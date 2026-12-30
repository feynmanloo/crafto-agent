using Crafto.Abstractions;

namespace Crafto.Agent;

/// <summary>Reads capability metadata without probing servers or executing configured commands.</summary>
internal static class CapabilityScanner
{
    public static AgentCapabilities ScanMaf(AssistantSettings settings, IReadOnlyList<AgentToolInfo> builtinTools,
        string? agentDir = null)
    {
        var workspace = AgentResourcePaths.WorkspaceRoot(settings.WorkspacePath);
        var servers = MafMcpConfig.Load(workspace, settings.TrustWorkspace, agentDir)
            .Select(server => new McpServerInfo(server.Name, MafMcpSession.DescribeTarget(server.Config, workspace), server.IsProjectScope)
            {
                CanEdit = server.CanEdit,
                ConfigurationIdentity = server.Identity,
            }).ToArray();
        var target = settings.TrustWorkspace && PlainWorkspace.IsProject(settings.WorkspacePath)
            ? AgentResourcePaths.WorkspaceConfigDirectory(workspace) : agentDir ?? AgentResourcePaths.UserDirectory;
        return new AgentCapabilities(builtinTools, new MafSkillCatalog(settings, settings.WorkspacePath, agentDir).Skills,
            servers, Path.Combine(target, "skills"), Path.Combine(target, "mcp.json"));
    }

}
