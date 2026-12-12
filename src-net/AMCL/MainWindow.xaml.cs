using System.Linq;
using AMCL.Views;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics;

namespace AMCL;

/// <summary>主窗口：图标折叠导航（NavigationView LeftCompact）+ Frame 内容区。</summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        // 窗口图标：单文件发布后 exe 旁边没有 Assets 目录，相对路径 SetIcon 必然失败
        // → 左上角只剩一个空白小方块。改成把 ico 内嵌进程序集，运行期释放到 exe 同级再用绝对路径设置。
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "AppIcon.ico");
            if (!File.Exists(iconPath))
            {
                using var res = typeof(App).Assembly.GetManifestResourceStream("AMCL.Assets.AppIcon.ico");
                if (res != null)
                {
                    using var fs = File.Create(iconPath);
                    res.CopyTo(fs);
                }
            }
            if (File.Exists(iconPath)) AppWindow.SetIcon(iconPath);
            else Helpers.DebugLog.Write("MainWindow: 找不到 AppIcon.ico，窗口图标保持默认");
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "MainWindow.SetIcon");
        }

        // 供 FileOpenPicker 等关联窗口句柄
        App.MainWindow = this;

        // 1200×760 起步，最小 900×600——太窄时图标栏会把内容挤扁
        AppWindow.Resize(new SizeInt32(1200, 760));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 900;
            presenter.PreferredMinimumHeight = 600;
        }

        // 开机落地主页
        Helpers.DebugLog.Write("MainWindow: 启动，落地主页");
        ContentFrame.Navigate(typeof(HomePage));

        // 自检钩子：AMCL.exe --selftest-picker
        // 只验证三种 picker 能不能挂上窗口句柄（这一步在 CsWinRT 下最容易抛
        // InvalidCastException），不真的弹对话框——GUI 没法在沙箱里点。
        if (Environment.GetCommandLineArgs()
            .Any(a => a.Equals("--selftest-picker", StringComparison.OrdinalIgnoreCase)))
        {
            ContentFrame.Loaded += (_, _) =>
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                try
                {
                    var folder = new Windows.Storage.Pickers.FolderPicker();
                    folder.FileTypeFilter.Add("*");
                    WinRT.Interop.InitializeWithWindow.Initialize(folder, hwnd);
                    Helpers.DebugLog.Write("picker 自检: FolderPicker OK");

                    var open = new Windows.Storage.Pickers.FileOpenPicker();
                    open.FileTypeFilter.Add(".png");
                    WinRT.Interop.InitializeWithWindow.Initialize(open, hwnd);
                    Helpers.DebugLog.Write("picker 自检: FileOpenPicker OK");

                    var save = new Windows.Storage.Pickers.FileSavePicker();
                    save.FileTypeChoices.Add("安装器 jar",
                        new System.Collections.Generic.List<string> { ".jar" });
                    WinRT.Interop.InitializeWithWindow.Initialize(save, hwnd);
                    Helpers.DebugLog.Write("picker 自检: FileSavePicker OK");
                }
                catch (Exception ex)
                {
                    Helpers.DebugLog.Write($"picker 自检失败: {ex}");
                }
            };
        }

        // 自检钩子：AMCL.exe --page=accounts 直接落地指定页。
        // 存在的意义：GUI 没法在沙箱/CI 里点，只能靠这个参数 + 日志确认每个页面
        // 的 XAML 能真实加载、构造函数不抛（XAML 编译通过 ≠ 运行期能装配）。
        // ⚠️ 必须等 Frame 首次 Loaded 之后再跳：NavigationView 初始选中「主页」
        // 会在构造后触发一次 SelectionChanged，在 ctor 里直接 Navigate 会被它盖回去。
        var pageArg = Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--page=", StringComparison.OrdinalIgnoreCase));
        if (pageArg != null)
        {
            var tag = pageArg["--page=".Length..];
            ContentFrame.Loaded += (_, _) =>
            {
                Helpers.DebugLog.Write($"启动参数指定页面: {tag}");
                // detail:<实例名> 是二级页（实例详情），不在导航栏里，单独走一条。
                // 还支持 detail:<实例名>:<内容区>（mods / saves / screenshots …），
                // 直接落到左侧二级导航的对应页——自检截图要用（GUI 里点不了）。
                if (tag.StartsWith("detail:", StringComparison.OrdinalIgnoreCase))
                {
                    var rest = tag["detail:".Length..];
                    var parts = rest.Split(':', 2); // 实例名不可能含 ':'（Windows 目录名限制）
                    InstanceDetailPage.PendingInstanceName = parts[0];
                    InstanceDetailPage.PendingSectionSlug = parts.Length > 1 ? parts[1] : null;
                    ContentFrame.Navigate(typeof(InstanceDetailPage));
                    return;
                }
                NavigateTo(tag);
            };
        }
    }

    /// <summary>
    /// 供页面做二级导航（如实例详情页）。
    /// ⚠️ 别叫 Content：会遮蔽 Window.Content，XAML 编译器 Pass2 收集页面类型时
    /// 会在「Content 到底返回 UIElement 还是 Frame」上直接崩掉（WMC9999
    /// 「System.Xaml.XamlType 无法转成 DirectUIXamlType」，2026-10-24 实测）。
    /// </summary>
    public Frame RootFrame => ContentFrame;

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem item) Navigate(item.Tag as string);
    }

    /// <summary>按 Tag 切页。未知 Tag 一律落实例页（新增标签忘了加分支时会掉这儿，好排查）。</summary>
    private void Navigate(string? tag)
    {
        var type = tag switch
        {
            "home" => typeof(HomePage),
            "accounts" => typeof(AccountsPage),
            "java" => typeof(JavaPage),
            "settings" => typeof(SettingsPage),
            "download" => typeof(DownloadPage),
            // 二级页：从版本列表点进来，一次选好加载器再安装（导航栏没有对应项）
            "versioninstall" => typeof(VersionInstallPage),
            // 二级页：实例文件夹管理（实例管理页的「>」进来）
            "gameroots" => typeof(GameFoldersPage),
            _ => typeof(InstancesPage),
        };

        if (ContentFrame.CurrentSourcePageType == type)
        {
            // 同一页再点一次：当前在二级页（实例详情）就退回列表，否则什么也不做
            if (ContentFrame.CanGoBack) ContentFrame.GoBack();
            return;
        }

        // 从二级页（实例详情 / 文件夹管理）回到实例列表：用后退而不是再压一页，避免导航栈越堆越深
        if (type == typeof(InstancesPage)
            && ContentFrame.CurrentSourcePageType is { } cur
            && (cur == typeof(InstanceDetailPage) || cur == typeof(GameFoldersPage))
            && ContentFrame.CanGoBack)
        {
            ContentFrame.GoBack();
            return;
        }

        ContentFrame.Navigate(type, null, new SuppressNavigationTransitionInfo());
        // 导航链路的唯一 ground truth：GUI 没法在沙箱里点，出问题只能靠这行日志复原
        Helpers.DebugLog.Write($"导航 -> {type.Name} (tag={tag ?? "null"})");
    }

    /// <summary>
    /// 供其他页跳转导航（如主页账号卡片 → 账户管理）。
    /// 已在目标页时直接调用 Navigate，保证二级页能正确弹回。
    /// </summary>
    public void NavigateTo(string tag)
    {
        foreach (var item in Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>())
        {
            if ((item.Tag as string) != tag) continue;
            if (ReferenceEquals(Nav.SelectedItem, item)) Navigate(tag);
            else Nav.SelectedItem = item; // 触发 SelectionChanged → Navigate
            return;
        }
        Navigate(tag);
    }
}
