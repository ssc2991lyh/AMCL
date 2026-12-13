using System.Collections.ObjectModel;
using AMCL.Core;
using AMCL.Core.ModLoaders;
using AMCL.Core.Mods;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AMCL.ViewModels;

/// <summary>下拉框选项（ValueTuple 的字段不吃 DisplayMemberPath，得用真属性）。</summary>
public sealed record ComboOption(string Id, string Label);

/// <summary>社区资源的下载去向：某个实例的对应子目录，或纯下载目录。</summary>
public sealed record DownloadTarget(string Label, string? InstanceName);

/// <summary>
/// 资源下载页 VM。左分类右内容：
/// <list type="bullet">
/// <item>安装包（原版 / Forge / NeoForge / Fabric / Quilt / OptiFine / Cleanroom）→ 列版本，导出发安装器 Jar 或建实例</item>
/// <item>LiteLoader / LabyMod → 只给官网入口（没有可脚本化的安装器）</item>
/// <item>社区资源（模组 / 整合包 / 资源包 / 光影 / 数据包）→ Modrinth 搜索 + 下载到实例</item>
/// </list>
/// 与实例内「安装模组加载器」页的分工：本页只导出 jar / 建新实例，不往已有实例里装东西。
/// </summary>
public partial class DownloadPageViewModel : ObservableObject
{
    public const string VanillaId = "vanilla";

    private readonly CoreServices _services;
    private readonly InstancesViewModel _instances;

    /// <summary>原版清单缓存（正式版 + 快照 + 远古版，一次拉取反复过滤）。</summary>
    private List<VersionManager.VersionEntry>? _manifest;

    private readonly List<LoaderVersionInfo> _vanillaAll = new();

    public DownloadPageViewModel(CoreServices services, InstancesViewModel instances)
    {
        _services = services;
        _instances = instances;

        CommunityIds = new[] { "mod", "modpack", "resourcepack", "shader", "datapack" };
        foreach (var t in ModrinthClient.ProjectTypes) TypeOptions.Add(new ComboOption(t.Id, t.Label));
        foreach (var t in ModrinthClient.Loaders) LoaderOptions.Add(new ComboOption(t.Id, t.Label));
        foreach (var t in ModrinthClient.SortOrders) SortOptions.Add(new ComboOption(t.Id, t.Label));
        _selectedType = TypeOptions[0];
        _selectedLoader = LoaderOptions[0];
        _selectedSort = SortOptions[0];

        ReloadTargets();
        _ = InitAsync();
    }

    // ---------- 分类 ----------

    /// <summary>社区资源分类的 id 集合（与 Modrinth project_type 同名，能直接当查询参数）。</summary>
    public string[] CommunityIds { get; }

    /// <summary>安装包分类（原版排第一，其余按 <see cref="LoaderCatalog.InstallerIds"/>）。</summary>
    public IReadOnlyList<string> InstallerIds { get; } =
        new[] { VanillaId }.Concat(LoaderCatalog.InstallerIds).ToArray();

    [ObservableProperty] private string _categoryId = VanillaId;
    [ObservableProperty] private string _categoryTitle = "Minecraft";
    [ObservableProperty] private string _categoryHint = "";

    /// <summary>分类所属分组，显示在页面表头那行小字上（左栏的分组标题已经撤掉）。</summary>
    [ObservableProperty] private string _groupLabel = "安装";

    /// <summary>社区资源在左栏仍有「社区资源」标题，表头就不再重复写一遍。</summary>
    public bool ShowGroupLabel => !IsCommunity;

    /// <summary>
    /// 供页面绑定「创建实例」的下载进度：真正的下载跑在单例 InstancesVM 里，
    /// 它的 ShowProgress/ProgressValue/ProgressLabel 是现成的，别在这儿再造一套。
    /// </summary>
    public InstancesViewModel Instances => _instances;

    // ---------- 面板可见性（x:Bind 直读，切换分类时手动 Notify） ----------

    /// <summary>基岩版（空页占位，等基岩启动链做好再接，CodeBuddy 那边负责）。</summary>
    public const string BedrockId = "bedrock";

    public bool IsBedrock => CategoryId == BedrockId;

    public bool IsCommunity => CommunityIds.Contains(CategoryId);
    public bool IsVanilla => CategoryId == VanillaId;

    /// <summary>没有可导出安装器、只能给官网入口的分类（LiteLoader / LabyMod）。</summary>
    public bool IsWebsiteOnly => CategoryId is LoaderCatalog.LiteLoader or LoaderCatalog.LabyMod;
    public bool HasWebsite => IsWebsiteOnly;
    public string? WebsiteUrl => LoaderCatalog.Website(CategoryId);

    public bool ShowVersionList => !IsBedrock && !IsCommunity && !IsWebsiteOnly;
    public bool ShowGameVersionPicker => ShowVersionList && !IsVanilla && LoaderCatalog.NeedsGameVersion(CategoryId);
    public bool ShowVanillaFilter => IsVanilla;
    public bool ShowExportButton => ShowVersionList && !IsVanilla;

    /// <summary>分类切换（页面 NavigationView 选中项变化时调）。</summary>
    public void SelectCategory(string id)
    {
        if (CategoryId == id) return;
        CategoryId = id;
        ApplyCategory();
    }

    private void ApplyCategory()
    {
        CategoryTitle = IsBedrock ? "Bedrock MC"
            : IsVanilla ? "Java MC" : IsCommunity
            ? (ModrinthClient.ProjectTypes.FirstOrDefault(t => t.Id == CategoryId).Label ?? CategoryId)
            : LoaderCatalog.Display(CategoryId);
        GroupLabel = IsCommunity ? "社区资源" : "安装";
        // Hint 只给 LiteLoader / LabyMod 这种「官网入口」页用（2026-12-13 哥哥标注删掉各页副标题）
        CategoryHint = IsWebsiteOnly ? LoaderCatalog.Hint(CategoryId) : "";

        Versions.Clear();
        SelectedVersion = null;
        StatusText = "";
        if (IsBedrock)
        {
            // 空页：不列版本、不给主操作（基岩版下载还没接）
            OnPropertyChanged(nameof(IsBedrock));
            OnPropertyChanged(nameof(IsCommunity));
            OnPropertyChanged(nameof(IsVanilla));
            OnPropertyChanged(nameof(ShowVersionList));
            OnPropertyChanged(nameof(ShowExportButton));
            return;
        }
        ExportLabel = IsVanilla ? "安装这个版本" : "导出安装 Jar";

        OnPropertyChanged(nameof(IsCommunity));
        OnPropertyChanged(nameof(IsVanilla));
        OnPropertyChanged(nameof(IsWebsiteOnly));
        OnPropertyChanged(nameof(HasWebsite));
        OnPropertyChanged(nameof(ShowVersionList));
        OnPropertyChanged(nameof(ShowGameVersionPicker));
        OnPropertyChanged(nameof(ShowVanillaFilter));
        OnPropertyChanged(nameof(ShowExportButton));
        OnPropertyChanged(nameof(ShowGroupLabel));

        if (IsCommunity)
        {
            // 左栏分类 id 就是 Modrinth 的 project_type：必须把它同步到下拉框，
            // 否则切「整合包/资源包/光影」都还在按上一次的 type 搜（表现为「所有页全是模组」）。
            var match = TypeOptions.FirstOrDefault(t => t.Id == CategoryId);
            if (match != null) SelectedType = match;
            _ = SearchAsync();
            return;
        }
        if (IsWebsiteOnly) return;
        _ = LoadVersionsAsync();
    }

    // ---------- Minecraft 版本串（加载器分类要选底座版本） ----------

    /// <summary>「全部版本」哨兵：选中它就不按 MC 版本过滤，直接列加载器的完整目录。</summary>
    public const string AllVersionsLabel = "全部版本";

    public ObservableCollection<string> GameVersions { get; } = new();

    [ObservableProperty] private string? _selectedGameVersion;

    /// <summary>选中项转成真正的 MC 版本号；「全部版本」→ null（过滤条件一律省略）。</summary>
    public string? SelectedGameVersionMc =>
        string.IsNullOrEmpty(SelectedGameVersion) || SelectedGameVersion == AllVersionsLabel
            ? null
            : SelectedGameVersion;

    partial void OnSelectedGameVersionChanged(string? value)
    {
        OnPropertyChanged(nameof(SelectedGameVersionMc));
        if (string.IsNullOrEmpty(value)) return;
        if (IsCommunity)
        {
            _ = SearchAsync();   // 社区资源按 MC 版本过滤
            return;
        }
        if (ShowVersionList && !IsVanilla) _ = LoadVersionsAsync();
    }

    // ---------- 原版类型过滤 ----------

    public ObservableCollection<ComboOption> VanillaFilters { get; } = new()
    {
        new ComboOption("release", "正式版"),
        new ComboOption("snapshot", "快照"),
        new ComboOption("all", "全部"),
    };

    [ObservableProperty] private ComboOption? _selectedVanillaFilter;

    /// <summary>页面把下拉选中项回写进来（改完立刻重排列表）。</summary>
    public void SetVanillaFilter(ComboOption? option)
    {
        SelectedVanillaFilter = option;
        if (IsVanilla) FilterVanilla();
    }

    // ---------- 版本列表 ----------

    public ObservableCollection<LoaderVersionInfo> Versions { get; } = new();

    [ObservableProperty] private LoaderVersionInfo? _selectedVersion;

    [ObservableProperty] private bool _isLoadingVersions;

    /// <summary>原版版本清单是否还在拉取（哥哥 2026-12-13：别让玩家看到一闪而过的「没有版本」）。</summary>
    [ObservableProperty] private bool _isLoadingVanilla;

    [ObservableProperty] private string _emptyHint = "";

    public bool HasVersions => Versions.Count > 0;

    /// <summary>列表到底在不在加载（两个来源合一，转圈只认这个）。</summary>
    public bool IsListLoading => IsLoadingVersions || IsLoadingVanilla;

    /// <summary>只有「加载完了且确实没有」才显示空提示。</summary>
    public bool HasNoVersions => Versions.Count == 0 && !IsListLoading;

    partial void OnIsLoadingVersionsChanged(bool value) => NotifyListState();

    partial void OnIsLoadingVanillaChanged(bool value) => NotifyListState();

    private void NotifyListState()
    {
        OnPropertyChanged(nameof(IsListLoading));
        OnPropertyChanged(nameof(HasNoVersions));
        OnPropertyChanged(nameof(HasVersions));
    }

    partial void OnSelectedVersionChanged(LoaderVersionInfo? value)
    {
        if (value == null) return;
        // 原版：进版本安装页（一次选好加载器）；加载器分类：导出安装 jar
        ExportLabel = IsVanilla ? "安装这个版本" : "导出安装 Jar";
    }

    [ObservableProperty] private string _exportLabel = "导出安装 Jar";

    private async Task InitAsync()
    {
        // 先立加载标记，再碰筛选：FilterVanilla 在清单为空时会被调用，此时不能让 UI 说「没有版本」
        IsLoadingVanilla = true;
        SelectedVanillaFilter = VanillaFilters[0];
        try
        {
            _manifest = await Task.Run(_services.Versions.FetchVersionManifest);
            // 只留能装的（远古版 alpha/beta 老启动器结构不一样，塞进来只会装失败）
            var usable = _manifest.Where(v => v.Type is "release" or "snapshot").ToList();
            _vanillaAll.Clear();
            foreach (var v in usable.OrderByDescending(v => v.Id,
                         Comparer<string>.Create((a, b) => VersionCompare.Compare(a, b))))
            {
                _vanillaAll.Add(new LoaderVersionInfo(
                    v.Id,
                    null,
                    v.Type == "snapshot" ? "快照" : "正式版",
                    v.Type == "snapshot",
                    null,
                    null));
            }

            GameVersions.Clear();
            // 「全部版本」排第一并默认选中：用户不用先挑 MC 版本也能看到加载器的完整目录
            GameVersions.Add(AllVersionsLabel);
            foreach (var v in usable.Where(v => v.Type == "release")
                         .OrderByDescending(v => v.Id,
                             Comparer<string>.Create((a, b) => VersionCompare.Compare(a, b)))
                         .Select(v => v.Id))
            {
                GameVersions.Add(v);
            }
            _selectedGameVersion = GameVersions.FirstOrDefault();

            if (IsVanilla) FilterVanilla();
            else if (ShowVersionList) await LoadVersionsAsync();
        }
        catch (Exception ex)
        {
            StatusText = "";
            ErrorRaised?.Invoke("版本清单拉取失败: " + ex.Message);
        }
        finally
        {
            IsLoadingVanilla = false;
            // 清单到手后补一次筛选，把空提示 / 列表状态刷新到正确值
            if (IsVanilla) FilterVanilla();
        }
    }

    private void FilterVanilla()
    {
        var filter = SelectedVanillaFilter?.Id ?? "release";
        Versions.Clear();
        foreach (var v in _vanillaAll)
        {
            var isSnapshot = v.IsPreview;
            if (filter == "release" && isSnapshot) continue;
            if (filter == "snapshot" && !isSnapshot) continue;
            Versions.Add(v);
        }
        SelectedVersion = Versions.FirstOrDefault();
        // ⚠️ 只有真的筛空了才给提示。以前无条件写「这个筛选下没有版本」，
        // 而工具栏那个 TextBlock 是直接绑 EmptyHint、没有可见性条件的 → 列表有货也一直挂着这句。
        // 清单还没到时（IsLoadingVanilla）不写「没有版本」——否则会闪一下假提示
        EmptyHint = Versions.Count == 0 && !IsListLoading ? "这个筛选下没有版本" : "";
        NotifyListState();
    }

    private async Task LoadVersionsAsync()
    {
        if (IsVanilla) { FilterVanilla(); return; }

        // 「全部版本」= 不按 MC 版本过滤，直接列加载器的完整目录（每条自带适配范围）
        var gameVersion = SelectedGameVersionMc;

        IsLoadingVersions = true;
        EmptyHint = "";
        Versions.Clear();
        SelectedVersion = null;
        try
        {
            var list = gameVersion == null
                ? await LoaderCatalog.ListAllAsync(CategoryId, default)
                : await LoaderCatalog.ListAsync(CategoryId, gameVersion, default);
            foreach (var item in list) Versions.Add(item);
            SelectedVersion = Versions.FirstOrDefault();
            EmptyHint = list.Count == 0
                ? (gameVersion == null
                    ? $"{LoaderCatalog.Display(CategoryId)} 没有可列出的版本"
                    : $"{LoaderCatalog.Display(CategoryId)} 没有适配 Minecraft {gameVersion} 的版本")
                : "";
        }
        catch (Exception ex)
        {
            EmptyHint = "";
            StatusText = "";
            ErrorRaised?.Invoke($"{LoaderCatalog.Display(CategoryId)} 版本列表拉取失败: " + ex.Message);
        }
        finally
        {
            IsLoadingVersions = false;
            OnPropertyChanged(nameof(HasVersions));
            OnPropertyChanged(nameof(HasNoVersions));
        }
    }

    // ---------- 主操作 ----------

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "";

    public bool IsNotBusy => !IsBusy;
    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(IsNotBusy));

    /// <summary>「刷新」按钮：重拉当前分类的版本列表（原版走本地缓存重排）。</summary>
    public Task RefreshAsync()
    {
        if (IsVanilla)
        {
            FilterVanilla();
            return Task.CompletedTask;
        }
        LoaderCatalog.ClearCache();   // 手动刷新要真的重新联网，别又把缓存吐回来
        return LoadVersionsAsync();
    }

    public event Action<string>? ErrorRaised;
    public event Action<string>? InfoRaised;

    /// <summary>
    /// 页面把 SaveFilePicker 选好的路径传进来（picker 需要窗口句柄，只能在 View 层做）。
    /// 返回给用户看的一句话结果。
    /// </summary>
    public async Task<string> ExportAsync(LoaderVersionInfo info, string savePath)
    {
        IsBusy = true;
        StatusText = $"正在下载 {info.FileName ?? "安装器"}…";
        Helpers.DebugLog.Write($"DownloadPage: 导出开始 {info.Version} -> {savePath}");
        try
        {
            var size = await ModLoaderInstaller.ExportInstallerAsync(_services, info, savePath);
            var msg = $"已导出到 {savePath}（{size / 1024.0 / 1024:0.#} MB）";
            Helpers.DebugLog.Write($"DownloadPage: 导出完成 bytes={size}");

            // Fabric / Quilt 的安装器与 MC 版本无关，纯 jar 用户会不知道怎么用 → 附一份说明
            if (CategoryId is LoaderCatalog.Fabric or LoaderCatalog.Quilt)
            {
                try
                {
                    // 说明里要写「装哪个 MC 版本」：优先用这一条自己的适配范围（列表模式下
                    // SelectedGameVersion 是「全部版本」，直接写进去会变成一句废话）
                    var mcForHint = info.McRange is { Length: > 0 } r && r != "全版本"
                        ? r
                        : SelectedGameVersionMc ?? "（你的 MC 版本）";
                    var txt = Path.ChangeExtension(savePath, ".txt");
                    File.WriteAllText(txt, ModLoaderInstaller.BuildCommandHint(
                        CategoryId, Path.GetFileName(savePath), mcForHint, info.Version));
                    msg += $"，同目录附了用法说明 {Path.GetFileName(txt)}";
                }
                catch { /* 说明写不进去不影响主流程 */ }
            }

            StatusText = msg;
            InfoRaised?.Invoke(msg);

            // 只弹一句话用户还是不知道该去哪拿 → 直接把文件在资源管理器里选中
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "explorer.exe", $"/select,\"{savePath}\"") { UseShellExecute = true });
            }
            catch { /* 拉不起资源管理器不影响导出结果 */ }

            return msg;
        }
        catch (Exception ex)
        {
            StatusText = "";
            var msg = "导出失败: " + ex.Message;
            Helpers.DebugLog.Write($"DownloadPage: 导出失败 {ex.GetType().Name}: {ex.Message}");
            ErrorRaised?.Invoke(msg);
            return msg;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>原版分类的主操作：按选中版本建实例。</summary>
    [RelayCommand]
    private async Task CreateInstanceAsync()
    {
        if (SelectedVersion is not { } v)
        {
            ErrorRaised?.Invoke("先在上面的列表里选一个版本，再点「创建实例」。");
            return;
        }
        if (!_instances.IsLoggedIn)
        {
            ErrorRaised?.Invoke("还没登录。先去「账户管理」登录（离线昵称也行），再回来创建实例。");
            return;
        }

        Helpers.DebugLog.Write($"DownloadPage: 创建实例 {v.Version}");
        StatusText = $"正在创建 {v.Version} 实例，下面会出现下载进度…";
        await _instances.CreateInstanceCommand.ExecuteAsync(
            new InstancesViewModel.NewInstanceRequest(v.Version, ModLoaderKind.Vanilla));
        StatusText = $"已提交 {v.Version} 的创建请求；进度见下方进度条或「实例管理」页";
    }

    // ---------- 社区资源（Modrinth） ----------

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _isSearching;
    [ObservableProperty] private string _searchSummary = "输入关键词搜索 Modrinth（留空 = 按当前筛选浏览）";

    public ObservableCollection<ComboOption> TypeOptions { get; } = new();
    public ObservableCollection<ComboOption> LoaderOptions { get; } = new();
    public ObservableCollection<ComboOption> SortOptions { get; } = new();

    [ObservableProperty] private ComboOption? _selectedType;
    [ObservableProperty] private ComboOption? _selectedLoader;
    [ObservableProperty] private ComboOption? _selectedSort;

    public ObservableCollection<ModrinthHit> Results { get; } = new();
    [ObservableProperty] private ModrinthHit? _selectedHit;

    public ObservableCollection<DownloadTarget> Targets { get; } = new();
    [ObservableProperty] private DownloadTarget? _selectedTarget;

    public bool HasResults => Results.Count > 0;
    public bool HasNoResults => Results.Count == 0 && !IsSearching;

    partial void OnIsSearchingChanged(bool value) => OnPropertyChanged(nameof(HasNoResults));

    /// <summary>实例增删后刷新下载去向列表（进页面时调）。选项名就是实例名（2026-12-13 哥哥标注去掉「实例：」前缀）。</summary>
    public void ReloadTargets()
    {
        var keep = SelectedTarget?.Label;
        Targets.Clear();
        Targets.Add(new DownloadTarget("仅下载到 AMCL\\downloads（不装进实例）", null));
        foreach (var inst in InstanceStore.Load(_services.BaseDir)
                     .Where(i => i.Kind == InstanceKind.Java))
        {
            Targets.Add(new DownloadTarget(inst.Name, inst.Name));
        }
        SelectedTarget = Targets.FirstOrDefault(t => t.Label == keep) ?? Targets[0];
    }

    /// <summary>下拉选中项回写（DisplayMemberPath 的 ComboBox 只能靠事件拿到对象）。</summary>
    public void SetCommunityFilters(ComboOption? type, ComboOption? loader, ComboOption? sort)
    {
        var changed = false;
        if (type != null && type.Id != SelectedType?.Id) { SelectedType = type; changed = true; }
        if (loader != null && loader.Id != SelectedLoader?.Id) { SelectedLoader = loader; changed = true; }
        if (sort != null && sort.Id != SelectedSort?.Id) { SelectedSort = sort; changed = true; }
        if (changed && IsCommunity) _ = SearchAsync();
    }

    /// <summary>
    /// 搜索序号：连续切分类/改筛选时，旧请求回来不许覆盖新结果。
    /// （之前用 `if (IsSearching) return;` 直接丢掉新请求，切到「整合包」时就再也不会搜了。）
    /// </summary>
    private int _searchSeq;

    [RelayCommand]
    private async Task SearchAsync()
    {
        var seq = ++_searchSeq;
        IsSearching = true;
        Results.Clear();
        OnPropertyChanged(nameof(HasResults));
        SearchSummary = "正在搜索…";
        try
        {
            var type = SelectedType?.Id ?? "mod";
            var loader = SelectedLoader?.Id ?? "";
            var gameVersion = SelectedGameVersionMc;
            var (hits, total) = await ModrinthClient.SearchAsync(
                SearchText, type, gameVersion, loader, SelectedSort?.Id ?? "relevance",
                offset: 0, limit: 20);

            if (seq != _searchSeq) return; // 已经有更新的搜索在跑，丢弃这次结果

            foreach (var h in hits) Results.Add(h);
            SelectedHit = Results.FirstOrDefault();
            SearchSummary = total == 0
                ? $"没有匹配结果——换个关键词，或把版本/加载器放宽（当前类型：{SelectedType?.Label}）"
                : $"共 {total} 个结果，显示前 {hits.Count} 个（{SelectedType?.Label}）";
        }
        catch (Exception ex)
        {
            if (seq != _searchSeq) return;
            SearchSummary = "";
            ErrorRaised?.Invoke("Modrinth 搜索失败: " + ex.Message);
        }
        finally
        {
            if (seq == _searchSeq)
            {
                IsSearching = false;
                OnPropertyChanged(nameof(HasResults));
            }
        }
    }

    /// <summary>
    /// 由页面挂进来的「选安装去向」回调（哥哥 2026-12-13 要求：下载前弹实例选择，选哪个装哪个）。
    /// 返回 null = 用户取消。页面没挂回调时退回旧行为（用 <see cref="SelectedTarget"/>）。
    /// </summary>
    public Func<Task<DownloadTarget?>>? PickTargetAsync;

    /// <summary>
    /// 由页面挂进来的「依赖确认」回调：参数 = (主资源名, 依赖名列表)。
    /// 返回 true = 一起安装，false = 只装主资源，null = 取消。
    /// </summary>
    public Func<string, IReadOnlyList<string>, Task<bool?>>? PickDependenciesAsync;

    /// <summary>下载选中的社区资源到选中去向。</summary>
    public async Task DownloadHitAsync(ModrinthHit hit)
    {
        var subDir = ModrinthClient.TargetSubDir(hit.ProjectType);
        if (subDir == null)
        {
            ErrorRaised?.Invoke(
                $"「{hit.Title}」是{ModrinthClient.ProjectTypes.FirstOrDefault(t => t.Id == hit.ProjectType).Label ?? hit.ProjectType}，" +
                "暂不支持一键安装。请用浏览器打开项目页手动下载后导入。");
            return;
        }

        // 哥哥 2026-12-13：默认是版本隔离，资源不该堆进公共 downloads——
        // 下载前先弹实例选择，选哪个实例就装哪个实例
        var target = PickTargetAsync != null ? await PickTargetAsync() : SelectedTarget;
        if (target == null) return; // 用户取消

        IsBusy = true;
        StatusText = $"正在解析 {hit.Title} 的可用文件…";
        try
        {
            var loader = SelectedLoader?.Id is { Length: > 0 } l && hit.ProjectType is "mod" or "modpack" ? l : null;
            var files = await ModrinthClient.ListFilesAsync(hit.ProjectId, SelectedGameVersionMc, loader);
            if (files.Count == 0)
            {
                StatusText = "";
                var scope = SelectedGameVersionMc is { Length: > 0 } gv ? gv : "任意版本";
                ErrorRaised?.Invoke($"「{hit.Title}」没有适配 {scope} / {loader ?? "任意加载器"} 的文件");
                return;
            }

            var file = files.FirstOrDefault(f => f.Primary) ?? files[0];

            // ── 依赖检查：装模组时把必需依赖找出来，问用户是一起装还是只装这个 ──
            var toDownload = new List<(string Title, ModrinthFile File)> { ("", file) };
            if (hit.ProjectType == "mod" && PickDependenciesAsync != null)
            {
                StatusText = "正在检查依赖…";
                var missingDeps = new List<(string Id, string Title, ModrinthFile File)>();
                foreach (var depId in file.RequiredDependencyIds)
                {
                    if (string.Equals(depId, hit.ProjectId, StringComparison.OrdinalIgnoreCase)) continue;
                    var dep = await ModrinthClient.ResolveDependencyAsync(
                        depId, SelectedGameVersionMc, loader);
                    if (dep != null) missingDeps.Add((depId, dep.Value.Title, dep.Value.File));
                    else
                        InfoRaised?.Invoke($"依赖 {depId} 没有适配当前版本/加载器的文件，跳过（模组可能无法启动，请手动确认）");
                }

                if (missingDeps.Count > 0)
                {
                    var choice = await PickDependenciesAsync(
                        hit.Title, missingDeps.Select(d => d.Title).ToList());
                    if (choice == null) return; // 取消
                    if (choice == true)
                        foreach (var d in missingDeps)
                            toDownload.Add((d.Title, d.File));
                }
            }

            string dir;
            if (target.InstanceName is { Length: > 0 } name)
            {
                dir = Path.Combine(_services.GameDirFor(name), subDir);
            }
            else
            {
                dir = Path.Combine(_services.BaseDir, "downloads", subDir);
            }
            Directory.CreateDirectory(dir);
            var where = target.InstanceName is { Length: > 0 } n2
                ? $"实例「{n2}」的 {subDir}"
                : $"AMCL\\downloads\\{subDir}";

            var installed = new List<string>();
            for (var i = 0; i < toDownload.Count; i++)
            {
                var (title, f) = toDownload[i];
                StatusText = toDownload.Count > 1
                    ? $"正在下载 ({i + 1}/{toDownload.Count}) {f.FileName}（{f.SizeText}）…"
                    : $"正在下载 {f.FileName}（{f.SizeText}）…";
                await _services.Downloads.DownloadFileAsync(f.Url, Path.Combine(dir, f.FileName), f.Size);
                if (title.Length > 0 && title != hit.Title) installed.Add(title);
            }

            StatusText = toDownload.Count > 1
                ? $"已安装 {hit.Title} 和 {installed.Count} 个依赖到{where}"
                : $"已下载 {file.FileName} 到{where}";
            InfoRaised?.Invoke(StatusText);
        }
        catch (Exception ex)
        {
            StatusText = "";
            ErrorRaised?.Invoke("下载失败: " + ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
