using Crafto.Abstractions;
using Crafto.Storage;
using System.Diagnostics;
using Xunit;

namespace Crafto.Agent.Tests;

public sealed class SkillMarketTests : IDisposable
{
    private const string FinderPath = "/usr/bin:/bin:/usr/sbin:/sbin";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("crafto-market-");
    private readonly HttpClient _http = new(new OfflineMarket());
    private readonly JsonSettingsProvider _settings;
    private readonly string _npx;

    public SkillMarketTests()
    {
        _settings = new JsonSettingsProvider(Path.Combine(_root.FullName, "settings.json"));
        _settings.Current.WorkspacePath = _root.FullName;
        _settings.Current.NpmRegistry = "https://registry.invalid";
        _npx = Path.Combine(_root.FullName, "npx");
    }

    public void Dispose()
    {
        _http.Dispose();
        _root.Delete(recursive: true);
    }

    [Fact]
    public void FinderPathFindsUserInstallationAndPreservesTerminalSelection()
    {
        if (!OperatingSystem.IsMacOS()) return;

        var bin = Path.Combine(_root.FullName, ".nvm", "versions", "node", "v22.10.0", "bin");
        Directory.CreateDirectory(bin);
        Script(Path.Combine(bin, "node"), "printf fixture");
        foreach (var tool in new[] { "npm", "npx" })
        {
            Script(Path.Combine(bin, tool), "exec /usr/bin/env node");
        }

        var candidates = NodeToolPath.Candidates(_root.FullName).Where(dir => dir.StartsWith(_root.FullName));
        var path = NodeToolPath.Extend(FinderPath, candidates);
        Assert.Equal($"{FinderPath}:{bin}", path);
        Assert.Equal(path, NodeToolPath.Extend(path, [".", "node_modules/.bin", bin]));
        Assert.Equal(FinderPath, NodeToolPath.Extend(FinderPath, [".", "node_modules/.bin"]));
        foreach (var tool in new[] { "npm", "npx" })
        {
            var start = new ProcessStartInfo("/usr/bin/env")
            {
                WorkingDirectory = _root.FullName, UseShellExecute = false, RedirectStandardOutput = true,
            };
            start.ArgumentList.Add(tool);
            start.Environment["PATH"] = path;
            using var process = Process.Start(start)!;
            Assert.True(process.WaitForExit(5000));
            Assert.Equal(0, process.ExitCode);
            Assert.Equal("fixture", process.StandardOutput.ReadToEnd());
        }
    }

    [Fact]
    public async Task SearchInstallAndRescanFromDisk()
    {
        if (OperatingSystem.IsWindows()) return;

        Script(_npx, """
            test "$*" = '-y skills add demo/repo --skill example -y'
            test "$npm_config_registry" = 'https://registry.invalid'
            /bin/mkdir -p .agents/skills/example
            printf '%s\n' '---' 'name: example' 'description: offline' '---' 'Hello' > .agents/skills/example/SKILL.md
            """);
        var store = new SkillMarketStore(_settings, _http, _npx, 5000);
        var skill = Assert.Single((await store.SearchAsync("example")).Items);
        Assert.Equal("offline", skill.Description);
        var target = CapabilityScanner.ScanMaf(_settings.Current, [], _root.FullName).SkillsRoot;
        var result = await store.InstallAsync(skill, target);
        Assert.True(result.Success, result.Message);
        var fresh = CapabilityScanner.ScanMaf(new AssistantSettings { WorkspacePath = _root.FullName }, [], _root.FullName);
        var installed = Assert.Single(fresh.Skills, item => item.IsProjectScope);
        Assert.Equal("example", installed.Name);
        Assert.Equal("offline", installed.Description);
        Assert.Equal(Path.Combine(target, "example"), installed.Directory);
    }

    [Theory]
    [InlineData(null, "找不到 npx", "Node.js")]
    [InlineData("exec /bin/sleep 5", "超时", "代理")]
    [InlineData("printf '\\033[32m███████╗\\033[0m\\n│  fatal: unable to access github.com: Failed to connect to github.com port 443 after 75016 ms\\n[1G[J■  Canceled\\n[?25h'; exit 1", "Git 无法连接 github.com:443", "代理")]
    [InlineData("exit 7", "退出码 7", "无输出")]
    [InlineData("printf problem >&2; printf detail; exit 8", "退出码 8", "problem\ndetail")]
    [InlineData("printf 'env: node: No such file' >&2; exit 127", "退出码 127", "Node.js")]
    [InlineData("/bin/mkdir -p .agents/skills/incomplete", "SKILL.md", "重试")]
    public async Task InstallFailureDistinguishesSpawnTimeoutAndExit(string? script, string reason, string detail)
    {
        if (OperatingSystem.IsWindows()) return;

        if (script is not null) Script(_npx, script);
        var store = new SkillMarketStore(_settings, _http, _npx, script == "exec /bin/sleep 5" ? 200 : 5000);
        var item = Assert.Single((await store.SearchAsync("example")).Items);
        var target = Path.Combine(_root.FullName, "skills");
        var result = await store.InstallAsync(item, target);
        Assert.False(result.Success);
        Assert.Contains(reason, result.Message);
        Assert.Contains(detail, result.Message);
        Assert.DoesNotContain("退出码 -1", result.Message);
        Assert.False(Directory.Exists(target));
    }

    [Theory]
    [InlineData("https_proxy", "http://localhost:3128", true)]
    [InlineData("ALL_PROXY", "socks5h://localhost:1080", true)]
    [InlineData("NO_PROXY", "localhost,.github.com", true)]
    [InlineData("no_proxy", "*", true)]
    [InlineData("no_proxy", "localhost,127.0.0.1", false)]
    [InlineData("GIT_CONFIG_COUNT", "2", true)]
    [InlineData("GIT_CONFIG_PARAMETERS", "", true)]
    public void ExplicitProxyPolicyTakesPrecedence(string key, string value, bool expected)
        => Assert.Equal(expected, MacGitProxy.HasOverride(name => name == key ? value : null));

    [Fact]
    public void TerminalControlCodesAndBannerAreNotShown()
    {
        var output = SkillMarketStore.CleanOutput("\x1b[32m███████╗\x1b[0m\n│  fatal: connection refused\r[1G[J■  Canceled\n[?25h");
        Assert.Equal("fatal: connection refused\nCanceled", output);
    }

    private static void Script(string path, string body)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        File.WriteAllText(path, $"#!/bin/sh\nset -eu\n{body}\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
    }

    private sealed class OfflineMarket : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage
            {
                Content = new StringContent(request.RequestUri!.AbsolutePath == "/api/search"
                    ? """{"skills":[{"source":"demo/repo","skillId":"example"}]}"""
                    : """<meta name="description" content="offline">"""),
            });
    }
}
