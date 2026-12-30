using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Crafto.Abstractions;
using Crafto.Agent.Tools;
using Microsoft.Extensions.AI;

namespace Crafto.Agent;

internal sealed class MafToolSet(AgentRunRequest request, ChannelWriter<AgentStreamEvent> events)
{
    private readonly ArtifactTracker _artifacts = new(request.WorkspacePath);
    // 串行执行；在同一轮阻止重复的模型调用 ID。
    private readonly HashSet<string> _calls = new(StringComparer.Ordinal);

    public IList<AITool> Create(IEnumerable<IAgentTool> tools, IReadOnlyCollection<string> disabled) =>
        SelectAvailable(tools, request.Permission, disabled).Select<IAgentTool, AITool>(tool => new Function(tool)).ToList();

    internal static IEnumerable<IAgentTool> SelectAvailable(IEnumerable<IAgentTool> tools, PermissionMode permission,
        IReadOnlyCollection<string> disabled) => tools
        .Where(tool => IsAvailable(tool.Info, permission) && !disabled.Contains(tool.Info.Name, StringComparer.Ordinal))
        .DistinctBy(tool => tool.Info.Name, StringComparer.Ordinal);

    internal static bool IsAvailable(AgentToolInfo info, PermissionMode permission)
        => (permission != PermissionMode.ReadOnly || !info.IsMutating)
           && (info.Name != "write" || permission == PermissionMode.FullAccess);

    public async ValueTask<object?> InvokeAsync(FunctionInvocationContext context, CancellationToken token)
    {
        if (context.Function is not Function function || context.CallContent?.CallId is not { Length: > 0 } callId)
            throw new InvalidOperationException("缺少可执行的 Crafto 工具或调用 ID。");
        if (!_calls.Add(callId))
            throw new InvalidOperationException("重复的工具调用 ID；未重新执行。");

        var info = function.Tool.Info;
        var watch = Stopwatch.StartNew();
        if (context.CallContent.Exception is not null)
        {
            token.ThrowIfCancellationRequested();
            const string error = "模型返回了无效的工具参数，未执行工具。请用合法的 JSON 对象重新调用。";
            events.TryWrite(new AgentStreamEvent.ToolStarted(callId, info.Name, info.Label, "{}"));
            events.TryWrite(new AgentStreamEvent.ToolFinished(callId, info.Name, error, true, watch.ElapsedMilliseconds));
            return new FunctionResultContent(callId, error) { Exception = new InvalidOperationException(error) };
        }
        var arguments = "{}";
        try
        {
            arguments = JsonSerializer.Serialize(context.Arguments.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal), AssistantAotJson.ToolObject);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new InvalidOperationException("工具参数无法解析，未执行。", ex);
        }
        using var args = JsonDocument.Parse(arguments);
        events.TryWrite(new AgentStreamEvent.ToolStarted(callId, info.Name, info.Label, arguments));
        try
        {
            token.ThrowIfCancellationRequested();
            if (!IsAvailable(info, request.Permission))
                throw new InvalidOperationException("当前权限已阻止此工具。");

            if (!PermissionModeText.SkipsApproval(request.Permission) && info.RequiresApproval)
            {
                var gate = request.ApprovalGate ?? throw new InvalidOperationException("没有可用的授权界面，已阻止该操作。");
                var decision = await gate.RequestAsync(new ToolApprovalRequest(request.SessionId, info.Name, info.Label,
                    arguments, ApprovalReason(info), request.Permission)
                {
                    AllowReuse = function.Tool is not MafMcpTool && info.Name is not ("open_path" or "fetch_url"),
                }, token).ConfigureAwait(false);
                if (!decision.Allowed || !string.IsNullOrWhiteSpace(decision.CorrectedArguments))
                {
                    if (string.IsNullOrWhiteSpace(decision.CorrectedArguments)) context.Terminate = true;
                    throw new InvalidOperationException(string.IsNullOrWhiteSpace(decision.CorrectedArguments)
                        ? "用户拒绝了该操作，请不要再次尝试。"
                        : $"原调用未获批准，请用这份参数发起新的调用并重新申请授权：{decision.CorrectedArguments}");
                }
            }

            token.ThrowIfCancellationRequested();
            var workspace = request.WorkspacePath;
            var hasOwnWorkspaceGuard = info.Name is "open_path" or "read" or "ls" or "find" or "grep" or "edit" or "write";
            var usesWorkspace = hasOwnWorkspaceGuard || info.Name is "run_command" or "write_file" or "read_document" or "write_document";
            if (usesWorkspace)
            {
                workspace = string.IsNullOrWhiteSpace(workspace) ? PlainWorkspace.Root : Path.GetFullPath(workspace);
                if (string.IsNullOrWhiteSpace(request.WorkspacePath)) Directory.CreateDirectory(workspace);
                if (!Directory.Exists(workspace)) throw new InvalidOperationException("工作区不可用，未执行工具。");
            }
            var invocation = new ToolInvocation(args.RootElement, workspace, request.Permission);
            if (usesWorkspace && !hasOwnWorkspaceGuard) ValidatePath(invocation);
            var checkedPath = info.Name is "edit" or "write" ? MafFileTools.ResolveMutationPath(invocation, info.Name, token) : null;
            _artifacts.ObserveStarted(callId, info.Name, arguments, checkedPath);
            var result = await function.Tool.ExecuteAsync(invocation, token).ConfigureAwait(false);
            events.TryWrite(new AgentStreamEvent.ToolFinished(callId, info.Name, result, false, watch.ElapsedMilliseconds));
            if (_artifacts.ObserveFinished(callId, info.Name, isError: false) is { } change)
                events.TryWrite(new AgentStreamEvent.FileChanged(change));
            return result;
        }
        catch (Exception ex)
        {
            _artifacts.ObserveFinished(callId, info.Name, isError: true);
            events.TryWrite(new AgentStreamEvent.ToolFinished(callId, info.Name, ex.Message, true, watch.ElapsedMilliseconds));
            if (ex is OperationCanceledException) throw;
            // 保留结构化失败；MEAI 的错误上限和 Messages 的 is_error 都依赖 Exception。
            return new FunctionResultContent(callId, ex.Message) { Exception = ex };
        }
    }

    private static string ApprovalReason(AgentToolInfo info) => info.Name switch
    {
        "open_path" => "将使用本机默认程序打开你看到的文件或文件夹。",
        "fetch_url" => "将向你看到的公开网页地址发出请求，并把返回文本交给模型。",
        _ => $"{info.Label} 会修改本机状态，需要你确认。",
    };

    private static void ValidatePath(ToolInvocation invocation)
    {
        if (invocation.Permission == PermissionMode.FullAccess) return;
        var root = Path.GetFullPath(PlainWorkspace.Resolve(invocation.WorkspacePath));
        RejectReparsePoint(root);
        if (JsonArgs.OptionalString(invocation.Json, "path") is not { } path) return;
        var full = ToolPaths.Resolve(invocation, path);
        var relative = Path.GetRelativePath(root, full);
        var segments = relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (Path.IsPathRooted(relative) || segments.FirstOrDefault() == "..")
            throw new InvalidOperationException("路径不在工作区内。");
        var current = root;
        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            RejectReparsePoint(current);
        }
    }

    private static void RejectReparsePoint(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("受限权限下不允许通过符号链接或联接访问文件。");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    private sealed class Function(IAgentTool tool) : AIFunction
    {
        public IAgentTool Tool => tool;
        public override string Name => Tool.Info.Name;
        public override string Description => AgentToolRegistry.BuildDescription(Tool.Info);
        public override JsonElement JsonSchema { get; } = tool is MafMcpTool mcp ? mcp.Schema
            : JsonSerializer.SerializeToElement(AgentToolRegistry.SchemaProperties(tool.Info), AssistantAotJson.ToolObject);
        public override JsonSerializerOptions JsonSerializerOptions => AssistantAotJson.Options;

        // 只有带原始调用 ID 的 FunctionInvoker 能通过权限检查并调用工具。
        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
            => ValueTask.FromException<object?>(new InvalidOperationException("Crafto 工具必须通过授权入口执行。"));
    }
}
