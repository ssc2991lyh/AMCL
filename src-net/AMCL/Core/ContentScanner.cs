using AMCL.Core.Mods;

namespace AMCL.Core;

/// <summary>
/// 实例里一条可见内容（模组 / 资源包 / 光影 / 存档 / 截图 / 投影 / 服务器）的统一形态。
/// <para>7 类内容长得不一样（有的是文件、有的是文件夹、服务器还只是 servers.dat 里的一行），
/// 但列表页要的东西是同一套：标题、副标题、是否禁用、能不能删，所以统一成这个类型，
/// 页面只写一份模板。</para>
/// </summary>
public sealed class ContentItem
{
    /// <summary>文件或文件夹的绝对路径（服务器是 servers.dat 的路径）。</summary>
    public required string Path { get; init; }

    /// <summary>磁盘上的名字（文件名 / 文件夹名 / 服务器名）。</summary>
    public required string Name { get; init; }

    /// <summary>显示标题（存档取 level.dat 里的世界名、模组取元数据里的名字）。</summary>
    public string Title { get; set; } = "";

    public string Subtitle { get; set; } = "";

    /// <summary>false = 名字带 <c>.disabled</c> 后缀（只有模组/资源包/光影会有）。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>条目本身是个文件夹（存档）。</summary>
    public bool IsFolder { get; init; }

    public long SizeBytes { get; set; }

    public DateTime Modified { get; set; }

    /// <summary>可选的缩略图文件（截图的图片本身 / 存档目录里的 icon.png）。</summary>
    public string? IconFile { get; set; }

    /// <summary>
    /// 跨会话稳定的键（模组用 modId，其他用文件名）。图标缓存按它存——
    /// 用文件名当键会在升级换名后丢图标，模组 id 不随文件名变。
    /// </summary>
    public string CacheKey { get; init; } = "";

    /// <summary>模组的 modId（fabric.mod.json / mods.toml 里的 id），联网搜索用它最准。</summary>
    public string? ModId { get; init; }

    /// <summary>jar 里那张 mod 图标的 zip 条目名（有就能离线出图，不用联网）。</summary>
    public string? LogoEntry { get; init; }

    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Name : Title;

    /// <summary>x:Bind 直接绑它给「已禁用」角标用（Enabled 取反）。</summary>
    public bool IsDisabled => !Enabled;

    public bool HasIcon => !string.IsNullOrEmpty(IconFile) && File.Exists(IconFile);

    /// <summary>「1.2 MB · 2026-12-12 20:13」这种副标题片段。</summary>
    public static string Describe(long bytes, DateTime modified)
    {
        var parts = new List<string>();
        if (bytes > 0) parts.Add(FormatSize(bytes));
        if (modified != default) parts.Add(modified.ToString("yyyy-MM-dd HH:mm"));
        return string.Join(" · ", parts);
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024 / 1024:0.##} GB",
        >= 1024 * 1024 => $"{bytes / 1024.0 / 1024.0:0.#} MB",
        >= 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => bytes + " B",
    };
}

/// <summary>
/// 按 <see cref="ContentArea"/> 扫实例目录，产出统一的 <see cref="ContentItem"/> 列表。
/// <para>模组/资源包/光影直接复用 <see cref="ModScanner"/>（读 jar 元数据那套已经调好了）；
/// 存档读 <c>level.dat</c> 拿真世界名；服务器解析 <c>servers.dat</c>（只读，不改写）。</para>
/// </summary>
public static class ContentScanner
{
    /// <summary>这一类内容所在的目录（服务器没有独立目录，就是游戏根）。</summary>
    public static string Dir(string gameDir, ContentArea area)
    {
        var info = ContentAreas.Get(area);
        return string.IsNullOrEmpty(info.SubDir) ? gameDir : System.IO.Path.Combine(gameDir, info.SubDir);
    }

    public static List<ContentItem> Scan(string gameDir, ContentArea area)
    {
        if (area == ContentArea.Server) return ScanServers(gameDir);

        var info = ContentAreas.Get(area);
        var dir = Dir(gameDir, area);
        var list = new List<ContentItem>();
        if (!Directory.Exists(dir)) return list;

        // 1. 模组 / 资源包 / 光影：交给 ModScanner（能读 fabric.mod.json / mods.toml / pack.mcmeta）
        if (area is ContentArea.Mod or ContentArea.ResourcePack or ContentArea.ShaderPack)
        {
            var kind = area switch
            {
                ContentArea.ResourcePack => ContentKind.ResourcePack,
                ContentArea.ShaderPack => ContentKind.ShaderPack,
                _ => ContentKind.Mod,
            };
            foreach (var m in ModScanner.Scan(dir, kind))
            {
                // 模组：用 mods.toml / fabric.mod.json 里的 displayName（作者起的名字，中文整合包也是中文）
                // 资源包 / 光影：用**文件名**当标题——它们的 description 大多只是作者署名
                //（「By 零雾〇五Fogg05 优先级：1」这种），35 个包会撞成一片，认不出谁是谁。
                var isMod = kind == ContentKind.Mod;
                // ⚠️ 标题保留**原始文本**（含 § 格式码），交给 McTextBlock 按游戏规则渲染；
                // Name / Subtitle 是给弹窗和纯文本场景用的，才剥码
                var title = isMod ? m.DisplayName : m.FileName;
                var subtitle = isMod
                    ? Clean(m.Subtitle)
                    : BuildPackSubtitle(Clean(m.Name), m.Version, m.SizeBytes);

                list.Add(new ContentItem
                {
                    Path = m.FilePath,
                    // 文件名里常有 §r§f§l 这类颜色码（资源包尤其多），显示前统一剥掉
                    Name = Clean(m.FileName),
                    Title = title,
                    Subtitle = subtitle,
                    Enabled = m.Enabled,
                    SizeBytes = m.SizeBytes,
                    Modified = SafeTime(m.FilePath),
                    // 图标缓存的键：modId 比文件名稳（升级换版本号后文件名会变）
                    CacheKey = ContentAreas.Slug(area) + "|" +
                               (string.IsNullOrWhiteSpace(m.ModId) ? m.FileName : m.ModId),
                    ModId = m.ModId,
                    LogoEntry = m.LogoEntry,
                });
            }
            return list;
        }

        // 2. 存档：一个文件夹 = 一个世界，真名字在 level.dat 的 Data.LevelName
        if (info.IsFolderItem)
        {
            foreach (var d in Directory.EnumerateDirectories(dir))
            {
                var name = Clean(System.IO.Path.GetFileName(d));
                if (name.StartsWith('.')) continue; // .DS_Store 之类
                var levelName = Nbt.ReadLevelName(System.IO.Path.Combine(d, "level.dat"));
                var icon = System.IO.Path.Combine(d, "icon.png");
                var modified = SafeTime(d);
                list.Add(new ContentItem
                {
                    Path = d,
                    Name = name,
                    Title = string.IsNullOrWhiteSpace(levelName) ? name : levelName!,
                    Subtitle = string.IsNullOrWhiteSpace(levelName) || levelName == name
                        ? "修改于 " + modified.ToString("yyyy-MM-dd HH:mm")
                        : $"{name} · 修改于 {modified:yyyy-MM-dd HH:mm}",
                    IsFolder = true,
                    Modified = modified,
                    IconFile = File.Exists(icon) ? icon : null,
                    CacheKey = "save|" + name,
                });
            }
            list.Sort((a, b) => b.Modified.CompareTo(a.Modified));
            return list;
        }

        // 3. 截图 / 投影原理图：纯文件，按扩展名过滤
        foreach (var p in Directory.EnumerateFiles(dir))
        {
            var rawName = System.IO.Path.GetFileName(p);
            var enabled = !rawName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
            var core = Clean(enabled ? rawName : rawName[..^".disabled".Length]);
            var fileName = Clean(rawName);
            if (info.Extensions.Length > 0
                && !info.Extensions.Any(e => core.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            long size = 0;
            try { size = new FileInfo(p).Length; } catch { /* 占用/权限忽略 */ }
            var modified = SafeTime(p);
            list.Add(new ContentItem
            {
                Path = p,
                Name = fileName,
                Title = core,
                Subtitle = ContentItem.Describe(size, modified),
                Enabled = enabled,
                SizeBytes = size,
                Modified = modified,
                IconFile = area == ContentArea.Screenshot ? p : null,
                CacheKey = ContentAreas.Slug(area) + "|" + fileName,
            });
        }
        list.Sort((a, b) => b.Modified.CompareTo(a.Modified));
        return list;
    }

    /// <summary>
    /// 读 <c>servers.dat</c>（GZip 的 NBT，根 Compound 里的 <c>servers</c> 列表）。
    /// <para>⚠️ 只读：本启动器不改写 servers.dat，服务器列表在页面上只做展示和「复制地址」。</para>
    /// </summary>
    private static List<ContentItem> ScanServers(string gameDir)
    {
        var list = new List<ContentItem>();
        var dat = System.IO.Path.Combine(gameDir, "servers.dat");
        var root = Nbt.TryReadFile(dat);
        if (root == null) return list;
        if (!root.TryGetValue("servers", out var node) || node is not List<object?> servers) return list;

        foreach (var entry in servers)
        {
            if (entry is not Dictionary<string, object?> server) continue;
            // ⚠️ 名字保留原始文本（服务器名常带 §a§l 配色，交给 McTextBlock 按游戏规则渲染）
            var name = server.TryGetValue("name", out var n) ? n as string : null;
            var ip = server.TryGetValue("ip", out var i) ? i as string : null;
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(ip)) continue;

            var title = string.IsNullOrWhiteSpace(name) ? ip! : name!;
            var iconBase64 = server.TryGetValue("icon", out var ic) ? ic as string : null;
            var cacheKey = "servers|" + (ip ?? "") + "|" + (name ?? "");
            list.Add(new ContentItem
            {
                Path = dat,
                Name = ModScanner.StripFormatCodes(title),
                Title = title,
                Subtitle = string.IsNullOrWhiteSpace(ip) ? "(没有地址)" : ip!,
                // 图标 = servers.dat 里的 base64 → 解码落缓存；没有就回落到内置的默认服务器图标
                //（就是 MC 多人游戏菜单里那张草山图，PCL 也是这么兜底的）
                IconFile = ModIconCache.EnsureFromBase64(cacheKey, iconBase64)
                           ?? ModIconCache.DefaultServerIcon,
                CacheKey = cacheKey,
            });
        }
        return list;
    }

    /// <summary>启用/禁用（改 <c>.disabled</c> 后缀），返回新路径。文件夹类内容不支持。</summary>
    public static string SetEnabled(ContentItem item, bool enabled)
    {
        var path = item.Path;
        var isDisabled = path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
        string target;
        if (enabled && isDisabled) target = path[..^".disabled".Length];
        else if (!enabled && !isDisabled) target = path + ".disabled";
        else return path; // 已经是目标状态
        File.Move(path, target);
        return target;
    }

    /// <summary>资源包 / 光影的副标题：描述（如果有）· 格式 · 大小。</summary>
    private static string BuildPackSubtitle(string? description, string? version, long sizeBytes)
    {
        var bits = new List<string>();
        if (!string.IsNullOrWhiteSpace(description)) bits.Add(description!.Trim());
        if (!string.IsNullOrWhiteSpace(version)) bits.Add(version!);
        if (sizeBytes > 0) bits.Add(ContentItem.FormatSize(sizeBytes));
        return string.Join(" · ", bits);
    }

    /// <summary>剥掉 Minecraft 的格式码（资源包文件名里特别多，形如 前缀 U+00A7 + 字母）。</summary>
    private static string Clean(string? text) =>
        string.IsNullOrEmpty(text) ? "" : ModScanner.StripFormatCodes(text).Trim();

    private static DateTime SafeTime(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.LastWriteTime : Directory.GetLastWriteTime(path);
        }
        catch
        {
            return default;
        }
    }
}
