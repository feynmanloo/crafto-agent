using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Crafto.Abstractions;
using Crafto.Agent.Tools;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ProtocolTool = ModelContextProtocol.Protocol.Tool;

namespace Crafto.Agent;

/// <summary>Per-run MCP clients. Crafto owns configuration; only direct tools are exposed to MAF.</summary>
internal sealed class MafMcpSession : IAsyncDisposable
{
    private const int MaxModelToolNameLength = 64;
    private const int MaxToolNameLength = 256;
    private const int MaxToolSchemaLength = 64 * 1024;
    private const int MaxToolPages = 32;
    private const int MaxToolsPerServer = 256;
    private static readonly TimeSpan DiscoveryTimeout = TimeSpan.FromSeconds(20);

    private readonly Connection[] _connections;

    private MafMcpSession(Connection[] connections, IReadOnlyList<MafMcpTool> tools)
        => (_connections, Tools) = (connections, tools);

    public IReadOnlyList<MafMcpTool> Tools { get; }
    internal int ConnectedServerCount => _connections.Length;

    public static Task<MafMcpSession> ConnectAsync(AssistantSettings settings, AgentRunRequest request, CancellationToken token)
        => ConnectAsync(settings, request, null, token);

    internal static async Task<MafMcpSession> ConnectAsync(AssistantSettings settings, AgentRunRequest request,
        string? agentDir, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (request.Permission is not (PermissionMode.Workspace or PermissionMode.FullAccess)
            || (request.Permission == PermissionMode.Workspace && request.ApprovalGate is null)
            || ResolveWorkspace(request.WorkspacePath) is not { } cwd)
            return new([], []);

        var entries = MafMcpConfig.Load(cwd, settings.TrustWorkspace, agentDir);
        var approved = new List<MafMcpServerEntry>();
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (!entry.Config.Enabled || !entry.Config.MayExposeDirectTools) continue;
            if (request.Permission == PermissionMode.Workspace)
            {
                var config = entry.Config;
                var target = DescribeTarget(config, cwd);
                var scope = entry.IsProjectScope ? "项目级（可覆盖同名用户配置）" : "用户级";
                var warning = config.Endpoint is null
                    ? "将运行配置中的本地进程及其参数；该进程不受工作区权限限制。"
                    : "将连接配置的远程服务器，并发送其配置的请求头。";
                var keys = config.Endpoint is null ? config.Env?.Keys : config.Headers?.Keys;
                var names = string.Join("、", (keys ?? []).Take(12).Select(key => SafeDisplay(key, 80)));
                var reason = $"{warning} 来源：{scope}。目标：{target}。"
                    + (names.Length == 0 ? string.Empty : $" 配置的{(config.Endpoint is null ? "环境变量" : "请求头")}名称：{names}。值不显示。");
                var decision = await request.ApprovalGate!.RequestAsync(new ToolApprovalRequest(request.SessionId,
                    $"mcp_connect__{entry.Name}", $"连接 MCP · {entry.Name}", $"{{\"server\":\"{entry.Name}\"}}",
                    reason, request.Permission) { AllowReuse = false }, token).ConfigureAwait(false);
                if (!decision.Allowed || decision.CorrectedArguments is not null) continue;
            }
            approved.Add(entry);
        }

        using var slots = new SemaphoreSlim(3);
        using var discoveryBudget = CancellationTokenSource.CreateLinkedTokenSource(token);
        discoveryBudget.CancelAfter(DiscoveryTimeout);
        // Wait for all attempts, including on cancellation, so every partial connection is disposed.
        var results = await Task.WhenAll(approved.Select(async entry =>
        {
            try { await slots.WaitAsync(discoveryBudget.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return null; }
            try { return await TryConnectAsync(entry, cwd, discoveryBudget.Token).ConfigureAwait(false); }
            finally { slots.Release(); }
        })).ConfigureAwait(false);
        var connections = results.OfType<Connection>().ToArray();
        try
        {
            token.ThrowIfCancellationRequested();
            var disabled = new HashSet<string>(settings.DisabledTools, StringComparer.Ordinal);
            var names = new HashSet<string>(StringComparer.Ordinal);
            var tools = new List<MafMcpTool>();
            foreach (var connection in connections)
            {
                foreach (var tool in connection.DirectTools)
                {
                    token.ThrowIfCancellationRequested();
                    var name = CreateToolName(connection.Entry.Name, tool.Name, names);
                    if (names.Add(name) && !disabled.Contains(name))
                        tools.Add(new MafMcpTool(connection.Client, tool, name, CallTimeout(connection.Entry.Config)));
                }
            }
            return new(connections, tools);
        }
        catch
        {
            await DisposeConnectionsAsync(connections).ConfigureAwait(false);
            throw;
        }
    }

    public static Task<McpProbeResult> ProbeAsync(AssistantSettings settings, string serverName, CancellationToken token)
        => ProbeAsync(settings, serverName, null, token);

    internal static async Task<McpProbeResult> ProbeAsync(AssistantSettings settings, string serverName,
        string? agentDir, CancellationToken token, string? expectedIdentity = null)
    {
        token.ThrowIfCancellationRequested();
        // In Workspace mode this is an explicit user action, not a background discovery mechanism.
        if (settings.Permission is not (PermissionMode.Workspace or PermissionMode.FullAccess))
            return McpProbeResult.Failed("只读模式不会连接 MCP 服务。");
        if (ResolveWorkspace(settings.WorkspacePath) is not { } cwd)
            return McpProbeResult.Failed("配置的工作区不可用。");

        var entry = MafMcpConfig.Load(cwd, settings.TrustWorkspace, agentDir)
            .FirstOrDefault(item => string.Equals(item.Name, serverName, StringComparison.Ordinal));
        if (entry is null || !entry.Config.Enabled)
            return McpProbeResult.Failed("未找到可用的 MCP 服务端配置。");
        if (expectedIdentity is not null && entry.Identity != expectedIdentity)
            return McpProbeResult.Failed("MCP 配置已变更。请重新扫描并核对目标，再点击检测。");

        await using var connection = await TryConnectAsync(entry, cwd, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (connection is null)
            return McpProbeResult.Failed("无法连接 MCP 服务端或读取其工具。请检查配置和服务状态。");

        var count = connection.DirectTools.Count;
        return new(true, count, count == 0
            ? "已连接，但没有直接暴露的工具。MAF 仅支持 exposure: direct。"
            : $"已连接 · {count} 个直接暴露的工具");
    }

    public async ValueTask DisposeAsync() => await DisposeConnectionsAsync(_connections).ConfigureAwait(false);

    private static Task DisposeConnectionsAsync(IEnumerable<Connection> connections)
        => Task.WhenAll(connections.Select(connection => connection.DisposeAsync().AsTask()));

    // Preserve existing names, including the suffix for long or colliding sanitized names,
    // so disabled-tool settings survive the runtime migration.
    internal static string CreateToolName(string server, string tool, IReadOnlySet<string> used)
    {
        var name = $"mcp__{server}__{tool}";
        name = string.Create(name.Length, name, static (chars, source) =>
        {
            for (var i = 0; i < chars.Length; i++)
                chars[i] = char.IsAsciiLetterOrDigit(source[i]) || source[i] == '_' ? source[i] : '_';
        });
        if (name.Length <= MaxModelToolNameLength && !used.Contains(name)) return name;
        var suffix = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{server}\0{tool}")))[..8];
        return $"{name[..Math.Min(name.Length, MaxModelToolNameLength - suffix.Length - 1)]}_{suffix}";
    }

    private static string? ResolveWorkspace(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return Directory.CreateDirectory(PlainWorkspace.Root).FullName;
            return Directory.Exists(path) ? Path.GetFullPath(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static async Task<Connection?> TryConnectAsync(MafMcpServerEntry entry, string cwd, CancellationToken token)
    {
        McpClient? client = null;
        HttpClient? http = null;
        try
        {
            token.ThrowIfCancellationRequested();
            var config = entry.Config;
            IClientTransport transport;
            if (config.Endpoint is { } endpoint)
            {
                if (config.HasUnsupportedAuth
                    || (config.Headers is { Count: > 0 } && !endpoint.IsLoopback && endpoint.Scheme != Uri.UriSchemeHttps))
                    return null;

                var headers = ResolveValues(config.Headers, StringComparer.OrdinalIgnoreCase);
                if (headers.ContainsKey("Host")) return null;
                // Do not follow redirects, perform an OAuth discovery flow, or switch to legacy SSE,
                // where the remote server could supply a different message endpoint.
                http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                {
                    Timeout = Timeout.InfiniteTimeSpan,
                };
                transport = new HttpClientTransport(new HttpClientTransportOptions
                {
                    Endpoint = endpoint,
                    TransportMode = HttpTransportMode.StreamableHttp,
                    AdditionalHeaders = headers,
                }, http);
            }
            else
            {
                var serverCwd = Path.GetFullPath(ExpandHome(config.Cwd ?? "."), cwd);
                var command = ExpandHome(config.Command!);
                if (command.Contains(Path.DirectorySeparatorChar) || command.Contains(Path.AltDirectorySeparatorChar))
                    command = Path.GetFullPath(command, serverCwd);
                var environmentComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
                var environment = new Dictionary<string, string?>(StdioClientTransportOptions.GetDefaultEnvironmentVariables(), environmentComparer);
                foreach (var (key, value) in ResolveValues(config.Env, environmentComparer)) environment[key] = value;
                transport = new StdioClientTransport(new StdioClientTransportOptions
                {
                    Command = command,
                    Arguments = config.Args?.Select(ExpandHome).ToArray(),
                    WorkingDirectory = serverCwd,
                    InheritEnvironmentVariables = false,
                    EnvironmentVariables = environment,
                    StandardErrorLines = _ => { },
                    ShutdownTimeout = TimeSpan.FromSeconds(1),
                });
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(DiscoveryTimeout);
            client = await McpClient.CreateAsync(transport, new McpClientOptions
            {
                ClientInfo = new Implementation { Name = "Crafto", Version = "1" },
                InitializationTimeout = DiscoveryTimeout,
                ProtocolVersion = config.Protocol == "2026-07-28" ? config.Protocol : null,
            }, cancellationToken: timeout.Token).ConfigureAwait(false);
            var tools = await ListDirectToolsAsync(client, config, timeout.Token).ConfigureAwait(false);
            return new(entry, client, http, tools);
        }
        catch (Exception)
        {
            // An offline or invalid server must not break unrelated servers or the chat run, and
            // raw transport exceptions (URLs, configured arguments, headers, stderr) must not escape.
            await DisposeClientAsync(client, http).ConfigureAwait(false);
            return null;
        }
    }

    private static async Task<IReadOnlyList<ProtocolTool>> ListDirectToolsAsync(McpClient client,
        MafMcpServerConfig config, CancellationToken token)
    {
        var tools = new List<ProtocolTool>();
        if (client.ServerCapabilities?.Tools is null) return tools;

        var names = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        for (var page = 0; page < MaxToolPages; page++)
        {
            var result = await client.ListToolsAsync(new ListToolsRequestParams { Cursor = cursor }, token).ConfigureAwait(false);
            foreach (var tool in result.Tools)
            {
                if (tool.Name.Length is 0 or > MaxToolNameLength || !names.Add(tool.Name)
                    || !config.ExposesDirectTool(tool.Name)
                    || tool.InputSchema.GetRawText().Length > MaxToolSchemaLength)
                    continue;
                tools.Add(tool);
                if (tools.Count == MaxToolsPerServer) return tools;
            }
            cursor = result.NextCursor;
            if (string.IsNullOrEmpty(cursor)) break;
        }
        return tools;
    }

    private static Dictionary<string, string> ResolveValues(IReadOnlyDictionary<string, string>? configured, StringComparer comparer)
    {
        var values = new Dictionary<string, string>(comparer);
        if (configured is null) return values;
        foreach (var (name, template) in configured)
        {
            // Credential templates never launch commands; only the explicit stdio command may run.
            if (MafMcpConfig.ResolveValue(template) is not { } value)
                throw new InvalidOperationException("无法解析 MCP 配置中的环境变量引用。");
            values[name] = value;
        }
        return values;
    }

    internal static string DescribeTarget(MafMcpServerConfig config, string cwd)
    {
        if (config.Endpoint is { } endpoint) return SafeDisplay($"{endpoint.Scheme}://{endpoint.Authority}", 240);
        try
        {
            var folder = Path.GetFullPath(ExpandHome(config.Cwd ?? "."), cwd);
            var command = ExpandHome(config.Command ?? string.Empty);
            if (command.Contains(Path.DirectorySeparatorChar) || command.Contains(Path.AltDirectorySeparatorChar))
                command = Path.GetFullPath(command, folder);
            return $"stdio · {SafeDisplay(command, 160)} · {SafeDisplay(folder, 160)} · {config.Args?.Count ?? 0} 个参数";
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return "stdio · 路径无效";
        }
    }

    private static string SafeDisplay(string value, int limit) => ToolText.Cap(new string(value.Where(c => !char.IsControl(c)).ToArray()), limit);

    private static string ExpandHome(string value)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (value == "~") return home;
        return value.StartsWith("~/", StringComparison.Ordinal)
            || (OperatingSystem.IsWindows() && value.StartsWith("~\\", StringComparison.Ordinal))
            ? Path.Combine(home, value[2..]) : value;
    }

    private static TimeSpan CallTimeout(MafMcpServerConfig config)
        => TimeSpan.FromSeconds(Math.Clamp(config.Timeout, 0.1, 600));

    private static async ValueTask DisposeClientAsync(McpClient? client, HttpClient? http)
    {
        try
        {
            if (client is not null) await client.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Cleanup is best effort and must not surface remote diagnostics.
        }
        finally
        {
            http?.Dispose();
        }
    }

    private sealed record Connection(MafMcpServerEntry Entry, McpClient Client, HttpClient? Http,
        IReadOnlyList<ProtocolTool> DirectTools) : IAsyncDisposable
    {
        private int _disposed;
        public ValueTask DisposeAsync() => Interlocked.Exchange(ref _disposed, 1) == 0
            ? DisposeClientAsync(Client, Http) : ValueTask.CompletedTask;
    }
}

internal sealed class MafMcpTool(McpClient client, ProtocolTool tool, string name, TimeSpan callTimeout) : IAgentTool
{
    public AgentToolInfo Info { get; } = new(name, ToolText.Cap(tool.Title ?? name, 160),
        ToolText.Cap(tool.Description ?? string.Empty, 2000), "MCP", RequiresApproval: true, Parameters: [])
    {
        IsMutating = true,
    };

    public JsonElement Schema => tool.InputSchema;

    // Runtime applies the per-call approval gate before invoking this descriptor.
    public async Task<string> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (invocation.Permission is not (PermissionMode.Workspace or PermissionMode.FullAccess))
            throw new InvalidOperationException("只读模式不会调用 MCP 工具。");

        var json = invocation.Json;
        if (json.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null or JsonValueKind.Undefined))
            throw new InvalidOperationException("MCP 工具参数必须是 JSON 对象。");

        var arguments = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (json.ValueKind == JsonValueKind.Object)
            foreach (var property in json.EnumerateObject()) arguments[property.Name] = property.Value;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(callTimeout);
        CallToolResult result;
        try
        {
            result = await client.CallToolAsync(new CallToolRequestParams { Name = tool.Name, Arguments = arguments },
                timeout.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException(timeout.IsCancellationRequested ? "MCP 工具调用超时。" : "MCP 工具调用失败。");
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (result.IsError == true) throw new InvalidOperationException("MCP 服务端报告工具调用失败。");

        var text = result.StructuredContent?.GetRawText()
            ?? string.Join('\n', result.Content.OfType<TextContentBlock>().Select(item => item.Text));
        if (result.Content.Any(item => item is not TextContentBlock))
            text += "\n[MCP 返回了非文本内容；当前只向模型转发文本或结构化 JSON。]";
        return ToolText.Cap(text.Trim());
    }
}
