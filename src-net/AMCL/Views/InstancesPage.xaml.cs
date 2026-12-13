using System;
using System.Linq;
using AMCL.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace AMCL.Views;

/// <summary>实例管理页：Java / Bedrock 分页。</summary>
public sealed partial class InstancesPage : Page
{
    public InstancesViewModel VM => App.InstancesVM;

    /// <summary>重铺下拉框时挡住 SelectionChanged，防止「设置 ItemsSource → 选中项被打回 null → 又触发切换」。</summary>
    private bool _syncingRootCombo;

    public InstancesPage()
    {
        InitializeComponent();
        Helpers.DebugLog.Write("页面加载: InstancesPage");
        VM.JavaMissing += OnJavaMissing;
        VM.ErrorRaised += OnError;
        VM.InfoRaised += OnInfo;
        App.LoginVM.LoginSucceeded += VM.RefreshAccount;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // Frame 默认不缓存页面，不退订会在单例 VM 上累积订阅（弹窗叠弹窗）
        VM.JavaMissing -= OnJavaMissing;
        VM.ErrorRaised -= OnError;
        VM.InfoRaised -= OnInfo;
        App.LoginVM.LoginSucceeded -= VM.RefreshAccount;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 别的页面（版本安装 / 实例详情）可能增删过实例：进页面一律以磁盘为准重读
        VM.RefreshInstances();
        ReloadRootCombo();
        await VM.LoadManifestCommand.ExecuteAsync(null);
        RestoreSelection();
    }

    /// <summary>点亮主页启动栏当前选中的实例（视觉对齐）。</summary>
    private void RestoreSelection()
    {
        var selId = App.Services.Settings.SelectedInstanceId;
        if (string.IsNullOrEmpty(selId)) return;
        var item = VM.JavaInstances.FirstOrDefault(i => i.Model.Id == selId);
        if (item != null) JavaList.SelectedItem = item;
    }

    /// <summary>点选实例 → 同步为「主页启动栏目标」。</summary>
    private void JavaList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (JavaList.SelectedItem is InstanceItemViewModel item)
        {
            App.Services.Settings.SelectedInstanceId = item.Model.Id;
            App.Services.SaveSettings();
        }
    }

    /// <summary>「>」角标：进实例文件夹管理页（2026-12-13 哥哥标注不要按钮外壳，改成裸箭头 + Tapped）。</summary>
    private void ManageGameFolders_Tapped(object sender, TappedRoutedEventArgs e)
        => App.MainWindow?.RootFrame.Navigate(typeof(GameFoldersPage));

    /// <summary>
    /// 重铺下拉框。约定：
    /// 第一项＝默认目录，其后按添加顺序，最后一项＝「＋ 添加文件夹…」。
    /// ⚠️ 重铺过程中会把 SelectedItem 打回 null 再选回来，会触发 SelectionChanged，
    /// 全靠 <see cref="_syncingRootCombo"/> 挡住，否则会自己弹自己在递归里打转。
    /// </summary>
    private void ReloadRootCombo()
    {
        _syncingRootCombo = true;
        try
        {
            // 热切换后记档与本进程在用的永远是同一个（无需重启），所以「使用中」=「已选中」
            var active = Core.GameRoot.Resolve();
            var running = App.Services.BaseDir;
            var options = new System.Collections.Generic.List<GameFolderOption>();
            foreach (var p in Core.GameRoot.List())
                options.Add(GameFolderOption.ForRoot(p, Core.GameRoot.Default, active, running));
            options.Add(GameFolderOption.AddRow());

            RootCombo.ItemsSource = options;
            RootCombo.SelectedItem = options.FirstOrDefault(o => o.IsActive) ?? options[0];
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "InstancesPage.ReloadRootCombo");
        }
        finally
        {
            _syncingRootCombo = false;
        }
    }

    /// <summary>
    /// 下拉框选中：
    /// ①「添加文件夹…」→ 退回原选中项再弹选择框；
    /// ② 已在用的那个 → 忽略（切到自己没有意义）；
    /// ③ 其他 → 切根，提示重启（CoreServices 构造时就吃死了 BaseDir，运行期换会一半新一半旧）。
    /// </summary>
    private async void RootCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingRootCombo) return;
        if (RootCombo.SelectedItem is not GameFolderOption opt) return;

        if (opt.IsAdd)
        {
            // 先把选中态还原，否则下拉框会一直显示「添加文件夹…」，看着像已经是当前目录
            ReloadRootCombo();
            var picked = await Helpers.GameFolderActions.PickAsync();
            if (string.IsNullOrEmpty(picked)) return;

            var added = Core.GameRoot.Add(picked);
            ReloadRootCombo();
            if (added)
            {
                await ShowMessage("已加入列表",
                    $"「{picked}」已经加进实例文件夹列表。\n\n" +
                    "在下拉框里选中它就能切过去（立即生效，不用重启）。\n" +
                    "点右边的「>」可以进管理页查看、打开或移除。",
                    "知道了");
            }
            return;
        }

        if (opt.IsActive) return;

        // 热切换（哥哥 2026-12-13：切换文件夹是简单操作，不该重启）
        var changed = await Helpers.GameFolderActions.SwitchAsync(XamlRoot, opt.Path);
        ReloadRootCombo();
        if (changed) VM.RefreshInstances();
    }

    /// <summary>
    /// 从触发控件反查列表项。卡片里的按钮与菜单项用 Tag 绑实例名
    /// （MenuFlyout 弹出后的 DataContext 不可靠），其他情况回退 DataContext。
    /// </summary>
    private InstanceItemViewModel? ItemOf(object sender)
    {
        if (sender is FrameworkElement { Tag: string name })
            return VM.JavaInstances.FirstOrDefault(i => i.Name == name);
        return (sender as FrameworkElement)?.DataContext as InstanceItemViewModel;
    }

    /// <summary>点卡片 → 进单实例管理页。</summary>
    private void JavaList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not InstanceItemViewModel item) return;
        InstanceDetailPage.PendingInstanceName = item.Name;
        App.MainWindow?.RootFrame.Navigate(typeof(InstanceDetailPage));
    }

    private void OpenJavaPage_Click(object sender, RoutedEventArgs e)
        => App.MainWindow?.NavigateTo("java");

    /// <summary>
    /// 「新建实例」跳资源下载页（原版分类）——版本选择、加载器导出都在那边，
    /// 这里再放一个版本下拉框等于两份逻辑，容易走岔。
    /// </summary>
    /// <summary>
    /// 导入梦鱼（DreamingFish）服务器整合包部署包：
    /// 识别 → 验签 → 解压到 versions\&lt;版本id&gt; → 取回版本 JSON 与客户端 jar → 注册实例。
    /// 其余托管文件由玩家端在首次启动时自己还原（2026-12-13 哥哥确认的路线）。
    /// </summary>
    private async void ImportServerPack_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Desktop,
        };
        picker.FileTypeFilter.Add(".zip");
        WinRT.Interop.InitializeWithWindow.Initialize(
            picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        var file = await picker.PickSingleFileAsync();
        if (file == null) return;

        var (pack, message) = Core.ServerPack.PackImporter.Preview(file.Path);
        if (pack == null)
        {
            await ShowMessage("无法导入", message, "知道了");
            return;
        }

        var confirm = new ContentDialog
        {
            Title = "导入服务器整合包",
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = $"项目：{pack.Binding.ProjectId}\n"
                     + $"版本：{pack.Manifest.DisplayVersion}（{pack.Manifest.ReleaseId}）\n"
                     + $"更新地址：{pack.Binding.BaseUrl}\n"
                     + $"托管文件：{pack.ManagedFiles.Count} 个 / {pack.ManagedBytes / 1048576.0:F0} MB"
                     + $"（已跳过 {pack.DefaultOptionalSkipped} 个非默认可选内容）\n\n"
                     + "签名校验已通过。导入会解压部署包并下载版本 JSON 与客户端 jar；"
                     + "其余模组与配置在首次启动时由玩家端自动补齐。",
            },
            PrimaryButtonText = "导入",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

        var progressDialog = new ContentDialog
        {
            Title = "正在导入…",
            Content = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new ProgressBar { IsIndeterminate = true, Width = 360 },
                    new TextBlock { Text = "准备中", TextWrapping = TextWrapping.Wrap, Opacity = 0.7 },
                },
            },
            XamlRoot = XamlRoot,
        };
        var progressText = (TextBlock)((StackPanel)progressDialog.Content).Children[1];
        var progress = new Progress<string>(text => progressText.Text = text);
        _ = progressDialog.ShowAsync();

        Core.ServerPack.PackImportResult result;
        try
        {
            result = await Core.ServerPack.PackImporter.ImportAsync(
                App.Services, file.Path, progress, CancellationToken.None);
        }
        finally
        {
            progressDialog.Hide();
        }

        if (result.Ok)
        {
            VM.RefreshInstances();
            await ShowMessage("导入完成", result.Message, "知道了");
        }
        else
        {
            await ShowMessage("导入失败", result.Message, "知道了");
        }
    }

    private void NewInstance_Click(object sender, RoutedEventArgs e)
        => App.MainWindow?.NavigateTo("download");

    private async void LaunchInstance_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item)
        {
            await VM.LaunchCommand.ExecuteAsync(item);
        }
    }

    /// <summary>「>」进单实例管理页（原「…」菜单里的功能都搬过去了）。</summary>
    private void OpenDetail_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        InstanceDetailPage.PendingInstanceName = item.Name;
        App.MainWindow?.RootFrame.Navigate(typeof(InstanceDetailPage));
    }

    private async void OnJavaMissing(int requiredMajor)
        => await Helpers.JavaDownloadPrompt.ShowAsync(XamlRoot, requiredMajor);

    private async void OnError(string message)
    {
        await ShowMessage("出错了", message, "知道了");
    }

    private async void OnInfo(string message)
    {
        await ShowMessage("提示", message, "知道了");
    }

    private async System.Threading.Tasks.Task ShowMessage(string title, string message, string closeText)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new ScrollViewer
            {
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                MaxHeight = 400,
            },
            CloseButtonText = closeText,
            XamlRoot = XamlRoot,
        };
        await dialog.ShowAsync();
    }
}
