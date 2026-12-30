using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Crafto.Abstractions;
using Crafto.Agent.Tools;
using Xunit;

namespace Crafto.Agent.Tests;

public sealed class MafDesktopToolTests
{
    [Fact]
    public async Task OpensOnlyWorkspaceDocumentsOrFolders()
    {
        using var fixture = new Workspace();
        var opened = new List<string>();
        var tool = new OpenPathTool(open: opened.Add);
        var pdf = Path.Combine(fixture.Root, "notes.pdf");
        await File.WriteAllTextAsync(pdf, "test");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "preview.app"));
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "shortcut.lnk"), "test");
        await File.WriteAllTextAsync(Path.Combine(fixture.Parent, "outside.txt"), "outside");
        await tool.ExecuteAsync(PathArgument("notes.pdf", fixture.Root), default);
        await tool.ExecuteAsync(PathArgument(".", fixture.Root), default);
        Assert.Equal([pdf, fixture.Root], opened);

        foreach (var path in new[] { "preview.app", "shortcut.lnk", "../outside.txt" })
            await Assert.ThrowsAsync<InvalidOperationException>(() => tool.ExecuteAsync(PathArgument(path, fixture.Root), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => tool.ExecuteAsync(PathArgument("notes.pdf", fixture.Root, PermissionMode.ReadOnly), default));
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(fixture.Root, "linked.txt"), Path.Combine(fixture.Parent, "outside.txt"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => tool.ExecuteAsync(PathArgument("linked.txt", fixture.Root), default));
            File.SetUnixFileMode(pdf, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            await Assert.ThrowsAsync<InvalidOperationException>(() => tool.ExecuteAsync(PathArgument("notes.pdf", fixture.Root), default));
        }
        Assert.Equal(2, opened.Count);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("100.100.100.200")]
    [InlineData("192.168.1.1")]
    [InlineData("::1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("fe80::1")]
    [InlineData("fc00::1")]
    [InlineData("2001:db8::1")]
    public void NonPublicDestinationsAreRejected(string address) => Assert.False(FetchUrlTool.IsPublicAddress(IPAddress.Parse(address)));

    [Fact]
    public async Task FetchAllowsTextAndRejectsRedirectsBinaryAndOversizeBodies()
    {
        var status = HttpStatusCode.OK;
        var html = "<title>Fixture</title><script>invisible</script><p>hello &amp; goodbye</p>";
        var mediaType = "text/html";
        using var handler = new TestHandler(() =>
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(html) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
            if (status == HttpStatusCode.Found) response.Headers.Location = new Uri("http://127.0.0.1/");
            return response;
        });
        using var client = new HttpClient(handler);
        var tool = new FetchUrlTool(client: client);
        var input = UrlArgument("https://example.com/page?query=approved");
        var result = await tool.ExecuteAsync(input, default);
        Assert.Contains("hello & goodbye", result);
        Assert.DoesNotContain("invisible", result);
        Assert.DoesNotContain("query=", result);
        Assert.Equal(1, handler.Calls);
        status = HttpStatusCode.Found;
        await Assert.ThrowsAsync<InvalidOperationException>(() => tool.ExecuteAsync(input, default));
        Assert.Equal(2, handler.Calls);
        status = HttpStatusCode.OK;
        mediaType = "application/octet-stream";
        await Assert.ThrowsAsync<InvalidOperationException>(() => tool.ExecuteAsync(input, default));
        mediaType = "text/plain";
        html = new string('a', 512 * 1024 + 1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => tool.ExecuteAsync(input, default));
        Assert.Equal(4, handler.Calls);
    }

    [Theory]
    [InlineData("http://127.0.0.1/")]
    [InlineData("http://172.16.0.1/")]
    [InlineData("http://[::ffff:127.0.0.1]/")]
    [InlineData("https://user:pass@example.com/")]
    [InlineData("https://example.com:444/")]
    [InlineData("file:///tmp/a")]
    public async Task InvalidUrlsNeverReachTransport(string url)
    {
        using var handler = new TestHandler(() => throw new InvalidOperationException("unexpected request"));
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new FetchUrlTool(client: client).ExecuteAsync(UrlArgument(url), default));
        Assert.Equal(0, handler.Calls);
    }

    private static ToolInvocation PathArgument(string path, string workspace, PermissionMode permission = PermissionMode.FullAccess)
        => new(JsonSerializer.SerializeToElement(new { path }), workspace, permission);

    private static ToolInvocation UrlArgument(string url) => new(JsonSerializer.SerializeToElement(new { url }), null, PermissionMode.Workspace);

    private sealed class TestHandler(Func<HttpResponseMessage> response) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(response());
        }
    }

    private sealed class Workspace : IDisposable
    {
        public string Parent { get; } = Directory.CreateTempSubdirectory("crafto-maf-open-").FullName;
        public string Root { get; }
        public Workspace()
        {
            // Resolve the macOS temporary-directory alias for the no-symlink workspace policy.
            var pathRoot = Path.GetPathRoot(Parent)!;
            foreach (var part in Parent[pathRoot.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                var info = new DirectoryInfo(Path.Combine(pathRoot, part));
                pathRoot = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? info.FullName;
            }
            Root = Directory.CreateDirectory(Path.Combine(pathRoot, "workspace")).FullName;
        }
        public void Dispose() => Directory.Delete(Parent, recursive: true);
    }
}
