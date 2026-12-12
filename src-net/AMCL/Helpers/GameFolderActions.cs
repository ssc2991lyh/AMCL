using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AMCL.Helpers;

/// <summary>
/// 「实例文件夹」（数据根）的交互：挑文件夹、切换、重启。
/// <para>抽出来的原因：实例管理页的下拉框、文件夹管理页的按钮都要这套流程，
/// 各写一份必然走岔（提示文案不一样、归一化漏做、忘了给 picker 挂窗口句柄 -> COM 抛）。</para>
/// <para>⚠️ 切换根目录**必须重启生效**：<c>CoreServices</c> 里的版本/下载/实例各个组件在构造时
/// 就把 BaseDir 吃死了，运行期换会一半新一半旧，比不换更糟。</para>
/// </summary>
public static class GameFolderActions
{
    /// <summary>
    /// 弹文件夹选择框，返回**归一化后**的路径（选到外层会自动下沉进 .minecraft）。
    /// 取消或失败返回 null。
    /// </summary>
    public static async Task<string?> PickAsync()
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder,
            };
            picker.FileTypeFilter.Add("*");

            // unpackaged 应用必须给 picker 挂窗口句柄，否则 COM 直接抛
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var folder = await picker.PickSingleFolderAsync();
            if (folder == null) return null;
            // 玩家嘴里的「Minecraft 文件夹」通常是外层（D:\Minecraft，里面有 .minecraft 和 PCL2.exe），
            // 真正的 versions/libraries/assets 在 .minecraft 里。选到外层就自动下沉一层。
            return Core.GameRoot.Normalize(folder.Path);
        }
        catch (Exception ex)
        {
            DebugLog.Write(ex, "GameFolderActions.PickAsync");
            return null;
        }
    }

    /// <summary>
    /// 切到某个目录。跟当前根相同则什么也不做；否则记档 + 提示重启（可选立即重启）。
    /// 返回是否真的换了。
    /// </summary>
    public static async Task<bool> SwitchAsync(XamlRoot? xamlRoot, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (Core.GameRoot.Same(path, App.Services.BaseDir)) return false;

        Core.GameRoot.Remember(path);
        DebugLog.Write($"实例文件夹切换: {App.Services.BaseDir} -> {path}");

        var dialog = new ContentDialog
        {
            Title = "实例文件夹已切换",
            Content = new TextBlock
            {
                Text = $"新文件夹：\n{path}\n\n重启 AMCL 后生效。" +
                       "\n（当前窗口里的列表还是旧文件夹的内容，重启会把新文件夹里的实例读出来。）" +
                       "\n\n账号、设置、Java 列表不受影响，它们固定存在 %APPDATA%\\AMCL。",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "立即重启",
            CloseButtonText = "稍后",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = xamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) RestartApp();
        return true;
    }

    /// <summary>拉一个新进程再关自己。拉不起来就只关自己，让用户手动再开。</summary>
    public static void RestartApp()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe)
                {
                    UseShellExecute = true,
                });
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write(ex, "GameFolderActions.RestartApp");
        }
        Microsoft.UI.Xaml.Application.Current.Exit();
    }

    /// <summary>在资源管理器里打开目录（不存在就先建）。</summary>
    public static void OpenInExplorer(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            DebugLog.Write(ex, $"GameFolderActions.OpenInExplorer({dir})");
        }
    }
}
