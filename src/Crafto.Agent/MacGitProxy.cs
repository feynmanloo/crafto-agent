using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Diagnostics;

namespace Crafto.Agent;

/// <summary>Git/libcurl 不解析 macOS PAC。只为技能安装的 GitHub HTTPS 请求传递系统路由。</summary>
internal static class MacGitProxy
{
    private const string Target = "https://github.com/";

    internal static void Apply(Dictionary<string, string?> env, string cwd, string source)
    {
        if (!OperatingSystem.IsMacOS() || HasOverride(Environment.GetEnvironmentVariable)) return;

        // 仅接受市场常用的 owner/repo，其他来源不参与系统代理查询。
        var parts = source.Split('/');
        if (parts.Length != 2 || parts.Any(x => x is "" or "." or ".." ||
            x.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_')))) return;
        var url = Target + source + ".git";
        if (!HasNoGitProxyOverride(cwd, url)) return;
        var proxy = Resolve(url);
        if (proxy is null) return;
        env["GIT_CONFIG_COUNT"] = "1";
        env["GIT_CONFIG_KEY_0"] = $"http.{Target}.proxy";
        env["GIT_CONFIG_VALUE_0"] = proxy;
    }

    private static bool HasNoGitProxyOverride(string cwd, string url)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = cwd, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var argument in new[] { "config", "--get-urlmatch", "http.proxy", url }) start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start);
            if (process is null) return false;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (process.WaitForExit(3000))
            {
                Task.WhenAll(stdout, stderr).GetAwaiter().GetResult();
                return process.ExitCode == 1 && string.IsNullOrEmpty(stderr.Result);
            }
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException) { }
        return false;
    }

    internal static bool HasOverride(Func<string, string?> get)
    {
        string[] names = ["HTTPS_PROXY", "https_proxy", "ALL_PROXY", "all_proxy", "GIT_CONFIG_COUNT", "GIT_CONFIG_PARAMETERS"];
        if (names.Any(name => get(name) is not null)) return true;
        return new[] { "no_proxy", "NO_PROXY" }.Any(name => (get(name) ?? "").Split(',').Any(value =>
        {
            var host = value.Trim().TrimStart('.').Split(':')[0];
            return host == "*" || host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                || host.Equals("com", StringComparison.OrdinalIgnoreCase);
        }));
    }

    // 在安装工作线程的独立 run-loop 模式执行 PAC。系统不可用、超时或 DIRECT 均保留 Git 的原有行为。
    private static string? Resolve(string url)
    {
        nint settings = 0, target = 0, list = 0, mode = 0, source = 0;
        try
        {
            settings = CFNetworkCopySystemProxySettings();
            if (settings == 0) return null;
            var bytes = System.Text.Encoding.UTF8.GetBytes(url);
            target = CFURLCreateWithBytes(0, bytes, bytes.Length, Utf8, 0);
            if (target == 0) return null;
            list = CFNetworkCopyProxiesForURL(target, settings);
            var first = First(list);
            if (first == 0) return null;
            var pac = Value(first, "kCFProxyAutoConfigurationURLKey");
            if (pac == 0) return ReadProxy(first);

            mode = CFStringCreateWithCString(0, "Crafto.GitProxy", Utf8);
            if (mode == 0) return null;
            var context = new StreamContext();
            source = CFNetworkExecuteProxyAutoConfigurationURL(pac, target, Callback, ref context);
            if (source == 0) return null;
            CFRunLoopAddSource(CFRunLoopGetCurrent(), source, mode);
            _result = 0;
            CFRunLoopRunInMode(mode, 5, 1);
            return ReadProxy(First(_result));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or UriFormatException)
        {
            return null;
        }
        finally
        {
            if (source != 0) CFRunLoopSourceInvalidate(source);
            foreach (var item in new[] { _result, source, mode, list, target, settings })
                if (item != 0) CFRelease(item);
            _result = 0;
        }
    }

    // CFNetwork 在调度该 source 的线程上回调，代理列表只在回调期间有效。
    [ThreadStatic] private static nint _result;
    private static readonly ProxyCallback Callback = (_, proxies, error) =>
    {
        if (error == 0 && proxies != 0) _result = CFRetain(proxies);
    };

    private static nint First(nint list) => list == 0 || CFArrayGetCount(list) == 0 ? 0 : CFArrayGetValueAtIndex(list, 0);

    private static string? ReadProxy(nint entry)
    {
        if (entry == 0) return null;
        var scheme = Text(Value(entry, "kCFProxyTypeKey")) switch
        {
            "kCFProxyTypeSOCKS" => "socks5h",
            "kCFProxyTypeHTTP" or "kCFProxyTypeHTTPS" => "http",
            _ => null,
        };
        if (scheme is null) return null;
        var host = Text(Value(entry, "kCFProxyHostNameKey"));
        var number = Value(entry, "kCFProxyPortNumberKey");
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown || number == 0 ||
            CFNumberGetValue(number, 3 /* kCFNumberSInt32Type */, out var port) == 0 || port is < 1 or > 65535) return null;
        return new UriBuilder(scheme, host, port).Uri.GetLeftPart(UriPartial.Authority);
    }

    private static nint Value(nint dictionary, string name)
    {
        var key = CFStringCreateWithCString(0, name, Utf8);
        if (key == 0) return 0;
        try { return CFDictionaryGetValue(dictionary, key); }
        finally { CFRelease(key); }
    }

    private static string Text(nint value)
    {
        if (value == 0) return "";
        var bytes = new byte[1024];
        return CFStringGetCString(value, bytes, bytes.Length, Utf8) == 0 ? "" :
            System.Text.Encoding.UTF8.GetString(bytes, 0, Array.IndexOf(bytes, (byte)0));
    }

    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string Net = "/System/Library/Frameworks/CFNetwork.framework/CFNetwork";
    private const uint Utf8 = 0x08000100;
    [StructLayout(LayoutKind.Sequential)] private struct StreamContext { public nint Version, Info, Retain, Release, Description; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ProxyCallback(nint info, nint list, nint error);
    [DllImport(Net)] private static extern nint CFNetworkCopySystemProxySettings();
    [DllImport(Net)] private static extern nint CFNetworkCopyProxiesForURL(nint target, nint settings);
    [DllImport(Net)] private static extern nint CFNetworkExecuteProxyAutoConfigurationURL(nint pac, nint target, ProxyCallback callback, ref StreamContext context);
    [DllImport(CF)] private static extern nint CFURLCreateWithBytes(nint allocator, byte[] bytes, nint count, uint encoding, nint baseUrl);
    [DllImport(CF)] private static extern nint CFStringCreateWithCString(nint allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, uint encoding);
    [DllImport(CF)] private static extern byte CFStringGetCString(nint value, [Out] byte[] buffer, nint length, uint encoding);
    [DllImport(CF)] private static extern nint CFDictionaryGetValue(nint dictionary, nint key);
    [DllImport(CF)] private static extern nint CFArrayGetCount(nint list);
    [DllImport(CF)] private static extern nint CFArrayGetValueAtIndex(nint list, nint index);
    [DllImport(CF)] private static extern byte CFNumberGetValue(nint number, int type, out int result);
    [DllImport(CF)] private static extern nint CFRunLoopGetCurrent();
    [DllImport(CF)] private static extern void CFRunLoopAddSource(nint loop, nint source, nint mode);
    [DllImport(CF)] private static extern int CFRunLoopRunInMode(nint mode, double seconds, byte returnAfterSourceHandled);
    [DllImport(CF)] private static extern void CFRunLoopSourceInvalidate(nint source);
    [DllImport(CF)] private static extern nint CFRetain(nint value);
    [DllImport(CF)] private static extern void CFRelease(nint value);
}
