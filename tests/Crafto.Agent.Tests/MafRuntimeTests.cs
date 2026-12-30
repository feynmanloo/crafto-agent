using System.Runtime.CompilerServices;
using Crafto.Abstractions;
using Crafto.Storage;
using Microsoft.Extensions.AI;
using Xunit;

namespace Crafto.Agent.Tests;

public sealed class MafRuntimeTests : IDisposable
{
    private readonly string _workspace = Directory.CreateTempSubdirectory("crafto-maf-test-").FullName;

    [Fact]
    public async Task RunsRealMafLoopAndMapsToolEventsWithoutReplayingDuplicateCalls()
    {
        var first = Call("write_file", "one", "result.txt", "once", append: true);
        first.Contents.Add(new UsageContent(new UsageDetails { InputTokenCount = 7, OutputTokenCount = 2 }));
        var client = new ScriptedClient(
            first,
            Call("write_file", "one", "result.txt", "twice", append: true),
            new(ChatRole.Assistant, [new TextReasoningContent("thinking"), new TextContent("done"),
                new UsageContent(new UsageDetails { InputTokenCount = 10, OutputTokenCount = 3 })]) { FinishReason = ChatFinishReason.Stop });
        var events = await Collect(Runtime(client).RunAsync(Request()));
        Assert.Equal("once", File.ReadAllText(Path.Combine(_workspace, "result.txt")));
        Assert.Equal("one", Assert.Single(events.OfType<AgentStreamEvent.ToolStarted>()).CallId);
        Assert.False(Assert.Single(events.OfType<AgentStreamEvent.ToolFinished>()).IsError);
        Assert.Single(events.OfType<AgentStreamEvent.FileChanged>());
        Assert.Equal("thinking", Assert.Single(events.OfType<AgentStreamEvent.ThinkingDelta>()).Delta);
        Assert.Equal("done", Assert.Single(events.OfType<AgentStreamEvent.TextDelta>()).Delta);
        Assert.Equal(new AgentStreamEvent.RunCompleted(AgentStopReason.Completed, null, 17, 5, "fixture") { ContextTokens = 13 }, events[^1]);
        Assert.Equal(new[] { "prior user", "prior response", "new request" }, client.FirstMessages.Select(message => message.Text));
        Assert.Contains("write_file", client.ToolNames);
    }

    [Fact]
    public async Task MissingModelFinishReasonFailsInsteadOfCompleting()
    {
        var events = await Collect(Runtime(new ScriptedClient(new ChatResponseUpdate(ChatRole.Assistant, "partial"))).RunAsync(Request()));
        Assert.Contains(events, item => item is AgentStreamEvent.TextDelta { Delta: "partial" });
        Assert.IsType<AgentStreamEvent.RunFailed>(events[^1]);
    }

    [Fact]
    public async Task TruncatedToolStreamCannotExecuteSideEffects()
    {
        var call = Call("write_file", "partial-tool", "no-write.txt", "do not write");
        call.FinishReason = ChatFinishReason.Length;
        var events = await Collect(Runtime(new ScriptedClient(call)).RunAsync(Request()));
        Assert.IsType<AgentStreamEvent.RunFailed>(events[^1]);
        Assert.Empty(events.OfType<AgentStreamEvent.ToolStarted>());
        Assert.False(File.Exists(Path.Combine(_workspace, "no-write.txt")));
    }

    [Fact]
    public async Task DescribesDeclaredCapabilitiesWithoutConfusingReadOnlyWithUnconfiguredMcp()
    {
        var settings = new Settings();
        settings.Current.TrustWorkspace = false;
        settings.Current.DisabledTools = ["load_skill", "read_skill_resource"];
        foreach (var permission in new[] { PermissionMode.ReadOnly, PermissionMode.FullAccess })
        {
            var client = new ScriptedClient(Reply());
            var runtime = new MafAgentRuntime(settings, new AgentToolRegistry(), _ => client, TestAgentDirectory);
            var events = await Collect(runtime.RunAsync(Request(permission)));
            Assert.IsType<AgentStreamEvent.RunCompleted>(events[^1]);
            Assert.Contains($"权限：{PermissionModeText.Describe(permission)}", client.Instructions);
            Assert.Contains("本地工具：" + string.Join("、", client.ToolNames), client.Instructions);
            Assert.Contains("没有可通过 load_skill 加载的独立技能", client.Instructions);
            Assert.Contains("不需要扫描目录", client.Instructions);
            if (permission == PermissionMode.ReadOnly) Assert.Contains("只读模式，本轮未连接 MCP", client.Instructions);
        }
    }

    [Fact]
    public async Task ListsMacSystemAliasWorkspaceButNotAWorkspaceSymlink()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var alias = Path.Combine("/tmp", "crafto-alias-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(alias);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(alias, "ordinary.txt"), "fixture");
            Directory.CreateSymbolicLink(Path.Combine(alias, "outside"), _workspace);
            var ls = new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("list", "ls",
                new Dictionary<string, object?> { ["path"] = "." })]) { FinishReason = ChatFinishReason.ToolCalls };
            var events = await Collect(Runtime(new ScriptedClient(ls, Reply())).RunAsync(Request(PermissionMode.ReadOnly)
                with { WorkspacePath = alias }));
            var result = Assert.Single(events.OfType<AgentStreamEvent.ToolFinished>());
            Assert.False(result.IsError, result.Result);
            Assert.Contains("ordinary.txt", result.Result);
            Assert.DoesNotContain("outside", result.Result);
        }
        finally { Directory.Delete(alias, recursive: true); }
    }

    [Fact]
    public async Task CompactsOldTurnsBeforeProviderCallsAndKeepsTheActiveToolPair()
    {
        var settings = new Settings();
        settings.Current.ActiveModel!.ContextWindow = 8_000;
        settings.Current.MaxTokens = 512;
        var client = new ScriptedClient(Call("write_file", "open", "compacted.txt", "still executes"), Reply());
        var runtime = new MafAgentRuntime(settings, new AgentToolRegistry(), _ => client, TestAgentDirectory);
        HistoryTurn[] history = [HistoryTurn.User("OLD " + new string('a', 50_000)), HistoryTurn.Assistant("old response"),
            HistoryTurn.User("recent user"), HistoryTurn.Assistant("recent response")];
        var events = await Collect(runtime.RunAsync(Request() with { History = history }));

        Assert.IsType<AgentStreamEvent.RunCompleted>(events[^1]);
        Assert.Equal(["recent user", "recent response", "new request"], client.FirstMessages.Select(m => m.Text));
        Assert.Equal(4, history.Length);
        Assert.Contains(client.Requests[1].SelectMany(m => m.Contents), c => c is FunctionCallContent { CallId: "open" });
        Assert.Contains(client.Requests[1].SelectMany(m => m.Contents), c => c is FunctionResultContent { CallId: "open" });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProjectSkillInstructionsAndExecutionRequireWorkspaceTrust(bool trusted)
    {
        var settings = new Settings();
        settings.Current.TrustWorkspace = trusted;
        var key = "skill-" + Guid.NewGuid().ToString("N");
        var skillDir = Directory.CreateDirectory(Path.Combine(_workspace, ".pi", "skills", key)).FullName;
        await File.WriteAllTextAsync(Path.Combine(skillDir, "SKILL.md"), $"---\nname: {key}\ndescription: Fixture skill\n---\nSkill body marker.");
        var call = new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("skill", "load_skill",
            new Dictionary<string, object?> { ["name"] = key })]) { FinishReason = ChatFinishReason.ToolCalls };
        var client = new ScriptedClient(call, Reply());
        var runtime = new MafAgentRuntime(settings, new AgentToolRegistry(), _ => client, TestAgentDirectory);
        var events = await Collect(runtime.RunAsync(Request(PermissionMode.ReadOnly)));
        Assert.Equal(trusted, (client.Instructions ?? string.Empty).Contains(key, StringComparison.Ordinal));
        if (trusted)
            Assert.Contains("Skill body marker", Assert.Single(events.OfType<AgentStreamEvent.ToolFinished>()).Result);
        else
            Assert.Empty(events.OfType<AgentStreamEvent.ToolStarted>());
    }

    [Fact]
    public async Task DisabledSkillAndEscapingResourceAreRejected()
    {
        var settings = new Settings();
        var agentDir = Directory.CreateDirectory(Path.Combine(_workspace, "agent")).FullName;
        foreach (var name in new[] { "active", "disabled" })
        {
            var folder = Directory.CreateDirectory(Path.Combine(agentDir, "skills", name)).FullName;
            await File.WriteAllTextAsync(Path.Combine(folder, "SKILL.md"), $"---\nname: {name}\n---\nfixture");
        }
        settings.Current.DisabledSkills.Add("disabled");
        var catalog = new MafSkillCatalog(settings.Current, _workspace, agentDir);
        Assert.DoesNotContain("disabled", catalog.Instructions([]));
        var load = Assert.Single(catalog.CreateTools(), tool => tool.Info.Name == "load_skill");
        var read = Assert.Single(catalog.CreateTools(), tool => tool.Info.Name == "read_skill_resource");
        using var disabled = System.Text.Json.JsonDocument.Parse("""{"name":"disabled"}""");
        using var outside = System.Text.Json.JsonDocument.Parse("""{"name":"active","resource":"../disabled/SKILL.md"}""");
        await Assert.ThrowsAsync<InvalidOperationException>(() => load.ExecuteAsync(new(disabled.RootElement, _workspace, PermissionMode.ReadOnly), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => read.ExecuteAsync(new(outside.RootElement, _workspace, PermissionMode.ReadOnly), default));
    }

    [Fact]
    public void DesktopHistoryExcludesOnlyCurrentTurnAndKeepsPartialContinuation()
    {
        ChatEntry[] entries =
        [
            new() { Kind = ChatEntryKind.User, Text = "same" },
            new() { Kind = ChatEntryKind.Assistant, Text = "prior" },
            new() { Kind = ChatEntryKind.User, Text = "same" },
            new() { Kind = ChatEntryKind.Assistant, Text = "" },
        ];
        Assert.Equal([HistoryTurn.User("same"), HistoryTurn.Assistant("prior")],
            SessionText.BuildHistory(entries, continuing: false));
        entries[^1].Text = "partial";
        Assert.Equal([HistoryTurn.User("same"), HistoryTurn.Assistant("prior"), HistoryTurn.User("same"), HistoryTurn.Assistant("partial")],
            SessionText.BuildHistory(entries, continuing: true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyTrustedWorkspaceInstructionsReachTheModel(bool trusted)
    {
        var settings = new Settings();
        settings.Current.TrustWorkspace = trusted;
        await File.WriteAllTextAsync(Path.Combine(_workspace, "AGENTS.md"), "CRAFTORUNTIME-FIXTURE");
        var client = new ScriptedClient(Reply());
        var runtime = new MafAgentRuntime(settings, new AgentToolRegistry(), _ => client, TestAgentDirectory);
        var events = await Collect(runtime.RunAsync(Request(PermissionMode.ReadOnly)));
        Assert.IsType<AgentStreamEvent.RunCompleted>(events[^1]);
        Assert.Equal(trusted, client.Instructions!.Contains("CRAFTORUNTIME-FIXTURE", StringComparison.Ordinal));
        Assert.DoesNotContain("write", client.ToolNames);
    }

    [Theory]
    [InlineData(WorkStyleText.Craft)]
    [InlineData(WorkStyleText.Plan)]
    [InlineData(WorkStyleText.Ask)]
    public async Task HostWorkStyleUsesMafModeWithoutExposingModeSwitchTools(string style)
    {
        var settings = new Settings();
        settings.Current.WorkStyle = style;
        var client = new ScriptedClient(Reply());
        var runtime = new MafAgentRuntime(settings, new AgentToolRegistry(), _ => client, TestAgentDirectory);
        var events = await Collect(runtime.RunAsync(Request(PermissionMode.ReadOnly)));
        Assert.IsType<AgentStreamEvent.RunCompleted>(events[^1]);
        Assert.Contains($"本轮由用户选择的工作模式：{style}", client.Instructions);
        Assert.DoesNotContain("mode_set", client.ToolNames);
        Assert.DoesNotContain("mode_get", client.ToolNames);
        Assert.DoesNotContain("write", client.ToolNames);
    }

    [Fact]
    public async Task ExposesAllEightRegisteredToolsWithApprovalMetadata()
    {
        var client = new ScriptedClient(Reply());
        var registry = new AgentToolRegistry();
        var maf = new MafAgentRuntime(new Settings(), registry, _ => client, TestAgentDirectory);
        var events = await Collect(maf.RunAsync(Request()));
        Assert.IsType<AgentStreamEvent.RunCompleted>(events[^1]);
        Assert.Equal(registry.Tools.Select(tool => tool.Name).Order(), maf.Tools.Select(tool => tool.Name).Order());
        foreach (var name in new[] { "open_path", "fetch_url" })
        {
            Assert.True(Assert.Single(maf.Tools, tool => tool.Name == name).RequiresApproval);
            Assert.Contains(name, client.ToolNames);
        }
    }

    [Theory]
    [InlineData("open_path", "path", "not-opened.txt")]
    [InlineData("fetch_url", "url", "https://example.com/")]
    public async Task ExternalToolsRequireOneTimeApproval(string name, string parameter, string value)
    {
        var call = new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("external", name,
            new Dictionary<string, object?> { [parameter] = value })]) { FinishReason = ChatFinishReason.ToolCalls };
        var gate = new Approval(ToolApprovalDecision.Deny);
        var events = await Collect(Runtime(new ScriptedClient(call, Reply())).RunAsync(Request(gate: gate)));
        var approval = Assert.Single(gate.Requests);
        Assert.Equal(name, approval.ToolName);
        Assert.False(approval.AllowReuse);
        Assert.Contains(value, approval.Arguments);
        Assert.True(Assert.Single(events.OfType<AgentStreamEvent.ToolFinished>()).IsError);
    }

    [Fact]
    public async Task SavedFullAccessMatchesPreviewAndNextModelRequest()
    {
        var provider = new JsonSettingsProvider(Path.Combine(_workspace, "settings.json"));
        var settings = new Settings().Current;
        settings.Permission = PermissionMode.ReadOnly;
        await provider.SaveAsync(settings);
        var client = new ScriptedClient(Reply());
        var maf = new MafAgentRuntime(provider, new AgentToolRegistry(), _ => client, TestAgentDirectory);
        string[] external = ["write", "open_path", "fetch_url"];
        Assert.All(external, name => Assert.DoesNotContain(maf.PreviewLocalTools(provider.Current), tool => tool.Name == name));

        var draft = provider.Current.Clone();
        draft.Permission = PermissionMode.FullAccess;
        var preview = maf.PreviewLocalTools(draft).Select(tool => tool.Name).ToArray();
        Assert.All(external, name => Assert.Contains(name, preview));
        Assert.Equal(PermissionMode.ReadOnly, provider.Current.Permission);
        await provider.SaveAsync(draft);
        await provider.LoadAsync();
        Assert.Equal(PermissionMode.FullAccess, provider.Current.Permission);

        var events = await Collect(maf.RunAsync(Request(provider.Current.Permission)));
        Assert.IsType<AgentStreamEvent.RunCompleted>(events[^1]);
        Assert.All(preview, name => Assert.Contains(name, client.ToolNames));
        Assert.All(external, name => Assert.Contains(name, client.ToolNames));
    }

    [Fact]
    public async Task ExternalToolsAreNotExposedInReadOnlyOrWhenDisabled()
    {
        var readOnly = new ScriptedClient(Reply());
        await Collect(Runtime(readOnly).RunAsync(Request(PermissionMode.ReadOnly)));
        Assert.DoesNotContain("open_path", readOnly.ToolNames);
        Assert.DoesNotContain("fetch_url", readOnly.ToolNames);
        var settings = new Settings();
        settings.Current.DisabledTools = ["open_path", "fetch_url"];
        var disabled = new ScriptedClient(Reply());
        await Collect(new MafAgentRuntime(settings, new AgentToolRegistry(), _ => disabled, TestAgentDirectory).RunAsync(Request()));
        Assert.DoesNotContain("open_path", disabled.ToolNames);
        Assert.DoesNotContain("fetch_url", disabled.ToolNames);
    }

    [Fact]
    public async Task ReadOnlyDoesNotExposeOrExecuteWrites()
    {
        var client = new ScriptedClient(Call("write_file", "one", "result.txt", "no"), Reply());
        var events = await Collect(Runtime(client).RunAsync(Request(PermissionMode.ReadOnly)));
        Assert.DoesNotContain("write_file", client.ToolNames);
        Assert.Empty(events.OfType<AgentStreamEvent.ToolStarted>());
        Assert.False(File.Exists(Path.Combine(_workspace, "result.txt")));
    }

    [Fact]
    public async Task DeniedOrEditedCommandDoesNotUseOriginalArguments()
    {
        var gate = new Approval(ToolApprovalDecision.Correct("{\"command\":\"corrected\"}"), ToolApprovalDecision.Deny);
        var client = new ScriptedClient(Command("one", "original"), Command("two", "corrected"), Reply());
        var events = await Collect(Runtime(client).RunAsync(Request(gate: gate)));
        Assert.Equal(2, gate.Requests.Count);
        Assert.Contains("original", gate.Requests[0].Arguments);
        Assert.Contains("corrected", gate.Requests[1].Arguments);
        Assert.All(events.OfType<AgentStreamEvent.ToolFinished>(), result => Assert.True(result.IsError));
        Assert.Equal(2, events.OfType<AgentStreamEvent.ToolFinished>().Count());
    }

    [Fact]
    public async Task CancellationWhileWaitingForApprovalHasNoSideEffects()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var client = new ScriptedClient(Command("one", "echo approval > should-not-run.txt"), Reply());
        var gate = new WaitingGate();
        var settings = new Settings();
        var maf = new MafAgentRuntime(settings, new AgentToolRegistry(), _ => client, TestAgentDirectory);
        var request = Request(gate: gate);
        var pending = Collect(maf.RunAsync(request, timeout.Token));
        await gate.Waiting.Task.WaitAsync(timeout.Token);
        maf.Abort(request.SessionId);
        var events = await pending.WaitAsync(timeout.Token);
        Assert.Equal(AgentStopReason.Aborted, Assert.Single(events.OfType<AgentStreamEvent.RunCompleted>()).StopReason);
        Assert.DoesNotContain(events, item => item is AgentStreamEvent.RunFailed);
        Assert.True(Assert.Single(events.OfType<AgentStreamEvent.ToolFinished>()).IsError);
        Assert.False(File.Exists(Path.Combine(_workspace, "should-not-run.txt")));
    }

    [Fact]
    public async Task DisabledToolsAndMissingApprovalDoNotExecute()
    {
        var client = new ScriptedClient(Command("one", "echo missing > should-not-run.txt"), Reply());
        var settings = new Settings();
        settings.Current.DisabledTools.Add("write_document");
        var runtime = new MafAgentRuntime(settings, new AgentToolRegistry(), _ => client, TestAgentDirectory);
        var events = await Collect(runtime.RunAsync(Request()));
        Assert.DoesNotContain("write_document", client.ToolNames);
        Assert.Contains("授权", Assert.Single(events.OfType<AgentStreamEvent.ToolFinished>()).Result);
        Assert.False(File.Exists(Path.Combine(_workspace, "should-not-run.txt")));
    }

    private sealed class WaitingGate : IToolApprovalGate
    {
        public readonly TaskCompletionSource Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<ToolApprovalDecision> RequestAsync(ToolApprovalRequest request, CancellationToken cancellationToken)
        {
            Waiting.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return ToolApprovalDecision.Deny;
        }
    }

    [Fact]
    public async Task WriteThroughWorkspaceLinkIsBlocked()
    {
        if (OperatingSystem.IsWindows()) return; // Creating a Windows symlink may require developer mode.
        var outside = Path.Combine(_workspace, "outside.txt");
        await File.WriteAllTextAsync(outside, "unchanged");
        var inside = Directory.CreateDirectory(Path.Combine(_workspace, "inside")).FullName;
        File.CreateSymbolicLink(Path.Combine(inside, "link.txt"), outside);
        var client = new ScriptedClient(Call("write_file", "one", "link.txt", "no"), Reply());
        var events = await Collect(Runtime(client).RunAsync(Request() with { WorkspacePath = inside }));
        Assert.True(Assert.Single(events.OfType<AgentStreamEvent.ToolFinished>()).IsError);
        Assert.Equal("unchanged", await File.ReadAllTextAsync(outside));
    }

    [Theory]
    [InlineData("Pi")]
    [InlineData("Maf")]
    [InlineData("unknown")]
    public void ObsoleteRuntimeSelectionIsIgnoredAndNotWritten(string runtime)
    {
        var settings = JsonSettingsProvider.LoadFromJson($$"""{"agentRuntime":"{{runtime}}","model":"legacy"}""");
        Assert.Equal("legacy", settings.Model);
        var persisted = System.Text.Json.JsonSerializer.Serialize(settings, AssistantJson.Context.AssistantSettings);
        Assert.DoesNotContain("agentRuntime", persisted, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("legacy", JsonSettingsProvider.LoadFromJson(persisted).Model);
    }

    private string TestAgentDirectory => Path.Combine(_workspace, "fixture-agent");

    public void Dispose() => Directory.Delete(_workspace, recursive: true);

    private MafAgentRuntime Runtime(ScriptedClient client) => new(new Settings(), new AgentToolRegistry(), _ => client, TestAgentDirectory);

    private AgentRunRequest Request(PermissionMode permission = PermissionMode.Workspace, IToolApprovalGate? gate = null)
        => new("id", "new request", [HistoryTurn.User("prior user"), HistoryTurn.Assistant("prior response")],
            "office", permission, _workspace, gate);

    private static ChatResponseUpdate Reply() => new(ChatRole.Assistant, "done") { FinishReason = ChatFinishReason.Stop };
    private static ChatResponseUpdate Call(string name, string id, string path, string contents, bool append = false)
        => new(ChatRole.Assistant, [new FunctionCallContent(id, name, new Dictionary<string, object?>
            { ["path"] = path, ["content"] = contents, ["append"] = append })]) { FinishReason = ChatFinishReason.ToolCalls };
    private static ChatResponseUpdate Command(string id, string command)
        => new(ChatRole.Assistant, [new FunctionCallContent(id, "run_command", new Dictionary<string, object?> { ["command"] = command })])
            { FinishReason = ChatFinishReason.ToolCalls };

    internal static async Task<List<AgentStreamEvent>> Collect(IAsyncEnumerable<AgentStreamEvent> events)
    {
        var list = new List<AgentStreamEvent>();
        await foreach (var item in events) list.Add(item);
        return list;
    }

    internal sealed class Settings : ISettingsProvider
    {
        public AssistantSettings Current { get; private set; } = new() { ApiKey = "local-fixture", Model = "fixture" };
        public event EventHandler? Changed;
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveAsync(AssistantSettings settings, CancellationToken cancellationToken = default)
        {
            Current = settings.Clone();
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    private sealed class Approval(params ToolApprovalDecision[] decisions) : IToolApprovalGate
    {
        public List<ToolApprovalRequest> Requests { get; } = [];
        public Task<ToolApprovalDecision> RequestAsync(ToolApprovalRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(decisions[Requests.Count - 1]);
        }
    }

    private sealed class ScriptedClient(params ChatResponseUpdate[] updates) : IChatClient
    {
        private int _next;
        public List<ChatMessage> FirstMessages { get; } = [];
        public List<string> ToolNames { get; } = [];
        public List<ChatMessage[]> Requests { get; } = [];
        public string? Instructions { get; private set; }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(messages.ToArray());
            if (_next == 0)
            {
                Instructions = options?.Instructions;
                FirstMessages.AddRange(Requests[^1]);
                ToolNames.AddRange(options?.Tools?.Select(tool => tool.Name) ?? []);
            }
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield return updates[_next++];
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;
        public void Dispose() { }
    }
}
