namespace AMCL.Helpers;

/// <summary>
/// 默认主页背景图（哥哥 2026-12-13 指定的 art-dreamhaven）。
/// 内嵌在程序集里（Assets/Backgrounds/dreamhaven.jpg），单文件发布后不依赖 Assets 目录。
/// 玩家自己换过背景（Settings.BackgroundImagePath 有值且文件在）时用玩家的，否则用它。
/// </summary>
public static class DefaultBackground
{
    private const string ResourceName = "AMCL.Assets.Backgrounds.dreamhaven.jpg";

    /// <summary>默认背景位图；资源缺失返回 null（界面退渐变）。</summary>
    public static Microsoft.UI.Xaml.Media.Imaging.BitmapImage? Load()
    {
        try
        {
            using var s = System.Reflection.Assembly.GetExecutingAssembly()
                .GetManifestResourceStream(ResourceName);
            if (s == null) return null;
            var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            // webp 走流式解码：SetSourceAsync 需要 IRandomAccessStream
            var mem = new MemoryStream();
            s.CopyTo(mem);
            mem.Position = 0;
            var ras = mem.AsRandomAccessStream();
            _ = bmp.SetSourceAsync(ras);
            return bmp;
        }
        catch (Exception ex)
        {
            DebugLog.Write(ex, "DefaultBackground.Load");
            return null;
        }
    }
}
