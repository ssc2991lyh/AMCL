using System.Collections.ObjectModel;
using AMCL.Core;
using AMCL.Core.Auth;
using AMCL.Helpers;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AMCL.ViewModels;

/// <summary>设置页 VM：Java 检测 / 镜像探测 / 默认内存 / 启动行为 / 背景图 / 外置登录 / 关于。</summary>
public partial class SettingsViewModel : ObservableObject
{
    private readonly CoreServices _services;

    [ObservableProperty] private string _manualJavaPath = "";
    [ObservableProperty] private int _defaultMemoryMb = 2048;
    [ObservableProperty] private ObservableCollection<JavaCandidate> _javaCandidates = new();
    [ObservableProperty] private string _javaStatusText = "尚未检测";
    [ObservableProperty] private bool _mirrorAlive;
    [ObservableProperty] private string _mirrorStatusText = "尚未探测";
    [ObservableProperty] private bool _isBusy;

    /// <summary>启动游戏后自动最小化主窗口。</summary>
    [ObservableProperty] private bool _minimizeOnLaunch = true;

    /// <summary>启动后自动进入的服务器（ip[:port]，空 = 只启动游戏不进服）。</summary>
    [ObservableProperty] private string _serverAddress = "";

    /// <summary>自定义 JVM 参数（空格分隔；空 = 用内置 GC/编码调优组，同名参数以自定义为准）。</summary>
    [ObservableProperty] private string _customJvmArgs = "";

    /// <summary>背景图状态文案。</summary>
    [ObservableProperty] private string _backgroundStatus = "默认渐变";

    /// <summary>保存后的提示文案。</summary>
    /// <summary>CurseForge 官方 API Key（空 = 只用 Modrinth）。</summary>
    [ObservableProperty] private string _curseForgeApiKey = "";

    [ObservableProperty] private string _saveHint = "";

    public SettingsViewModel(CoreServices services)
    {
        _services = services;
        _manualJavaPath = services.Settings.ManualJavaPath;
        _defaultMemoryMb = services.Settings.DefaultMemoryMb;
        _minimizeOnLaunch = services.Settings.MinimizeOnLaunch;
        _serverAddress = services.Settings.ServerAddress;
        _customJvmArgs = services.Settings.CustomJvmArgs;
        _curseForgeApiKey = services.Settings.CurseForgeApiKey;
        _backgroundStatus = string.IsNullOrEmpty(services.Settings.BackgroundImagePath)
            ? "默认渐变"
            : "自定义背景图";
    }

    [RelayCommand]
    private async Task DetectJavaAsync()
    {
        IsBusy = true;
        JavaStatusText = "正在检测...";
        try
        {
            var candidates = await Task.Run(() => JavaDetector.FindAll(_manualJavaPath));
            JavaCandidates.Clear();
            foreach (var c in candidates) JavaCandidates.Add(c);
            JavaStatusText = candidates.Count > 0
                ? $"检测到 {candidates.Count} 个 Java"
                : "未检测到 Java，请安装后重试（或手动指定 java.exe）";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ProbeMirrorAsync()
    {
        IsBusy = true;
        MirrorStatusText = "正在探测 BMCLAPI...";
        try
        {
            var alive = await Task.Run(MirrorManager.ReProbe);
            MirrorAlive = alive;
            MirrorStatusText = alive
                ? "BMCLAPI 可用（下载走镜像加速）"
                : "BMCLAPI 不可达（已回退 Mojang 官方源，不影响下载）";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Save()
    {
        _services.Settings.ManualJavaPath = ManualJavaPath?.Trim() ?? "";
        _services.Settings.DefaultMemoryMb = DefaultMemoryMb;
        _services.Settings.MinimizeOnLaunch = MinimizeOnLaunch;
        _services.Settings.ServerAddress = (ServerAddress ?? "").Trim();
        _services.Settings.CustomJvmArgs = (CustomJvmArgs ?? "").Trim();
        _services.Settings.CurseForgeApiKey = (CurseForgeApiKey ?? "").Trim();
        _services.ApplySettings();
        SaveHint = $"已保存（{DateTime.Now:HH:mm:ss}）";
    }

    /// <summary>更换主页背景图（复制到 backgrounds 并落设置）。</summary>
    [RelayCommand]
    private void ChangeBackgroundImage(string? pickedPath)
    {
        if (string.IsNullOrEmpty(pickedPath)) return;
        var dest = BackgroundStore.Install(_services.AppDataDir, pickedPath);
        if (dest == null)
        {
            SaveHint = "背景图复制失败";
            return;
        }
        _services.Settings.BackgroundImagePath = dest;
        _services.ApplySettings();
        BackgroundStatus = "自定义背景图";
    }

    [RelayCommand]
    private void ResetBackgroundImage()
    {
        BackgroundStore.Reset(_services.AppDataDir);
        _services.Settings.BackgroundImagePath = "";
        _services.ApplySettings();
        BackgroundStatus = "默认渐变";
    }

    /// <summary>
    /// 外置登录地址（只读展示）。
    /// LittleSkin 的 API 根是固定的，不该让用户改；想用别的皮肤站在登录对话框里选「自定义」，
    /// 站点会跟账号一起存进 account.YggdrasilRoot。
    /// </summary>
    public string YggdrasilRootText => YggdrasilClient.LittleSkinRoot;

    public string AboutText =>
        "AMCL 0.2.0（.NET / WinUI 3 线）\n" +
        "单文件绿色启动器 · Win10 1809+\n" +
        "镜像熔断与自动回退移植自 Java 版验证过的实现。\n" +
        "不内置任何下载入口；未正版购买的用户请支持 Mojang。";
}
