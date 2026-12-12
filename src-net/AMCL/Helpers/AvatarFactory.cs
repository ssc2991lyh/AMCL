using Microsoft.UI.Xaml.Media;

namespace AMCL.Helpers;

/// <summary>
/// 首字母头像的公共取色/取字逻辑（主页卡片与账号 flyout 共用）。
/// </summary>
public static class AvatarFactory
{
    /// <summary>稳定取色用的调色板（ Minecraft 菜单风深色卡片上的亮色）。</summary>
    public static readonly Windows.UI.Color[] Palette =
    {
        Windows.UI.Color.FromArgb(255, 92, 133, 214),   // 蓝
        Windows.UI.Color.FromArgb(255, 88, 166, 108),   // 绿
        Windows.UI.Color.FromArgb(255, 214, 138, 62),   // 橙
        Windows.UI.Color.FromArgb(255, 176, 106, 179),  // 紫
        Windows.UI.Color.FromArgb(255, 210, 96, 96),    // 红
        Windows.UI.Color.FromArgb(255, 86, 168, 188),   // 青
    };

    /// <summary>名字首字母（大写）；空名字退「?」。</summary>
    public static string LetterFor(string? name)
        => !string.IsNullOrEmpty(name) ? name![..1].ToUpperInvariant() : "?";

    /// <summary>
    /// 按 UUID 字符累加稳定取色。
    /// ⚠️ 不能用 string.GetHashCode——.NET 进程内随机，每次启动颜色都变。
    /// </summary>
    public static SolidColorBrush BrushFor(string? uuid)
    {
        var h = 0;
        if (!string.IsNullOrEmpty(uuid))
            foreach (var c in uuid!) h = (h * 31 + c) & 0x7FFFFFFF;
        return new SolidColorBrush(Palette[h % Palette.Length]);
    }
}
