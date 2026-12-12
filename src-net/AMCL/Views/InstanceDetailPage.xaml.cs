using System;
using AMCL.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AMCL.Views;

/// <summary>单实例管理页：运行设置 / 模组 / 目录 / 日志 / 删除。</summary>
public sealed partial class InstanceDetailPage : Page
{
    /// <summary>
    /// 导航前先赋值（Frame.Navigate 的参数要等 OnNavigatedTo 才到，
    /// 而 x:Bind 在构造函数 + InitializeComponent 阶段就要读 VM）。单窗口应用，无并发问题。
    /// </summary>
    public static string? PendingInstanceName;

    public InstanceDetailViewModel VM { get; }

    public InstanceDetailPage()
    {
        var name = PendingInstanceName ?? "";
        PendingInstanceName = null;
        VM = new InstanceDetailViewModel(App.Services, name);
        InitializeComponent();
        Helpers.DebugLog.Write($"页面加载: InstanceDetailPage(name={name})");

        VM.ErrorRaised += OnError;
        VM.InfoRaised += OnInfo;
        VM.Deleted += OnDeleted;
        Unloaded += OnUnloaded;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // 离开页面时把当前设置落盘（用户可能改完直接点左上角导航走了）
        VM.SaveCommand.Execute(null);
        VM.ErrorRaised -= OnError;
        VM.InfoRaised -= OnInfo;
        VM.Deleted -= OnDeleted;
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack) Frame.GoBack();
        else Frame.Navigate(typeof(InstancesPage));
    }

    /// <summary>进「安装模组加载器」二级页（先把当前设置落盘，避免改完没保存就跳走）。</summary>
    private void InstallLoader_Click(object sender, RoutedEventArgs e)
    {
        VM.SaveCommand.Execute(null);
        InstanceLoaderPage.PendingInstanceName = VM.Instance.Name;
        Frame.Navigate(typeof(InstanceLoaderPage));
    }

    /// <summary>下拉选中 → 回写 VM（SelectedItem 是 object，x:Bind TwoWay 反向转换不做，走事件）。</summary>
    private void JavaCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (JavaCombo.SelectedItem is Core.JavaInfo info && !ReferenceEquals(VM.SelectedJava, info))
            VM.SelectedJava = info;
    }

    private void ContentList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ContentList.SelectedItem is Core.ModEntry entry && !ReferenceEquals(VM.SelectedContent, entry))
            VM.SelectedContent = entry;
    }

    /// <summary>切换内容类型：模组 / 资源包 / 光影（SelectorBar 报的是选中项，换算成索引给 VM）。</summary>
    private void KindBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var index = sender.Items.IndexOf(sender.SelectedItem);
        if (index >= 0 && index != VM.ContentKindIndex) VM.ContentKindIndex = index;
    }

    private void OnDeleted()
    {
        if (Frame.CanGoBack) Frame.GoBack();
        else Frame.Navigate(typeof(InstancesPage));
    }

    private async void OnError(string message) => await ShowMessage("出错了", message);

    private async void OnInfo(string message) => await ShowMessage("提示", message);

    private async System.Threading.Tasks.Task ShowMessage(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new ScrollViewer
            {
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                MaxHeight = 400,
            },
            CloseButtonText = "知道了",
            XamlRoot = XamlRoot,
        };
        await dialog.ShowAsync();
    }

    private async void DeleteContent_Click(object sender, RoutedEventArgs e)
    {
        if (VM.SelectedContent is not { } entry) return;
        var dialog = new ContentDialog
        {
            Title = $"删除{VM.ContentTitle}",
            Content = new TextBlock
            {
                Text = $"确定删除「{entry.DisplayName}」？\n文件 {entry.FileName} 会被直接删掉，不能撤销。",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            VM.DeleteContentCommand.Execute(null);
    }

    /// <summary>
    /// 换图标：复用列表页那个选择器（预设方块 / Modrinth 在线 / 本地文件），
    /// 选完复制进 %APPDATA%\AMCL\icons\&lt;实例Id&gt;.ext 再回写实例记录。
    /// </summary>
    private async void ChangeIcon_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new IconPickerDialog(VM.Name) { XamlRoot = XamlRoot };
            await dialog.ShowAsync();
            if (string.IsNullOrEmpty(dialog.PickedPath)) return;

            var saved = Helpers.InstanceIconStore.Install(VM.Instance.Id, dialog.PickedPath);
            if (saved == null)
            {
                await ShowMessage("换图标失败", "这个图片没法用（支持 png / jpg / bmp / gif）。");
                return;
            }
            VM.ApplyIcon(saved);
        }
        catch (Exception ex)
        {
            await ShowMessage("换图标失败", ex.Message);
        }
    }

    private void ResetIcon_Click(object sender, RoutedEventArgs e)
    {
        Helpers.InstanceIconStore.Remove(VM.Instance.Id);
        VM.ApplyIcon(null);
    }

    private async void DeleteInstance_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "删除实例",
            Content = new TextBlock
            {
                Text = $"要删除实例「{VM.Name}」吗？\n\n" +
                       "· 删除但保留存档：只从列表移除，games 目录原封不动\n" +
                       "· 连存档一起删除：把整个游戏目录（存档/模组/配置/截图）一起删掉，不可恢复",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "删除但保留存档",
            SecondaryButtonText = "连存档一起删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary) VM.DeleteInstance(true);
        else if (result == ContentDialogResult.Secondary) VM.DeleteInstance(false);
    }
}
