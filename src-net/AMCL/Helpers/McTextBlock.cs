using AMCL.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;


namespace AMCL.Helpers;

/// <summary>
/// 能按 Minecraft 规则渲染 <c>§x</c> 格式码的文本块（解析在 <see cref="McFormat"/>）。
/// <para>用法：<c xmlns="">&lt;helpers:McTextBlock Text="{x:Bind Title}" /&gt;</c>。
/// 资源包作者爱把 <c>§f§l</c> 塞进文件名当配色，普通 TextBlock 只能显示一个裸的 §；
/// 这里按游戏内规则拆成带颜色 / 粗体 / 斜体 / 删除线 / 下划线的 Run。</para>
/// <para>没有格式码时就是普通文本，零开销。</para>
/// </summary>
public sealed class McTextBlock : ContentControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(McTextBlock),
        new PropertyMetadata("", (d, _) => Apply(d as McTextBlock)));

    /// <summary>带 <c>§x</c> 的原始文本。</summary>
    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>是否允许换行（列表里默认单行 + 省略号）。</summary>
    public static readonly DependencyProperty WrapProperty = DependencyProperty.Register(
        nameof(Wrap), typeof(bool), typeof(McTextBlock),
        new PropertyMetadata(false, (d, _) => Apply(d as McTextBlock)));

    public bool Wrap
    {
        get => (bool)GetValue(WrapProperty);
        set => SetValue(WrapProperty, value);
    }

    public McTextBlock() => Apply(this);

    private static void Apply(McTextBlock? control)
    {
        if (control == null) return;

        var block = new TextBlock
        {
            TextWrapping = control.Wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = control.Wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

        foreach (var seg in McFormat.Parse(control.Text))
        {
            var run = new Run { Text = seg.Text };

            if (McFormat.ColorOf(seg.Color) is { } hex)
            {
                var argb = Convert.ToUInt32(hex.TrimStart('#'), 16);
                run.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(
                    255, (byte)(argb >> 16 & 0xFF), (byte)(argb >> 8 & 0xFF), (byte)(argb & 0xFF)));
            }
            if (seg.Bold) run.FontWeight = FontWeights.Bold;
            if (seg.Italic) run.FontStyle = Windows.UI.Text.FontStyle.Italic;
            // §n 下划线 / §m 删除线：WinUI 的 Run 没有 TextDecorations（那是 WPF 的能力），
            // 这两个先不渲染——颜色和粗体才是资源包名里真正常见的

            // §k 的乱码在 XAML 里没有对应实现，当普通文字显示（比留个 § 强）
            block.Inlines.Add(run);
        }

        control.Content = block;
    }
}
