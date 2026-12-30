using System.Text;
using System.Security.Cryptography;
using System.Text.Json;

namespace Crafto.Agent;

/// <summary>Read-only MCP configuration shared by discovery, explicit probes, and agent runs.</summary>
internal static class MafMcpConfig
{
    private static readonly byte[] IdentityKey = RandomNumberGenerator.GetBytes(32);
    private const string FileName = "mcp.json";
    private const int MaxConfigBytes = 1024 * 1024;
    private const int MaxServerNameLength = 128;

    public static string WorkspaceConfigPath(string workspace)
        => Path.Combine(AgentResourcePaths.WorkspaceConfigDirectory(workspace), FileName);

    public static IReadOnlyList<MafMcpServerEntry> Load(string workspace, bool trustWorkspace,
        string? agentDir = null, string? legacyAgentDir = null)
    {
        var servers = new Dictionary<string, MafMcpServerEntry>(StringComparer.Ordinal);
        var namespaces = new HashSet<string>(StringComparer.Ordinal);

        // A Crafto file replaces the legacy file in its own scope, even if empty or malformed.
        // Do not resurrect old servers after removal, or when a new file can no longer be parsed.
        if (!ReadConfig(Path.Combine(agentDir ?? AgentResourcePaths.UserDirectory, FileName), false, !Crafto.Abstractions.PlainWorkspace.IsProject(workspace) || !trustWorkspace))
        {
            // The last Pi-based desktop release also used the plain workspace root for user resources.
            if ((agentDir is not null || legacyAgentDir is not null ||
                    !ReadConfig(Path.Combine(Crafto.Abstractions.PlainWorkspace.Root, FileName), false, false))
                && (legacyAgentDir ?? (agentDir is null ? AgentResourcePaths.LegacyUserDirectory : null)) is { } legacy)
                ReadConfig(Path.Combine(legacy, FileName), false, false);
        }
        if (trustWorkspace && Crafto.Abstractions.PlainWorkspace.IsProject(workspace)
            && !ReadConfig(WorkspaceConfigPath(workspace), true, true))
            ReadConfig(Path.Combine(AgentResourcePaths.LegacyWorkspaceConfigDirectory(workspace), FileName), true, false);
        return servers.Values.ToArray();

        // Return false only when absent, so an unreadable Crafto file also prevents legacy fallback.
        bool ReadConfig(string path, bool project, bool canEdit)
        {
            try
            {
                var attributes = File.GetAttributes(path);
                if (attributes.HasFlag(FileAttributes.Directory)) return true;
                canEdit = canEdit && !attributes.HasFlag(FileAttributes.ReparsePoint)
                    && !File.GetAttributes(Path.GetDirectoryName(path)!).HasFlag(FileAttributes.ReparsePoint);
                var length = new FileInfo(path).Length;
                if (length is <= 0 or > MaxConfigBytes) return true;
                using var stream = File.OpenRead(path);
                var bytes = new byte[(int)length + 1];
                var count = stream.ReadAtLeast(bytes, bytes.Length, false);
                if (count != length) return true; // File changed while reading it.
                var offset = bytes.AsSpan(0, count).StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
                using var document = JsonDocument.Parse(bytes.AsMemory(offset, count - offset));
                if (document.RootElement.ValueKind != JsonValueKind.Object
                    || !document.RootElement.TryGetProperty("mcpServers", out var entries)
                    || entries.ValueKind != JsonValueKind.Object)
                    return true;

                foreach (var entry in entries.EnumerateObject())
                {
                    var name = entry.Name;
                    var raw = entry.Value;
                    if (name.Length is 0 or > MaxServerNameLength || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-'))
                        || raw.ValueKind != JsonValueKind.Object)
                        continue;

                    var previous = servers.GetValueOrDefault(name);
                    var isPatch = project && !raw.TryGetProperty("type", out _)
                        && !raw.TryGetProperty("url", out _) && !raw.TryGetProperty("command", out _);
                    if (isPatch && (previous is null || raw.EnumerateObject().Any(
                            property => property.Name is not ("enabled" or "exposure" or "toolExposure"))))
                        continue;
                    if (ReadServer(raw, isPatch ? previous!.Config : null, project) is not { } config) continue;

                    // Legacy MCP names normalize '-' to '_' in their tool namespace.
                    if (previous is not null || namespaces.Add(name.Replace('-', '_')))
                    {
                        var material = string.Join('\n', workspace, path, name, isPatch ? previous?.Identity : null, raw.GetRawText());
                        var identity = Convert.ToHexString(HMACSHA256.HashData(IdentityKey, Encoding.UTF8.GetBytes(material)));
                        servers[name] = new(name, config, project, canEdit && !isPatch, identity);
                    }
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // Never reveal paths, credentials, or raw parse errors in discovery or startup.
            }
            return true;
        }
    }

    private static MafMcpServerConfig? ReadServer(JsonElement raw, MafMcpServerConfig? baseline, bool project)
    {
        var enabled = baseline?.Enabled ?? true;
        var exposure = baseline?.Exposure;
        var overrides = baseline?.ToolExposure;
        if (raw.TryGetProperty("enabled", out var flag))
        {
            if (flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
            enabled = flag.GetBoolean();
        }
        if (raw.TryGetProperty("exposure", out var mode))
        {
            if (!IsExposure(exposure = AsString(mode))) return null;
        }
        if (raw.TryGetProperty("toolExposure", out var modes))
        {
            overrides = ReadStringMap(modes);
            if (overrides is null || !overrides.Values.All(IsExposure)) return null;
        }

        var config = (baseline ?? new()) with { Enabled = enabled, Exposure = exposure, ToolExposure = overrides };
        if (baseline is not null) return config;

        if (raw.TryGetProperty("timeout", out var timeout))
        {
            if (timeout.ValueKind != JsonValueKind.Number || !timeout.TryGetDouble(out var seconds)
                || !double.IsFinite(seconds) || seconds <= 0)
                return null;
            config = config with { Timeout = seconds };
        }
        if (raw.TryGetProperty("description", out var description) && AsString(description) is null) return null;
        config = config with { Protocol = ReadString(raw, "protocol") };

        var type = ReadString(raw, "type");
        if (type is null && raw.TryGetProperty("type", out _)) return null;
        if (raw.TryGetProperty("url", out var url))
        {
            if (type is not (null or "http" or "streamable-http") || raw.TryGetProperty("command", out _)
                || !Uri.TryCreate(AsString(url), UriKind.Absolute, out var endpoint)
                || (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps) || endpoint.UserInfo.Length != 0)
                return null;
            var auth = raw.TryGetProperty("auth", out _);
            if (project && auth) return null;
            var oauth = raw.TryGetProperty("oauth", out var oauthElement) && oauthElement.ValueKind != JsonValueKind.Null;
            Dictionary<string, string>? headers = null;
            if (raw.TryGetProperty("headers", out var fields) && (headers = ReadStringMap(fields)) is null) return null;
            return config with { Endpoint = endpoint, Headers = headers, HasUnsupportedAuth = auth || oauth };
        }

        if (type is not (null or "stdio") || ReadString(raw, "command") is not { Length: > 0 } command) return null;
        List<string>? args = null;
        if (raw.TryGetProperty("args", out var argv))
        {
            if (argv.ValueKind != JsonValueKind.Array) return null;
            args = [];
            foreach (var arg in argv.EnumerateArray())
            {
                if (AsString(arg) is not { } text) return null;
                args.Add(text);
            }
        }
        Dictionary<string, string>? env = null;
        if (raw.TryGetProperty("env", out var variables) && (env = ReadStringMap(variables)) is null) return null;
        string? cwd = null;
        if (raw.TryGetProperty("cwd", out var workingDir) && (cwd = AsString(workingDir)) is null) return null;
        return config with { Command = command, Args = args, Env = env, Cwd = cwd };
    }

    private static bool IsExposure(string? mode) => mode is "direct" or "hidden" or "deferred" or "codemode" or "codemode-deferred";
    private static string? AsString(JsonElement element) => element.ValueKind == JsonValueKind.String ? element.GetString() : null;
    private static string? ReadString(JsonElement owner, string key) => owner.TryGetProperty(key, out var value) ? AsString(value) : null;

    private static Dictionary<string, string>? ReadStringMap(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (AsString(property.Value) is not { } value) return null;
            values[property.Name] = value;
        }
        return values;
    }

    // Literals, $VAR, ${VAR}, $$ and $! remain compatible. Shell commands are never resolved.
    internal static string? ResolveValue(string template)
    {
        if (template.StartsWith('!')) return null;
        if (!template.Contains('$')) return template;

        var value = new StringBuilder(template.Length);
        var rest = template.AsSpan();
        while (rest.IndexOf('$') is var dollar && dollar >= 0)
        {
            value.Append(rest[..dollar]);
            rest = rest[(dollar + 1)..];
            if (!rest.IsEmpty && rest[0] is '$' or '!')
            {
                value.Append(rest[0]);
                rest = rest[1..];
                continue;
            }

            ReadOnlySpan<char> name = default;
            if (!rest.IsEmpty && rest[0] == '{' && rest.IndexOf('}') is var end && end >= 0)
            {
                var candidate = rest[1..end];
                if (candidate.Length > 0 && EnvNameLength(candidate) == candidate.Length) name = candidate;
                else value.Append('$').Append(rest[..(end + 1)]);
                rest = rest[(end + 1)..];
                if (name.IsEmpty) continue;
            }
            else if (EnvNameLength(rest) is var length && length > 0)
            {
                name = rest[..length];
                rest = rest[length..];
            }

            if (name.IsEmpty) value.Append('$');
            else if (Environment.GetEnvironmentVariable(name.ToString()) is { Length: > 0 } resolved) value.Append(resolved);
            else return null;
        }
        return value.Append(rest).ToString();
    }

    private static int EnvNameLength(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty || !(char.IsAsciiLetter(text[0]) || text[0] == '_')) return 0;
        var length = 1;
        while (length < text.Length && (char.IsAsciiLetterOrDigit(text[length]) || text[length] == '_')) length++;
        return length;
    }
}

internal sealed record MafMcpServerEntry(string Name, MafMcpServerConfig Config, bool IsProjectScope, bool CanEdit, string Identity);

internal sealed record MafMcpServerConfig
{
    public bool Enabled { get; init; } = true;
    public string? Exposure { get; init; }
    public IReadOnlyDictionary<string, string>? ToolExposure { get; init; }
    public double Timeout { get; init; } = 60;
    public string? Protocol { get; init; }
    public string? Command { get; init; }
    public IReadOnlyList<string>? Args { get; init; }
    public IReadOnlyDictionary<string, string>? Env { get; init; }
    public string? Cwd { get; init; }
    public Uri? Endpoint { get; init; }
    public IReadOnlyDictionary<string, string>? Headers { get; init; }
    public bool HasUnsupportedAuth { get; init; }

    public bool MayExposeDirectTools => Exposure == "direct" || ToolExposure?.Values.Contains("direct") == true;

    public bool ExposesDirectTool(string name)
    {
        // An exact match wins; otherwise the first matching wildcard wins. Missing exposure is not direct.
        if (ToolExposure is not null)
        {
            if (ToolExposure.TryGetValue(name, out var exact)) return exact == "direct";
            foreach (var (pattern, exposure) in ToolExposure)
                if (MatchesWildcard(pattern, name)) return exposure == "direct";
        }
        return Exposure == "direct";
    }

    private static bool MatchesWildcard(ReadOnlySpan<char> pattern, ReadOnlySpan<char> name)
    {
        var first = pattern.IndexOf('*');
        if (first < 0 || !name.StartsWith(pattern[..first], StringComparison.Ordinal)) return false;
        var last = pattern.LastIndexOf('*');
        var suffix = pattern[(last + 1)..];
        if (name.Length < first + suffix.Length || !name.EndsWith(suffix, StringComparison.Ordinal)) return false;
        if (first == last) return true;
        var needle = pattern[(first + 1)..last];
        var middle = name[first..(name.Length - suffix.Length)];
        foreach (var part in needle.Split('*'))
        {
            var literal = needle[part];
            if (literal.IsEmpty) continue;
            var index = middle.IndexOf(literal, StringComparison.Ordinal);
            if (index < 0) return false;
            middle = middle[(index + literal.Length)..];
        }
        return true;
    }
}
