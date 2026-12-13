using System;
using System.Threading.Tasks;
using AMCL.Core;
using AMCL.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace AMCL.Views;

/// <summary>
/// 单实例管理页（PCL 式布局）：左侧二级导航 + 右侧 概览 / 设置 / 七类内容。
/// <para>页面只负责「弹框、拿文件路径、转事件」，业务都在
/// <see cref="InstanceDetailViewModel"/> 与 Core 里。</para>
/// </summary>
public sealed partial class InstanceDetailPage : Page
{
    /// <summary>
    /// 导航前先赋值（Frame.Navigate 的参数要等 OnNavigatedTo 才到，
    /// 而 x:Bind 在构造函数 + InitializeComponent 阶段就要读 VM）。单窗口应用，无并发问题。
    /// </summary>
    public static string? PendingInstanceName;

    /// <summary>
    /// 可选：直接落到哪个二级导航（<c>overview</c> / <c>settings</c> / 内容区 slug）。
    /// 自检 <c>--page=detail:实例名:mods</c> 用；正常点进来是 null（→ 概览）。
    /// </summary>
    public static string? PendingSectionSlug;

    public InstanceDetailViewModel VM { get; }

    public InstanceDetailPage()
    {
        var name = PendingInstanceName ?? "";
        var slug = PendingSectionSlug;
        PendingInstanceName = null;
        PendingSectionSlug = null;
        VM = new InstanceDetailViewModel(App.Services, name);
        InitializeComponent();
        Helpers.DebugLog.Write($"页面加载: InstanceDetailPage(name={name}, section={slug ?? "(概览)"})");

        SelectInitialSection(slug);
        VM.LoadServerPackInfo();

        VM.ErrorRaised += OnError;
        VM.InfoRaised += OnInfo;
        VM.Deleted += OnDeleted;
        Unloaded += OnUnloaded;
    }

    /// <summary>选绑定文件（project-binding.json 或部署包 zip），验签通过才写入实例。</summary>
    private async void PickBinding_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Desktop,
        };
        picker.FileTypeFilter.Add(".json");
        picker.FileTypeFilter.Add(".zip");
        WinRT.Interop.InitializeWithWindow.Initialize(
            picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        var file = await picker.PickSingleFileAsync();
        if (file == null) return;
        await VM.BindServerPackAsync(file.Path);
    }

    private async void CheckServerPack_Click(object sender, RoutedEventArgs e)
        => await VM.CheckServerPackCommand.ExecuteAsync(null);

    private async void UpdateServerPack_Click(object sender, RoutedEventArgs e)
        => await VM.UpdateServerPackCommand.ExecuteAsync(null);

    /// <summary>默认停在「概览」；带了 slug 就落到对应页（内容区按 <see cref="ContentAreas.Parse"/> 认）。</summary>
    private void SelectInitialSection(string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            NavGame.SelectedIndex = 0;
            return;
        }
        if (slug.Equals("settings", StringComparison.OrdinalIgnoreCase)
            || slug.Equals("setup", StringComparison.OrdinalIgnoreCase))
        {
            NavGame.SelectedIndex = 1;
            return;
        }
        if (slug.Equals("overview", StringComparison.OrdinalIgnoreCase))
        {
            NavGame.SelectedIndex = 0;
            return;
        }

        var area = ContentAreas.Parse(slug);
        var index = VM.ContentNav.FindIndex(n => n.Area == area);
        NavContent.SelectedIndex = index >= 0 ? index : 0;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // 离开页面时把当前设置落盘（用户可能改完直接点左侧导航走了）
        VM.SaveCommand.Execute(null);
        VM.ErrorRaised -= OnError;
        VM.InfoRaised -= OnInfo;
        VM.Deleted -= OnDeleted;
    }

    // ==================== 左侧二级导航 ====================

    /// <summary>
    /// 两个 ListView（游戏 / 内容）互斥：点了一个就把另一个的选中清掉，避免同时高亮两项。
    /// 清空动作会再触发一次对方事件，所以两个处理函数都要求 <c>SelectedItem is NavItem</c>。
    /// </summary>
    private void NavGame_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavGame.SelectedItem is not NavItem item) return;
        if (NavContent.SelectedItem != null) NavContent.SelectedItem = null;
        VM.SelectSection(item);
    }

    private void NavContent_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavContent.SelectedItem is not NavItem item) return;
        if (NavGame.SelectedItem != null) NavGame.SelectedItem = null;
        VM.SelectSection(item);
    }

    // ==================== 页头 / 通用导航 ====================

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
        if (JavaCombo.SelectedItem is JavaInfo info && !ReferenceEquals(VM.SelectedJava, info))
            VM.SelectedJava = info;
    }

    // ==================== 内容列表 ====================

    private void ContentList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ContentList.SelectedItem is ContentRow row && !ReferenceEquals(VM.SelectedItem, row))
            VM.SelectedItem = row;
    }

    /// <summary>双击条目 → 在资源管理器里定位（文件选中、文件夹打开）。</summary>
    private void ContentList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (ContentList.SelectedItem is ContentRow row) VM.RevealItem(row);
    }

    private async void DeleteItem_Click(object sender, RoutedEventArgs e)
    {
        if (VM.SelectedItem is not { } row) return;
        var info = ContentAreas.Get(VM.CurrentArea);
        var where = VM.AreaDeletesToRecycle
            ? "它会被移到回收站，想反悔还能捞回来。"
            : "文件会被直接删掉，不能撤销（缺了可以重新下载）。";

        var dialog = new ContentDialog
        {
            Title = $"删除{info.ShortLabel}",
            Content = new TextBlock
            {
                Text = $"确定删除「{row.PlainTitle}」？\n\n{where}",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) VM.DeleteItem(row);
    }

    // ==================== 模组：联网核对 / 升级 ====================

    private void CheckMods_Click(object sender, RoutedEventArgs e)
        => VM.CheckModsCommand.Execute(null);

    private void UpdateSelected_Click(object sender, RoutedEventArgs e)
        => VM.UpdateSelectedCommand.Execute(null);

    private async void UpdateAll_Click(object sender, RoutedEventArgs e)
    {
        var updatable = VM.Items.Count(r => r.CanUpdate);
        if (updatable == 0) return;

        var dialog = new ContentDialog
        {
            Title = "全部升级",
            Content = new TextBlock
            {
                Text = $"要升级 {updatable} 个模组吗？\n\n" +
                       "· 新版会下载到同一个 mods 目录\n" +
                       "· 旧文件不会删掉，而是移到回收站（想回退随时捞回来）\n" +
                       "· 原来被禁用的模组，升级后仍然是禁用状态",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "开始升级",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            VM.UpdateAllCommand.Execute(null);
    }

    // ==================== 概览：个性化 ====================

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

    private async void Rename_Click(object sender, RoutedEventArgs e)
    {
        var input = await AskInput("重命名实例", "给这个实例起个新名字（存档目录会跟着改名）：", VM.Name);
        if (input == null) return;
        var error = VM.Rename(input);
        if (error.Length > 0) await ShowMessage("改名失败", error);
    }

    private async void EditDescription_Click(object sender, RoutedEventArgs e)
    {
        var input = await AskInput("编辑描述", "写两句话备注这个实例（留空 = 清除描述）：",
            VM.Instance.Description ?? "", multiline: true);
        if (input == null) return;
        VM.ApplyDescription(input);
    }

    // ==================== 高级管理 ====================

    /// <summary>导出启动脚本：选保存位置 → 走和真启动完全相同的参数组装，写成 .bat。</summary>
    private async void ExportScript_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Desktop,
                SuggestedFileName = "启动 " + VM.Name,
            };
            picker.FileTypeChoices.Add("批处理脚本", new List<string> { ".bat" });
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var file = await picker.PickSaveFileAsync();
            if (file == null) return;
            await VM.ExportScriptAsync(file.Path);
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "InstanceDetailPage.ExportScript_Click");
            await ShowMessage("导出启动脚本失败", ex.Message);
        }
    }

    private async void ResetSettings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "重置设置",
            Content = new TextBlock
            {
                Text = "把最大内存、窗口大小、额外 JVM 参数、Java 选择全部恢复成默认值？\n\n" +
                       "只动这个实例的设置，不删任何文件。",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "重置",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) VM.ResetSettings();
    }

    private async void DeleteInstance_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "删除实例",
            Content = new TextBlock
            {
                Text = $"要删除实例「{VM.Name}」吗？\n\n" +
                       "· 删除但保留目录：只从列表移除，存档 / 模组 / 配置原封不动\n" +
                       "· 连目录一起删除：整个游戏目录移到回收站（还能捞回来，但很麻烦）",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "删除但保留目录",
            SecondaryButtonText = "连目录一起删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary) VM.DeleteInstance(true);
        else if (result == ContentDialogResult.Secondary) VM.DeleteInstance(false);
    }

    // ==================== 弹框工具 ====================

    /// <summary>单行/多行文本输入框。取消返回 null，确定返回输入内容（可能是空串）。</summary>
    private async Task<string?> AskInput(string title, string message, string value, bool multiline = false)
    {
        var box = new TextBox
        {
            Text = value,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = multiline ? 96 : 0,
        };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.75 });
        panel.Children.Add(box);

        var dialog = new ContentDialog
        {
            Title = title,
            Content = panel,
            PrimaryButtonText = "确定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? box.Text : null;
    }

    private void OnDeleted()
    {
        if (Frame.CanGoBack) Frame.GoBack();
        else Frame.Navigate(typeof(InstancesPage));
    }

    private async void OnError(string message) => await ShowMessage("出错了", message);

    private async void OnInfo(string message) => await ShowMessage("提示", message);

    private async Task ShowMessage(string title, string message)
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
}
