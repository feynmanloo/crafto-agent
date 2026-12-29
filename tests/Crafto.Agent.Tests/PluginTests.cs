using Crafto.Abstractions;
using Pi.CodingAgent.Core;
using Xunit;

namespace Crafto.Agent.Tests;

/// <summary>
/// 插件相关的两层验证：
/// <list type="number">
/// <item>源解析 / 扩展入口发现是纯逻辑，直接断言；</item>
/// <item>真正的包（本地目录形态）能不能被 1.4.5 的进程内 JS 宿主加载——这是升级到 1.4.5 的全部理由，
/// 只测「装上了」不算数。</item>
/// </list>
/// </summary>
public sealed class PluginTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "crafto-plugin-" + Guid.NewGuid().ToString("n"));

    public PluginTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响断言。
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MarketInstallPersistsAndRediscoversPackageInRequestedScope(bool projectScope)
    {
        var settings = new TestSettings();
        settings.Current.WorkspacePath = _root;
        var agent = Path.Combine(_root, "agent");
        var root = projectScope ? Path.Combine(_root, ".pi") : agent;
        var runner = new FixtureNpm(root);
        var store = new PiPluginStore(settings, agent, runner);
        var result = await store.InstallAsync("npm:@test/fixture", projectScope);

        Assert.True(result.Ok, result.Detail);
        Assert.Contains("npm:@test/fixture", File.ReadAllText(Path.Combine(root, "settings.json")));
        var plugin = Assert.Single(new PiPluginStore(settings, agent, runner).ListInstalled());
        Assert.Equal(projectScope, plugin.IsProjectScope);
        Assert.Equal("@test/fixture", plugin.Name);
        Assert.Equal(Path.Combine(root, "npm", "node_modules", "@test", "fixture"), plugin.InstalledPath);
        Assert.Single(plugin.Extensions);
    }

    [Theory]
    [InlineData("npm-error", "E404")]
    [InlineData("missing-package", "package.json")]
    [InlineData("failed-write", "settings.json")]
    [InlineData("invalid-json", "settings.json")]
    [InlineData("untrusted", "受信任")]
    [InlineData("missing-workspace", "工作区")]
    public async Task FailedMarketInstallDoesNotReportSuccess(string failure, string reason)
    {
        var settings = new TestSettings();
        settings.Current.WorkspacePath = failure == "missing-workspace" ? Path.Combine(_root, "absent") : _root;
        settings.Current.TrustWorkspace = failure != "untrusted";
        var config = Path.Combine(_root, ".pi", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        if (failure == "invalid-json") File.WriteAllText(config, "{");
        if (failure == "failed-write") Directory.CreateDirectory(config);
        var runner = new FixtureNpm(Path.Combine(_root, ".pi"), failure);
        var store = new PiPluginStore(settings, Path.Combine(_root, "agent"), runner);
        var result = await store.InstallAsync("npm:@test/fixture", projectScope: true);

        Assert.False(result.Ok);
        Assert.Contains(reason, result.Detail);
        Assert.Contains("重试", result.Detail);
        Assert.Equal(failure is "failed-write" or "missing-package" or "npm-error", runner.Ran);
        if (failure == "invalid-json") Assert.Equal("{", File.ReadAllText(config));
        else Assert.False(File.Exists(config));
    }

    // 使用真实 pi 包管理器和 settings.json，只替换 npm 子进程，不访问网络和用户配置。
    private sealed class FixtureNpm(string root, string? failure = null) : IPackageCommandRunner
    {
        public bool Ran { get; private set; }

        public Task<string> RunAsync(string command, IReadOnlyList<string> arguments,
            PackageProcessOptions? options = null, CancellationToken cancellationToken = default)
        {
            Assert.Equal("npm", command);
            Assert.Contains("install", arguments);
            Assert.Contains("@test/fixture", arguments);
            Ran = true;
            if (failure == "npm-error")
            {
                throw new InvalidOperationException("npm exited 1: npm warn deprecated\nnpm error code E404");
            }

            if (failure != "missing-package")
            {
                var prefix = Path.Combine(root, "npm");
                Assert.Contains(prefix, arguments);
                var package = Path.Combine(prefix, "node_modules", "@test", "fixture");
                Directory.CreateDirectory(package);
                File.WriteAllText(Path.Combine(package, "package.json"),
                    """{"name":"@test/fixture","version":"1.0.0","pi":{"extensions":["./index.js"]}}""");
                File.WriteAllText(Path.Combine(package, "index.js"), "// fixture");
            }

            return Task.FromResult("");
        }
    }

    // ---- 源解析 ----

    [Theory]
    [InlineData("pi-memory", "npm:pi-memory")]
    [InlineData("@scope/pkg", "npm:@scope/pkg")]
    [InlineData("@scope/pkg@1.2.3", "npm:@scope/pkg@1.2.3")]
    [InlineData("npm:pi-web-access@0.46.0", "npm:pi-web-access@0.46.0")]
    [InlineData("git:github.com/a/b@v1", "git:github.com/a/b@v1")]
    [InlineData("github.com/a/b", "github.com/a/b")]
    [InlineData("https://github.com/a/b", "https://github.com/a/b")]
    [InlineData("./local-plugin", "./local-plugin")]
    [InlineData("D:\\work\\plugin", "D:\\work\\plugin")]
    public void NormalizesSourceLikePi(string input, string expected)
        => Assert.Equal(expected, PluginDiscovery.NormalizeSource(input));

    [Theory]
    [InlineData("npm:pi-memory", "pi-memory")]
    [InlineData("npm:@scope/pkg@1.2.3", "@scope/pkg")]
    [InlineData("npm:@scope/pkg", "@scope/pkg")]
    [InlineData("git:github.com/a/b", "github.com/a/b")]
    public void DisplayNameDropsPrefixAndVersion(string source, string expected)
        => Assert.Equal(expected, PluginDiscovery.DisplayName(source));

    [Fact]
    public void BlankSourceStaysBlank()
        => Assert.Equal(string.Empty, PluginDiscovery.NormalizeSource("   "));

    // ---- 扩展入口发现 ----

    [Fact]
    public void FindsExtensionsDeclaredInManifest()
    {
        var package = Path.Combine(_root, "pkg");
        Directory.CreateDirectory(Path.Combine(package, "src"));
        File.WriteAllText(Path.Combine(package, "package.json"), """
            { "name": "demo", "pi": { "extensions": ["./src/main.ts"] } }
            """);
        File.WriteAllText(Path.Combine(package, "src", "main.ts"), "export default function () {}");

        Assert.Equal(["src/main.ts"], PluginDiscovery.FindExtensions(package));
    }

    [Fact]
    public void ExpandsManifestGlobs()
    {
        var package = Path.Combine(_root, "pkg-glob");
        Directory.CreateDirectory(Path.Combine(package, "tools", "a"));
        Directory.CreateDirectory(Path.Combine(package, "tools", "b"));
        File.WriteAllText(Path.Combine(package, "package.json"), """
            { "name": "demo", "pi": { "extensions": ["./tools/*/index.ts"] } }
            """);
        File.WriteAllText(Path.Combine(package, "tools", "a", "index.ts"), "export default function () {}");
        File.WriteAllText(Path.Combine(package, "tools", "b", "index.ts"), "export default function () {}");

        var entries = PluginDiscovery.FindExtensions(package);
        Assert.Equal(2, entries.Count);
        Assert.Contains("tools/a/index.ts", entries);
        Assert.Contains("tools/b/index.ts", entries);
    }

    [Fact]
    public void FallsBackToConventionalExtensionsDirectory()
    {
        var package = Path.Combine(_root, "pkg-conventional");
        Directory.CreateDirectory(Path.Combine(package, "extensions"));
        File.WriteAllText(Path.Combine(package, "extensions", "hello.ts"), "export default function () {}");
        File.WriteAllText(Path.Combine(package, "extensions", "readme.md"), "不是扩展");

        Assert.Equal(["extensions/hello.ts"], PluginDiscovery.FindExtensions(package));
    }

    [Fact]
    public void PackageRootIndexAloneIsNotAnExtension()
    {
        // 上游只对手动放置的扩展目录认 index.ts；包必须有 pi 清单或 extensions/ 目录，
        // 否则界面会报「扩展 1 个」，会话里一个都没加载。
        var package = Path.Combine(_root, "pkg-root");
        Directory.CreateDirectory(package);
        File.WriteAllText(Path.Combine(package, "index.js"), "module.exports = function () {}");

        Assert.Empty(PluginDiscovery.FindExtensions(package));
    }

    [Fact]
    public void ManifestWithoutExtensionsIgnoresConventionalDirectory()
    {
        // 有 pi 清单就只认清单，extensions/ 目录不再自动收——和 ResourceLoader 一致。
        var package = Path.Combine(_root, "pkg-manifest-empty");
        Directory.CreateDirectory(Path.Combine(package, "extensions"));
        File.WriteAllText(Path.Combine(package, "package.json"), """
            { "name": "demo", "pi": { "skills": ["./skills"] } }
            """);
        File.WriteAllText(Path.Combine(package, "extensions", "hello.ts"), "export default function () {}");

        Assert.Empty(PluginDiscovery.FindExtensions(package));
    }

    [Fact]
    public void ManifestDirectoryEntryExpandsItsOwnIndex()
    {
        var package = Path.Combine(_root, "pkg-dir-entry");
        Directory.CreateDirectory(Path.Combine(package, "tools", "review"));
        File.WriteAllText(Path.Combine(package, "package.json"), """
            { "name": "demo", "pi": { "extensions": ["./tools/review"] } }
            """);
        File.WriteAllText(Path.Combine(package, "tools", "review", "index.ts"), "export default function () {}");

        Assert.Equal(["tools/review/index.ts"], PluginDiscovery.FindExtensions(package));
    }

    [Fact]
    public void ManifestKeepsDotPrefixedDirectories()
    {
        // "./" 只去一层；不能把 ./.pi/... 变成 pi/...
        var package = Path.Combine(_root, "pkg-dot");
        Directory.CreateDirectory(Path.Combine(package, ".pi"));
        File.WriteAllText(Path.Combine(package, "package.json"), """
            { "name": "demo", "pi": { "extensions": ["./.pi/main.ts"] } }
            """);
        File.WriteAllText(Path.Combine(package, ".pi", "main.ts"), "export default function () {}");

        Assert.Equal([".pi/main.ts"], PluginDiscovery.FindExtensions(package));
    }

    [Fact]
    public void SkillOnlyPackageReportsNoExtensions()
    {
        var package = Path.Combine(_root, "pkg-skills");
        Directory.CreateDirectory(Path.Combine(package, "skills", "demo"));
        File.WriteAllText(Path.Combine(package, "skills", "demo", "SKILL.md"), "# demo");

        Assert.Empty(PluginDiscovery.FindExtensions(package));
    }

    // ---- 停用形态 ----

    [Fact]
    public void DisabledEntryIsRecognized()
    {
        // 停用 = 四类资源都写成空数组；只关一类不算整体停用
        var disabled = PluginDiscovery.DisabledEntry("npm:pi-memory");
        Assert.True(PluginDiscovery.IsDisabledEntry(disabled));
        Assert.Equal("npm:pi-memory", PluginDiscovery.PackageSourceOf(disabled));

        var onlyExtensionsOff = System.Text.Json.Nodes.JsonNode.Parse("""
            { "source": "npm:x", "extensions": [] }
            """);
        Assert.False(PluginDiscovery.IsDisabledEntry(onlyExtensionsOff));

        Assert.False(PluginDiscovery.IsDisabledEntry(System.Text.Json.Nodes.JsonValue.Create("npm:x")));
        Assert.Equal("npm:x", PluginDiscovery.PackageSourceOf(System.Text.Json.Nodes.JsonValue.Create("npm:x")));
    }

    [Fact]
    public async Task DisabledPackageIsNotLoaded()
    {
        var workspace = Path.Combine(_root, "ws-disabled");
        var package = Path.Combine(_root, "plugin-disabled");
        Directory.CreateDirectory(Path.Combine(workspace, ".pi"));
        Directory.CreateDirectory(package);

        File.WriteAllText(Path.Combine(package, "package.json"), """
            { "name": "disabled-fixture", "pi": { "extensions": ["./index.ts"] } }
            """);
        File.WriteAllText(Path.Combine(package, "index.ts"), """
            export default function (pi: any) {
              pi.registerCommand("disabled-fixture-hello", { description: "x", handler: async () => {} });
            }
            """);

        // 项目级对象条目：source 指向本地包，四类资源全空 = 停用
        File.WriteAllText(
            Path.Combine(workspace, ".pi", "settings.json"),
            System.Text.Json.JsonSerializer.Serialize(new
            {
                packages = new object[]
                {
                    new
                    {
                        source = package.Replace('\\', '/'),
                        extensions = Array.Empty<string>(),
                        skills = Array.Empty<string>(),
                        prompts = Array.Empty<string>(),
                        themes = Array.Empty<string>(),
                    },
                },
            }));

        var session = await CodingSessionFactory.CreateAsync(
            new TestSettings().Current, workspace, [], null, CancellationToken.None);

        var loaded = session.ResourceLoader.GetExtensions();
        Assert.DoesNotContain(
            loaded.Extensions,
            extension => extension.Commands.ContainsKey("disabled-fixture-hello"));
    }

    // ---- 1.4.5：TypeScript 扩展真能加载 ----

    [Fact]
    public async Task LoadsTypeScriptPackageExtension()
    {
        var workspace = Path.Combine(_root, "workspace");
        var package = Path.Combine(_root, "plugin-package");
        Directory.CreateDirectory(Path.Combine(workspace, ".pi"));
        Directory.CreateDirectory(package);

        File.WriteAllText(Path.Combine(package, "package.json"), """
            {
              "name": "crafto-plugin-fixture",
              "version": "0.0.1",
              "keywords": ["pi-package"],
              "pi": { "extensions": ["./index.ts"] }
            }
            """);

        // 故意带类型注解：只有真的走 TypeScript 转译才会成功。
        File.WriteAllText(Path.Combine(package, "index.ts"), """
            export default function (pi: any) {
              pi.registerCommand("plugin-hello", {
                description: "来自测试插件",
                handler: async () => {}
              });
            }
            """);

        File.WriteAllText(
            Path.Combine(workspace, ".pi", "settings.json"),
            System.Text.Json.JsonSerializer.Serialize(new
            {
                packages = new[] { package.Replace('\\', '/') },
            }));

        var settings = new TestSettings().Current;
        var session = await CodingSessionFactory.CreateAsync(
            settings, workspace, [], null, CancellationToken.None);

        var loaded = session.ResourceLoader.GetExtensions();
        var extension = loaded.Extensions.FirstOrDefault(
            item => item.ResolvedPath.EndsWith("index.ts", StringComparison.OrdinalIgnoreCase));

        Assert.NotNull(extension);
        Assert.Contains("plugin-hello", extension!.Commands.Keys);
        Assert.DoesNotContain(loaded.Errors, error => error.Path.Contains("index.ts", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class TestSettings : ISettingsProvider
    {
        public AssistantSettings Current { get; } = new()
        {
            Provider = AgentProviderKind.Custom,
            ApiKey = "test-key",
            BaseUrl = "http://localhost",
            Model = "test-model",
            Permission = PermissionMode.Workspace,
            TrustWorkspace = true,
        };

        public event EventHandler? Changed;

        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SaveAsync(AssistantSettings settings, CancellationToken cancellationToken = default)
        {
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }
}
