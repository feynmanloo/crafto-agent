namespace Crafto.Abstractions;

/// <summary>始终使用 Crafto 目录；旧版目录仅作迁移来源，不参与运行时路径选择。</summary>
public static class ProductDirectories
{
    public static string Resolve(string parent, bool hidden = false)
        => Path.Combine(parent, hidden ? PlainWorkspace.FolderName : "Crafto");
}
