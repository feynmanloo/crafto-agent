using System.Text.Json;
using Crafto.Abstractions;
using Xunit;

namespace Crafto.Agent.Tests;

public sealed class MafSkillCatalogTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crafto-skills-test-").FullName;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacySkillsAreFallbackWithinEachScope(bool trustWorkspace)
    {
        var workspace = Path.Combine(_root, "workspace");
        var user = Path.Combine(_root, "user");
        var legacyUser = Path.Combine(_root, "legacy-user");
        var project = AgentResourcePaths.WorkspaceConfigDirectory(workspace);
        var legacyProject = AgentResourcePaths.LegacyWorkspaceConfigDirectory(workspace);
        var legacyOnly = CreateSkill(legacyUser, "legacy-only", "legacy user only");
        CreateSkill(legacyUser, "shared", "legacy user default");
        CreateSkill(user, "shared", "current user default");
        CreateSkill(user, "project-fallback", "current user fallback");
        CreateSkill(legacyProject, "shared", "legacy project default");
        CreateSkill(legacyProject, "project-fallback", "legacy project preferred");
        CreateSkill(project, "shared", "current project preferred");
        // Scripts in skill packages are not published as callable tools.
        File.WriteAllText(Path.Combine(legacyOnly, "fixture.sh"), "exit 0");
        var catalog = new MafSkillCatalog(new AssistantSettings { TrustWorkspace = trustWorkspace }, workspace, user, legacyUser);
        var tools = catalog.CreateTools().ToArray();
        Assert.Equal(["load_skill", "read_skill_resource"], tools.Select(tool => tool.Info.Name));
        Assert.All(tools, tool => Assert.False(tool.Info.RequiresApproval));
        Assert.Equal(["name"], tools[0].Info.Parameters.Select(parameter => parameter.Name));
        Assert.Equal(["name", "resource"], tools[1].Info.Parameters.Select(parameter => parameter.Name));
        Assert.Equal(trustWorkspace, Assert.Single(catalog.Skills, info => info.Name == "shared").IsProjectScope);
        Assert.Contains(trustWorkspace ? "current project preferred" : "current user default", await Load("shared"));
        Assert.Contains(trustWorkspace ? "legacy project preferred" : "current user fallback", await Load("project-fallback"));
        Assert.Contains("legacy user only", await Load("legacy-only"));

        async Task<string> Load(string name)
        {
            using var json = JsonDocument.Parse($$"""{"name":"{{name}}"}""");
            return await tools[0].ExecuteAsync(new(json.RootElement, workspace, PermissionMode.ReadOnly), default);
        }
    }

    [Fact]
    public async Task ProjectConfigSymlinkIsRejectedAtDiscoveryAndAtUse()
    {
        // Directory symlinks on Windows require developer mode or additional privileges.
        if (OperatingSystem.IsWindows()) return;

        var workspace = Path.Combine(_root, "workspace");
        var project = AgentResourcePaths.WorkspaceConfigDirectory(workspace);
        var user = Path.Combine(_root, "user");
        CreateSkill(project, "sample", "safe body");
        var settings = new AssistantSettings { TrustWorkspace = true };
        var catalog = new MafSkillCatalog(settings, workspace, user);
        var load = Assert.Single(catalog.CreateTools(), tool => tool.Info.Name == "load_skill");

        var outside = Path.Combine(_root, "outside");
        Directory.Move(project, outside);
        Directory.CreateSymbolicLink(project, outside);
        Assert.Empty(new MafSkillCatalog(settings, workspace, user).Skills);
        using var json = JsonDocument.Parse("""{"name":"sample"}""");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            load.ExecuteAsync(new(json.RootElement, workspace, PermissionMode.ReadOnly), default));
    }

    private static string CreateSkill(string config, string name, string body)
    {
        var directory = Directory.CreateDirectory(Path.Combine(config, "skills", name)).FullName;
        File.WriteAllText(Path.Combine(directory, "SKILL.md"), $"---\nname: {name}\ndescription: Test fixture\n---\n{body}");
        return directory;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
