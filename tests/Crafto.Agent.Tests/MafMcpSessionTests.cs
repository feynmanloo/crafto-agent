using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Crafto.Abstractions;
using Crafto.Agent.Tools;
using Xunit;

namespace Crafto.Agent.Tests;

public sealed class MafMcpSessionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crafto-maf-mcp-").FullName;
    private string AgentDir => Path.Combine(_root, "agent");
    private string Workspace => Path.Combine(_root, "workspace");
    private string ProjectDir => AgentResourcePaths.WorkspaceConfigDirectory(Workspace);
    private string LegacyProjectDir => AgentResourcePaths.LegacyWorkspaceConfigDirectory(Workspace);
    private string LegacyAgentDir => Path.Combine(_root, "legacy-agent");

    [Theory]
    [InlineData(PermissionMode.ReadOnly, true)]
    [InlineData(PermissionMode.Workspace, false)]
    [InlineData(PermissionMode.Workspace, true)]
    public async Task DiscoveryDoesNotConnectWithoutPermission(PermissionMode permission, bool hasGate)
    {
        await using var http = new LocalMcpHttp();
        WriteConfig(ProjectDir, "demo", HttpConfig(http.Endpoint));
        var gate = hasGate ? new Gate(ToolApprovalDecision.Deny) : null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var session = await MafMcpSession.ConnectAsync(new(), Request(permission, gate), AgentDir, timeout.Token);
        Assert.Empty(session.Tools);
        if (gate is not null)
        {
            if (permission == PermissionMode.Workspace)
            {
                var approval = Assert.Single(gate.Requests);
                Assert.Equal("mcp_connect__demo", approval.ToolName);
                Assert.False(approval.AllowReuse);
                Assert.Contains("项目级", approval.Reason);
                Assert.Contains(http.Endpoint.Authority, approval.Reason);
                Assert.Equal("""{"server":"demo"}""", approval.Arguments);
            }
            else Assert.Empty(gate.Requests);
        }
        Assert.Equal(0, http.Requests);
    }

    [Fact]
    public async Task ProbeRejectsChangedConfigurationWithoutConnectingToReplacement()
    {
        await using var original = new LocalMcpHttp();
        await using var replacement = new LocalMcpHttp();
        var settings = new AssistantSettings { WorkspacePath = Workspace };
        WriteConfig(ProjectDir, "demo", HttpConfig(original.Endpoint));
        var card = Assert.Single(CapabilityScanner.ScanMaf(settings, [], AgentDir).McpServers);
        Assert.NotNull(card.ConfigurationIdentity);
        File.Delete(Path.Combine(ProjectDir, "mcp.json"));
        WriteConfig(ProjectDir, "demo", HttpConfig(replacement.Endpoint));
        var probe = await MafMcpSession.ProbeAsync(settings, "demo", AgentDir, default, card.ConfigurationIdentity);
        Assert.False(probe.Ok);
        Assert.Contains("配置已变更", probe.Detail);
        Assert.Equal(0, original.Requests);
        Assert.Equal(0, replacement.Requests);
    }

    [Fact]
    public async Task LaunchUsesRequestedCwdAndProjectPrecedenceAndDisposesStdioProcesses()
    {
        if (!NodeAvailable()) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var server = Directory.CreateDirectory(Path.Combine(Workspace, "server")).FullName;
        File.WriteAllText(Path.Combine(server, "server.cjs"), ServerCode);
        WriteConfig(AgentDir, "demo", StdioConfig("global"));
        WriteConfig(ProjectDir, "demo", StdioConfig("project"));
        WriteConfig(ProjectDir, "implicit_codemode", new JsonObject
        {
            ["command"] = "node", ["cwd"] = "server", ["args"] = new JsonArray("server.cjs"),
            ["env"] = new JsonObject { ["MCP_FIXTURE"] = "should-not-launch" },
        });
        WriteConfig(ProjectDir, "offline", new JsonObject
        {
            ["command"] = Path.Combine(Workspace, "missing-executable"), ["exposure"] = "direct",
        });
        var gate = new Gate(ToolApprovalDecision.Allow);
        var settings = new AssistantSettings { WorkspacePath = Path.Combine(_root, "not-the-requested-workspace") };
        await using (var session = await MafMcpSession.ConnectAsync(settings, Request(PermissionMode.Workspace, gate), AgentDir, timeout.Token))
        {
            var tool = Assert.Single(session.Tools);
            Assert.Equal("mcp__demo__echo", tool.Info.Name);
            Assert.True(tool.Info.RequiresApproval);
            Assert.True(tool.Info.IsMutating);
            Assert.Equal("string", tool.Schema.GetProperty("properties").GetProperty("text").GetProperty("type").GetString());
            Assert.Equal("project:hello", await tool.ExecuteAsync(Invocation("hello"), timeout.Token));
            Assert.Equal(new[] { "mcp_connect__demo", "mcp_connect__offline" }, gate.Requests.Select(item => item.ToolName));
        }
        AssertProcessExited(Path.Combine(server, "project.opened"));
        Assert.False(File.Exists(Path.Combine(server, "should-not-launch.opened")));
        Assert.False(File.Exists(Path.Combine(server, "global.opened")));

        settings.TrustWorkspace = false;
        await using (var session = await MafMcpSession.ConnectAsync(settings, Request(), AgentDir, timeout.Token))
        {
            var tool = Assert.Single(session.Tools);
            Assert.Equal("global:hello", await tool.ExecuteAsync(Invocation("hello"), timeout.Token));
        }
        AssertProcessExited(Path.Combine(server, "global.opened"));
    }

    [Fact]
    public async Task LegacyPatchChangesExposureOnlyInTrustedWorkspace()
    {
        await using var http = new LocalMcpHttp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var user = HttpConfig(http.Endpoint);
        user["enabled"] = false;
        user["exposure"] = "codemode-deferred";
        WriteConfig(AgentDir, "demo", user);
        WriteConfig(LegacyProjectDir, "demo", new JsonObject
        {
            ["enabled"] = true,
            ["toolExposure"] = new JsonObject { ["*o"] = "direct", ["h*tool"] = "direct", ["hidden_tool"] = "hidden" },
        });

        var settings = new AssistantSettings { TrustWorkspace = false };
        await using (var session = await MafMcpSession.ConnectAsync(settings, Request(), AgentDir, timeout.Token))
            Assert.Empty(session.Tools);
        Assert.Equal(0, http.Requests);

        settings.TrustWorkspace = true;
        await using (var session = await MafMcpSession.ConnectAsync(settings, Request(), AgentDir, timeout.Token))
            Assert.Equal("mcp__demo__echo", Assert.Single(session.Tools).Info.Name);
        Assert.NotEqual(0, http.Requests);
        Assert.Equal(0, http.InvalidHeaders);
    }

    [Fact]
    public void CraftoConfigShadowsLegacyFileInEachScope()
    {
        WriteConfig(LegacyAgentDir, "legacy_user", StdioConfig("legacy-user"));
        WriteConfig(LegacyProjectDir, "legacy_project", StdioConfig("legacy-project"));
        var legacy = MafMcpConfig.Load(Workspace, true, AgentDir, LegacyAgentDir);
        Assert.Equal(new[] { "legacy_user", "legacy_project" }, legacy.Select(entry => entry.Name));
        Assert.All(legacy, entry => Assert.False(entry.CanEdit));

        WriteConfig(AgentDir, "user", StdioConfig("user"));
        var previewPath = MafMcpConfig.WorkspaceConfigPath(Workspace);
        Directory.CreateDirectory(ProjectDir);
        foreach (var content in new[] { "{", "{}", """{"mcpServers":{}}""", new string(' ', 1024 * 1024 + 1) })
        {
            File.WriteAllText(previewPath, content);
            Assert.Equal("user", Assert.Single(MafMcpConfig.Load(Workspace, true, AgentDir, LegacyAgentDir)).Name);
        }

        File.WriteAllText(previewPath, "{}");
        WriteConfig(ProjectDir, "project", StdioConfig("project"));
        var current = MafMcpConfig.Load(Workspace, true, AgentDir, LegacyAgentDir);
        Assert.Equal(new[] { "user", "project" }, current.Select(entry => entry.Name));
        Assert.False(current[0].CanEdit);
        Assert.True(current[1].CanEdit);
        Assert.True(File.Exists(Path.Combine(LegacyProjectDir, "mcp.json")));
    }

    [Fact]
    public async Task UiDiscoveryIsReadOnlyAndUsesCraftoPreviewPath()
    {
        await using var http = new LocalMcpHttp();
        WriteConfig(AgentDir, "demo", HttpConfig(new Uri(http.Endpoint, "private-path?token=private-token")));
        WriteConfig(LegacyProjectDir, "stdio", StdioConfig("private-argument"));
        var settings = new AssistantSettings { WorkspacePath = Workspace };
        var discovered = CapabilityScanner.ScanMaf(settings, [], AgentDir);
        Assert.Equal(Path.Combine(Workspace, ".crafto", "mcp.json"), discovered.McpConfigPath);
        Assert.False(Directory.Exists(ProjectDir));
        Assert.Collection(discovered.McpServers,
            item => { Assert.Equal(http.Endpoint.GetLeftPart(UriPartial.Authority), item.Target); Assert.False(item.CanEdit); },
            item => { Assert.StartsWith("stdio · node", item.Target); Assert.DoesNotContain("private-argument", item.Target); Assert.True(item.IsProjectScope); Assert.False(item.CanEdit); });
        Assert.Equal(0, http.Requests);
        settings.TrustWorkspace = false;
        Assert.Equal("demo", Assert.Single(CapabilityScanner.ScanMaf(settings, [], AgentDir).McpServers).Name);
    }

    [Fact]
    public async Task WorkspaceDiscoveryRejectsCorrectedConnectionArgumentsAndShellTemplates()
    {
        await using var http = new LocalMcpHttp();
        var config = HttpConfig(http.Endpoint);
        WriteConfig(ProjectDir, "demo", config);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var gate = new Gate(new(true, "{}"));
        await using (var session = await MafMcpSession.ConnectAsync(new(), Request(PermissionMode.Workspace, gate), AgentDir, timeout.Token))
            Assert.Empty(session.Tools);
        Assert.Single(gate.Requests);
        Assert.Equal(0, http.Requests);

        config["headers"]!["Authorization"] = "!printf 'fixture-secret'";
        WriteConfig(ProjectDir, "demo", config);
        await using (var session = await MafMcpSession.ConnectAsync(new(), Request(), AgentDir, timeout.Token))
            Assert.Empty(session.Tools);
        Assert.Equal(0, http.Requests);
    }

    [Fact]
    public void CredentialTemplatesPreserveLiteralAndEnvironmentCompatibility()
    {
        const string name = "CRAFTOMCP_TEST_63BB2B9041";
        var previous = Environment.GetEnvironmentVariable(name);
        try
        {
            Environment.SetEnvironmentVariable(name, "fixture");
            Assert.Equal("!$fixture:fixture:${not-valid}", MafMcpConfig.ResolveValue($"$!$$${{{name}}}:${name}:${{not-valid}}"));
            Assert.Equal("${unclosed", MafMcpConfig.ResolveValue("${unclosed"));
            Environment.SetEnvironmentVariable(name, null);
            Assert.Null(MafMcpConfig.ResolveValue($"Bearer ${name}"));
            Assert.Null(MafMcpConfig.ResolveValue("!printf credential"));
        }
        finally { Environment.SetEnvironmentVariable(name, previous); }
    }

    [Fact]
    public void PreservesExistingNamesForSanitizationCollisionsAndLengthLimit()
    {
        var names = new HashSet<string>(StringComparer.Ordinal) { "mcp__demo__a_b" };
        Assert.Equal("mcp__demo__a_b_108b2fb7", MafMcpSession.CreateToolName("demo", "a-b", names));
        var longName = MafMcpSession.CreateToolName("demo", new string('a', 100), names);
        Assert.Equal(64, longName.Length);
        Assert.Matches("^mcp__demo__a+_[0-9a-f]{8}$", longName);
    }

    [Fact]
    public async Task HttpDiscoversAndCallsDirectToolsWithConfiguredHeadersAndDisposesSession()
    {
        await using var http = new LocalMcpHttp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        WriteConfig(ProjectDir, "demo", HttpConfig(http.Endpoint));
        var settings = new AssistantSettings { WorkspacePath = Workspace };
        var probe = await MafMcpSession.ProbeAsync(settings, "demo", AgentDir, timeout.Token);
        Assert.True(probe.Ok, probe.Detail);
        Assert.Equal(2, probe.ToolCount);

        settings.DisabledTools = ["mcp__demo__disabled"];
        await using (var session = await MafMcpSession.ConnectAsync(settings, Request(), AgentDir, timeout.Token))
        {
            var tool = Assert.Single(session.Tools);
            Assert.Equal("mcp__demo__echo", tool.Info.Name);
            Assert.Equal("hello", await tool.ExecuteAsync(Invocation("hello"), timeout.Token));
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => tool.ExecuteAsync(Invocation("error"), timeout.Token));
            Assert.DoesNotContain("credential-echo", exception.Message, StringComparison.Ordinal);
        }
        Assert.Equal(1, http.Calls);
        Assert.Equal(2, http.Deletes);
        Assert.Equal(0, http.InvalidHeaders);
    }

    [Fact]
    public async Task ReadOnlyProbeAndHttpRedirectNeverContactAnotherEndpoint()
    {
        await using var target = new LocalMcpHttp();
        await using var redirect = new LocalMcpHttp(redirect: target.Endpoint);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        WriteConfig(ProjectDir, "demo", HttpConfig(redirect.Endpoint));
        var settings = new AssistantSettings { WorkspacePath = Workspace, Permission = PermissionMode.ReadOnly };

        Assert.False((await MafMcpSession.ProbeAsync(settings, "demo", AgentDir, timeout.Token)).Ok);
        Assert.Equal(0, redirect.Requests);
        settings.Permission = PermissionMode.Workspace;
        var result = await MafMcpSession.ProbeAsync(settings, "demo", AgentDir, timeout.Token);
        Assert.False(result.Ok);
        Assert.DoesNotContain("fixture-secret", result.Detail, StringComparison.Ordinal);
        Assert.NotEqual(0, redirect.Requests);
        Assert.Equal(0, target.Requests);
    }

    [Fact]
    public async Task DiscoveryCancellationPropagatesWhileWaitingForAnOfflineServer()
    {
        await using var http = new LocalMcpHttp(hang: true);
        WriteConfig(ProjectDir, "demo", HttpConfig(http.Endpoint));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var connecting = MafMcpSession.ConnectAsync(new(), Request(), AgentDir, cancellation.Token);
        await http.FirstRequest.Task.WaitAsync(timeout.Token);
        await cancellation.CancelAsync();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting.WaitAsync(timeout.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    private AgentRunRequest Request(PermissionMode permission = PermissionMode.FullAccess, Gate? gate = null)
        => new("test", "test", [], "default", permission, Workspace, gate);

    private static ToolInvocation Invocation(string text) => new(JsonSerializer.SerializeToElement(new { text }), null, PermissionMode.FullAccess);

    private static JsonObject HttpConfig(Uri endpoint) => new()
    {
        ["type"] = "http", ["url"] = endpoint.AbsoluteUri, ["exposure"] = "direct",
        ["headers"] = new JsonObject { ["Authorization"] = "Bearer fixture-secret", ["X-MCP-Test"] = "fixture-header" },
        ["toolExposure"] = new JsonObject { ["hidden*"] = "hidden" },
    };

    private static JsonObject StdioConfig(string value) => new()
    {
        ["command"] = "node", ["cwd"] = "server", ["args"] = new JsonArray("server.cjs"),
        ["exposure"] = "direct", ["env"] = new JsonObject { ["MCP_FIXTURE"] = value },
    };

    private static void WriteConfig(string directory, string name, JsonObject entry)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "mcp.json");
        var root = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))! : new JsonObject();
        if (root["mcpServers"] is null) root["mcpServers"] = new JsonObject();
        root["mcpServers"]![name] = entry.DeepClone();
        File.WriteAllText(path, root.ToJsonString());
    }

    private static void AssertProcessExited(string pidFile)
    {
        var pid = int.Parse(File.ReadAllText(pidFile), System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            using var process = Process.GetProcessById(pid);
            Assert.True(process.WaitForExit(3000), "Disposing the MCP session should stop its stdio server.");
        }
        catch (ArgumentException)
        {
            // The process exited before we looked it up.
        }
    }

    private static bool NodeAvailable()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("node", "--version")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            });
            return process is not null && process.WaitForExit(3000) && process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class Gate(ToolApprovalDecision decision) : IToolApprovalGate
    {
        public List<ToolApprovalRequest> Requests { get; } = [];
        public Task<ToolApprovalDecision> RequestAsync(ToolApprovalRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            return Task.FromResult(decision);
        }
    }

    private const string ServerCode = """
        const fs = require('node:fs');
        const fixture = process.env.MCP_FIXTURE;
        fs.writeFileSync(fixture + '.opened', String(process.pid));
        const rl = require('node:readline').createInterface({input: process.stdin});
        rl.on('line', line => {
          const message = JSON.parse(line);
          if (message.id === undefined) return;
          const reply = result => console.log(JSON.stringify({jsonrpc: '2.0', id: message.id, result}));
          if (message.method === 'initialize') reply({protocolVersion:'2025-11-25', capabilities:{tools:{}}, serverInfo:{name:'demo', version:'1'}});
          else if (message.method === 'tools/list') reply({tools:[{name:'echo',inputSchema:{type:'object',properties:{text:{type:'string'}}}}]});
          else if (message.method === 'tools/call') reply({content:[{type:'text',text:fixture + ':' + message.params.arguments.text}]});
          else console.log(JSON.stringify({jsonrpc:'2.0',id:message.id,error:{code:-32601,message:'Unsupported method'}}));
        });
        """;

    private sealed class LocalMcpHttp : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Task _loop;
        private readonly CancellationTokenSource _disposed = new();
        private readonly Uri? _redirect;
        private readonly bool _hang;
        private int _requests, _calls, _deletes, _invalidHeaders;
        public Uri Endpoint { get; }
        public TaskCompletionSource FirstRequest { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Requests => Volatile.Read(ref _requests);
        public int Calls => Volatile.Read(ref _calls);
        public int Deletes => Volatile.Read(ref _deletes);
        public int InvalidHeaders => Volatile.Read(ref _invalidHeaders);

        public LocalMcpHttp(Uri? redirect = null, bool hang = false)
        {
            (_redirect, _hang) = (redirect, hang);
            using var reservation = new TcpListener(IPAddress.Loopback, 0);
            reservation.Start();
            var port = ((IPEndPoint)reservation.LocalEndpoint).Port;
            reservation.Stop();
            Endpoint = new Uri($"http://127.0.0.1:{port}/mcp");
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _listener.Start();
            _loop = ServeAsync();
        }

        private async Task ServeAsync()
        {
            try
            {
                while (true)
                {
                    var context = await _listener.GetContextAsync().WaitAsync(_disposed.Token);
                    Interlocked.Increment(ref _requests);
                    FirstRequest.TrySetResult();
                    if (_hang) await Task.Delay(Timeout.Infinite, _disposed.Token);
                    await RespondAsync(context);
                }
            }
            catch (OperationCanceledException) when (_disposed.IsCancellationRequested) { }
        }

        private async Task RespondAsync(HttpListenerContext context)
        {
            var request = context.Request;
            using var response = context.Response;
            response.KeepAlive = false;
            response.ContentLength64 = 0;
            if (request.Headers["Authorization"] != "Bearer fixture-secret" || request.Headers["X-MCP-Test"] != "fixture-header")
                Interlocked.Increment(ref _invalidHeaders);
            if (_redirect is not null)
            {
                response.StatusCode = 307;
                response.RedirectLocation = _redirect.AbsoluteUri;
                return;
            }
            if (request.HttpMethod == "GET") { response.StatusCode = 405; return; }
            if (request.HttpMethod == "DELETE") { Interlocked.Increment(ref _deletes); response.StatusCode = 204; return; }

            using var rpc = await JsonDocument.ParseAsync(request.InputStream, cancellationToken: _disposed.Token);
            if (!rpc.RootElement.TryGetProperty("id", out var id)) { response.StatusCode = 202; return; }
            var method = rpc.RootElement.GetProperty("method").GetString();
            object payload = method switch
            {
                "initialize" => new
                {
                    protocolVersion = "2025-11-25", capabilities = new { tools = new { } }, serverInfo = new { name = "demo", version = "1" },
                },
                "tools/list" => new { tools = new[] { Tool("echo"), Tool("hidden_tool"), Tool("disabled") } },
                "tools/call" => Call(rpc.RootElement.GetProperty("params").GetProperty("arguments").GetProperty("text").GetString()),
                _ => new { },
            };
            if (method == "initialize") response.Headers["Mcp-Session-Id"] = Guid.NewGuid().ToString("N");
            var body = method == "server/discover"
                ? JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", id, error = new { code = -32601, message = "Unsupported method" } })
                : JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", id, result = payload });
            response.ContentType = "application/json";
            response.ContentLength64 = body.Length;
            await response.OutputStream.WriteAsync(body, _disposed.Token);
        }

        private static object Tool(string name) => new { name, inputSchema = new { type = "object" } };
        private object Call(string? text)
        {
            if (text == "error") return new { isError = true, content = new[] { new { type = "text", text = "credential-echo" } } };
            Interlocked.Increment(ref _calls);
            return new { content = new[] { new { type = "text", text } } };
        }

        public async ValueTask DisposeAsync()
        {
            await _disposed.CancelAsync();
            _listener.Close();
            try { await _loop; }
            catch (ObjectDisposedException) { }
            catch (HttpListenerException) when (_disposed.IsCancellationRequested) { }
            _disposed.Dispose();
        }
    }
}
