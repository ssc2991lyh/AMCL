using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AMCL.Core;

/// <summary>用户手工添加的 Java 记录（javas.json 条目）。</summary>
public sealed class JavaEntry
{
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("major")] public int MajorVersion { get; set; }
    [JsonPropertyName("vendor")] public string Vendor { get; set; } = "";
}

/// <summary>javas.json：自定义 Java 列表 + 默认项（默认项优先于自动检测得到的最优候选）。</summary>
public sealed class JavasFile
{
    [JsonPropertyName("defaultPath")] public string? DefaultPath { get; set; }
    [JsonPropertyName("entries")] public List<JavaEntry> Entries { get; set; } = new();
}

/// <summary>UI 用的 Java 条目（自动扫描 + 手工添加合并后的结果）。</summary>
public sealed class JavaInfo
{
    public required string JavaPath { get; init; }
    public required int MajorVersion { get; init; }
    public string Source { get; init; } = "";
    public string Vendor { get; init; } = "";
    public bool IsDefault { get; set; }

    /// <summary>来源是用户手工添加（可以移除出列表，不删盘）。</summary>
    public bool IsManual { get; init; }

    public string MajorText => "Java " + MajorVersion;

    /// <summary>下拉框单行展示：Java 21 · Eclipse Temurin。</summary>
    public string Display => $"{MajorText} · {Vendor}";

    public string Subtitle
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Vendor)) parts.Add(Vendor);
            if (!string.IsNullOrWhiteSpace(Source)) parts.Add(Source);
            return string.Join(" · ", parts);
        }
    }
}

/// <summary>
/// Java 管理：把「自动探测到的」和「用户手工添加的」合并成一份列表，并记住默认项。
/// 删除只从列表移除，不动磁盘文件（启动器不该碰玩家的 JDK 安装）。
/// </summary>
public static class JavaStore
{
    private static string FilePath(string baseDir) => Path.Combine(baseDir, "javas.json");

    public static JavasFile Load(string baseDir)
    {
        try
        {
            var file = FilePath(baseDir);
            if (!File.Exists(file)) return new JavasFile();
            return JsonSerializer.Deserialize(File.ReadAllText(file), AppJsonContext.Default.JavasFile)
                   ?? new JavasFile();
        }
        catch
        {
            return new JavasFile();
        }
    }

    public static void Save(string baseDir, JavasFile data)
    {
        Directory.CreateDirectory(baseDir);
        File.WriteAllText(FilePath(baseDir),
            JsonSerializer.Serialize(data, AppJsonContext.Default.JavasFile));
    }

    /// <summary>
    /// 扫描全部 Java：自动探测（注册表 / 常见目录 / JAVA_HOME / 设置页手动路径）+ 手工添加列表，
    /// 按路径去重，标记默认项。检测失败的（文件被删 / 跑不起来）自动从手工列表里剔除。
    /// </summary>
    public static List<JavaInfo> ScanAll(string baseDir, string? manualPath)
    {
        var data = Load(baseDir);
        var result = new List<JavaInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string path, string source, bool isManual)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string full;
            try { full = Path.GetFullPath(path); } catch { return; }
            if (!seen.Add(full)) return;
            if (!File.Exists(full)) return;
            var major = JavaDetector.QueryMajor(full);
            if (major <= 0) return;
            result.Add(new JavaInfo
            {
                JavaPath = full,
                MajorVersion = major,
                Source = source,
                Vendor = JavaDetector.QueryVendor(full),
                IsManual = isManual,
            });
        }

        // 手工添加的优先（来源标"手动添加"，排序靠前）
        var dropped = new List<JavaEntry>();
        foreach (var e in data.Entries)
        {
            var before = result.Count;
            Add(e.Path, "手动添加", true);
            if (result.Count == before) dropped.Add(e); // 文件没了或跑不起来
        }
        if (dropped.Count > 0)
        {
            data.Entries.RemoveAll(e => dropped.Contains(e));
            Save(baseDir, data);
        }

        foreach (var c in JavaDetector.FindAll(manualPath))
            Add(c.JavaPath, c.Source, false);

        foreach (var info in result)
            info.IsDefault = data.DefaultPath != null
                && string.Equals(info.JavaPath, data.DefaultPath, StringComparison.OrdinalIgnoreCase);

        // 排序：手动添加优先，然后版本降序，最后路径
        return result
            .OrderByDescending(i => i.IsManual)
            .ThenByDescending(i => i.MajorVersion)
            .ThenBy(i => i.JavaPath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>添加一个 java.exe 或 JDK 目录；返回提示文案（null = 成功）。</summary>
    public static string? Add(string baseDir, string pathOrDir)
    {
        var exe = NormalizeExe(pathOrDir);
        if (exe == null) return "请选择 java.exe 或 JDK 安装目录";
        var major = JavaDetector.QueryMajor(exe);
        if (major <= 0) return "这不是可用的 java.exe（跑不起来或版本读不出）";

        var data = Load(baseDir);
        if (data.Entries.Any(e => string.Equals(
                SafeFullPath(e.Path), SafeFullPath(exe), StringComparison.OrdinalIgnoreCase)))
            return "这个 Java 已经在列表里了";

        data.Entries.Add(new JavaEntry
        {
            Path = exe,
            MajorVersion = major,
            Vendor = JavaDetector.QueryVendor(exe),
        });
        Save(baseDir, data);
        return null;
    }

    /// <summary>从列表移除（不删磁盘文件）。</summary>
    public static void Remove(string baseDir, string javaPath)
    {
        var data = Load(baseDir);
        data.Entries.RemoveAll(e => string.Equals(
            SafeFullPath(e.Path), SafeFullPath(javaPath), StringComparison.OrdinalIgnoreCase));
        if (string.Equals(SafeFullPath(data.DefaultPath), SafeFullPath(javaPath), StringComparison.OrdinalIgnoreCase))
            data.DefaultPath = null;
        Save(baseDir, data);
    }

    /// <summary>设默认 Java（null = 取消，回到自动选择）。</summary>
    public static void SetDefault(string baseDir, string? javaPath)
    {
        var data = Load(baseDir);
        data.DefaultPath = string.IsNullOrWhiteSpace(javaPath) ? null : SafeFullPath(javaPath);
        Save(baseDir, data);
    }

    /// <summary>
    /// 把「java.exe 路径」或「JDK 目录」统一成 java.exe 全路径；两者都不像就返回 null。
    /// 顺便接住玩家从资源管理器拖/选到 bin 目录的情况。
    /// </summary>
    public static string? NormalizeExe(string pathOrDir)
    {
        if (string.IsNullOrWhiteSpace(pathOrDir)) return null;
        var p = pathOrDir.Trim().Trim('"');
        try
        {
            if (File.Exists(p))
            {
                if (p.EndsWith("java.exe", StringComparison.OrdinalIgnoreCase)) return Path.GetFullPath(p);
                return null;
            }
            if (Directory.Exists(p))
            {
                var direct = Path.Combine(p, "java.exe");
                if (File.Exists(direct)) return Path.GetFullPath(direct);
                var inBin = Path.Combine(p, "bin", "java.exe");
                if (File.Exists(inBin)) return Path.GetFullPath(inBin);
            }
        }
        catch
        {
            // 路径非法
        }
        return null;
    }

    private static string? SafeFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.GetFullPath(path); } catch { return path; }
    }
}
