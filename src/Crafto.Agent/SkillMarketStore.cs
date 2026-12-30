using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Crafto.Abstractions;
using Crafto.Storage;

namespace Crafto.Agent;

/// <summary>
/// skills.sh 的读写两头：
/// <list type="bullet">
/// <item>搜索走 <c>GET /api/search?q=…&amp;limit=20</c>——这是官方 CLI 自己用的接口，
/// 返回 <c>id / source / skillId / installs</c>，但<b>没有描述</b>；</item>
/// <item>描述逐个从技能详情页的 <c>&lt;meta name="description"&gt;</c> 补，那正是 SKILL.md
/// 里 frontmatter 的 description；</item>
/// <item>安装不自己拼 raw URL：技能在仓库里的路径是任意的（<c>skills/engineering/tdd/</c>），
/// 由官方 CLI 解析最稳，装完再整目录拷进本应用的技能目录。</item>
/// </list>
/// </summary>
public sealed partial class SkillMarketStore : ISkillMarket
{
    private const string SearchEndpoint = "https://skills.sh/api/search";
    private const string SiteBase = "https://skills.sh";

    /// <summary>接口上限 20；再多也没意义，一屏放不下。</summary>
    private const int ResultLimit = 20;

    /// <summary>描述要一页一页抓，并发 6 个比较稳：20 条大约一两秒。</summary>
    private const int DescriptionConcurrency = 6;

    /// <summary>下面这个接口对少于 2 个字符的查询直接返回 400。</summary>
    private const int MinQueryLength = 2;

    private readonly ISettingsProvider _settings;
    private readonly HttpClient _http;
    private readonly string _npx;
    private readonly int _timeoutMs;

    public SkillMarketStore(ISettingsProvider settings)
        : this(settings, CreateHttp(), OperatingSystem.IsWindows() ? "npx.cmd" : "npx", 180_000) { }

    internal SkillMarketStore(ISettingsProvider settings, HttpClient http, string npx, int timeoutMs)
        => (_settings, _http, _npx, _timeoutMs) = (settings, http, npx, timeoutMs);

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Crafto/1.0 (skills market)");
        return http;
    }

    public async Task<AgentSkillSearchResult> SearchAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        var keyword = (query ?? string.Empty).Trim();
        if (keyword.Length < MinQueryLength)
        {
            return AgentSkillSearchResult.Empty;
        }

        var url = $"{SearchEndpoint}?q={Uri.EscapeDataString(keyword)}&limit={ResultLimit}";
        using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return AgentSkillSearchResult.Empty;
        }

        await using var stream = await response.Content
            .ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var root = await JsonNode
            .ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

        if (root?["skills"] is not JsonArray array)
        {
            return AgentSkillSearchResult.Empty;
        }

        var items = new List<AgentSkillMarketItem>(array.Count);
        foreach (var entry in array)
        {
            var source = ReadString(entry?["source"]);
            var skillId = ReadString(entry?["skillId"]);
            if (source.Length == 0 || skillId.Length == 0)
            {
                continue;
            }

            var name = ReadString(entry?["name"]);
            var installs = entry?["installs"]?.GetValue<int>() ?? 0;

            items.Add(new AgentSkillMarketItem(
                source,
                skillId,
                name.Length == 0 ? skillId : name,
                installs,
                string.Empty,
                $"{SiteBase}/{source}/{skillId}"));
        }

        var filled = await FillDescriptionsAsync(items, cancellationToken).ConfigureAwait(false);
        return new AgentSkillSearchResult(
            filled.OrderByDescending(item => item.Installs).ToList());
    }

    /// <summary>搜索接口不带描述，逐个去详情页补。抓不到就留空，不影响列表。</summary>
    private async Task<List<AgentSkillMarketItem>> FillDescriptionsAsync(
        List<AgentSkillMarketItem> items,
        CancellationToken cancellationToken)
    {
        if (items.Count == 0)
        {
            return items;
        }

        using var gate = new SemaphoreSlim(DescriptionConcurrency);
        var slots = new AgentSkillMarketItem?[items.Count];

        var tasks = items.Select(async (item, index) =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var description = await FetchDescriptionAsync(item.Url, cancellationToken)
                    .ConfigureAwait(false);
                slots[index] = description.Length == 0 ? item : item with { Description = description };
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return slots.Where(slot => slot is not null).Select(slot => slot!).ToList();
    }

    private async Task<string> FetchDescriptionAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            var html = await _http.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
            return ExtractDescription(html);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            // 详情页抓不到只是少了句描述，别让整条搜索失败。
            return string.Empty;
        }
    }

    /// <summary>
    /// 页面里同名 meta 有好几个（description / og:description / twitter:description），
    /// 取第一个 name="description" 就是 SKILL.md 那份原文。
    /// </summary>
    private static string ExtractDescription(string html)
    {
        foreach (Match meta in MetaTagPattern().Matches(html))
        {
            var tag = meta.Value;
            if (!tag.Contains("name=\"description\"", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var content = ContentAttributePattern().Match(tag);
            if (content.Success)
            {
                return WebUtility.HtmlDecode(content.Groups[1].Value).Trim();
            }
        }

        return string.Empty;
    }

    public async Task<AgentSkillInstallResult> InstallAsync(
        AgentSkillMarketItem item,
        string skillsRoot,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(skillsRoot))
        {
            return new AgentSkillInstallResult(false, "技能目录不可用，先选一个工作区。");
        }

        // 用一个一次性目录当 cwd：CLI 会把技能落到 <cwd>/.agents/skills/<name>，
        // 顺带写一份 skills-lock.json，都留在临时目录里，不碰用户的项目。
        var sandbox = Path.Combine(
            Path.GetTempPath(),
            "crafto-skill-" + Guid.NewGuid().ToString("N")[..8]);

        try
        {
            Directory.CreateDirectory(sandbox);

            var error = await RunNpxAsync(sandbox, item, cancellationToken).ConfigureAwait(false);
            if (error is not null) return new AgentSkillInstallResult(false, error);

            var landed = Path.Combine(sandbox, ".agents", "skills");
            var directories = Directory.Exists(landed)
                ? Directory.GetDirectories(landed).Where(dir => File.Exists(Path.Combine(dir, "SKILL.md"))).ToArray()
                : [];

            if (directories.Length == 0)
            {
                return new AgentSkillInstallResult(
                    false,
                    "未找到技能文件 SKILL.md，请检查仓库中的技能名和网络后重试。");
            }

            // 正常只会有一个；多个时取名字最接近的那个，免得把整仓库搬进来。
            var source = directories.FirstOrDefault(directory =>
                    string.Equals(
                        Path.GetFileName(directory),
                        ToSlug(item.SkillId),
                        StringComparison.OrdinalIgnoreCase))
                ?? directories[0];

            var target = CapabilityInstaller.InstallSkill(source, skillsRoot);

            return new AgentSkillInstallResult(true, $"已装到 {target}");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new AgentSkillInstallResult(false, "装不上：" + exception.Message);
        }
        finally
        {
            TryDelete(sandbox);
        }
    }

    private async Task<string?> RunNpxAsync(
        string workingDirectory,
        AgentSkillMarketItem item,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var startInfo = new ProcessStartInfo
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        if (OperatingSystem.IsWindows())
        {
            // npm installs a .cmd shim. Use raw cmd quoting rather than .NET's executable argument quoting.
            startInfo.FileName = Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe";
            startInfo.Arguments = $"/d /s /v:off /c \"{QuoteCmdValue(_npx)} -y skills add {QuoteCmdValue(item.Source)} --skill {QuoteCmdValue(item.SkillId)} -y\"";
        }
        else
        {
            startInfo.FileName = _npx;
            foreach (var argument in new[] { "-y", "skills", "add", item.Source, "--skill", item.SkillId, "-y" })
                startInfo.ArgumentList.Add(argument);
        }

        // Keep inherited proxies, including loopback proxies used to reach skills.sh and GitHub.
        if (_settings.Current.NpmRegistry is { } registry)
            startInfo.Environment["npm_config_registry"] = registry;
        else
            startInfo.Environment.Remove("npm_config_registry");

        startInfo.Environment["NO_COLOR"] = "1";
        var additions = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        await Task.Run(() => MacGitProxy.Apply(additions, workingDirectory, item.Source), cancellationToken).ConfigureAwait(false);
        foreach (var (key, value) in additions) startInfo.Environment[key] = value;
        cancellationToken.ThrowIfCancellationRequested();

        Process? started;
        try { started = Process.Start(startInfo); }
        catch (Exception ex) when (ex is Win32Exception { NativeErrorCode: 2 } or FileNotFoundException)
        {
            return "找不到 npx 或其解释器。" + NodeHint;
        }
        using var process = started ?? throw new InvalidOperationException("无法启动 npx。");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(_timeoutMs));
        var token = deadline.Token;
        try
        {
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync(token);
            var stderr = process.StandardError.ReadToEndAsync(token);
            await Task.WhenAll(process.WaitForExitAsync(token), stdout, stderr).WaitAsync(token).ConfigureAwait(false);
            return DescribeProcessResult(process.ExitCode, $"{stderr.Result}\n{stdout.Result}");
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                // The child may have exited just before cancellation.
            }

            cancellationToken.ThrowIfCancellationRequested();
            return $"npx 安装超时（{Math.Ceiling(_timeoutMs / 1000d)} 秒），请检查 npm 源、代理和 GitHub 连接后重试。";
        }
    }

    private const string NodeHint = "请安装 Node.js（含 npm），确认 node -v 和 npx -v 可用，再重启 Crafto。";

    private static string? DescribeProcessResult(int exitCode, string rawOutput)
    {
        if (exitCode == 0) return null;
        var status = $"npx 退出码 {exitCode}";
        // CLI 在非 TTY 下也会把错误写到 stdout。限制通知长度，避免整段日志挤掉市场页面。
        var output = CleanOutput(rawOutput);
        if (output.Length == 0)
        {
            return $"{status}，无输出。请检查 npx -v、npm 源和 GitHub 连接后重试。";
        }

        if (exitCode == 127 && output.Contains("node", StringComparison.OrdinalIgnoreCase))
        {
            return $"{status}：找不到 node。" + NodeHint;
        }

        var fatal = output.Split('\n').FirstOrDefault(line => line.Contains("fatal:", StringComparison.OrdinalIgnoreCase));
        if (fatal is not null)
        {
            if (fatal.Contains("github.com", StringComparison.OrdinalIgnoreCase) &&
                (fatal.Contains("Failed to connect", StringComparison.OrdinalIgnoreCase) ||
                 fatal.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
                 fatal.Contains("Couldn't connect", StringComparison.OrdinalIgnoreCase)))
            {
                return "Git 无法连接 github.com:443，未能下载技能仓库。请检查网络和 GitHub 代理后重试；更换 npm 源不能解决 Git 连接问题。";
            }
            output = fatal;
        }

        return $"{status}：" + (output.Length > 600 ? output[..300] + "…" + output[^300..] : output);
    }

    internal static string CleanOutput(string text)
    {
        var lines = TerminalEscape().Replace(text, "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        return string.Join('\n', lines.Select(line => line.Trim(' ', '\t', '│', '┌', '└', '■'))
            .Where(line => line.Length > 0 && !line.Contains('█') && !line.Contains('═') &&
                           !line.StartsWith("Tip:", StringComparison.OrdinalIgnoreCase) &&
                           !line.Equals("skills", StringComparison.OrdinalIgnoreCase)));
    }

    [GeneratedRegex(@"(?:\x1b\[|\x9b)[0-?]*[ -/]*[@-~]|\[(?:\d+G|J|\?25[hl])")]
    private static partial Regex TerminalEscape();

    private static string QuoteCmdValue(string value)
    {
        // A .cmd shim forwards its arguments through cmd again; don't accept expansion or shell syntax.
        if (value.Any(c => char.IsControl(c) || c is '"' or '%' or '!' or '^' or '&' or '|' or '<' or '>' or '(' or ')'))
            throw new ArgumentException("技能来源或名称包含 Windows 命令不支持的字符。");
        return "\"" + value + new string('\\', value.Length - value.TrimEnd('\\').Length) + "\"";
    }

    /// <summary>CLI 落盘时会把名字转成 slug（小写、空格改连字符）。</summary>
    private static string ToSlug(string name)
    {
        var lowered = name.ToLowerInvariant().Replace(' ', '-').Replace('_', '-');
        var cleaned = SlugNoisePattern().Replace(lowered, "-");
        return cleaned.Trim('-');
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 临时目录删不掉不影响结果，交给系统清理。
        }
    }

    private static string ReadString(JsonNode? node)
        => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : string.Empty;

    [GeneratedRegex("<meta\\s[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex MetaTagPattern();

    [GeneratedRegex("content=\"([^\"]*)\"", RegexOptions.IgnoreCase)]
    private static partial Regex ContentAttributePattern();

    [GeneratedRegex("[^a-z0-9-]+")]
    private static partial Regex SlugNoisePattern();
}
