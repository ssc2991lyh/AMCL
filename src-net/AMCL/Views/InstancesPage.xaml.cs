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

    /// <summary>在资源管理器里打开当前实例文件夹。</summary>
    private void OpenGameRoot_Click(object sender, RoutedEventArgs e)
        => Helpers.GameFolderActions.OpenInExplorer(App.Services.BaseDir);

    /// <summary>「>」角标：进实例文件夹管理页。</summary>
    private void ManageGameFolders_Click(object sender, RoutedEventArgs e)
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
            // 已选中 = 记档里的那个（切完立刻变），使用中 = 本进程真正在用的（重启才变）
            var active = Core.GameRoot.Resolve();
            var running = App.Services.BaseDir;
            var options = new System.Collections.Generic.List<GameFolderOption>();
            foreach (var p in Core.GameRoot.List())
                options.Add(GameFolderOption.ForRoot(p, Core.GameRoot.Default, active, running));
            options.Add(GameFolderOption.AddRow());

            RootCombo.ItemsSource = options;
            RootCombo.SelectedItem = options.FirstOrDefault(o => o.IsActive) ?? options[0];

            // 切过还没重启：在标题旁点一句，避免用户以为切换失效
            SwitchedHint.Visibility = Core.GameRoot.Same(active, running)
                ? Visibility.Collapsed
                : Visibility.Visible;
            SwitchedHint.Text = $"已切到「{active}」，重启后生效";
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
                    "在下拉框里选中它就能切过去（切换需要重启 AMCL 才生效）。\n" +
                    "点右边的「>」可以进管理页查看、打开或移除。",
                    "知道了");
            }
            return;
        }

        if (opt.IsActive) return;
        await Helpers.GameFolderActions.SwitchAsync(XamlRoot, opt.Path);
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
