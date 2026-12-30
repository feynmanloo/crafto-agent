using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Crafto.Abstractions;
using Crafto.Agent.Tools;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Crafto.Agent;

/// <summary>MAF 运行时。每轮从 Crafto 历史重建会话，绝不重放历史工具调用。</summary>
public sealed class MafAgentRuntime : IAssistantRuntime
{
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _running = new(StringComparer.Ordinal);
    private readonly ISettingsProvider _settings;
    private readonly AgentToolRegistry _registry;
    private readonly Func<AssistantSettings, IChatClient> _createClient;
    private readonly string? _agentDir;

    public MafAgentRuntime(ISettingsProvider settings, AgentToolRegistry registry)
        : this(settings, registry, MafChatClientFactory.Create) { }

    internal MafAgentRuntime(ISettingsProvider settings, AgentToolRegistry registry, Func<AssistantSettings, IChatClient> createClient, string? agentDir = null)
        => (_settings, _registry, _createClient, _agentDir) = (settings, registry, createClient, agentDir);

    public IReadOnlyList<ModelOption> Models => RuntimeModels.BuildModels(_settings.Current);
    public IReadOnlyList<AgentToolInfo> Tools => _registry.Tools;
    private IEnumerable<IAgentTool> LocalTools() => _registry.Implementations.Concat(MafFileTools.Create());

    public IReadOnlyList<AgentToolInfo> PreviewLocalTools(AssistantSettings settings)
        => MafToolSet.SelectAvailable(LocalTools(), settings.Permission, settings.DisabledTools).Select(tool => tool.Info).ToArray();

    public AgentCapabilities Capabilities
    {
        get
        {
            var settings = _settings.Current;
            return CapabilityScanner.ScanMaf(settings, MafFileTools.Create().Select(tool => tool.Info)
                .Where(info => MafToolSet.IsAvailable(info, settings.Permission)
                    && !settings.DisabledTools.Contains(info.Name, StringComparer.Ordinal)).ToArray());
        }
    }

    public IAsyncEnumerable<AgentStreamEvent> RunAsync(AgentRunRequest request, CancellationToken cancellationToken = default)
        => RunWithSettingsAsync(request, _settings.Current.Clone(), cancellationToken);

    internal async IAsyncEnumerable<AgentStreamEvent> RunWithSettingsAsync(AgentRunRequest request, AssistantSettings snapshot,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var settings = RunSettingsOverride.Apply(snapshot, request.ModelProfileId, request.Permission);
        if (ValidateModel(settings) is { } validation)
        {
            yield return new AgentStreamEvent.RunFailed(validation);
            yield break;
        }

        using var run = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (!_running.TryAdd(request.SessionId, run))
        {
            yield return new AgentStreamEvent.RunFailed("这个会话已有一个请求正在运行。");
            yield break;
        }
        var channel = Channel.CreateUnbounded<AgentStreamEvent>(new UnboundedChannelOptions { SingleReader = true });
        var producer = Task.Run(() => ProduceAsync(request, settings, channel.Writer, run.Token), CancellationToken.None);
        try
        {
            // 已取消时仍然让生产者发送终止事件；释放枚举器时再取消并等待资源退出。
            await foreach (var update in channel.Reader.ReadAllAsync().ConfigureAwait(false)) yield return update;
        }
        finally
        {
            try
            {
                if (!producer.IsCompleted) await run.CancelAsync().ConfigureAwait(false);
                await producer.ConfigureAwait(false);
            }
            finally
            {
                _running.TryRemove(request.SessionId, out _);
            }
        }
    }

    private async Task ProduceAsync(AgentRunRequest request, AssistantSettings settings,
        ChannelWriter<AgentStreamEvent> writer, CancellationToken cancellationToken)
    {
        long input = 0, output = 0;
        long? contextTokens = null;
        try
        {
            writer.TryWrite(new AgentStreamEvent.RunStarted(request.SessionId, settings.Model));
            cancellationToken.ThrowIfCancellationRequested();
            var tools = new MafToolSet(request, writer);
            var skills = new MafSkillCatalog(settings, request.WorkspacePath, _agentDir);
            await using var mcp = await MafMcpSession.ConnectAsync(settings, request, _agentDir, cancellationToken).ConfigureAwait(false);
            var availableTools = LocalTools().Concat(skills.CreateTools()).Concat(mcp.Tools);
            var declaredTools = tools.Create(availableTools, settings.DisabledTools);
            var instructions = DescribeCapabilities(declaredTools, skills, mcp, settings.DisabledTools, request.Permission);
            using var client = new FunctionInvokingChatClient(new MafCompactingChatClient(new CompletedToolCallsChatClient(_createClient(settings)), settings))
            {
                AllowConcurrentInvocation = false,
                MaximumIterationsPerRequest = 16,
                FunctionInvoker = tools.InvokeAsync,
            };
            // Crafto owns the user selection; MAF supplies mode instructions but cannot switch host permissions.
            using var mode = CreateModeProvider(settings.WorkStyle);
            var agent = new ChatClientAgent(client, new ChatClientAgentOptions
            {
                AIContextProviders = settings.TrustWorkspace ? [mode, new WorkspaceInstructionsProvider(request.WorkspacePath)] : [mode],
                ChatOptions = new ChatOptions
                {
                    MaxOutputTokens = settings.MaxTokens,
                    Temperature = (float)settings.Temperature,
                    Tools = declaredTools,
                    Instructions = instructions,
                },
            });
            var session = await agent.CreateSessionAsync(cancellationToken).ConfigureAwait(false);
            var messages = await BuildMessagesAsync(request, cancellationToken).ConfigureAwait(false);
            ChatFinishReason? finish = null;
            await foreach (var update in agent.RunStreamingAsync(messages, session, cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                finish = update.FinishReason ?? finish;
                foreach (var content in update.Contents)
                {
                    switch (content)
                    {
                        case ErrorContent error:
                            throw new InvalidOperationException(error.Message);
                        case TextContent text when (update.Role is null || update.Role == ChatRole.Assistant) && !string.IsNullOrEmpty(text.Text):
                            writer.TryWrite(new AgentStreamEvent.TextDelta(text.Text));
                            break;
                        case TextReasoningContent reasoning when !string.IsNullOrEmpty(reasoning.Text):
                            writer.TryWrite(new AgentStreamEvent.ThinkingDelta(reasoning.Text));
                            break;
                        case UsageContent usage:
                            var currentInput = usage.Details.InputTokenCount ?? 0;
                            var currentOutput = usage.Details.OutputTokenCount ?? 0;
                            input += currentInput;
                            output += currentOutput;
                            contextTokens = usage.Details.TotalTokenCount ?? (currentInput + currentOutput);
                            break;
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            var reason = finish == ChatFinishReason.Length ? AgentStopReason.Length : AgentStopReason.Completed;
            if (finish != ChatFinishReason.Stop && finish != ChatFinishReason.Length)
            {
                writer.TryWrite(new AgentStreamEvent.RunFailed(finish == ChatFinishReason.ContentFilter
                    ? "模型服务筛除了本轮内容。" : finish == ChatFinishReason.ToolCalls
                        ? "本轮工具调用未能完成。" : "模型流已断开，未收到正常结束状态。"));
            }
            else
            {
                writer.TryWrite(new AgentStreamEvent.RunCompleted(reason, null, input, output, settings.Model) { ContextTokens = contextTokens });
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            writer.TryWrite(new AgentStreamEvent.RunCompleted(AgentStopReason.Aborted, null, input, output, settings.Model) { ContextTokens = contextTokens });
        }
        catch (Exception ex)
        {
            writer.TryWrite(new AgentStreamEvent.RunFailed(ex.Message));
        }
        finally
        {
            writer.TryComplete();
        }
    }

    private static AgentModeProvider CreateModeProvider(string? workStyle) => new(new AgentModeProviderOptions
    {
        DefaultMode = WorkStyleText.Normalize(workStyle),
        DisableModeGetTool = true,
        DisableModeSetTool = true,
        Instructions = "本轮由用户选择的工作模式：{current_mode}。请仅遵守当前模式的行为指令。模式不改变工具权限。\n{available_modes}",
        Modes =
        [
            new(WorkStyleText.Craft, WorkStyleText.Detail(WorkStyleText.Craft)),
            new(WorkStyleText.Plan, WorkStyleText.Directive(WorkStyleText.Plan)),
            new(WorkStyleText.Ask, WorkStyleText.Directive(WorkStyleText.Ask)),
        ],
    });

    private static string DescribeCapabilities(IList<AITool> declaredTools, MafSkillCatalog skills, MafMcpSession mcp,
        IReadOnlyCollection<string> disabled, PermissionMode permission)
    {
        var mcpNames = mcp.Tools.Select(tool => tool.Info.Name).ToHashSet(StringComparer.Ordinal);
        var names = declaredTools.Select(tool => tool.Name).ToArray();
        var local = string.Join("、", names.Where(name => !mcpNames.Contains(name)));
        var mcpTools = string.Join("、", names.Where(mcpNames.Contains));
        var skillInfo = skills.Instructions(disabled);
        var mcpStatus = permission == PermissionMode.ReadOnly ? "只读模式，本轮未连接 MCP。"
            : mcpTools.Length != 0 ? mcpTools
            : mcp.ConnectedServerCount == 0 ? "本轮没有连接成功的 MCP 服务。不要推断没有配置。"
            : "本轮已连接 MCP，但没有可调用的直接工具。";
        return $"""
            本轮实际能力（权限：{PermissionModeText.Describe(permission)}）：
            本地工具：{(local.Length == 0 ? "无" : local)}
            独立技能：{skillInfo ?? "本轮没有可通过 load_skill 加载的独立技能。"}
            MCP 工具：{mcpStatus}
            用户询问当前有哪些工具、技能或 MCP 时，直接根据本清单回答，不需要扫描目录或调用工具探查。
            不要把办公场景、文档处理等一般能力称作已加载的独立技能；不要把配置存在等同于已连接。
            """;
    }

    private static async Task<List<ChatMessage>> BuildMessagesAsync(AgentRunRequest request, CancellationToken token)
    {
        var messages = request.History
            .Where(turn => !string.IsNullOrWhiteSpace(turn.Text))
            .Select(turn => new ChatMessage(turn.Role == "assistant" ? ChatRole.Assistant : ChatRole.User, turn.Text))
            .ToList();
        var prompt = new ChatMessage(ChatRole.User, request.Prompt);
        foreach (var image in request.Images ?? [])
        {
            if (string.IsNullOrWhiteSpace(image.Path) || !File.Exists(image.Path)) continue;
            try
            {
                var data = await File.ReadAllBytesAsync(image.Path, token).ConfigureAwait(false);
                prompt.Contents.Add(new DataContent(data, string.IsNullOrWhiteSpace(image.MimeType) ? "image/png" : image.MimeType));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 与 Pi 一样，跳过坏附件。 */ }
        }
        messages.Add(prompt);
        return messages;
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(AssistantSettings settings, CancellationToken cancellationToken = default)
    {
        var watch = Stopwatch.StartNew();
        if (ValidateModel(settings) is { } validation) return ConnectionTestResult.Failure("无法测试连接", validation, 0);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var client = _createClient(settings);
            await client.GetResponseAsync([new ChatMessage(ChatRole.User, "ping")],
                new ChatOptions { MaxOutputTokens = 16 }, deadline.Token).ConfigureAwait(false);
            return ConnectionTestResult.Success(settings.Model, watch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return ConnectionTestResult.Failure("MAF 连接测试失败", ex.Message, watch.ElapsedMilliseconds);
        }
    }

    private static string? ValidateModel(AssistantSettings settings) => string.IsNullOrWhiteSpace(settings.ApiKey)
        ? "还没有配置模型服务。打开「设置」填入 API Key 后再试。"
        : string.IsNullOrWhiteSpace(settings.Model) ? "还没有选择模型。" : null;

    public void Abort(string sessionId)
    {
        if (!_running.TryGetValue(sessionId, out var run)) return;
        try { run.Cancel(); }
        catch (ObjectDisposedException) { /* 请求恰好已退出。 */ }
    }

    // MAF 不维护跨轮会话缓存。
    public void InvalidateSessions() { }
    public Task<McpProbeResult> ProbeMcpServerAsync(McpServerInfo server, CancellationToken cancellationToken = default)
        => MafMcpSession.ProbeAsync(_settings.Current.Clone(), server.Name, _agentDir, cancellationToken, server.ConfigurationIdentity ?? string.Empty);
}
