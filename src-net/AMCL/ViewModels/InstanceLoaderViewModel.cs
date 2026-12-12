using System.Collections.ObjectModel;
using AMCL.Core;
using AMCL.Core.ModLoaders;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AMCL.ViewModels;

/// <summary>
/// 「安装模组加载器」页里的一行加载器。
/// Status 取值：检查中… / 可以添加 / 无可用版本 / 获取失败 / 仅支持导出安装器。
/// </summary>
public partial class LoaderRowViewModel : ObservableObject
{
    public LoaderRowViewModel(string loaderId, string display, string glyph, bool installable)
    {
        LoaderId = loaderId;
        Display = display;
        Glyph = glyph;
        Installable = installable;
        _status = installable ? "检查中…" : "仅支持导出安装器";
        _detail = installable ? "" : "在「资源下载 → 安装」里导出安装器 jar 后手动安装";
    }

    public string LoaderId { get; }
    public string Display { get; }
    public string Glyph { get; }
    public bool Installable { get; }

    public ObservableCollection<LoaderVersionInfo> Versions { get; } = new();

    [ObservableProperty] private LoaderVersionInfo? _selectedVersion;
    [ObservableProperty] private string _status;
    [ObservableProperty] private string _detail;
    [ObservableProperty] private bool _canInstall;

    /// <summary>状态是否为「可以添加」——决定状态文字用强调色还是灰字。</summary>
    public bool IsAvailable => CanInstall;

    /// <summary>可安装时状态文字提亮，不可用时压暗（省一个转换器）。</summary>
    public double StatusOpacity => CanInstall ? 1.0 : 0.45;

    partial void OnCanInstallChanged(bool value)
    {
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(StatusOpacity));
    }
}

/// <summary>
/// 实例内「安装模组加载器」VM。
/// 与「资源下载」页的分工：这里真的把加载器装进这个实例（产出新版本目录并改写实例的 VersionId），
/// 资源下载页只导出安装器 jar。
/// </summary>
public partial class InstanceLoaderViewModel : ObservableObject
{
    private readonly CoreServices _services;

    public InstanceLoaderViewModel(CoreServices services, string instanceName)
    {
        _services = services;
        Instance = InstanceStore.Load(services.BaseDir).FirstOrDefault(i => i.Name == instanceName)
                   ?? throw new InvalidOperationException("实例不存在：" + instanceName);

        var inherits = services.Versions.LoadLocalVersionDetail(Instance.VersionId)?.Str("inheritsFrom");
        BaseVersion = BaseVersionResolver.Resolve(Instance.VersionId, inherits) ?? "";

        Rows.Add(new LoaderRowViewModel(LoaderCatalog.Forge, "Forge", "\uE90F", true));
        Rows.Add(new LoaderRowViewModel(LoaderCatalog.NeoForge, "NeoForge", "\uE90F", true));
        Rows.Add(new LoaderRowViewModel(LoaderCatalog.Fabric, "Fabric", "\uE8F1", true));
        Rows.Add(new LoaderRowViewModel(LoaderCatalog.Quilt, "Quilt", "\uE8F1", true));
        Rows.Add(new LoaderRowViewModel(LoaderCatalog.OptiFine, "OptiFine", "\uE706", false));
        Rows.Add(new LoaderRowViewModel(LoaderCatalog.Cleanroom, "Cleanroom", "\uE9D9", false));

        // LiteLoader / LabyMod 连安装器都没有，别写「去资源下载导出 jar」那种误导文案
        var lite = new LoaderRowViewModel(LoaderCatalog.LiteLoader, "LiteLoader", "\uE774", false)
        {
            Status = "无可用版本",
            Detail = "LiteLoader 已停止维护（最后支持 1.12.2），没有可装进实例的加载器文件",
        };
        Rows.Add(lite);

        var laby = new LoaderRowViewModel(LoaderCatalog.LabyMod, "LabyMod", "\uE8AB", false)
        {
            Status = "无可用版本",
            Detail = "LabyMod 已改为自家独立启动器（Laby Launcher），不再提供可安装到本启动器的版本",
        };
        Rows.Add(laby);

        _ = LoadRowsAsync();
    }

    public GameInstance Instance { get; }

    /// <summary>实例的 MC 底座版本（反解失败时为空，界面会提示）。</summary>
    public string BaseVersion { get; }

    public string Title => "安装模组加载器";

    public string Subtitle => string.IsNullOrEmpty(BaseVersion)
        ? $"实例「{Instance.Name}」· 无法识别底座版本"
        : $"实例「{Instance.Name}」· Minecraft {BaseVersion} · 当前 {CurrentLoaderText}";

    public string CurrentLoaderText => Instance.Loader switch
    {
        null or "" or "vanilla" => "原版",
        "forge" => $"Forge {Instance.LoaderVersion}",
        "neoforge" => $"NeoForge {Instance.LoaderVersion}",
        "fabric" => $"Fabric {Instance.LoaderVersion}",
        "quilt" => $"Quilt {Instance.LoaderVersion}",
        _ => Instance.Loader!,
    };

    public ObservableCollection<LoaderRowViewModel> Rows { get; } = new();

    [ObservableProperty] private LoaderRowViewModel? _selectedRow;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "";

    public bool IsNotBusy => !IsBusy;
    public bool HasBaseVersion => !string.IsNullOrEmpty(BaseVersion);
    public bool HasNoBaseVersion => !HasBaseVersion;

    /// <summary>有选中行才显示底部「版本 + 安装」条。</summary>
    public bool HasSelection => SelectedRow != null;

    public event Action<string>? ErrorRaised;
    public event Action<string>? InfoRaised;

    /// <summary>装完了：View 应退回实例详情。</summary>
    public event Action? Installed;

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(IsNotBusy));
        InstallCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedRowChanged(LoaderRowViewModel? value)
    {
        OnPropertyChanged(nameof(SelectedVersions));
        OnPropertyChanged(nameof(HasSelection));
        InstallCommand.NotifyCanExecuteChanged();
    }

    public ObservableCollection<LoaderVersionInfo>? SelectedVersions => SelectedRow?.Versions;

    private async Task LoadRowsAsync()
    {
        if (string.IsNullOrEmpty(BaseVersion))
        {
            foreach (var row in Rows.Where(r => r.Installable)) row.Status = "无法识别版本";
            return;
        }

        foreach (var row in Rows)
        {
            if (!row.Installable) continue;
            try
            {
                var list = await LoaderCatalog.ListAsync(row.LoaderId, BaseVersion, default);
                row.Versions.Clear();
                foreach (var v in list) row.Versions.Add(v);
                row.SelectedVersion = row.Versions.FirstOrDefault();
                row.CanInstall = list.Count > 0;
                row.Status = list.Count == 0 ? "无可用版本" : "可以添加";
                row.Detail = list.Count == 0
                    ? $"没有适配 Minecraft {BaseVersion} 的版本"
                    : $"共 {list.Count} 个版本，最新的 {list[0].Version}";
            }
            catch (Exception ex)
            {
                row.CanInstall = false;
                row.Status = "获取失败";
                row.Detail = ex.Message;
            }
        }
        SelectedRow = Rows.FirstOrDefault(r => r.CanInstall);
    }

    private bool CanInstall() =>
        !IsBusy && SelectedRow is { CanInstall: true } && SelectedRow.SelectedVersion?.CanExport == true;

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallAsync()
    {
        if (SelectedRow is not { CanInstall: true } row || row.SelectedVersion is not { } version) return;
        if (string.IsNullOrEmpty(BaseVersion))
        {
            ErrorRaised?.Invoke("无法识别实例的 Minecraft 版本，装不了加载器。");
            return;
        }

        IsBusy = true;
        StatusText = $"正在安装 {row.Display} {version.Version}…（首次会下载若干 MB，请稍候）";
        try
        {
            var kind = ModLoaderKinds.Parse(row.LoaderId);
            var result = await Task.Run(() =>
                ModLoaderInstaller.InstallAsync(_services, BaseVersion, kind, version.Version)
                    .GetAwaiter().GetResult());

            // 改写实例指向新版本目录：这是「装进这个实例」的关键一步
            Instance.VersionId = result.VersionId;
            Instance.Loader = kind.Id();
            Instance.LoaderVersion = result.LoaderVersion;

            var all = InstanceStore.Load(_services.BaseDir);
            var idx = all.FindIndex(i => i.Name == Instance.Name);
            if (idx >= 0) all[idx] = Instance;
            else all.Add(Instance);
            InstanceStore.Save(_services.BaseDir, all);

            StatusText = $"{row.Display} {result.LoaderVersion} 安装完成";
            InfoRaised?.Invoke($"「{Instance.Name}」已切换为 {row.Display} {result.LoaderVersion}，可以启动游戏了。");
            Installed?.Invoke();
        }
        catch (Exception ex)
        {
            StatusText = "";
            ErrorRaised?.Invoke($"{row.Display} 安装失败: " + ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
