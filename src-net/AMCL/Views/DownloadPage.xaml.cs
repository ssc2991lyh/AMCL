using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using AMCL.Core.ModLoaders;
using AMCL.Core.Mods;
using AMCL.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Storage.Pickers;
using Windows.System;

namespace AMCL.Views;

/// <summary>
/// 资源下载页。
/// 两条路径要分清：
/// · 本页只「导出安装器 jar」或「建新实例」，不往已有实例里装东西（那是实例详情页的「安装模组加载器」）。
/// · Fabric / Quilt 的安装器与 MC 版本无关，导出时同目录附一份命令行/图形界面说明。
/// </summary>
public sealed partial class DownloadPage : Page
{
    public DownloadPageViewModel VM { get; }

    /// <summary>
    /// 左栏分类图标（XAML 里 <c>{x:Bind CategoryIcon('forge')}</c> 函数绑定）。
    /// 内嵌 PNG，见 <see cref="Helpers.AssetImages"/>；LiteLoader 没有素材，仍用字体图标。
    /// </summary>
    public Microsoft.UI.Xaml.Media.ImageSource? CategoryIcon(string id)
        => Helpers.AssetImages.Category(id);

    public DownloadPage()
    {
        VM = new DownloadPageViewModel(App.Services, App.InstancesVM);
        InitializeComponent();
        Helpers.DebugLog.Write("页面加载: DownloadPage");

        VM.ErrorRaised += OnError;
        VM.InfoRaised += OnInfo;
        // 下载前弹「装到哪个实例」+ 依赖确认（哥哥 2026-12-13：默认版本隔离，
        // 资源要装进实例自己的目录；装模组要查依赖并询问一起装还是只装）
        VM.PickTargetAsync = PickTargetAsync;
        VM.PickDependenciesAsync = PickDependenciesAsync;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>下载前选去向：列全部实例（默认版本隔离目录）+「仅下载不安装」。取消返回 null。</summary>
    private async Task<DownloadTarget?> PickTargetAsync()
    {
        var combo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxDropDownHeight = 320,
            ItemsSource = VM.Targets,
            DisplayMemberPath = "Label",
            SelectedItem = VM.SelectedTarget,
        };

        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = "选哪个实例，模组 / 资源包 / 光影就装进哪个实例自己的目录（版本隔离）。\n"
                 + "选「仅下载」则落到 AMCL\\downloads 公共文件夹。",
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(combo);

        var dialog = new ContentDialog
        {
            Title = "安装到哪个实例？",
            Content = panel,
            PrimaryButtonText = "下载",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        return combo.SelectedItem as DownloadTarget;
    }

    /// <summary>依赖确认：一起安装（true）/ 只装这一个（false）/ 取消（null）。</summary>
    private async Task<bool?> PickDependenciesAsync(string mainTitle, IReadOnlyList<string> deps)
    {
        var list = new StackPanel { Spacing = 4 };
        foreach (var d in deps)
            list.Children.Add(new TextBlock { Text = "· " + d, TextWrapping = TextWrapping.Wrap });

        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = $"「{mainTitle}」需要以下前置模组才能运行：",
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(list);

        var dialog = new ContentDialog
        {
            Title = "需要依赖模组",
            Content = panel,
            PrimaryButtonText = "一起安装",
            SecondaryButtonText = "只装这一个",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        var r = await dialog.ShowAsync();
        return r switch
        {
            ContentDialogResult.Primary => true,
            ContentDialogResult.Secondary => false,
            _ => null,
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 实例可能在别处新建/删除过，进页面时对齐一次下载去向
        VM.ReloadTargets();

        // 「创建实例」真正跑的下载在单例 InstancesVM 上：
        // 它抛的错误/提示原先只有实例管理页订阅，本页点了按钮会「毫无反应」——必须接过来。
        App.InstancesVM.ErrorRaised += OnError;
        App.InstancesVM.InfoRaised += OnInfo;
        App.InstancesVM.JavaMissing += OnJavaMissing;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        VM.ErrorRaised -= OnError;
        VM.InfoRaised -= OnInfo;
        App.InstancesVM.ErrorRaised -= OnError;
        App.InstancesVM.InfoRaised -= OnInfo;
        App.InstancesVM.JavaMissing -= OnJavaMissing;
    }

    private async void OnJavaMissing(int requiredMajor)
        => await ShowMessage($"需要 Java {requiredMajor}", Core.JavaDetector.InstallGuideText(requiredMajor));

    // ---------- 左栏分类 ----------

    private void CommunityList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CommunityList.SelectedItem is not ListViewItem item) return;
        // 三个列表共用一个「当前分类」：选这边就把另外两个清掉（原版和加载器是分开的两个列表）
        ClearSelection(InstallerList, CommunityList);
        ClearSelection(LoaderList, CommunityList);
        if (item.Tag is string id) VM?.SelectCategory(id);
    }

    private void InstallerList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListView list || list.SelectedItem is not ListViewItem item) return;
        // 原版 / 导出加载器是两个 ListView，单选互斥得手动维护，
        // 否则选中 Forge 之后「Minecraft」那行还会亮着，看起来像同时选了两个分类。
        // ⚠️ 必须空安全：XAML 里 vanilla 那项带 IsSelected="True"，这个事件在页面
        //    构造期间就会触发一次，此时排在后面的 LoaderList 还没被赋值（2026-12-12 踩过）。
        ClearSelection(CommunityList, list);
        ClearSelection(ReferenceEquals(list, InstallerList) ? LoaderList : InstallerList, list);
        if (item.Tag is string id) VM?.SelectCategory(id);
    }

    /// <summary>把「别的列表」的选中项清掉；目标为空（还没构造出来）或就是自己时直接跳过。</summary>
    private static void ClearSelection(ListView? target, ListView? except)
    {
        if (target == null || ReferenceEquals(target, except)) return;
        if (target.SelectedItem != null) target.SelectedItem = null;
    }

    // ---------- 工具栏 ----------

    private void VanillaFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => VM.SetVanillaFilter(VanillaFilterCombo.SelectedItem as ComboOption);

    private void GameVersion_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var combo = sender as ComboBox;
        if (combo?.SelectedItem is not string version) return;
        if (VM.SelectedGameVersion == version) return;
        VM.SelectedGameVersion = version;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await VM.RefreshAsync();

    /// <summary>主操作：原版 = 建实例；加载器 = 导出安装器 jar。</summary>
    private async void PrimaryAction_Click(object sender, RoutedEventArgs e)
    {
        Helpers.DebugLog.Write($"DownloadPage: 主操作 click category={VM.CategoryId} " +
                               $"selected={(VM.SelectedVersion?.Version ?? "null")}");
        try
        {
            if (VM.IsVanilla)
            {
                // 原版不再「就地建实例」——统一进版本安装页，那里可以顺带选好模组加载器
                if (!OpenInstallPage())
                    await ShowMessage("还没选版本", "先在列表里点一个 Minecraft 版本，再点「安装这个版本」。");
                return;
            }
            await ExportSelectedAsync();
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write($"DownloadPage: 主操作异常 {ex.GetType().Name}: {ex.Message}");
            await ShowMessage("操作失败", ex.Message);
        }
    }

    private void VersionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (VersionList.SelectedItem is LoaderVersionInfo info && !ReferenceEquals(VM.SelectedVersion, info))
            VM.SelectedVersion = info;
    }

    /// <summary>原版列表双击 = 直接进版本安装页（和点主按钮等价）。</summary>
    private void VersionList_DoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
        => OpenInstallPage();

    /// <summary>进版本安装页：把当前选中的 MC 版本带过去。</summary>
    private bool OpenInstallPage()
    {
        if (VM.SelectedVersion is not { } ver) return false;
        VersionInstallPage.PendingVersionId = ver.Version;
        App.MainWindow?.NavigateTo("versioninstall");
        return true;
    }

    private async System.Threading.Tasks.Task ExportSelectedAsync()
    {
        if (VM.SelectedVersion is not { } info)
        {
            await ShowMessage("还没选版本", "先在列表里点一个版本，再点「导出安装 Jar」。");
            return;
        }
        if (!info.CanExport)
        {
            await ShowMessage("无法导出", "这个条目没有可用的安装器 jar。");
            return;
        }

        var fileName = info.FileName ?? "loader-installer.jar";
        string? path = null;

        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.Downloads,
                SuggestedFileName = fileName,
            };
            picker.FileTypeChoices.Add("安装器 jar", new List<string> { ".jar" });

            // unpackaged 应用必须给 picker 挂窗口句柄，否则 COM 直接抛
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var file = await picker.PickSaveFileAsync();
            if (file == null) return; // 用户取消
            path = file.Path;
            Helpers.DebugLog.Write($"DownloadPage: 导出目标 {path}");
        }
        catch (Exception ex)
        {
            // 保存对话框在某些环境（无交互桌面 / COM 未注册）会直接抛：
            // 不让它变成「点了没反应」，退回自动存到数据目录的 downloads。
            Helpers.DebugLog.Write($"DownloadPage: 保存对话框失败 {ex.GetType().Name}: {ex.Message}，改用默认目录");
            path = Path.Combine(App.Services.BaseDir, "downloads", fileName);
        }

        if (path is null) return;
        await VM.ExportAsync(info, path);
    }

    // ---------- 社区资源 ----------

    private void Filter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TypeCombo == null || LoaderCombo == null || SortCombo == null) return;
        VM.SetCommunityFilters(
            TypeCombo.SelectedItem as ComboOption,
            LoaderCombo.SelectedItem as ComboOption,
            SortCombo.SelectedItem as ComboOption);
    }

    private void Target_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TargetCombo.SelectedItem is DownloadTarget t) VM.SelectedTarget = t;
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
        => await VM.SearchCommand.ExecuteAsync(null);

    private async void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        await VM.SearchCommand.ExecuteAsync(null);
    }

    private async void DownloadHit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string projectId }) return;
        var hit = VM.Results.FirstOrDefault(h => h.ProjectId == projectId);
        if (hit == null) return;
        await VM.DownloadHitAsync(hit);
    }

    // ---------- 官网 ----------

    private async void OpenWebsite_Click(object sender, RoutedEventArgs e)
    {
        var url = VM.WebsiteUrl;
        if (string.IsNullOrEmpty(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            await ShowMessage("打开失败", ex.Message);
        }
    }

    // ---------- 消息 ----------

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
                MaxHeight = 380,
            },
            CloseButtonText = "知道了",
            XamlRoot = XamlRoot,
        };
        await dialog.ShowAsync();
    }

    // picker 挂窗口句柄走 WinRT.Interop.InitializeWithWindow（老式 COM 强转在 CsWinRT 下必抛）
}
