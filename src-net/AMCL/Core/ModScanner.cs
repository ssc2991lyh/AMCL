using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

namespace AMCL.Core;

/// <summary>实例里可管理的内容类型。三种都是「一个文件 = 一个条目」，启用/禁用靠 .disabled 后缀。</summary>
public enum ContentKind
{
    /// <summary>mods/*.jar（读 jar 内元数据拿名字/版本）。</summary>
    Mod,
    /// <summary>resourcepacks/*.zip（读 pack.mcmeta）。</summary>
    ResourcePack,
    /// <summary>shaderpacks/*.zip（没有标准元数据，用文件名）。</summary>
    ShaderPack,
}

/// <summary>mods / resourcepacks / shaderpacks 目录里的一个条目。</summary>
public sealed class ModEntry
{
    public required string FilePath { get; init; }
    public required string FileName { get; init; }

    /// <summary>元数据里的显示名（读不到就用文件名）。</summary>
    public string Name { get; set; } = "";

    public string? Version { get; set; }

    public string? ModId { get; set; }

    /// <summary>
    /// jar 里那张 mod 图标的 zip 条目名（<c>mods.toml</c> 的 <c>logoFile</c> /
    /// <c>fabric.mod.json</c> 的 <c>icon</c> / 老版 <c>mcmod.info</c> 的 <c>logoFile</c>）。
    /// <para>PCL 也是这么拿图标的（ModLocalComp 里 GetEntry(logoFile)）：jar 自己带图就<b>不用联网</b>，
    /// 而且一定是这个模组的图，不会像按名字搜那样配错。</para>
    /// </summary>
    public string? LogoEntry { get; set; }

    /// <summary>作者的描述（搜不到就算了，列表不显示）。</summary>
    public string? Description { get; set; }

    /// <summary>false = 文件名带 .disabled 后缀（已禁用）。</summary>
    public bool Enabled { get; set; }

    /// <summary>列表里显示"已禁用"角标用（Enabled 的取反，方便 x:Bind 直接绑 Visibility）。</summary>
    public bool IsDisabled => !Enabled;

    public long SizeBytes { get; set; }

    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? FileName : Name;

    /// <summary>列表副标题：版本 · 体积 · 文件名。</summary>
    public string Subtitle
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Version)) parts.Add("v" + Version);
            parts.Add(FormatSize(SizeBytes));
            parts.Add(FileName);
            return string.Join(" · ", parts);
        }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / 1024.0 / 1024.0:0.#} MB",
        >= 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => bytes + " B",
    };
}

/// <summary>
/// 内容目录扫描：模组读 jar 元数据（Fabric/Quilt 的 fabric.mod.json、Forge/NeoForge 的 mods.toml），
/// 资源包读 pack.mcmeta，光影没有标准元数据就用文件名。
/// 禁用状态靠文件名后缀 <c>.disabled</c> 表达（跟 PCL / 启动器通行做法一致，游戏自己会忽略）。
/// 全程只读 zip 中央目录，不解压、不加载类，坏包静默跳过。
/// </summary>
public static class ModScanner
{
    /// <summary>某种内容认的扩展名（不含 .disabled）。</summary>
    private static string[] Extensions(ContentKind kind) =>
        kind == ContentKind.Mod ? new[] { ".jar" } : new[] { ".zip" };

    /// <summary>这种内容放在实例游戏目录下的哪个子目录。</summary>
    public static string SubDir(ContentKind kind) => kind switch
    {
        ContentKind.ResourcePack => "resourcepacks",
        ContentKind.ShaderPack => "shaderpacks",
        _ => "mods",
    };

    /// <summary>扫描目录，按文件名排序；目录不存在返回空列表。</summary>
    public static List<ModEntry> Scan(string dir, ContentKind kind)
    {
        var list = new List<ModEntry>();
        if (!Directory.Exists(dir)) return list;

        var exts = Extensions(kind);
        foreach (var path in Directory.EnumerateFiles(dir)
                     .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
        {
            var fileName = Path.GetFileName(path);
            var enabled = !fileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
            var core = enabled ? fileName : fileName[..^".disabled".Length];

            // 只看目标扩展名；.txt / .zip.bak / 解压出来的文件夹旁边的杂物都不进列表
            if (!exts.Any(e => core.EndsWith(e, StringComparison.OrdinalIgnoreCase))) continue;

            var entry = new ModEntry
            {
                FilePath = path,
                FileName = fileName,
                Enabled = enabled,
            };
            try { entry.SizeBytes = new FileInfo(path).Length; } catch { /* 权限/占用忽略 */ }

            if (kind == ContentKind.Mod) ReadMeta(entry);
            else ReadPackMeta(entry);

            list.Add(entry);
        }
        return list;
    }

    /// <summary>
    /// 启用/禁用：改扩展名，返回新路径。失败抛异常由调用方提示。
    /// <para>不认「base 扩展名是不是 .jar」——资源包/光影是 .zip，后缀协议一样（.disabled 挂最后）。</para>
    /// </summary>
    public static string SetEnabled(ModEntry mod, bool enabled)
    {
        var path = mod.FilePath;
        var isDisabled = path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
        string target;
        if (enabled && isDisabled) target = path[..^".disabled".Length];
        else if (!enabled && !isDisabled) target = path + ".disabled";
        else return path; // 已经是目标状态

        File.Move(path, target);
        return target;
    }

    private static void ReadMeta(ModEntry entry)
    {
        try
        {
            using var zip = ZipFile.OpenRead(entry.FilePath);

            // Fabric / Quilt
            var fabric = zip.GetEntry("fabric.mod.json") ?? zip.GetEntry("quilt.mod.json");
            if (fabric is { })
            {
                using var fs = fabric.Open();
                var node = JsonNode.Parse(fs);
                entry.ModId = node?["id"]?.ToString();
                var name = node?["name"]?.ToString();
                entry.Name = string.IsNullOrWhiteSpace(name) ? entry.ModId ?? "" : name!;
                var ver = node?["version"]?.ToString();
                // 构建脚本没替换的占位符（${version}）当没有
                entry.Version = ver != null && !ver.Contains("${") ? ver : null;
                // icon 一般是字符串路径；少数模组写成 {"1x":"...","2x":"..."}，取第一个
                entry.LogoEntry = ReadIconField(node?["icon"]);
                return;
            }

            // Forge / NeoForge
            var toml = zip.GetEntry("META-INF/neoforge.mods.toml") ?? zip.GetEntry("META-INF/mods.toml");
            if (toml is { })
            {
                using var ts = toml.Open();
                using var reader = new StreamReader(ts);
                ParseToml(reader.ReadToEnd(), entry);
                return;
            }

            // 1.12 及更老的 Forge：mcmod.info（JSON 数组，或 {modList:[...]}）
            var legacy = zip.GetEntry("mcmod.info");
            if (legacy is { })
            {
                using var ls = legacy.Open();
                ParseMcmodInfo(ls, entry);
            }
        }
        catch
        {
            // 损坏 / 非 zip / 加密 jar：保留文件信息，名字退文件名
        }
    }

    /// <summary>fabric.mod.json 的 icon 字段：字符串或 <c>{"1x": "...", "2x": "..."}</c> 对象。</summary>
    private static string? ReadIconField(JsonNode? node) => node switch
    {
        null => null,
        JsonValue v => v.TryGetValue(out string? s) ? s : null,
        JsonObject o => o.Select(kv => kv.Value?.ToString())
            .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)),
        _ => null,
    };

    /// <summary>
    /// 老版 Forge 的 <c>mcmod.info</c>：可能是数组，也可能是 <c>{"modList":[...]}</c>。
    /// 只取第一条（一个 jar 对应一个主模组足够展示）。
    /// </summary>
    private static void ParseMcmodInfo(Stream stream, ModEntry entry)
    {
        try
        {
            var node = JsonNode.Parse(stream);
            JsonNode? first = node switch
            {
                JsonArray arr when arr.Count > 0 => arr[0],
                JsonObject obj => obj["modList"] is JsonArray list && list.Count > 0 ? list[0] : obj,
                _ => null,
            };
            if (first is not JsonObject o) return;

            entry.ModId ??= o["modid"]?.ToString();
            var name = o["name"]?.ToString();
            if (!string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(entry.Name)) entry.Name = name!;
            var ver = o["version"]?.ToString();
            if (ver != null && !ver.Contains("${")) entry.Version ??= ver;
            entry.LogoEntry ??= o["logoFile"]?.ToString();
            entry.Description ??= o["description"]?.ToString();
        }
        catch
        {
            // mcmod.info 坏掉不影响列表
        }
    }

    /// <summary>
    /// 读资源包的 <c>pack.mcmeta</c>：description 当显示名，pack_format 当副标题。
    /// <para>⚠️ description 是 <b>文本组件</b>，有三种形态：字符串、<c>{"text":"..."}</c> 对象、
    /// 以及<b>组件数组</b>（<c>[{"text":"By xxx","color":"#fff"},{"text":"优先级：1"}]</c>）。
    /// 早先只认前两种，数组直接 <c>ToString()</c> —— 列表标题里就出现了一大坨原始 JSON
    /// （2026-12-13 哥哥截图指出）。现在统一走 <see cref="ComponentText"/> 拍平。</para>
    /// <para>图标：zip 根目录的 <c>pack.png</c>（PCL 也是这么取的）。光影包大多没有这个文件，
    /// 没图就由 UI 显示占位图标。</para>
    /// </summary>
    private static void ReadPackMeta(ModEntry entry)
    {
        try
        {
            using var zip = ZipFile.OpenRead(entry.FilePath);

            // 图标：pack.png（资源包几乎都有；光影包基本没有，属正常）
            if (zip.GetEntry("pack.png") is { }) entry.LogoEntry = "pack.png";

            var meta = zip.GetEntry("pack.mcmeta");
            if (meta is null) return;

            using var fs = meta.Open();
            var node = JsonNode.Parse(fs);
            var pack = node?["pack"];

            var text = ComponentText(pack?["description"]);
            if (!string.IsNullOrWhiteSpace(text)) entry.Name = text!;

            var format = pack?["pack_format"]?.ToString();
            if (!string.IsNullOrWhiteSpace(format)) entry.Version = "格式 " + format;
        }
        catch
        {
            // 不是 zip / 没有 mcmeta / JSON 坏了：保留文件信息，名字退文件名
        }
    }

    /// <summary>
    /// 把 Minecraft 的「文本组件」拍平成一行纯文字。
    /// <list type="bullet">
    /// <item>字符串 → 原样</item>
    /// <item>对象 → <c>text</c> / <c>extra[]</c> 递归拼接；只有 <c>translate</c> 的当读不到（返回 null，
    /// 让调用方退文件名，别把 <c>pack.description</c> 这种键名怼到界面上）</item>
    /// <item>数组 → 逐项递归再拼起来</item>
    /// </list>
    /// 顺手剥掉 <c>§a</c> 这类格式码（整合包作者很喜欢往标题里塞颜色）。
    /// </summary>
    internal static string? ComponentText(JsonNode? node)
    {
        var text = Flatten(node);
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = StripFormatCodes(text).Trim();
        return text.Length == 0 ? null : text;
    }

    private static string Flatten(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return "";
            case JsonValue v:
                // 字符串直接取；数字/布尔走 JSON 文本（组件的 text 偶尔写成数字）
                return v.TryGetValue(out string? s) ? s ?? "" : v.ToJsonString().Trim('"');
            case JsonArray arr:
            {
                var sb = new StringBuilder();
                foreach (var item in arr) sb.Append(Flatten(item));
                return sb.ToString();
            }
            case JsonObject o:
            {
                var sb = new StringBuilder();
                var text = o["text"]?.ToString();
                if (!string.IsNullOrEmpty(text)) sb.Append(text);
                else if (o["translate"] is not null) return ""; // 键名不给用户看
                if (o["extra"] is JsonArray extra) foreach (var item in extra) sb.Append(Flatten(item));
                return sb.ToString();
            }
            default:
                return "";
        }
    }

    /// <summary>去掉 <c>§r</c> / <c>§l</c> / <c>§0</c> 这类两字符格式码。</summary>
    internal static string StripFormatCodes(string text)
    {
        if (text.IndexOf('§') < 0) return text;
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '§' && i + 1 < text.Length)
            {
                i++; // 跳过格式符本身
                continue;
            }
            sb.Append(text[i]);
        }
        return sb.ToString();
    }

    /// <summary>
    /// 极简 TOML 抽取：只认 <c>[[mods]]</c> 段里的 modId / displayName / version / logoFile / description。
    /// 不做完整 TOML 解析——mods.toml 对启动器的用途只有这几个字段。
    /// <para>⚠️ <c>logoFile</c> 值得单独说：PCL 压根没读它（新版 Forge/NeoForge 的图标
    /// 它是靠联网资源补的），但 mods.toml 里确实有这个键，jar 里也真有这张图——
    /// 读出来就能<b>离线</b>显示真图标，比联网猜准得多。</para>
    /// </summary>
    private static void ParseToml(string text, ModEntry entry)
    {
        var inMods = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            // 行尾注释（"value" # 注释）
            var hash = line.IndexOf('#');
            if (hash > 0) line = line[..hash].Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("[[", StringComparison.Ordinal))
            {
                inMods = line.StartsWith("[[mods]]", StringComparison.Ordinal);
                continue;
            }
            if (!inMods) continue;

            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim().Trim('"', '\'');
            if (value.Length == 0) continue;
            switch (key)
            {
                case "modId":
                    entry.ModId ??= value;
                    break;
                case "displayName":
                    if (string.IsNullOrWhiteSpace(entry.Name)) entry.Name = value;
                    break;
                case "version":
                    entry.Version ??= value.Contains("${") ? null : value;
                    break;
                case "logoFile":
                    entry.LogoEntry ??= value.Contains("${") ? null : value;
                    break;
                case "description":
                    entry.Description ??= value.Contains("${") ? null : value;
                    break;
            }
        }
    }
}
