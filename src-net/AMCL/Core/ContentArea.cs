namespace AMCL.Core;

/// <summary>
/// 实例内可以单独开管理页的「内容 / 文件」种类。
/// <para>7 类都长得差不多（一堆文件或文件夹 + 打开目录 + 删除），所以共用
/// <see cref="ContentScanner"/> 和同一个页面 <c>InstanceContentPage</c>，
/// 只是目录名、空态文案、可用操作不同。</para>
/// </summary>
public enum ContentArea
{
    Mod,
    ResourcePack,
    ShaderPack,
    Save,
    Screenshot,
    Schematic,
    Server,
}

/// <summary>某一类内容的元信息（目录名 / 标题 / 空态文案 / 允许哪些操作）。</summary>
public sealed record ContentAreaInfo(
    ContentArea Area,
    string Title,
    string SubDir,
    string EmptyHint,
    bool CanToggle,
    bool IsFolderItem,
    string[] Extensions,
    string ShortLabel);

public static class ContentAreas
{
    /// <summary>详情页里「内容管理」入口的排列顺序（也是页面里的顺序）。</summary>
    public static readonly ContentArea[] All =
    {
        ContentArea.Mod,
        ContentArea.ResourcePack,
        ContentArea.ShaderPack,
        ContentArea.Save,
        ContentArea.Screenshot,
        ContentArea.Schematic,
        ContentArea.Server,
    };

    public static ContentAreaInfo Get(ContentArea area) => area switch
    {
        ContentArea.Mod => new(area, "模组管理", "mods",
            "把 .jar 丢进 mods 目录，重启游戏就会加载。",
            CanToggle: true, IsFolderItem: false, new[] { ".jar" }, "模组"),

        ContentArea.ResourcePack => new(area, "资源包管理", "resourcepacks",
            "把资源包 .zip 丢进 resourcepacks 目录，或在游戏里「选项 → 资源包」打开文件夹。",
            CanToggle: true, IsFolderItem: false, new[] { ".zip" }, "资源包"),

        ContentArea.ShaderPack => new(area, "光影管理", "shaderpacks",
            "把光影包 .zip 丢进 shaderpacks 目录（游戏内需要 Iris 或 OptiFine 才能选）。",
            CanToggle: true, IsFolderItem: false, new[] { ".zip" }, "光影"),

        ContentArea.Save => new(area, "存档管理", "saves",
            "saves 目录里还没有存档。进游戏新建一个世界，或在「游戏目录」里导入别人的存档文件夹。",
            CanToggle: false, IsFolderItem: true, Array.Empty<string>(), "存档"),

        ContentArea.Screenshot => new(area, "截图管理", "screenshots",
            "screenshots 目录里还没有截图。游戏里按 F2 就会存到这里。",
            CanToggle: false, IsFolderItem: false, new[] { ".png", ".jpg", ".jpeg" }, "截图"),

        ContentArea.Schematic => new(area, "投影原理图", "schematics",
            "把 Litematica 的 .litematic（或 WorldEdit 的 .schematic）丢进 schematics 目录。",
            CanToggle: false, IsFolderItem: false, new[] { ".litematic", ".schematic", ".nbt" }, "投影"),

        ContentArea.Server => new(area, "服务器列表", "",
            "还没有保存过服务器。进游戏「多人游戏 → 添加服务器」保存一次，这里就能看到。",
            CanToggle: false, IsFolderItem: false, Array.Empty<string>(), "服务器"),

        _ => throw new ArgumentOutOfRangeException(nameof(area)),
    };

    /// <summary>URL / 页内参数里用的短名（--page=content:实例名:mods）。</summary>
    public static string Slug(ContentArea area) => area switch
    {
        ContentArea.Mod => "mods",
        ContentArea.ResourcePack => "resourcepacks",
        ContentArea.ShaderPack => "shaderpacks",
        ContentArea.Save => "saves",
        ContentArea.Screenshot => "screenshots",
        ContentArea.Schematic => "schematics",
        ContentArea.Server => "servers",
        _ => "mods",
    };

    public static ContentArea Parse(string? slug) => (slug ?? "").ToLowerInvariant() switch
    {
        "mods" or "mod" => ContentArea.Mod,
        "resourcepacks" or "resourcepack" => ContentArea.ResourcePack,
        "shaderpacks" or "shaderpack" or "shaders" => ContentArea.ShaderPack,
        "saves" or "save" => ContentArea.Save,
        "screenshots" or "screenshot" or "shots" => ContentArea.Screenshot,
        "schematics" or "schematic" or "litematica" => ContentArea.Schematic,
        "servers" or "server" => ContentArea.Server,
        _ => ContentArea.Mod,
    };
}
