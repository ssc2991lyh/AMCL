using System.Collections.ObjectModel;
using AMCL.Core;
using AMCL.Core.ModLoaders;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AMCL.ViewModels;

/// <summary>
/// 版本安装页里的「加载器选项」。
/// 原版 / Forge / NeoForge / Fabric / Quilt 互斥（一个实例只能有一个主加载器），
/// 所以这里是单选而不是多选；选中后按需懒加载它的版本列表。
/// </summary>
public partial class LoaderChoiceViewModel : ObservableObject
{
    public LoaderChoiceViewModel(ModLoaderKind kind) => Kind = kind;

    public ModLoaderKind Kind { get; }

    public string Id => Kind.Id();
    public string Display => Kind.Display();
    public bool IsVanilla => Kind == ModLoaderKind.Vanilla;

    /// <summary>列表行副标题：一句话说清这个选择意味着什么。</summary>
    public string Hint => Kind switch
    {
        ModLoaderKind.Vanilla => "纯净原版，能装资源包 / 光影 / 数据包，不能加载模组",
        ModLoaderKind.Fabric => "轻量、更新快，绝大多数现代模组首选",
        ModLoaderKind.Quilt => "Fabric 的社区分支，兼容大部分 Fabric 模组",
        ModLoaderKind.NeoForge => "1.20.2 之后从 Forge 分出来的主线，新版本模组多",
        ModLoaderKind.Forge => "老牌加载器，1.12.2 / 1.16.5 等老整合包生态最全",
        _ => "",
    };

    /// <summary>版本列表（原版不需要）。</summary>
    public ObservableCollection<LoaderVersionInfo> Versions { get; } = new();

    [ObservableProperty] private LoaderVersionInfo? _selectedVersion;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _status = "";

    /// <summary>是否已经尝试过加载（避免每次选中都重拉）。</summary>
    internal bool Loaded;
}

/// <summary>
/// 版本安装页 VM：选一个 MC 版本 → 勾一个加载器（可选具体版本）→ 一次性建实例 + 装加载器。
/// <para>这就是为了解决「先装原版、再回实例里装加载器」那条绕路。</para>
/// </summary>
public partial class VersionInstallViewModel : ObservableObject
{
    private readonly InstancesViewModel _instances;

    public VersionInstallViewModel(CoreServices services, InstancesViewModel instances, string versionId)
    {
        _instances = instances;
        _instances = instances;
        VersionId = versionId;
        InstanceName = $"{versionId} 实例";

        Choices = new ObservableCollection<LoaderChoiceViewModel>
        {
            new(ModLoaderKind.Vanilla),
            new(ModLoaderKind.Fabric),
            new(ModLoaderKind.Quilt),
            new(ModLoaderKind.NeoForge),
            new(ModLoaderKind.Forge),
        };
        _selectedChoice = Choices[0];
    }

    public string VersionId { get; }
    public string Title => $"安装 Minecraft {VersionId}";

    /// <summary>实例名（可改）。选加载器 / 版本时自动重排（2026-12-13 哥哥标注），改完仍可手动编辑。</summary>
    [ObservableProperty] private string _instanceName = "";

    public ObservableCollection<LoaderChoiceViewModel> Choices { get; }

    [ObservableProperty] private LoaderChoiceViewModel? _selectedChoice;

    private LoaderChoiceViewModel? _hookedChoice;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "";

    /// <summary>供页面绑定下载进度（真实下载跑在单例 InstancesVM 上）。</summary>
    public InstancesViewModel Instances => _instances;

    public bool IsNotBusy => !IsBusy;
    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(IsNotBusy));

    /// <summary>当前选中的加载器需不需要选具体版本（原版不需要）。</summary>
    public bool ShowVersionPicker => SelectedChoice is { IsVanilla: false };

    /// <summary>版本下拉是否可用（列表已就绪）。</summary>
    public bool HasVersions => SelectedChoice is { Versions.Count: > 0 };

    public string VersionHint => SelectedChoice switch
    {
        null => "",
        { IsVanilla: true } => "原版不需要加载器版本",
        { IsLoading: true } => "正在拉取版本列表…",
        { Status.Length: > 0 } s => s.Status,
        { Versions.Count: > 0 } s => $"共 {s.Versions.Count} 个版本，默认选最新的",
        _ => "",
    };

    public event Action<string>? ErrorRaised;
    public event Action<string>? InfoRaised;
    public event Action? Installed;

    /// <summary>某个加载器的版本列表拉完了（页面据此把下拉框重新同步一次）。</summary>
    public event Action? VersionsLoaded;

    partial void OnSelectedChoiceChanged(LoaderChoiceViewModel? value)
    {
        OnPropertyChanged(nameof(ShowVersionPicker));
        OnPropertyChanged(nameof(HasVersions));
        OnPropertyChanged(nameof(VersionHint));
        if (value is { IsVanilla: false }) _ = EnsureVersionsAsync(value);

        // 实例名随加载器版本变化（2026-12-13 哥哥标注：26.4-Fabric_0.19.3 这种）
        if (_hookedChoice != null) _hookedChoice.PropertyChanged -= OnChoicePropertyChanged;
        _hookedChoice = value;
        if (value != null) value.PropertyChanged += OnChoicePropertyChanged;
        UpdateSuggestedName();
    }

    private void OnChoicePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LoaderChoiceViewModel.SelectedVersion)) UpdateSuggestedName();
    }

    private void UpdateSuggestedName()
    {
        var choice = SelectedChoice;
        InstanceName = choice is null or { IsVanilla: true }
            ? $"{VersionId} 实例"
            : $"{VersionId}-{choice.Display}_{choice.SelectedVersion?.Version ?? "…"}";
    }

    /// <summary>懒加载某个加载器的版本列表（每个加载器只拉一次）。</summary>
    private async Task EnsureVersionsAsync(LoaderChoiceViewModel choice)
    {
        if (choice.Loaded || choice.IsLoading) return;
        choice.Loaded = true;
        choice.IsLoading = true;
        choice.Status = "正在拉取版本列表…";
        NotifyVersionHint();
        try
        {
            var list = await LoaderCatalog.ListAsync(choice.Id, VersionId);
            choice.Versions.Clear();
            foreach (var v in list) choice.Versions.Add(v);
            choice.SelectedVersion = choice.Versions.FirstOrDefault();
            choice.Status = list.Count == 0
                ? $"{choice.Display} 没有适配 Minecraft {VersionId} 的版本"
                : "";
        }
        catch (Exception ex)
        {
            // 失败允许重试：把 Loaded 放回 false
            choice.Loaded = false;
            choice.Status = $"{choice.Display} 版本列表拉取失败：{ex.Message}";
        }
        finally
        {
            choice.IsLoading = false;
            NotifyVersionHint();
            VersionsLoaded?.Invoke();
        }
    }

    private void NotifyVersionHint()
    {
        OnPropertyChanged(nameof(VersionHint));
        OnPropertyChanged(nameof(HasVersions));
    }

    /// <summary>重试当前加载器的版本列表。</summary>
    [RelayCommand]
    private async Task RetryVersionsAsync()
    {
        if (SelectedChoice is not { IsVanilla: false } choice) return;
        choice.Loaded = false;
        await EnsureVersionsAsync(choice);
    }

    [RelayCommand]
    private async Task InstallAsync()
    {
        if (SelectedChoice is not { } choice)
        {
            ErrorRaised?.Invoke("先选一个加载器（不想装就选「原版」）。");
            return;
        }
        if (!choice.IsVanilla && choice.SelectedVersion == null)
        {
            ErrorRaised?.Invoke(choice.Versions.Count == 0
                ? $"{choice.Display} 没有可用版本，换一个加载器或选「原版」。"
                : "还没选加载器版本。");
            return;
        }

        var name = string.IsNullOrWhiteSpace(InstanceName) ? null : InstanceName.Trim();
        IsBusy = true;
        StatusText = choice.IsVanilla
            ? $"正在安装 Minecraft {VersionId}…"
            : $"正在安装 Minecraft {VersionId} + {choice.Display} {choice.SelectedVersion!.Version}…";
        Helpers.DebugLog.Write(
            $"VersionInstall: 开始 version={VersionId} loader={choice.Id} " +
            $"lv={choice.SelectedVersion?.Version ?? "-"} name={name ?? "(默认)"}");
        try
        {
            await _instances.CreateInstanceCommand.ExecuteAsync(
                new InstancesViewModel.NewInstanceRequest(
                    VersionId, choice.Kind, choice.SelectedVersion?.Version, name));

            // CreateInstanceAsync 自己吞错误走 ErrorRaised；这里靠「列表里有没有新实例」判断成败
            var done = _instances.JavaInstances.FirstOrDefault(i =>
                i.Model.VersionId.Contains(VersionId, StringComparison.OrdinalIgnoreCase) &&
                i.Model.Loader == choice.Id &&
                (name == null || i.Name == name));

            if (done != null)
            {
                StatusText = $"实例「{done.Name}」已就绪，可以启动了";
                InfoRaised?.Invoke(
                    choice.IsVanilla
                        ? $"Minecraft {VersionId} 安装完成，可以启动了"
                        : $"Minecraft {VersionId} + {choice.Display} {choice.SelectedVersion!.Version} 安装完成");
                Installed?.Invoke();
            }
            else
            {
                StatusText = "";
            }
        }
        catch (Exception ex)
        {
            StatusText = "";
            Helpers.DebugLog.Write($"VersionInstall: 异常 {ex.GetType().Name}: {ex.Message}");
            ErrorRaised?.Invoke("安装失败: " + ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
