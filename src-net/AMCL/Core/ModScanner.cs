using System.IO.Compression;
using System.Text.Json.Nodes;

namespace AMCL.Core;

/// <summary>mods 目录里的一个模组文件。</summary>
public sealed class ModEntry
{
    public required string FilePath { get; init; }
    public required string FileName { get; init; }

    /// <summary>元数据里的显示名（读不到就用文件名）。</summary>
    public string Name { get; set; } = "";

    public string? Version { get; set; }

    public string? ModId { get; set; }

    /// <summary>false = 文件名是 .jar.disabled（已禁用）。</summary>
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
/// 模组目录扫描：读 jar 里的元数据（Fabric/Quilt 的 fabric.mod.json、Forge/NeoForge 的 mods.toml），
/// 禁用状态靠扩展名 .jar ↔ .jar.disabled 表达（跟 PCL / 启动器通行做法一致，游戏自己就忽略非 .jar）。
/// 全程只读 zip 中央目录，不解压、不加载类，坏 jar 静默跳过。
/// </summary>
public static class ModScanner
{
    /// <summary>扫描 mods 目录，按文件名排序；目录不存在返回空列表。</summary>
    public static List<ModEntry> Scan(string modsDir)
    {
        var list = new List<ModEntry>();
        if (!Directory.Exists(modsDir)) return list;

        foreach (var path in Directory.EnumerateFiles(modsDir)
                     .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
        {
            var fileName = Path.GetFileName(path);
            string? enabledName;
            if (fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                enabledName = fileName;
            else if (fileName.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
                enabledName = fileName[..^".disabled".Length];
            else
                continue; // 其他文件（.txt、.zip 备份等）不进列表

            var entry = new ModEntry
            {
                FilePath = path,
                FileName = fileName,
                Enabled = fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase),
            };
            try { entry.SizeBytes = new FileInfo(path).Length; } catch { /* 权限/占用忽略 */ }
            ReadMeta(entry);
            list.Add(entry);
        }
        return list;
    }

    /// <summary>启用/禁用：改扩展名，返回新路径。失败抛异常由调用方提示。</summary>
    public static string SetEnabled(ModEntry mod, bool enabled)
    {
        var path = mod.FilePath;
        string target;
        if (enabled && path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
            target = path[..^".disabled".Length];
        else if (!enabled && path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            target = path + ".disabled";
        else
            return path; // 已经是目标状态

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
                return;
            }

            // Forge / NeoForge
            var toml = zip.GetEntry("META-INF/neoforge.mods.toml") ?? zip.GetEntry("META-INF/mods.toml");
            if (toml is { })
            {
                using var ts = toml.Open();
                using var reader = new StreamReader(ts);
                ParseToml(reader.ReadToEnd(), entry);
            }
        }
        catch
        {
            // 损坏 / 非 zip / 加密 jar：保留文件信息，名字退文件名
        }
    }

    /// <summary>
    /// 极简 TOML 抽取：只认 [[mods]] 段里的 modId / displayName / version 三个键。
    /// 不做完整 TOML 解析——mods.toml 对启动器的用途只有这三个字段。
    /// </summary>
    private static void ParseToml(string text, ModEntry entry)
    {
        var inMods = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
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
            }
        }
    }
}
