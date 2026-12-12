using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using AMCL.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AMCL.ViewModels;

/// <summary>
/// 单实例管理 VM：运行设置（内存 / Java / 额外参数 / 窗口）、模组列表、目录入口、日志、删除。
/// 定位实例用 Name——创建时同版本不能重复建实例，所以 Name 实际唯一，且改目录名后存档也跟着走。
/// </summary>
public partial class InstanceDetailViewModel : ObservableObject
{
    private readonly CoreServices _services;

    /// <summary>实例已被删除（阻止页面卸载时的自动落盘把实例复活）。</summary>
    private bool _deleted;

    public InstanceDetailViewModel(CoreServices services, string instanceName)
    {
        _services = services;
        Instance = InstanceStore.Load(services.BaseDir).FirstOrDefault(i => i.Name == instanceName)
                   ?? throw new InvalidOperationException("实例不存在：" + instanceName);

        _memoryMb = Instance.MemoryMb;
        _extraJvmArgs = Instance.ExtraJvmArgs ?? "";
        _windowWidth = Instance.WindowWidth > 0 ? Instance.WindowWidth : 854;
        _windowHeight = Instance.WindowHeight > 0 ? Instance.WindowHeight : 480;
        _autoJava = string.IsNullOrWhiteSpace(Instance.JavaPath);

        RefreshMods();
        RefreshLog();
        _ = LoadJavasAsync();
    }

    public GameInstance Instance { get; }

    public string Name => Instance.Name;
    public string VersionId => Instance.VersionId;

    public string LoaderText => Instance.Loader switch
    {
        null or "" or "vanilla" => "原版",
        "fabric" => $"Fabric {Instance.LoaderVersion}",
        "quilt" => $"Quilt {Instance.LoaderVersion}",
        "forge" => $"Forge {Instance.LoaderVersion}",
        "neoforge" => $"NeoForge {Instance.LoaderVersion}",
        _ => Instance.Loader!,
    };

    public string CreatedText => Instance.CreatedAt == default
        ? "—"
        : Instance.CreatedAt.ToString("yyyy-MM-dd HH:mm");

    /// <summary>页头副标题：版本 · 加载器。</summary>
    public string SubtitleText => $"{VersionId} · {LoaderText}";

    /// <summary>启动按钮可用性（启动中禁用，防连点开两个进程）。</summary>
    public bool IsNotBusy => !IsBusy;

    public string LastPlayedText => Instance.LastPlayed == default
        ? "还没启动过"
        : Instance.LastPlayed.ToString("yyyy-MM-dd HH:mm");

    public string GameDir => _services.GameDir(Instance.Name);

    public string ModsDir => Path.Combine(GameDir, "mods");

    // ---------- 运行设置 ----------

    [ObservableProperty] private double _memoryMb;
    [ObservableProperty] private string _extraJvmArgs = "";
    [ObservableProperty] private double _windowWidth;
    [ObservableProperty] private double _windowHeight;
    [ObservableProperty] private bool _autoJava;

    public ObservableCollection<JavaInfo> Javas { get; } = new();
    [ObservableProperty] private JavaInfo? _selectedJava;
    [ObservableProperty] private bool _isJavaLoading;

    public string JavaHint
    {
        get
        {
            if (AutoJava) return "按版本需求自动挑一份（推荐）";
            return SelectedJava == null ? "还没选 Java" : $"{SelectedJava.MajorText} · {SelectedJava.Vendor}";
        }
    }

    /// <summary>开了「自动选择」时下拉框锁住，避免语义打架。</summary>
    public bool IsJavaComboEnabled => !AutoJava;

    // ---------- 模组 ----------

    public ObservableCollection<ModEntry> Mods { get; } = new();
    [ObservableProperty] private ModEntry? _selectedMod;
    [ObservableProperty] private string _modCountText = "";

    public bool HasMods => Mods.Count > 0;
    public bool HasNoMods => Mods.Count == 0;

    // ---------- 日志 ----------

    [ObservableProperty] private string _logText = "";
    [ObservableProperty] private string _logSourceText = "";

    // ---------- 状态 ----------

    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _isBusy;

    public event Action<string>? ErrorRaised;
    public event Action<string>? InfoRaised;
    /// <summary>实例已被删除：View 应退回列表页。</summary>
    public event Action? Deleted;

    partial void OnAutoJavaChanged(bool value)
    {
        OnPropertyChanged(nameof(JavaHint));
        OnPropertyChanged(nameof(IsJavaComboEnabled));
        if (!value && SelectedJava == null) SelectedJava = Javas.FirstOrDefault();
    }

    partial void OnSelectedJavaChanged(JavaInfo? value) => OnPropertyChanged(nameof(JavaHint));

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(IsNotBusy));

    private async Task LoadJavasAsync()
    {
        IsJavaLoading = true;
        try
        {
            var manual = _services.Settings.ManualJavaPath;
            var baseDir = _services.BaseDir;
            var list = await Task.Run(() => JavaStore.ScanAll(baseDir, manual));

            Javas.Clear();
            foreach (var j in list) Javas.Add(j);

            var wanted = Instance.JavaPath;
            SelectedJava = Javas.FirstOrDefault(j => string.Equals(
                               j.JavaPath, wanted, StringComparison.OrdinalIgnoreCase))
                           ?? Javas.FirstOrDefault();
            OnPropertyChanged(nameof(JavaHint));
        }
        catch (Exception ex)
        {
            ErrorRaised?.Invoke("读取 Java 列表失败: " + ex.Message);
        }
        finally
        {
            IsJavaLoading = false;
        }
    }

    // ---------- 保存 / 启动 ----------

    /// <summary>把界面上的设置写回实例并落盘（离开页面、启动前都会调）。</summary>
    [RelayCommand]
    private void Save()
    {
        // 已经被删除的实例不许再落盘。
        // ⚠️ 删除后页面会 GoBack → Unloaded → SaveCommand，旧实现的 `else all.Add(Instance)`
        // 会把刚删掉的实例原样加回去：用户看到「提示已删除」但条目还在、怎么删都删不掉（2026-10-25 修）。
        if (_deleted)
        {
            Helpers.DebugLog.Write($"InstanceDetail.Save: 实例已删除，跳过落盘 name={Instance.Name}");
            return;
        }

        Instance.MemoryMb = (int)Math.Round(MemoryMb);
        Instance.ExtraJvmArgs = string.IsNullOrWhiteSpace(ExtraJvmArgs) ? null : ExtraJvmArgs.Trim();
        Instance.WindowWidth = (int)Math.Round(WindowWidth);
        Instance.WindowHeight = (int)Math.Round(WindowHeight);
        Instance.JavaPath = AutoJava ? null : SelectedJava?.JavaPath;

        var all = InstanceStore.Load(_services.BaseDir);
        var idx = all.FindIndex(i => i.Name == Instance.Name);
        // 找不到就说明这个实例已经从列表里消失了（别处删的）：这里只记日志，绝不 Add 回去
        if (idx >= 0) all[idx] = Instance;
        else Helpers.DebugLog.Write($"InstanceDetail.Save: 列表中已无 {Instance.Name}，放弃写回");
        InstanceStore.Save(_services.BaseDir, all);
        StatusText = "设置已保存";
    }

    [RelayCommand]
    private async Task LaunchAsync()
    {
        if (IsBusy) return;
        Save(); // 先落盘，启动读的是文件里的配置
        IsBusy = true;
        StatusText = "正在启动…";
        try
        {
            await App.LaunchVM.RunAsync(_services, Instance);
            Instance.LastPlayed = DateTime.Now;
            var all = InstanceStore.Load(_services.BaseDir);
            var idx = all.FindIndex(i => i.Name == Instance.Name);
            if (idx >= 0) all[idx] = Instance;
            InstanceStore.Save(_services.BaseDir, all);
            StatusText = "游戏已启动";
            InfoRaised?.Invoke($"游戏进程已拉起，存档目录：{GameDir}");
            RefreshLog();
        }
        catch (JavaNotInstalledException ex)
        {
            Helpers.DebugLog.Write($"Detail: 启动缺 Java {ex.RequiredMajor} name={Instance.Name}");
            StatusText = "";
            ErrorRaised?.Invoke(
                $"没找到能跑这个版本的 Java（需要 Java {ex.RequiredMajor}）。\n可以去「Java 管理」添加，或在本页指定一份。");
        }
        catch (GameExitedException ex)
        {
            Helpers.DebugLog.Write($"Detail: 游戏提前退出 code={ex.ExitCode} name={Instance.Name}");
            StatusText = "";
            ErrorRaised?.Invoke(ex.ToUserMessage());
        }
        catch (GameWindowTimeoutException ex)
        {
            Helpers.DebugLog.Write($"Detail: 等窗口超时 name={Instance.Name}");
            StatusText = "";
            ErrorRaised?.Invoke(ex.ToUserMessage());
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(
                $"Detail: 启动失败 {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
            StatusText = "";
            ErrorRaised?.Invoke("启动失败: " + ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---------- 目录 ----------

    [RelayCommand]
    private void OpenDir(string? kind)
    {
        var sub = kind switch
        {
            "mods" => "mods",
            "logs" => "logs",
            "config" => "config",
            "resourcepacks" => "resourcepacks",
            "shaderpacks" => "shaderpacks",
            "screenshots" => "screenshots",
            "crash" => "crash-reports",
            "saves" => "saves",
            _ => "",
        };
        var dir = string.IsNullOrEmpty(sub) ? GameDir : Path.Combine(GameDir, sub);
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ErrorRaised?.Invoke("打开目录失败: " + ex.Message);
        }
    }

    // ---------- 模组 ----------

    [RelayCommand]
    private void RefreshMods()
    {
        var keep = SelectedMod?.FilePath;
        Mods.Clear();
        foreach (var m in ModScanner.Scan(ModsDir)) Mods.Add(m);
        SelectedMod = Mods.FirstOrDefault(m => m.FilePath == keep) ?? Mods.FirstOrDefault();

        var enabled = Mods.Count(m => m.Enabled);
        ModCountText = Mods.Count == 0
            ? "还没有模组。把 .jar 丢进 mods 目录，重启游戏就会加载。"
            : $"共 {Mods.Count} 个，启用 {enabled} 个";
        OnPropertyChanged(nameof(HasMods));
        OnPropertyChanged(nameof(HasNoMods));
    }

    /// <summary>切换启用/禁用（改扩展名，游戏自己会忽略 .disabled）。</summary>
    [RelayCommand]
    private void ToggleMod()
    {
        if (SelectedMod is not { } mod) return;
        try
        {
            var target = ModScanner.SetEnabled(mod, !mod.Enabled);
            var index = Mods.IndexOf(mod);
            RefreshMods();
            if (index >= 0 && index < Mods.Count) SelectedMod = Mods[index];
            StatusText = (mod.Enabled ? "已启用 " : "已禁用 ") + Path.GetFileName(target);
        }
        catch (Exception ex)
        {
            ErrorRaised?.Invoke("切换失败: " + ex.Message);
        }
    }

    [RelayCommand]
    private void DeleteMod()
    {
        if (SelectedMod is not { } mod) return;
        try
        {
            File.Delete(mod.FilePath);
            RefreshMods();
            StatusText = "已删除 " + mod.FileName;
        }
        catch (Exception ex)
        {
            ErrorRaised?.Invoke("删除失败: " + ex.Message);
        }
    }

    // ---------- 日志 ----------

    [RelayCommand]
    private void RefreshLog()
    {
        // 游戏日志优先（games/<name>/logs/latest.log），没有就看启动器的 run.log
        var gameLog = Path.Combine(GameDir, "logs", "latest.log");
        if (File.Exists(gameLog))
        {
            LogText = ReadTail(gameLog, 400);
            LogSourceText = "games\\" + Instance.Name + "\\logs\\latest.log";
            return;
        }
        var runLog = _services.RunLogFile;
        if (File.Exists(runLog))
        {
            LogText = ReadTail(runLog, 400);
            LogSourceText = "run.log（启动器输出）";
            return;
        }
        LogText = "";
        LogSourceText = "还没有日志——启动一次游戏后再看";
    }

    /// <summary>读文件尾部若干行（FileShare.ReadWrite：游戏正在写也能读）。</summary>
    private static string ReadTail(string path, int maxLines)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            var lines = new Queue<string>();
            while (reader.ReadLine() is { } line)
            {
                lines.Enqueue(line);
                if (lines.Count > maxLines) lines.Dequeue();
            }
            return string.Join(Environment.NewLine, lines);
        }
        catch (Exception ex)
        {
            return "读取日志失败: " + ex.Message;
        }
    }

    // ---------- 删除 ----------

    /// <summary>删除实例。keepSaves = 保留 games 目录（存档 / 模组 / 配置都不动，只从列表摘掉）。</summary>
    public void DeleteInstance(bool keepSaves)
    {
        var all = InstanceStore.Load(_services.BaseDir);
        var removed = all.RemoveAll(i => i.Name == Instance.Name || i.Id == Instance.Id);
        InstanceStore.Save(_services.BaseDir, all);

        // 先立旗：之后无论页面怎么卸载，Save() 都不许再把这个实例写回去
        _deleted = true;

        // 回读校验，避免「提示已删除但条目还在」
        var still = InstanceStore.Load(_services.BaseDir).Any(i => i.Name == Instance.Name);
        Helpers.DebugLog.Write($"DeleteInstance: name={Instance.Name} removed={removed} still={still} keepSaves={keepSaves}");
        if (still)
        {
            _deleted = false;
            ErrorRaised?.Invoke($"「{Instance.Name}」没能从实例列表里移除，instances.json 可能被占用或只读。");
            return;
        }

        if (!keepSaves)
        {
            try { Directory.Delete(GameDir, true); }
            catch (Exception ex) { ErrorRaised?.Invoke("实例已移除，但存档目录删除失败: " + ex.Message); }
        }
        Deleted?.Invoke();
    }
}
