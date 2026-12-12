using System;
using System.Collections.Generic;
using System.Linq;
using AMCL.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AMCL.Views;

/// <summary>
/// 实例文件夹管理页（二级页，导航栏里没有对应项，从实例管理页的「&gt;」进来）。
/// <para>做这页的原因：单根时代只有「选择文件夹…」一个按钮，换过的地方想换回来得重新翻盘。
/// 现在是一个可累积的清单：加、切、打开、移除，一眼看清「现在用哪个 / 下次启动用哪个」。</para>
/// <para>⚠️ 切换根目录必须重启才生效——<c>CoreServices</c> 的组件在构造时就把 BaseDir
/// 吃死了，运行期换会一半新一半旧。所以这里只记档 + 明示「重启后生效」，不假装已经切好。</para>
/// </summary>
public sealed partial class GameFoldersPage : Page
{
    public GameFoldersPage()
    {
        InitializeComponent();
        Helpers.DebugLog.Write("页面加载: GameFoldersPage");
        Loaded += (_, _) => Reload();
    }

    /// <summary>重铺页面：状态卡 + 文件夹清单。</summary>
    private void Reload()
    {
        try
        {
            var running = App.Services.BaseDir;
            var active = Core.GameRoot.Resolve();

            RunningText.Text = running;
            PendingPanel.Visibility = Core.GameRoot.Same(active, running)
                ? Visibility.Collapsed
                : Visibility.Visible;
            PendingText.Text = active;

            var options = new List<GameFolderOption>();
            foreach (var p in Core.GameRoot.List())
                options.Add(GameFolderOption.ForRoot(p, Core.GameRoot.Default, active, running));
            FolderList.ItemsSource = options;
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "GameFoldersPage.Reload");
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack) Frame.GoBack();
        else Frame.Navigate(typeof(InstancesPage));
    }

    private void OpenRunning_Click(object sender, RoutedEventArgs e)
        => Helpers.GameFolderActions.OpenInExplorer(App.Services.BaseDir);

    private void Restart_Click(object sender, RoutedEventArgs e)
        => Helpers.GameFolderActions.RestartApp();

    /// <summary>加一个目录进清单。加完不自动切过去（用户可能只是想先把老文件夹登记上）。</summary>
    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var picked = await Helpers.GameFolderActions.PickAsync();
        if (string.IsNullOrEmpty(picked)) return;

        if (Core.GameRoot.Add(picked))
        {
            Reload();
            await ShowMessage("已加入列表",
                $"「{picked}」已经加进实例文件夹列表。\n\n点它那一行的「切换到此」就能切过去（需要重启生效）。",
                "知道了");
        }
        else
        {
            Reload();
            await ShowMessage("已经在列表里", $"「{picked}」本来就在列表中，不用重复添加。", "知道了");
        }
    }

    private async void Switch_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string path) return;
        if (await Helpers.GameFolderActions.SwitchAsync(XamlRoot, path)) Reload();
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string path)
            Helpers.GameFolderActions.OpenInExplorer(path);
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string path) return;

        var dialog = new ContentDialog
        {
            Title = "从列表移除",
            Content = new TextBlock
            {
                Text = $"把「{path}」从实例文件夹列表里去掉？\n\n" +
                       "只是不再显示在这里——文件夹本身和里面的东西一个都不会动。\n" +
                       "如果它正好是当前选中的那个，移除后会自动回到默认文件夹。",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "移除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        Core.GameRoot.Remove(path);
        Reload();
    }

    private async System.Threading.Tasks.Task ShowMessage(string title, string message, string closeText)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = closeText,
            XamlRoot = XamlRoot,
        };
        await dialog.ShowAsync();
    }
}
