using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Crafto.Abstractions;
using Crafto.Agent.Tools;
using Xunit;

namespace Crafto.Agent.Tests;

public sealed class MafFileToolTests : IDisposable
{
    private static readonly IReadOnlyDictionary<string, IAgentTool> Tools = MafFileTools.Create()
        .ToDictionary(tool => tool.Info.Name, StringComparer.Ordinal);
    private readonly string _temp;
    private readonly string _workspace;

    public MafFileToolTests()
    {
        // macOS conventionally reports its temp directory through the /var symlink.
        var temp = Path.GetFullPath(Path.GetTempPath());
        var root = Path.GetPathRoot(temp)!;
        foreach (var part in temp[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var info = new DirectoryInfo(Path.Combine(root, part));
            root = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? info.FullName;
        }
        var created = Directory.CreateTempSubdirectory("crafto-maf-files-");
        _temp = Path.Combine(root, created.Name);
        _workspace = Directory.CreateDirectory(Path.Combine(_temp, "workspace")).FullName;
    }

    [Fact]
    public void RegistersSixToolsWithExpectedPermissionMetadata()
    {
        Assert.Equal(new[] { "edit", "find", "grep", "ls", "read", "write" }, Tools.Keys.Order(StringComparer.Ordinal));
        foreach (var name in new[] { "find", "grep", "ls", "read" })
        {
            Assert.False(Tools[name].Info.IsMutating);
            Assert.False(Tools[name].Info.RequiresApproval);
        }
        Assert.True(Tools["edit"].Info.IsMutating);
        Assert.True(Tools["edit"].Info.RequiresApproval);
        Assert.True(Tools["write"].Info.IsMutating);
        Assert.False(Tools["write"].Info.RequiresApproval);
    }

    [Fact]
    public async Task ReadUsesOneBasedLinesPreservesNewlinesAndBoundsOutput()
    {
        var path = Seed("text.txt", "one\r\ntwo\nthree\rfour");
        Assert.Equal("one\r\ntwo\nthree\rfour", await Run("read", new { path }, PermissionMode.ReadOnly));
        var window = await Run("read", new { path = "text.txt", offset = 2, limit = 2 });
        Assert.StartsWith("two\nthree\r", window);
        Assert.DoesNotContain("four", window);
        Assert.Contains("已截断", window);
        Assert.Equal("four", await Run("read", new { path, offset = 4 }));
        Assert.Empty(await Run("read", new { path, offset = 5 }));
        Assert.Empty(await Run("read", new { path = Seed("empty.txt", "") }));

        var large = Seed("large.txt", new string('x', 30_000));
        var result = await Run("read", new { path = large });
        Assert.InRange(result.Length, 1, 20_000);
        Assert.Contains("已截断", result);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("read", new { path, offset = 0 }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("read", new { path, limit = "1" }));
    }

    [Fact]
    public async Task ListAndFindReturnRelativePathsAndRespectGlobAndLimit()
    {
        Seed("root.txt", "text");
        Seed("sub/one.txt", "text");
        Seed("sub/deep/two.txt", "text");
        Seed("sub/three.md", "text");
        var listed = (await Run("ls", new { }, PermissionMode.ReadOnly)).Split('\n');
        Assert.Equal(new[] { "root.txt", "sub/" }, listed.Order(StringComparer.Ordinal));
        var one = await Run("ls", new { limit = 1 });
        Assert.Contains("已截断", one);
        Assert.Equal(2, one.Split('\n').Length);

        var found = (await Run("find", new { pattern = "**/*.txt" })).Split('\n');
        Assert.Equal(new[] { "root.txt", "sub/deep/two.txt", "sub/one.txt" }, found.Order(StringComparer.Ordinal));
        Assert.Equal("sub/deep/two.txt", await Run("find", new { path = "sub", pattern = "deep/t?o.txt" }));
        Assert.Equal("sub/deep/two.txt", await Run("find", new { path = "sub", pattern = "two.txt" }));
        Assert.Equal("sub/deep/", await Run("find", new { path = "sub", pattern = "deep" }));
        Assert.Contains("未找到", await Run("find", new { pattern = "*.png" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("find", new { pattern = "../*.txt" }));
    }

    [Fact]
    public async Task GrepMatchesLinesWithGlobLiteralCaseAndLimitOptions()
    {
        Seed("sub/one.txt", "header\nNEEDLE 7\nneedle.\nneedle 8\n");
        Seed("sub/two.md", "needle 9");
        var found = await Run("grep", new { pattern = @"^needle \d$", glob = "*.txt", ignoreCase = true }, PermissionMode.ReadOnly);
        Assert.Equal("sub/one.txt:2:NEEDLE 7\nsub/one.txt:4:needle 8", found);
        var literal = await Run("grep", new { path = "sub/one.txt", pattern = "needle.", literal = true });
        Assert.Equal("sub/one.txt:3:needle.", literal);
        var limited = await Run("grep", new { path = "sub/one.txt", pattern = "needle", limit = 1 });
        Assert.StartsWith("sub/one.txt:3:needle.\n", limited);
        Assert.Contains("已截断", limited);
        Assert.DoesNotContain(":4:", limited);
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Run("grep", new { pattern = "[" }));
        await Assert.ThrowsAsync<NotSupportedException>(() => Run("grep", new { pattern = @"(?=needle)" }));
    }

    [Fact]
    public async Task ReadAndGrepRejectOrSkipBinaryAndOversizedFiles()
    {
        var binary = Seed("binary.txt", "");
        File.WriteAllBytes(binary, [0xFF, 0x20, 0x61]);
        var big = Seed("oversize.txt", new string('z', 1024 * 1024 + 1));
        Seed("text.txt", "needle");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("read", new { path = binary }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("read", new { path = big }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("grep", new { path = binary, pattern = "a" }));
        var result = await Run("grep", new { pattern = "needle" });
        Assert.Contains("text.txt:1:needle", result);
        Assert.Contains("已跳过 2 个", result);
    }

    [Fact]
    public async Task GrepBoundsTotalInputAndShowsTruncationEvenWithNoMatches()
    {
        for (var i = 0; i < 17; i++) Seed($"{i}.txt", new string('a', 1024 * 1024));
        Assert.Contains("已截断", await Run("grep", new { pattern = "needle", literal = true }));
    }

    [Fact]
    public async Task EditReplacesOneExactOccurrenceAndPreservesBomAndOtherNewlines()
    {
        var path = Seed("file.txt", "");
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        File.WriteAllText(path, "title\r\n  target\r\nend\n", encoding);
        var result = await Run("edit", new { path, oldText = "  target\r\n", newText = "  新文字\r\n" });
        Assert.Contains("file.txt", result);
        Assert.Equal(encoding.GetPreamble().Concat(encoding.GetBytes("title\r\n  新文字\r\nend\n")), File.ReadAllBytes(path));
        await Run("edit", new { path, oldText = "  新文字\r\n", newText = "" });
        Assert.Equal("title\r\nend\n", File.ReadAllText(path));
        Assert.Single(Directory.GetFileSystemEntries(_workspace));
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("write")]
    public async Task MacReplacementPreservesAclOwnershipAndPermissions(string tool)
    {
        if (!OperatingSystem.IsMacOS()) return;
        var path = Seed("protected.txt", "original");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        await MacCommand("/bin/chmod", "+a", "everyone deny execute", path);
        await MacCommand("/bin/chmod", "+a", "everyone deny writeextattr", path);
        var acl = await MacCommand("/bin/ls", "-le", path);
        Assert.Contains("deny execute", acl);
        var security = await MacCommand("/usr/bin/stat", "-f", "%u:%g:%p", path);

        await Run(tool, new { path, oldText = "original", newText = "updated", content = "updated" }, PermissionMode.FullAccess);

        Assert.Equal("updated", File.ReadAllText(path));
        Assert.Equal(security, await MacCommand("/usr/bin/stat", "-f", "%u:%g:%p", path));
        // The first line also reports changing size/time; compare the ordered ACL entries beneath it.
        var updatedAcl = await MacCommand("/bin/ls", "-le", path);
        Assert.Equal(acl.Split('\n').Skip(1), updatedAcl.Split('\n').Skip(1));
        Assert.Single(Directory.GetFileSystemEntries(_workspace));
    }

    [Fact]
    public async Task MacReplacementDoesNotAddAclInheritedByStagingFile()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var path = Seed("original.txt", "original");
        await MacCommand("/bin/chmod", "+a", "everyone allow read,file_inherit,only_inherit", _workspace);
        var control = Seed("control.txt", "control");
        Assert.Contains("inherited", await MacCommand("/bin/ls", "-le", control));
        var originalAcl = (await MacCommand("/bin/ls", "-le", path)).Split('\n').Skip(1);

        await Run("edit", new { path, oldText = "original", newText = "updated" });

        Assert.Equal("updated", File.ReadAllText(path));
        Assert.Equal(originalAcl, (await MacCommand("/bin/ls", "-le", path)).Split('\n').Skip(1));
        Assert.Equal(2, Directory.GetFileSystemEntries(_workspace).Length);
    }

    [Theory]
    [InlineData("acl")]
    [InlineData("xattr")]
    public async Task MacReplacementFailsWithoutChangingProtectedOriginal(string protection)
    {
        if (!OperatingSystem.IsMacOS()) return;
        var path = Seed("protected.txt", "original");
        if (protection == "acl") await MacCommand("/bin/chmod", "+a", "everyone deny write", path);
        else await MacCommand("/usr/bin/xattr", "-w", "com.crafto.test", "original", path);

        await Assert.ThrowsAsync<IOException>(() => Run("edit", new { path, oldText = "original", newText = "updated" }));

        Assert.Equal("original", File.ReadAllText(path));
        Assert.Single(Directory.GetFileSystemEntries(_workspace));
        if (protection == "acl") Assert.Contains("deny write", await MacCommand("/bin/ls", "-le", path));
        else Assert.Equal("original", (await MacCommand("/usr/bin/xattr", "-p", "com.crafto.test", path)).TrimEnd());
    }

    private static async Task<string> MacCommand(string executable, params string[] args)
    {
        var info = new ProcessStartInfo(executable) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, await error);
        return await output;
    }

    [Theory]
    [InlineData("one\r\nend", "one\n")]
    [InlineData("One", "one")]
    [InlineData("one one", "one")]
    [InlineData("aaa", "aa")]
    [InlineData("one", "")]
    public async Task EditWithNoUniqueExactMatchDoesNotChangeFile(string content, string oldText)
    {
        var path = Seed("file.txt", content);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("edit", new { path, oldText, newText = "replace" }));
        Assert.Equal(content, File.ReadAllText(path));
    }

    [Fact]
    public async Task WriteOnlyExecutesWithFullAccessAndDoesNotCreateParents()
    {
        var args = new { path = "new.txt", content = "你好\r\n" };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("write", args, PermissionMode.Workspace));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("write", args, PermissionMode.ReadOnly));
        Assert.Empty(Directory.GetFileSystemEntries(_workspace));
        await Run("write", args, PermissionMode.FullAccess);
        var path = Path.Combine(_workspace, args.path);
        Assert.Equal(Encoding.UTF8.GetBytes(args.content), File.ReadAllBytes(path));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("edit", new { path, oldText = "你", newText = "我" }, PermissionMode.ReadOnly));
        Assert.Equal(args.content, File.ReadAllText(path));
        await Run("write", new { path, content = "" }, PermissionMode.FullAccess);
        Assert.Empty(File.ReadAllBytes(path));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("write", new { path = "missing/file.txt", content = "x" }, PermissionMode.FullAccess));
        Assert.False(Directory.Exists(Path.Combine(_workspace, "missing")));
    }

    [Theory]
    [InlineData("read", false)]
    [InlineData("ls", true)]
    [InlineData("find", true)]
    [InlineData("grep", false)]
    [InlineData("edit", false)]
    [InlineData("write", false)]
    public async Task AllToolsRejectOutsideWorkspaceEvenWithFullAccess(string tool, bool directory)
    {
        var sibling = Directory.CreateDirectory(_workspace + "-sibling").FullName;
        var outside = Path.Combine(sibling, "outside.txt");
        File.WriteAllText(outside, "secret");
        var target = directory ? sibling : outside;
        foreach (var path in new[] { target, Path.GetRelativePath(_workspace, target) })
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(tool,
                new { path, pattern = "*", oldText = "secret", newText = "modified", content = "modified" }, PermissionMode.FullAccess));
            Assert.Contains("不在工作区", error.Message);
        }
        Assert.Equal("secret", File.ReadAllText(outside));
    }

    [Fact]
    public void MutationResolverChecksTheExactSnapshotTargetWithoutCreatingIt()
    {
        var existing = Seed("existing.txt", "text");
        var edit = new ToolInvocation(JsonSerializer.SerializeToElement(new { path = "existing.txt" }), _workspace, PermissionMode.Workspace);
        var write = new ToolInvocation(JsonSerializer.SerializeToElement(new { path = "new.txt" }), _workspace, PermissionMode.FullAccess);
        Assert.Equal(existing, MafFileTools.ResolveMutationPath(edit, "edit", default));
        var resolved = MafFileTools.ResolveMutationPath(write, "write", default);
        Assert.Equal(Path.Combine(_workspace, "new.txt"), resolved);
        Assert.False(File.Exists(resolved));
        Assert.Throws<InvalidOperationException>(() => MafFileTools.ResolveMutationPath(write, "edit", default));
        Assert.Throws<InvalidOperationException>(() => MafFileTools.ResolveMutationPath(write with { Permission = PermissionMode.Workspace }, "write", default));
        Assert.Throws<InvalidOperationException>(() => MafFileTools.ResolveMutationPath(write with
        {
            Json = JsonSerializer.SerializeToElement(new { path = "../outside.txt" }),
        }, "write", default));
    }

    [Fact]
    public async Task MissingExplicitWorkspaceDoesNotFallBackOrCreateDirectory()
    {
        var missing = Path.Combine(_temp, "missing-workspace");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("ls", new { }, PermissionMode.ReadOnly, workspace: missing));
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public async Task DirectAndRecursiveAccessRejectOrSkipSymlinks()
    {
        if (OperatingSystem.IsWindows()) return; // Creating symlinks can require Developer Mode or elevation.
        var outside = Path.Combine(_temp, "private.txt");
        File.WriteAllText(outside, "needle secret");
        File.CreateSymbolicLink(Path.Combine(_workspace, "visible-link.txt"), outside);
        File.CreateSymbolicLink(Path.Combine(_workspace, "broken-link.txt"), Path.Combine(_temp, "does-not-exist"));
        var safe = Seed("sub/visible.txt", "needle public");
        File.CreateSymbolicLink(Path.Combine(_workspace, "internal-link.txt"), safe);
        Directory.CreateSymbolicLink(Path.Combine(_workspace, "dir-link"), _temp);
        Directory.CreateSymbolicLink(Path.Combine(_workspace, "sub", "cycle"), _workspace);
        Directory.CreateSymbolicLink(Path.Combine(_temp, "root-link"), _workspace);

        Assert.Equal("sub/", await Run("ls", new { }));
        Assert.Equal("sub/visible.txt", await Run("find", new { pattern = "*.txt" }));
        Assert.Equal("sub/visible.txt:1:needle public", await Run("grep", new { pattern = "needle" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("read", new { path = "visible-link.txt" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("read", new { path = "dir-link/private.txt" }, PermissionMode.FullAccess));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("ls", new { path = "dir-link/" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("grep", new { path = "internal-link.txt", pattern = "needle" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("edit", new { path = "visible-link.txt", oldText = "secret", newText = "modified" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("write", new { path = "broken-link.txt", content = "x" }, PermissionMode.FullAccess));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("write", new { path = "dir-link/new.txt", content = "x" }, PermissionMode.FullAccess));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("ls", new { }, workspace: Path.Combine(_temp, "root-link")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("ls", new { }, workspace: Path.Combine(_temp, "root-link", "sub")));
        Assert.Equal("needle secret", File.ReadAllText(outside));
        Assert.False(File.Exists(Path.Combine(_temp, "new.txt")));
    }

    [Fact]
    public async Task RejectsCaseDifferentWorkspacePrefixOnCaseSensitiveVolumes()
    {
        var sibling = Path.Combine(_temp, "Workspace");
        if (Directory.Exists(sibling)) return;
        Directory.CreateDirectory(sibling);
        var outside = Path.Combine(sibling, "private.txt");
        File.WriteAllText(outside, "secret");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("read", new { path = outside }));
    }

    [Fact]
    public async Task RejectsWindowsDevicesAndAlternateDataStreams()
    {
        if (!OperatingSystem.IsWindows()) return;
        Seed("file.txt", "text");
        foreach (var path in new[] { "NUL.txt", "COM1.txt", "file.txt:secret", "file.txt. " })
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => Run("read", new { path }));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Run("write", new { path, content = "x" }, PermissionMode.FullAccess));
        }
    }

    [Theory]
    [InlineData("read")]
    [InlineData("ls")]
    [InlineData("find")]
    [InlineData("grep")]
    [InlineData("edit")]
    [InlineData("write")]
    public async Task AllToolsHonorPreCanceledToken(string tool)
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(tool, new { }, PermissionMode.FullAccess, cts.Token));
        Assert.Equal(cts.Token, error.CancellationToken);
        Assert.Empty(Directory.GetFileSystemEntries(_workspace));
    }

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private Task<string> Run(string tool, object args, PermissionMode permission = PermissionMode.Workspace,
        CancellationToken token = default, string? workspace = null)
        => Tools[tool].ExecuteAsync(new ToolInvocation(JsonSerializer.SerializeToElement(args), workspace ?? _workspace, permission), token);

    private string Seed(string relative, string content)
    {
        var path = Path.Combine(_workspace, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }
}
