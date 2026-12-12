using Microsoft.UI.Xaml.Media.Imaging;

namespace AMCL.Helpers;

/// <summary>
/// 内嵌图片资源（<c>Assets/**/*.png</c>）的统一入口。
/// <para>⚠️ 单文件绿色发布后 exe 旁边**没有** Assets 目录，所以图标一律按 EmbeddedResource 内嵌，
/// 运行时从程序集流解码成 <see cref="BitmapImage"/>。别用 <c>ms-appx:///Assets/...</c>：
/// unpackaged + single-file 下那条路径必然取不到文件（2026-11-16 的窗口图标就栽过）。</para>
/// <para>缓存在静态字典里：同一张图在左栏 / 卡片 / 对话框里反复用，只解码一次。</para>
/// </summary>
public static class AssetImages
{
    private static readonly Dictionary<string, BitmapImage?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>相对 <c>Assets/</c> 的路径，如 <c>CategoryIcons/forge.png</c>。</summary>
    private static string ResourceName(string relativePath)
        => "AMCL.Assets." + relativePath.Replace('/', '.').Replace('\\', '.');

    /// <summary>取原始字节（写盘用，比如把预设图标释放到 icons 目录）。</summary>
    public static byte[]? Bytes(string relativePath)
    {
        try
        {
            using var s = typeof(AssetImages).Assembly.GetManifestResourceStream(ResourceName(relativePath));
            if (s == null)
            {
                DebugLog.Write($"内嵌图片缺失: {ResourceName(relativePath)}");
                return null;
            }
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
        catch (Exception ex)
        {
            DebugLog.Write(ex, $"AssetImages.Bytes({relativePath})");
            return null;
        }
    }

    /// <summary>解码成 BitmapImage（必须在 UI 线程调用）。取不到返回 null，调用方自行回落。</summary>
    public static BitmapImage? Bitmap(string relativePath)
    {
        if (Cache.TryGetValue(relativePath, out var cached)) return cached;

        BitmapImage? bmp = null;
        try
        {
            var bytes = Bytes(relativePath);
            if (bytes is { Length: > 0 })
            {
                bmp = new BitmapImage();
                using var ms = new MemoryStream(bytes);
                _ = bmp.SetSourceAsync(ms.AsRandomAccessStream());
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write(ex, $"AssetImages.Bitmap({relativePath})");
        }

        Cache[relativePath] = bmp;
        return bmp;
    }

    /// <summary>左栏分类图标（原版 / Forge / NeoForge / Fabric / Quilt / OptiFine / Cleanroom / LabyMod）。</summary>
    public static BitmapImage? Category(string id) => Bitmap($"CategoryIcons/{id}.png");

    /// <summary>实例默认图标：按加载器取，取不到回落原版，再取不到返回 null（UI 退回色块文字）。</summary>
    public static BitmapImage? LoaderDefault(string? loader)
    {
        var id = (loader ?? "").Trim().ToLowerInvariant();
        if (id is "forge" or "neoforge" or "fabric" or "quilt")
        {
            var hit = Bitmap($"InstanceIcons/Default/{id}.png");
            if (hit != null) return hit;
        }
        return Bitmap("InstanceIcons/Default/vanilla.png");
    }
}
