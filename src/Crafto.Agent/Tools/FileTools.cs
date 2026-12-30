using Crafto.Abstractions;

namespace Crafto.Agent.Tools;

internal sealed class WriteFileTool : IAgentTool
{
    public AgentToolInfo Info { get; } = new(
        "write_file",
        "写入文本文件",
        "把文本写入工作区里的文件（自动创建父目录）。只允许写工作区内部；只读模式下会被拦截。",
        "文件",
        RequiresApproval: false,
        Parameters:
        [
            new ToolParameterInfo("path", "string", "目标文件路径，相对路径按工作区解析", true),
            new ToolParameterInfo("content", "string", "要写入的完整文本", true),
            new ToolParameterInfo("append", "boolean", "为 true 时追加而不是覆盖，默认 false", false),
        ])
    {
        IsMutating = true,
    };

    public async Task<string> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var path = JsonArgs.RequiredString(invocation.Json, "path");
        var content = JsonArgs.OptionalString(invocation.Json, "content")
            ?? throw new InvalidOperationException("缺少参数 content。");
        var append = JsonArgs.OptionalBool(invocation.Json, "append", false);
        var full = ToolPaths.Resolve(invocation, path);

        var directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (append)
        {
            await File.AppendAllTextAsync(full, content, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await File.WriteAllTextAsync(full, content, cancellationToken).ConfigureAwait(false);
        }

        return $"已{(append ? "追加" : "写入")} {content.Length} 个字符到 {full}。";
    }
}

internal sealed class OpenPathTool(Action<string>? open = null) : IAgentTool
{
    private static readonly HashSet<string> SafeDocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".pdf", ".docx", ".xlsx", ".pptx", ".png", ".jpg", ".jpeg", ".gif", ".webp",
    };

    private static readonly HashSet<string> OpenableBundles = new(StringComparer.OrdinalIgnoreCase)
    {
        ".app", ".appex", ".bundle", ".plugin", ".framework", ".service", ".workflow", ".action", ".scptd",
        ".pkg", ".mpkg", ".prefPane", ".saver", ".qlgenerator", ".xpc", ".kext", ".mdimporter", ".wdgt",
    };

    public AgentToolInfo Info { get; } = new(
        "open_path",
        "打开文件或文件夹",
        "用系统程序打开工作区内的普通文件夹或常见文档、图片；不打开可执行文件或应用包。",
        "文件",
        RequiresApproval: true,
        Parameters:
        [
            new ToolParameterInfo("path", "string", "要打开的文件或文件夹路径", true),
        ]) { IsMutating = true };

    public Task<string> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (invocation.Permission is not (PermissionMode.Workspace or PermissionMode.FullAccess))
            throw new InvalidOperationException("只读模式不能通过系统程序打开文件。");

        var path = JsonArgs.RequiredString(invocation.Json, "path");
        var full = MafFileTools.ResolveExistingPath(invocation, path, cancellationToken);
        if (!IsSafeToOpen(full))
            throw new InvalidOperationException("open_path 只允许打开普通文件夹或支持的非可执行文档和图片。");

        cancellationToken.ThrowIfCancellationRequested();
        (open ?? Shell.Open)(full);
        return Task.FromResult($"已打开：{full}");
    }

    private static bool IsSafeToOpen(string path)
    {
        for (string? parent = path; parent is not null; parent = Path.GetDirectoryName(parent))
            if (OpenableBundles.Contains(Path.GetExtension(parent))) return false;
        if (Directory.Exists(path)) return true;
        if (!SafeDocumentExtensions.Contains(Path.GetExtension(path))) return false;
        const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return OperatingSystem.IsWindows() || (File.GetUnixFileMode(path) & execute) == 0;
    }
}
