using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace AMCL.Core;

/// <summary>一个可用的 Java 候选。</summary>
public sealed class JavaCandidate
{
    public required string JavaPath { get; init; }
    public required int MajorVersion { get; init; }
    public required string Source { get; init; }

    public string Display =>
        $"Java {MajorVersion}  ({Source})  {JavaPath}";
}

/// <summary>
/// Java 运行时探测：按版本 JSON 的 javaVersion.majorVersion 找合适的 java.exe。
/// 查找顺序：手动指定 → JAVA_HOME → 注册表 → 常见安装目录扫描。
/// 策略（哥哥定的）：启动器不内置 JRE，玩家自装；找不到就出引导，不硬启。
/// </summary>
public static class JavaDetector
{
    /// <summary>版本 JSON 声明的所需 Java 主版本；缺省按 8 处理（老版本没有该字段）。</summary>
    public static int RequiredMajor(JsonObject? detail)
    {
        // majorVersion 在部分版本 JSON 里是字符串、部分是数字，两种都接
        if (int.TryParse(detail.StrAt("javaVersion.majorVersion"), out var v)) return v;
        var l = detail.LongAt("javaVersion.majorVersion", 0);
        return l > 0 ? (int)l : 8;
    }

    /// <summary>
    /// 解析出适合运行指定版本的 java.exe。
    /// 选择规则：已装 major ≥ 需求 major 的候选里取 major 最小者（贴近需求，避免高版本跑老版本出怪问题）。
    /// </summary>
    /// <param name="manualPath">设置页手动指定的 java.exe（优先）。</param>
    /// <param name="preferredPath">Java 管理页设的默认项：多份都满足时优先用它。</param>
    /// <returns>可用候选；没有则 null。</returns>
    public static JavaCandidate? Resolve(JsonObject? detail, string? manualPath = null,
        string? preferredPath = null, IEnumerable<string>? extraPaths = null)
    {
        var required = RequiredMajor(detail);
        var candidates = FindAll(manualPath, extraPaths);

        // 默认项优先，但要防"用 Java 21 跑 1.8 直接崩"：
        // 只在现代版本（17+）且版本差 ≤4 时才认默认项，老版本一律走自动最小匹配。
        if (!string.IsNullOrWhiteSpace(preferredPath))
        {
            var preferred = candidates.FirstOrDefault(c =>
                string.Equals(c.JavaPath, SafeFullPath(preferredPath), StringComparison.OrdinalIgnoreCase));
            if (preferred != null
                && preferred.MajorVersion >= required
                && required >= 17
                && preferred.MajorVersion - required <= 4)
            {
                return preferred;
            }
        }

        JavaCandidate? best = null;
        foreach (var c in candidates)
        {
            if (c.MajorVersion < required) continue;
            if (best == null || c.MajorVersion < best.MajorVersion) best = c;
        }
        return best;
    }

    private static string? SafeFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.GetFullPath(path); } catch { return path; }
    }

    /// <summary>枚举所有探测到的 Java（含手动指定路径 + 用户自定义路径）。</summary>
    /// <param name="manualPath">设置页手动指定的 java.exe。</param>
    /// <param name="extraPaths">Java 管理页手工添加的路径（javas.json），不参与自动扫描的目录也能用。</param>
    public static List<JavaCandidate> FindAll(string? manualPath = null, IEnumerable<string>? extraPaths = null)
    {
        var found = new List<JavaCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string javaExe, string source)
        {
            if (string.IsNullOrWhiteSpace(javaExe)) return;
            var full = Path.GetFullPath(javaExe);
            if (!seen.Add(full)) return;
            if (!File.Exists(full)) return;
            var major = QueryMajor(full);
            if (major > 0) found.Add(new JavaCandidate
            {
                JavaPath = full,
                MajorVersion = major,
                Source = source,
            });
        }

        if (!string.IsNullOrWhiteSpace(manualPath))
        {
            var p = manualPath.Trim();
            TryAdd(p.EndsWith("java.exe", StringComparison.OrdinalIgnoreCase) ? p : Path.Combine(p, "bin", "java.exe"), "手动指定");
        }

        // Java 管理页添加的路径（可能装在任意盘，自动扫描覆盖不到）
        if (extraPaths != null)
        {
            foreach (var p in extraPaths)
            {
                if (string.IsNullOrWhiteSpace(p)) continue;
                TryAdd(p, "自定义");
            }
        }

        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(javaHome))
            TryAdd(Path.Combine(javaHome, "bin", "java.exe"), "JAVA_HOME");

        // 注册表（64 位 + 32 位视图，HKLM 与 HKCU）
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            foreach (var sub in new[]
                     {
                         @"SOFTWARE\JavaSoft\Java Runtime Environment",
                         @"SOFTWARE\JavaSoft\JDK",
                         @"SOFTWARE\WOW6432Node\JavaSoft\Java Runtime Environment",
                         @"SOFTWARE\WOW6432Node\JavaSoft\JDK",
                     })
            {
                try
                {
                    using var key = hive.OpenSubKey(sub);
                    if (key == null) continue;
                    var current = key.GetValue("CurrentVersion") as string;
                    if (!string.IsNullOrEmpty(current))
                    {
                        using var verKey = key.OpenSubKey(current);
                        var home = verKey?.GetValue("JavaHome") as string;
                        if (!string.IsNullOrEmpty(home))
                            TryAdd(Path.Combine(home, "bin", "java.exe"), "注册表");
                    }
                    // 没有 CurrentVersion 时遍历所有版本子键
                    foreach (var verName in key.GetSubKeyNames())
                    {
                        using var verKey = key.OpenSubKey(verName);
                        var home = verKey?.GetValue("JavaHome") as string;
                        if (!string.IsNullOrEmpty(home))
                            TryAdd(Path.Combine(home, "bin", "java.exe"), "注册表");
                    }
                }
                catch { /* 注册表不可读就跳过 */ }
            }
        }

        // 常见安装目录扫描
        var programDirs = new List<string>();
        var pf = Environment.GetEnvironmentVariable("ProgramFiles");
        var pf86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)");
        var pfDrive = Environment.GetEnvironmentVariable("ProgramW6432");
        if (!string.IsNullOrEmpty(pf)) programDirs.Add(pf);
        if (!string.IsNullOrEmpty(pf86)) programDirs.Add(pf86);
        if (!string.IsNullOrEmpty(pfDrive)) programDirs.Add(pfDrive);
        var dirNames = new[]
        {
            "Java", "Eclipse Adoptium", "Microsoft", "Zulu", "BellSoft", "Amazon Corretto",
            "Semeru", "IBM", "RedHat", "OpenJDK", "JavaSoft", "jdk",
        };
        foreach (var dir in programDirs)
        {
            foreach (var name in dirNames)
            {
                TryScan(Path.Combine(dir, name), TryAdd, "目录扫描");
            }
        }

        return found;
    }

    private static void TryScan(string root, Action<string, string> tryAdd, string source)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            // 两层：<root>\<版本目录>\bin\java.exe，以及 <root>\bin\java.exe
            foreach (var sub in Directory.EnumerateDirectories(root))
            {
                tryAdd(Path.Combine(sub, "bin", "java.exe"), source);
            }
            tryAdd(Path.Combine(root, "bin", "java.exe"), source);
        }
        catch { /* 无权限目录跳过 */ }
    }

    /// <summary>跑 java -version 解析主版本号（输出在 stderr）。失败返回 0。</summary>
    public static int QueryMajor(string javaExe) => ParseMajor(RunVersion(javaExe));

    /// <summary>跑 java -version 识别发行商（Temurin / Zulu / Microsoft...）。失败返回"未知"。</summary>
    public static string QueryVendor(string javaExe) => ParseVendor(RunVersion(javaExe));

    private static string RunVersion(string javaExe)
    {
        try
        {
            var psi = new ProcessStartInfo(javaExe, "-version")
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return "";
            var text = p.StandardError.ReadToEnd() + p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return text;
        }
        catch
        {
            return "";
        }
    }

    /// <summary>
    /// 从 java -version 输出里认发行商。判定顺序有讲究：
    /// GraalVM / Temurin 的输出里也含 "OpenJDK"，必须先匹配具体品牌。
    /// </summary>
    public static string ParseVendor(string versionText)
    {
        if (string.IsNullOrWhiteSpace(versionText)) return "未知";
        bool Has(string s) => versionText.Contains(s, StringComparison.OrdinalIgnoreCase);

        if (Has("GraalVM")) return "GraalVM";
        if (Has("Temurin") || Has("Adoptium")) return "Eclipse Temurin";
        if (Has("Zulu")) return "Azul Zulu";
        if (Has("Microsoft")) return "Microsoft OpenJDK";
        if (Has("Corretto")) return "Amazon Corretto";
        if (Has("Semeru") || Has("IBM")) return "IBM Semeru";
        if (Has("Oracle")) return "Oracle JDK";
        if (Has("OpenJDK")) return "OpenJDK";
        return "未知发行版";
    }

    /// <summary>解析 version 串主版本：'1.8.0_301'→8，'17.0.2'→17，'21'→21。</summary>
    public static int ParseMajor(string versionText)
    {
        // 取第一对引号内的 version 串
        var start = versionText.IndexOf('"');
        if (start < 0) return 0;
        var end = versionText.IndexOf('"', start + 1);
        if (end < 0) return 0;
        var ver = versionText.Substring(start + 1, end - start - 1);
        var parts = ver.Split('.', '-', '+', '_');
        if (parts.Length == 0 || !int.TryParse(parts[0], out var first)) return 0;
        if (first == 1 && parts.Length > 1 && int.TryParse(parts[1], out var legacy))
            return legacy; // 1.8.x -> 8
        return first;
    }

    /// <summary>
    /// Zulu JDK 直链（Azul CDN，哥哥 2026-12-13 提供；国内可用，解压即用的 zip 版）。
    /// BMCLAPI 的 /java/list 目前 403，先用这份。
    /// </summary>
    public static string? ZuluUrl(int requiredMajor) => requiredMajor switch
    {
        25 => "https://cdn.azul.com/zulu/bin/zulu25.38.201-ca-jdk25.0.5.1-win_x64.zip",
        21 => "https://cdn.azul.com/zulu/bin/zulu21.54.201-ca-jdk21.0.13.1-win_x64.zip",
        17 => "https://cdn.azul.com/zulu/bin/zulu17.70.201-ca-jdk17.0.21.1-win_x64.zip",
        11 => "https://cdn.azul.com/zulu/bin/zulu11.92.201-ca-jdk11.0.33.1-win_x64.zip",
        8 => "https://cdn.azul.com/zulu/bin/zulu8.98.0.201-ca-jdk8.0.514-win_x64.zip",
        _ => null,
    };

    /// <summary>没找到 Java 时给用户看的人话引导。</summary>
    public static string InstallGuideText(int requiredMajor) =>
        $"启动 Minecraft {requiredMajor} 需要 Java {requiredMajor} 或更高版本，但未在电脑上检测到。\n\n" +
        "直链下载（解压后在 Java 管理页添加里面的 bin\\java.exe）：\n" +
        (ZuluUrl(requiredMajor) is { } zulu ? $"  · Zulu JDK {requiredMajor}（Azul CDN）：{zulu}\n\n" : "\n") +
        "其他发行版（任选其一，装完点\"重新检测\"）：\n" +
        "  · Eclipse Temurin (Adoptium)：https://adoptium.net\n" +
        "  · Microsoft Build of OpenJDK：https://aka.ms/download-jdk\n" +
        "  · Azul Zulu：https://www.azul.com/downloads/\n\n" +
        "也可以在设置页手动指定已安装的 java.exe 路径。";
}
