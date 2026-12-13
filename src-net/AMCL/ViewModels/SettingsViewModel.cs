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

    /// <summary>CurseForge 官方 API Key（备用直连；UI 上已删卡，字段保留兼容旧 settings.json）。</summary>
    [ObservableProperty] private string _curseForgeApiKey = "";

    /// <summary>内存自动分配（哥哥 2026-12-13 引用 PCL 的思路：按系统内存算）。</summary>
    [ObservableProperty] private bool _memoryAuto = true;

    /// <summary>手动输入框只在关闭自动时显示。</summary>
    public bool MemoryManual => !MemoryAuto;

    partial void OnMemoryAutoChanged(bool value) => OnPropertyChanged(nameof(MemoryManual));

    /// <summary>下载源：auto / mirror / official（设置页三选下拉）。</summary>
    [ObservableProperty] private string _downloadSource = "auto";

    public ObservableCollection<ComboOption> DownloadSourceOptions { get; } = new()
    {
        new ComboOption("auto", "自动选择（镜像健康走镜像，失败回官方）"),
        new ComboOption("mirror", "镜像源（BMCLAPI）"),
        new ComboOption("official", "官方源（Mojang）"),
    };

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
        _memoryAuto = services.Settings.MemoryAuto;
        _downloadSource = services.Settings.DownloadSource;
        _backgroundStatus = string.IsNullOrEmpty(services.Settings.BackgroundImagePath)
            ? "默认渐变"
            : "自定义背景图";
        MirrorManager.Source = services.Settings.DownloadSource;
        if (services.Settings.MemoryAuto)
            _defaultMemoryMb = ComputeAutoMemoryMb();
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

    /// <summary>系统物理内存（MB）。P/Invoke GlobalMemoryStatusEx 不合适，用 kernel32 的这条最省事。</summary>
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GetPhysicallyInstalledSystemMemory(out long totalKb);

    /// <summary>按系统内存算推荐值：总内存 / 4，落在 [1024, 8192]（PCL 同款思路）。</summary>
    public static int ComputeAutoMemoryMb()
    {
        try
        {
            GetPhysicallyInstalledSystemMemory(out var kb);
            var ramMb = (int)Math.Min(kb / 1024, int.MaxValue / 1024);
            if (ramMb <= 0) return 2048;
            return Math.Clamp(ramMb / 4, 1024, Math.Min(8192, Math.Max(1024, ramMb - 1024)));
        }
        catch
        {
            return 2048;
        }
    }

    [RelayCommand]
    private void Save()
    {
        _services.Settings.ManualJavaPath = ManualJavaPath?.Trim() ?? "";
        if (MemoryAuto) DefaultMemoryMb = ComputeAutoMemoryMb();
        _services.Settings.DefaultMemoryMb = DefaultMemoryMb;
        _services.Settings.MinimizeOnLaunch = MinimizeOnLaunch;
        _services.Settings.ServerAddress = (ServerAddress ?? "").Trim();
        _services.Settings.CustomJvmArgs = (CustomJvmArgs ?? "").Trim();
        _services.Settings.CurseForgeApiKey = (CurseForgeApiKey ?? "").Trim();
        _services.Settings.MemoryAuto = MemoryAuto;
        _services.Settings.DownloadSource = DownloadSource;
        MirrorManager.Source = DownloadSource;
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
        $"AMCL Version {System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "?"}\n" +
        "Made by 玖时柒MSE with ♥︎\n\n" +
        "Copyright (C) 星源云创 2026. All Rights Reserved.\n" +
        "非 MINECRAFT 官方产品. 未经 MOJANG 或 MICROSOFT 批准, 也不与 MOJANG 或 MICROSOFT 关联.";
}
