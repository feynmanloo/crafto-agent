using Crafto.Abstractions;
using Crafto.Storage;

namespace Crafto.Agent;

/// <summary>Crafto owns new resource locations; legacy paths are import/read-only compatibility.</summary>
internal static class AgentResourcePaths
{
    public static string UserDirectory => AppPaths.Root;

    public static string LegacyUserDirectory => Environment.GetEnvironmentVariable("PI_CODING_AGENT_DIR") is { Length: > 0 } path
        ? Path.GetFullPath(path)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".pi", "agent");

    public static string WorkspaceRoot(string? workspace) => string.IsNullOrWhiteSpace(workspace)
        ? PlainWorkspace.Root : Path.GetFullPath(workspace);

    public static string WorkspaceConfigDirectory(string? workspace) => Path.Combine(WorkspaceRoot(workspace), ".crafto");

    public static string LegacyWorkspaceConfigDirectory(string? workspace) => Path.Combine(WorkspaceRoot(workspace), ".pi");
}
