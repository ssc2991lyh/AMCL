namespace AMCL.Core.ModLoaders;

/// <summary>模组加载器类型（Vanilla = 原版，不装加载器）。</summary>
public enum ModLoaderKind
{
    Vanilla,
    Fabric,
    Quilt,
    NeoForge,
    Forge,
}

/// <summary>加载器枚举的字符串互转（instances.json 持久化用短 id）。</summary>
public static class ModLoaderKinds
{
    /// <summary>持久化短 id；空/未知按 Vanilla。</summary>
    public static string Id(this ModLoaderKind kind) => kind switch
    {
        ModLoaderKind.Fabric => "fabric",
        ModLoaderKind.Quilt => "quilt",
        ModLoaderKind.NeoForge => "neoforge",
        ModLoaderKind.Forge => "forge",
        _ => "vanilla",
    };

    /// <summary>UI 展示名。</summary>
    public static string Display(this ModLoaderKind kind) => kind switch
    {
        ModLoaderKind.Fabric => "Fabric",
        ModLoaderKind.Quilt => "Quilt",
        ModLoaderKind.NeoForge => "NeoForge",
        ModLoaderKind.Forge => "Forge",
        _ => "原版",
    };

    public static ModLoaderKind Parse(string? id) => id?.Trim().ToLowerInvariant() switch
    {
        "fabric" => ModLoaderKind.Fabric,
        "quilt" => ModLoaderKind.Quilt,
        "neoforge" => ModLoaderKind.NeoForge,
        "forge" => ModLoaderKind.Forge,
        _ => ModLoaderKind.Vanilla,
    };
}
