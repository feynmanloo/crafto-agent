namespace Crafto.Agent;

/// <summary>Finder 不读 shell 配置。让 pi 的 npm 和通过 /usr/bin/env node 启动的 npx 共用 PATH。</summary>
public static class NodeToolPath
{
    public static void ConfigureForDesktop()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var updated = Extend(path, Candidates(home));
        if (updated != path)
        {
            Environment.SetEnvironmentVariable("PATH", updated);
        }
    }

    internal static string Extend(string path, IEnumerable<string> candidates)
    {
        // 保留终端选定的版本；不运行登录脚本，也不从当前工作区寻找可执行文件。
        var existing = path.Split(Path.PathSeparator).Where(Path.IsPathFullyQualified).ToArray();
        if (new[] { "node", "npm", "npx" }.All(tool => existing.Any(dir => Executable(dir, tool))))
        {
            return path;
        }

        foreach (var dir in candidates)
        {
            if (Path.IsPathFullyQualified(dir) && !dir.Contains(Path.PathSeparator)
                && Executable(dir, "node") && Executable(dir, "npm") && Executable(dir, "npx"))
            {
                return string.Join(Path.PathSeparator, existing.Append(dir));
            }
        }

        return path;
    }

    private static bool Executable(string dir, string tool)
    {
        var file = Path.Combine(dir, tool);
        try
        {
            const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            return File.Exists(file) && !OperatingSystem.IsWindows() && (File.GetUnixFileMode(file) & execute) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static IEnumerable<string> Candidates(string home)
    {
        yield return "/opt/homebrew/bin";
        yield return "/usr/local/bin";
        yield return "/opt/local/bin";
        if (!Path.IsPathFullyQualified(home))
        {
            yield break;
        }

        yield return Path.Combine(home, ".volta", "bin");
        yield return Path.Combine(home, ".nvm", "current", "bin");
        var root = Path.Combine(home, ".nvm", "versions", "node");
        string[] versions;
        try
        {
            versions = Directory.GetDirectories(root, "v*");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        var installed = versions.Select(dir => (Dir: dir, Version:
            Version.TryParse(Path.GetFileName(dir).AsSpan(1), out var version) ? version : null));
        foreach (var entry in installed.Where(v => v.Version is not null).OrderByDescending(v => v.Version))
        {
            yield return Path.Combine(entry.Dir, "bin");
        }
    }
}
