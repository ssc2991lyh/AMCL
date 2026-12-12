using System;
using System.Linq;
using AMCL.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace AMCL.Views;

/// <summary>实例管理页：Java / Bedrock 分页。</summary>
public sealed partial class InstancesPage : Page
{
    public InstancesViewModel VM => App.InstancesVM;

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

    /// <summary>在资源管理器里打开当前实例文件夹。</summary>
    private async void OpenGameRoot_Click(object sender, RoutedEventArgs e)
    {
        var dir = App.Services.BaseDir;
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
            await ShowMessage("打开失败", ex.Message, "知道了");
        }
    }

    /// <summary>
    /// 换一个实例文件夹（其实就是换数据根：versions / assets / instances.json 都跟着走）。
    /// ⚠️ CoreServices 的各个组件都在构造时吃死了 BaseDir，运行期换会一半新一半旧，
    /// 所以这里只记路径、提示重启，并提供「立即重启」。
    /// </summary>
    private async void ChooseGameRoot_Click(object sender, RoutedEventArgs e)
    {
        string? picked;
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
            // 玩家嘴里的「Minecraft 文件夹」通常是外层（D:\Minecraft，里面有 .minecraft 和 PCL2.exe），
            // 真正的 versions/libraries/assets 在 .minecraft 里。选到外层就自动下沉一层。
            picked = folder is null ? null : Core.GameRoot.Normalize(folder.Path);
        }
        catch (Exception ex)
        {
            await ShowMessage("选择失败", ex.Message, "知道了");
            return;
        }

        if (string.IsNullOrEmpty(picked)) return; // 用户取消
        if (string.Equals(picked!.TrimEnd('\\'), App.Services.BaseDir.TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase))
            return; // 选的还是原来那个

        Core.GameRoot.Remember(picked);
        Helpers.DebugLog.Write($"实例文件夹切换: {App.Services.BaseDir} -> {picked}");

        var dialog = new ContentDialog
        {
            Title = "实例文件夹已切换",
            Content = new TextBlock
            {
                Text = $"新文件夹：\n{picked}\n\n重启 AMCL 后生效。" +
                       "\n（当前窗口里的列表还是旧文件夹的内容，重启会把新文件夹里的实例读出来。）" +
                       "\n\n账号、设置、Java 列表不受影响，它们固定存在 %APPDATA%\\AMCL。",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "立即重启",
            CloseButtonText = "稍后",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) RestartApp();
    }

    private static void RestartApp()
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
        catch
        {
            // 拉不起来就只关自己，用户手动再开
        }
        Microsoft.UI.Xaml.Application.Current.Exit();
    }

    // picker 挂窗口句柄走 WinRT.Interop.InitializeWithWindow（老式 COM 强转在 CsWinRT 下必抛）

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
    private void NewInstance_Click(object sender, RoutedEventArgs e)
        => App.MainWindow?.NavigateTo("download");

    private async void LaunchInstance_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item)
        {
            await VM.LaunchCommand.ExecuteAsync(item);
        }
    }

    /// <summary>
    /// 「更多」菜单：Flyout 在 code-behind 现造。
    /// ⚠️ 把 MenuFlyout / MenuFlyoutItem 写进 ListView 的 DataTemplate 会让 XAML 编译器
    /// 内部崩掉（WMC9999「无法把 System.Xaml.XamlType 转成 DirectUIXamlType」，2026-10-24 实测）。
    /// </summary>
    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement button || ItemOf(sender) is not { } item) return;

        var flyout = new MenuFlyout();

        var openGame = new MenuFlyoutItem { Text = "打开存档目录" };
        openGame.Click += (_, _) => VM.OpenGameDirCommand.Execute(item);

        var openMods = new MenuFlyoutItem { Text = "打开模组目录", IsEnabled = item.IsModded };
        openMods.Click += (_, _) => VM.OpenModsDirCommand.Execute(item);

        var delete = new MenuFlyoutItem { Text = "删除实例…" };
        delete.Click += async (_, _) => await ConfirmDeleteAsync(item);

        var changeIcon = new MenuFlyoutItem { Text = "更换图标…" };
        changeIcon.Click += async (_, _) => await ChangeIconAsync(item);

        var resetIcon = new MenuFlyoutItem
        {
            Text = "恢复默认图标",
            IsEnabled = !string.IsNullOrEmpty(item.Model.IconPath),
        };
        resetIcon.Click += (_, _) => ResetIcon(item);

        flyout.Items.Add(openGame);
        flyout.Items.Add(openMods);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(changeIcon);
        flyout.Items.Add(resetIcon);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(delete);
        flyout.ShowAt(button);
    }

    /// <summary>
    /// 换实例图标：弹选择器（预设方块 / Modrinth 在线 / 本地文件）→ 复制进
    /// %APPDATA%\AMCL\icons\&lt;实例Id&gt;.ext → 记进实例。
    /// 复制而不是引用原路径，避免用户挪动/删掉原图后卡片变成空白。
    /// </summary>
    private async System.Threading.Tasks.Task ChangeIconAsync(InstanceItemViewModel item)
    {
        try
        {
            var dialog = new IconPickerDialog(item.Name) { XamlRoot = XamlRoot };
            await dialog.ShowAsync();
            if (string.IsNullOrEmpty(dialog.PickedPath)) return; // 取消

            var saved = Helpers.InstanceIconStore.Install(item.Model.Id, dialog.PickedPath);
            if (saved == null)
            {
                await ShowMessage("换图标失败", "这个图片没法用（支持 png / jpg / bmp / gif）。", "知道了");
                return;
            }

            UpdateInstance(item, i => i.IconPath = saved);
            VM.RefreshInstances();
        }
        catch (Exception ex)
        {
            await ShowMessage("换图标失败", ex.Message, "知道了");
        }
    }

    private void ResetIcon(InstanceItemViewModel item)
    {
        Helpers.InstanceIconStore.Remove(item.Model.Id);
        UpdateInstance(item, i => i.IconPath = null);
        VM.RefreshInstances();
    }

    /// <summary>
    /// 改实例记录里的单个字段：读盘 → 改 → 写盘。
    /// ⚠️ 别拿内存里的整表回写，会把别的页面刚做的增删覆盖掉（instances.json 的老教训）。
    /// </summary>
    private static void UpdateInstance(InstanceItemViewModel item, Action<Core.GameInstance> change)
    {
        var dir = App.Services.BaseDir;
        var all = Core.InstanceStore.Load(dir);
        var target = all.FirstOrDefault(i => !string.IsNullOrEmpty(item.Model.Id) && i.Id == item.Model.Id)
                     ?? all.FirstOrDefault(i => i.Name == item.Name);
        if (target == null) return;
        change(target);
        Core.InstanceStore.Save(dir, all);
    }

    private async System.Threading.Tasks.Task ConfirmDeleteAsync(InstanceItemViewModel item)
    {
        var dialog = new ContentDialog
        {
            Title = "删除实例",
            Content = new TextBlock
            {
                Text = $"删除实例「{item.Name}」？\n只会把它从启动器列表里去掉，游戏目录和存档原样保留。" +
                       "\n想连存档一起删，请进实例详情页操作。",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            VM.DeleteCommand.Execute(item);
    }

    private async void OnJavaMissing(int requiredMajor)
    {
        await ShowMessage($"需要 Java {requiredMajor}",
            Core.JavaDetector.InstallGuideText(requiredMajor), "知道了");
    }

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
