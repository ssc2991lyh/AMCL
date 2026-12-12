using System.Collections.ObjectModel;
using System.Diagnostics;
using AMCL.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AMCL.ViewModels;

/// <summary>
/// Java 管理页 VM：合并「自动探测 + 手工添加」成一份列表，可设默认 / 移除出列表。
/// 扫描要跑 java -version（多进程），一律丢后台线程，别卡 UI。
/// </summary>
public partial class JavaPageViewModel : ObservableObject
{
    private readonly CoreServices _services;

    public JavaPageViewModel(CoreServices services)
    {
        _services = services;
        _ = RefreshAsync();
    }

    public ObservableCollection<JavaInfo> Javas { get; } = new();

    [ObservableProperty] private JavaInfo? _selected;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string _statusText = "准备扫描…";

    public bool HasSelection => Selected != null;
    public bool HasNoJava => Javas.Count == 0 && !IsScanning;
    public bool CanSetDefault => Selected != null && !Selected.IsDefault;
    public bool CanRemove => Selected?.IsManual == true;

    /// <summary>当前默认项文案（"自动选择" 或 具体路径）。</summary>
    public string DefaultText
    {
        get
        {
            var d = JavaStore.Load(_services.AppDataDir).DefaultPath;
            return string.IsNullOrWhiteSpace(d) ? "自动选择（按版本挑最合适的）" : d;
        }
    }

    public event Action<string>? ErrorRaised;
    public event Action<string>? InfoRaised;

    partial void OnSelectedChanged(JavaInfo? value) => NotifySelectionFlags();

    partial void OnIsScanningChanged(bool value) => OnPropertyChanged(nameof(HasNoJava));

    private void NotifySelectionFlags()
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CanSetDefault));
        OnPropertyChanged(nameof(CanRemove));
    }

    private void NotifyListFlags()
    {
        OnPropertyChanged(nameof(HasNoJava));
        OnPropertyChanged(nameof(DefaultText));
        NotifySelectionFlags();
    }

    /// <summary>重新扫描（调用点：进页面 / 点「重新扫描」/ 加完 Java）。</summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsScanning) return;
        IsScanning = true;
        StatusText = "正在扫描已安装的 Java…";
        try
        {
            var manual = _services.Settings.ManualJavaPath;
            var baseDir = _services.AppDataDir;
            var list = await Task.Run(() => JavaStore.ScanAll(baseDir, manual));
            var keep = Selected?.JavaPath;

            Javas.Clear();
            foreach (var info in list) Javas.Add(info);
            Selected = Javas.FirstOrDefault(j => string.Equals(j.JavaPath, keep, StringComparison.OrdinalIgnoreCase))
                       ?? Javas.FirstOrDefault();

            StatusText = list.Count == 0
                ? "没找到可用的 Java。点「添加 Java」手动指定，或先安装一个 JDK。"
                : $"检测到 {list.Count} 个 Java" + (list.Any(j => j.IsDefault) ? "（含默认项）" : "");
            NotifyListFlags();
        }
        catch (Exception ex)
        {
            StatusText = "";
            ErrorRaised?.Invoke("扫描失败: " + ex.Message);
        }
        finally
        {
            IsScanning = false;
        }
    }

    /// <summary>添加 Java（View 选完文件/目录后调）；返回错误文案，null = 成功。</summary>
    public async Task<string?> AddJavaAsync(string pathOrDir)
    {
        var error = JavaStore.Add(_services.AppDataDir, pathOrDir);
        if (error != null) return error;
        _services.ApplySettings(); // 重新挂默认项（新增后可能有变化）
        await RefreshAsync();
        InfoRaised?.Invoke("已添加 Java");
        return null;
    }

    [RelayCommand]
    private void SetDefault()
    {
        if (Selected is not { } item) return;
        JavaStore.SetDefault(_services.AppDataDir, item.JavaPath);
        _services.ApplySettings();
        foreach (var j in Javas) j.IsDefault = string.Equals(
            j.JavaPath, item.JavaPath, StringComparison.OrdinalIgnoreCase);
        StatusText = $"默认 Java 已设为 {item.MajorText}";
        NotifyListFlags();
    }

    /// <summary>取消默认，回到纯自动选择。</summary>
    [RelayCommand]
    private void ClearDefault()
    {
        JavaStore.SetDefault(_services.AppDataDir, null);
        _services.ApplySettings();
        foreach (var j in Javas) j.IsDefault = false;
        StatusText = "已取消默认项，改回自动选择";
        NotifyListFlags();
    }

    /// <summary>从列表移除（手工添加的才可移除；不删磁盘文件，View 侧先确认）。</summary>
    [RelayCommand]
    private void Remove()
    {
        if (Selected is not { IsManual: true } item) return;
        JavaStore.Remove(_services.AppDataDir, item.JavaPath);
        _services.ApplySettings();
        Javas.Remove(item);
        Selected = Javas.FirstOrDefault();
        StatusText = "已从列表移除（磁盘上的 Java 没动）";
        NotifyListFlags();
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (Selected is not { } item) return;
        try
        {
            var dir = Path.GetDirectoryName(item.JavaPath);
            if (string.IsNullOrEmpty(dir)) return;
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ErrorRaised?.Invoke("打开目录失败: " + ex.Message);
        }
    }

    /// <summary>没有选中项时也能打开 JDK 下载页。</summary>
    [RelayCommand]
    private void OpenDownloadPage()
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://adoptium.net/temurin/releases/")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ErrorRaised?.Invoke("打开下载页失败: " + ex.Message);
        }
    }
}
