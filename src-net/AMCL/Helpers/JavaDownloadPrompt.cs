using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AMCL.Helpers;

/// <summary>
/// 「缺 Java」弹窗：让用户自己选发行版下载（哥哥 2026-12-13）。
/// <para>两个直链都来自固定路径，架构也判断好了：</para>
/// <list type="bullet">
/// <item>Zulu（Azul CDN）——哥哥说游戏性能优化更好，作为推荐项排第一；只有 x64，
/// arm64 机器上没有对应包，自动隐藏这个按钮</item>
/// <item>微软 OpenJDK（aka.ms）——带 aarch64 版本</item>
/// </list>
/// </summary>
public static class JavaDownloadPrompt
{
    public static async Task ShowAsync(XamlRoot? xamlRoot, int requiredMajor)
    {
        var arm = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture
                  == System.Runtime.InteropServices.Architecture.Arm64;
        var zulu = Core.JavaDetector.ZuluUrl(requiredMajor);
        var ms = Core.JavaDetector.JdkDownloadUrl(requiredMajor);

        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = $"启动 Minecraft {requiredMajor} 需要 Java {requiredMajor} 或更高版本，但没在电脑上找到。\n"
                 + "下载后解压，在「Java 管理」页把里面的 bin\\java.exe 添加进来即可。",
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock
        {
            Text = $"当前系统：{(arm ? "ARM64" : "x64")}",
            Opacity = 0.6,
            FontSize = 12,
        });

        var zuluButton = new Button
        {
            Content = $"下载 Zulu JDK {requiredMajor}（推荐 · 游戏性能 · {(arm ? "ARM64" : "x64")}）",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var msButton = new Button
        {
            Content = $"下载微软 OpenJDK {requiredMajor}（{(arm ? "ARM64" : "x64")}）",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        if (zulu != null) panel.Children.Add(zuluButton);
        if (ms != null) panel.Children.Add(msButton);

        var dialog = new ContentDialog
        {
            Title = $"需要 Java {requiredMajor}",
            Content = panel,
            CloseButtonText = "稍后",
            DefaultButton = ContentDialogButton.None,
            XamlRoot = xamlRoot,
        };

        // 点按钮先开浏览器（边下边关窗，不用等下载完）
        if (zulu != null)
            zuluButton.Click += (_, _) =>
            {
                Open(zulu);
                dialog.Hide();
            };
        if (ms != null)
            msButton.Click += (_, _) =>
            {
                Open(ms);
                dialog.Hide();
            };
        await dialog.ShowAsync();
    }

    private static void Open(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            DebugLog.Write(ex, "JavaDownloadPrompt.Open(" + url + ")");
        }
    }
}
