using System.Linq;

namespace AMCL.Helpers;

/// <summary>
/// 主页背景图管理：用户选的图复制进 %APPDATA%\AMCL\backgrounds\，设置只记副本路径
/// （防原文件被挪走/删除后背景丢失）。
/// </summary>
public static class BackgroundStore
{
    private static readonly string[] Exts = { ".png", ".jpg", ".jpeg", ".webp", ".bmp" };

    public static bool IsSupported(string path)
        => Exts.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>复制为 backgrounds/bg&lt;ext&gt; 并返回新路径；失败返回 null。</summary>
    public static string? Install(string baseDir, string pickedPath)
    {
        try
        {
            var dir = Path.Combine(baseDir, "backgrounds");
            Directory.CreateDirectory(dir);
            var ext = Path.GetExtension(pickedPath).ToLowerInvariant();
            var dest = Path.Combine(dir, "bg" + ext);
            File.Copy(pickedPath, dest, overwrite: true);
            return dest;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>删全部副本，恢复默认渐变背景。</summary>
    public static void Reset(string baseDir)
    {
        try
        {
            var dir = Path.Combine(baseDir, "backgrounds");
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                try { File.Delete(f); } catch { /* 忽略单个失败 */ }
            }
        }
        catch
        {
            // 忽略
        }
    }
}
