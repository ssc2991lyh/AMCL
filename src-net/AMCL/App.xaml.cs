using AMCL.Core;
using AMCL.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AMCL;

/// <summary>
/// 应用入口：装配 Core 服务与 ViewModel 单例。
/// 数据目录默认 %APPDATA%\AMCL；用户在实例管理页选过别的文件夹则由 <see cref="GameRoot"/> 解析。
/// </summary>
public partial class App : Application
{
    /// <summary>Core 服务（账号/版本/下载/启动/设置）。</summary>
    public static CoreServices Services { get; } = new(GameRoot.Resolve());

    public static InstancesViewModel InstancesVM { get; } = new(Services);

    public static SettingsViewModel SettingsVM { get; } = new(Services);

    /// <summary>主页 VM（背景/账号卡片/启动栏）。</summary>
    public static HomeViewModel HomeVM { get; } = new(Services);

    /// <summary>登录对话框 VM（离线/Littleskin/正版预留）。</summary>
    public static LoginViewModel LoginVM { get; } = new(Services);

    /// <summary>启动进度遮罩（主窗口级别，任何页面启动游戏都走它）。</summary>
    public static LaunchProgressViewModel LaunchVM { get; } = new();

    /// <summary>主窗口引用（供 FileOpenPicker 关联句柄）。</summary>
    public static MainWindow? MainWindow { get; set; }

    public App()
    {
        // 兜底现场：GUI 崩了没法断点，只能靠日志复原。
        // 2026-11-16 启动即崩（Microsoft.UI.Xaml.dll / 0xc000027b）就是靠这两行抓到具体异常的。
        UnhandledException += (_, e) =>
            Helpers.DebugLog.Write($"UnhandledException: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Helpers.DebugLog.Write($"AppDomain UnhandledException: {e.ExceptionObject}");

        InitializeComponent();
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        MainWindow = new MainWindow();
        MainWindow.Activate();
    }
}
