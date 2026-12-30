using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Crafto.Abstractions;

namespace Crafto.Agent.Tools;

internal sealed partial class FetchUrlTool(HttpClient? client = null) : IAgentTool
{
    private const int MafBodyLimit = 512 * 1024;
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(25);
    private static readonly HttpClient DefaultClient = CreateClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectCallback = ConnectPublicAsync,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    });

    public AgentToolInfo Info { get; } = new(
        "fetch_url",
        "读取网页",
        "读取公开 HTTP(S) 网页或文本，不跟随重定向，不访问内网。",
        "网络",
        RequiresApproval: true,
        Parameters:
        [
            new ToolParameterInfo("url", "string", "http 或 https 地址", true),
            new ToolParameterInfo("max_chars", "integer", "最多返回的字符数，默认 12000", false),
        ]) { IsMutating = true };

    public async Task<string> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (invocation.Permission is not (PermissionMode.Workspace or PermissionMode.FullAccess))
            throw new InvalidOperationException("只读模式不能发起网页请求。");

        var url = JsonArgs.RequiredString(invocation.Json, "url");
        var maxChars = Math.Clamp(JsonArgs.OptionalInt(invocation.Json, "max_chars", 12_000), 1000, 50_000);

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("只支持 http/https 地址。");
        }

        if (url.Length > 4096 || uri.UserInfo.Length != 0 || uri.Port != (uri.Scheme == Uri.UriSchemeHttps ? 443 : 80)
            || uri.IsLoopback || (uri.HostNameType == UriHostNameType.Dns && !uri.IdnHost.TrimEnd('.').Contains('.'))
            || (IPAddress.TryParse(uri.IdnHost, out var address) && !IsPublicAddress(address)))
            throw new InvalidOperationException("网页工具仅接受不带凭据的公开 HTTP(S) 标准端口地址。");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(FetchTimeout);
        try
        {
            using var response = await (client ?? DefaultClient).GetAsync(uri,
                HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400)
                throw new InvalidOperationException("网页地址发生重定向；请核对并直接使用最终公开地址。");
            response.EnsureSuccessStatusCode();
            var contentType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            var body = await ReadBoundedAsync(response.Content, contentType, deadline.Token).ConfigureAwait(false);
            return Format(uri.GetLeftPart(UriPartial.Path), contentType, body, maxChars);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("读取网页超时。");
        }
    }

    private static string Format(string uri, string contentType, string body, int maxChars)
    {
        if (contentType.Contains("html", StringComparison.OrdinalIgnoreCase))
        {
            var title = TitleRegex().Match(body).Groups[1].Value.Trim();
            var text = ToPlainText(body);
            var header = string.IsNullOrWhiteSpace(title) ? $"网页：{uri}\n\n" : $"网页：{title}\n地址：{uri}\n\n";
            return header + ToolText.Cap(text, maxChars);
        }

        return $"地址：{uri}\n类型：{contentType}\n\n" + ToolText.Cap(body, maxChars);
    }

    private static string ToPlainText(string html)
    {
        var cleaned = ScriptStyleRegex().Replace(html, " ");
        cleaned = BlockBreakRegex().Replace(cleaned, "\n");
        cleaned = TagRegex().Replace(cleaned, " ");
        cleaned = WebUtility.HtmlDecode(cleaned);
        cleaned = WhitespaceRegex().Replace(cleaned, " ");
        cleaned = BlankLineRegex().Replace(cleaned, "\n\n");
        return cleaned.Trim();
    }

    private static HttpClient CreateClient(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler);
        client.Timeout = FetchTimeout;
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("DesktopClient", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
        return client;
    }

    private static async Task<string> ReadBoundedAsync(HttpContent content, string mediaType, CancellationToken token)
    {
        if (mediaType.Length > 0 && !mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
            && !mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            && !mediaType.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("网页工具只接受文本响应。");
        await using var stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (buffer.Length <= MafBodyLimit)
        {
            var count = await stream.ReadAsync(chunk.AsMemory(0, Math.Min(chunk.Length, MafBodyLimit + 1 - (int)buffer.Length)), token).ConfigureAwait(false);
            if (count == 0) break;
            buffer.Write(chunk, 0, count);
        }
        if (buffer.Length > MafBodyLimit)
            throw new InvalidOperationException("网页正文超过 512 KiB，未返回内容。");
        var encoding = Encoding.UTF8;
        if (content.Headers.ContentType?.CharSet?.Trim('"') is { Length: > 0 } charset)
        {
            try { encoding = Encoding.GetEncoding(charset); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { }
        }
        buffer.Position = 0;
        using var reader = new StreamReader(buffer, encoding, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(token).ConfigureAwait(false);
    }

    private static async ValueTask<Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var target = context.DnsEndPoint;
        var addresses = await Dns.GetHostAddressesAsync(target.Host, token).ConfigureAwait(false);
        if (addresses.Length == 0 || addresses.Any(address => !IsPublicAddress(address)))
            throw new HttpRequestException("网页地址未解析到公开网络。");

        // Connect to a validated IP directly; a second DNS lookup could resolve a different address.
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, target.Port), token).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new HttpRequestException("无法连接公开网页。");
    }

    internal static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        if (b.Length == 4)
        {
            return b[0] is > 0 and < 224 and not (10 or 127)
                && !(b[0] == 100 && b[1] is >= 64 and <= 127)
                && !(b[0] == 169 && b[1] == 254)
                && !(b[0] == 172 && b[1] is >= 16 and <= 31)
                && !(b[0] == 192 && (b[1] == 168 || b[1] == 0 && b[2] is 0 or 2 || b[1] == 88 && b[2] == 99))
                && !(b[0] == 198 && (b[1] is 18 or 19 || b[1] == 51 && b[2] == 100))
                && !(b[0] == 203 && b[1] == 0 && b[2] == 113);
        }
        return (b[0] & 0xe0) == 0x20 && address.ScopeId == 0
            && !(b[0] == 0x20 && b[1] == 0x01 && (b[2] < 2 || b[2] == 0x0d && b[3] == 0xb8))
            && !(b[0] == 0x20 && b[1] == 0x02)
            && !(b[0] == 0x3f && (b[1] & 0xf0) == 0xf0);
    }

    [GeneratedRegex("<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)]
    private static partial Regex TitleRegex();

    [GeneratedRegex("<(script|style|noscript)[^>]*>.*?</\\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)]
    private static partial Regex ScriptStyleRegex();

    [GeneratedRegex("<(br|/p|/div|/li|/h[1-6]|/tr)[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockBreakRegex();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"[ \t\f\v]+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"\n\s*\n\s*\n+")]
    private static partial Regex BlankLineRegex();
}

internal sealed class CurrentTimeTool : IAgentTool
{
    public AgentToolInfo Info { get; } = new(
        "current_time",
        "查看当前时间",
        "返回本机当前日期、时间和时区。安排日程或计算时间差时使用。",
        "时间",
        RequiresApproval: false,
        Parameters: []);

    public Task<string> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.Now;
        return Task.FromResult(
            $"当前时间：{now:yyyy-MM-dd HH:mm:ss}\n星期：{now:dddd}\n时区：{TimeZoneInfo.Local.DisplayName}（UTC{now.Offset:hh\\:mm}）");
    }
}
