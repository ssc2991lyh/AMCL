using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using AMCL.Core;
using AMCL.Core.Mods;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AMCL.ViewModels;

/// <summary>详情页右侧当前显示哪一块（左侧二级导航切换的）。</summary>
public enum DetailSection
{
    /// <summary>概览：实例信息 / 个性化 / 快捷方式 / 高级管理 / 日志。</summary>
    Overview,

    /// <summary>设置：内存 / Java / 窗口 / JVM 参数 / 模组加载器。</summary>
    Settings,

    /// <summary>内容管理：模组、资源包、光影、存档、截图、投影原理图、服务器 七选一。</summary>
    Content,
}

/// <summary>左侧二级导航的一项。</summary>
public sealed class NavItem
{
    public NavItem(string title, string glyph, DetailSection section, ContentArea? area = null)
    {
        Title = title;
        Glyph = glyph;
        Section = section;
        Area = area;
    }

    public string Title { get; }

    /// <summary>Segoe Fluent Icons 字形。</summary>
    public string Glyph { get; }

    public DetailSection Section { get; }

    /// <summary>Section == Content 时，指向哪个内容区。</summary>
    public ContentArea? Area { get; }
}

/// <summary>
/// 单实例管理 VM：按 PCL 的信息架构分成「左侧二级导航 + 右侧内容」。
/// <list type="bullet">
/// <item>概览：实例信息 / 个性化（图标、名称、描述、收藏）/ 快捷方式 / 高级管理 / 日志</item>
/// <item>设置：内存、Java、窗口、额外 JVM 参数、模组加载器</item>
/// <item>内容：模组 / 资源包 / 光影 / 存档 / 截图 / 投影原理图 / 服务器（七类共用一套列表）</item>
/// </list>
/// </summary>
public partial class InstanceDetailViewModel : ObservableObject
{
    private readonly CoreServices _services;

    /// <summary>构造线程的调度器：后台探测完成后用它回 UI 线程改行属性。</summary>
    private readonly Microsoft.UI.Dispatching.DispatcherQueue? _uiDispatcher;

    /// <summary>实例已被删除（阻止页面卸载时的自动落盘把实例复活）。</summary>
    private bool _deleted;

    public InstanceDetailViewModel(CoreServices services, string instanceName)
    {
        _services = services;
        _uiDispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        Instance = InstanceStore.Load(services.BaseDir).FirstOrDefault(i => i.Name == instanceName)
                   ?? throw new InvalidOperationException("实例不存在：" + instanceName);

        _memoryFollowGlobal = Instance.MemoryAuto;
        _memoryMb = Instance.MemoryAuto ? MemoryPlan.AutoMb() : Instance.MemoryMb;
        _extraJvmArgs = Instance.ExtraJvmArgs ?? "";
        _windowWidth = Instance.WindowWidth > 0 ? Instance.WindowWidth : 854;
        _windowHeight = Instance.WindowHeight > 0 ? Instance.WindowHeight : 480;
        _autoJava = string.IsNullOrWhiteSpace(Instance.JavaPath);
        _description = Instance.Description ?? "";
        _instanceServerAddress = Instance.ServerAddress ?? "";
        _instanceJvmArgs = Instance.ExtraJvmArgs ?? "";
        _isFavorite = Instance.IsFavorite;

        GameNav = new List<NavItem>
        {
            new("概览", "\uE80F", DetailSection.Overview),
            new("设置", "\uE713", DetailSection.Settings),
        };
        var isVanilla = string.IsNullOrWhiteSpace(Instance.Loader)
                        || string.Equals(Instance.Loader, "vanilla", StringComparison.OrdinalIgnoreCase);
        ContentNav = new List<NavItem>
        {
            new("模组", "\uE74C", DetailSection.Content, ContentArea.Mod),
            new("资源包", "\uE7B8", DetailSection.Content, ContentArea.ResourcePack),
            new("光影", "\uE76C", DetailSection.Content, ContentArea.ShaderPack),
            new("存档", "\uE8B7", DetailSection.Content, ContentArea.Save),
            new("截图", "\uE91B", DetailSection.Content, ContentArea.Screenshot),
            new("投影原理图", "\uE7C5", DetailSection.Content, ContentArea.Schematic),
            new("服务器", "\uE774", DetailSection.Content, ContentArea.Server),
        };
        if (isVanilla)
        {
            ContentNav.RemoveAll(n => n.Area is ContentArea.Mod or ContentArea.Schematic);
        }
        IsVanillaInstance = isVanilla;

        RefreshContent();
        RefreshLog();
        _ = LoadJavasAsync();

        // 图标要在 UI 线程上建 BitmapImage，构造函数本来就在 UI 线程跑
        try
        {
            IconSource = !string.IsNullOrWhiteSpace(Instance.IconPath) && File.Exists(Instance.IconPath)
                ? new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Instance.IconPath!))
                : Helpers.AssetImages.LoaderDefault(Instance.Loader);
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "InstanceDetailViewModel.IconSource");
        }
    }

    public GameInstance Instance { get; }

    // ==================== 基本展示 ====================

    /// <summary>
    /// 页头图标：和实例列表卡片同一套规则——自定义图优先，没设就按加载器取内嵌素材。
    /// <para>直接摆 PNG 本身，不垫底板（哥哥 2026-12-12 对列表卡片的同一要求）。</para>
    /// </summary>
    [ObservableProperty]
    private Microsoft.UI.Xaml.Media.ImageSource? _iconSource;

    public bool HasIcon => IconSource != null;

    /// <summary>个性化卡里图标那行说明：没自定义图标时写「实例默认图标」，有自定义图标就空着。</summary>
    public string IconCaption => HasIcon ? "" : "实例默认图标";

    public bool HasIconCaption => !HasIcon;

    partial void OnIconSourceChanged(Microsoft.UI.Xaml.Media.ImageSource? value)
    {
        OnPropertyChanged(nameof(HasIcon));
        OnPropertyChanged(nameof(IconCaption));
        OnPropertyChanged(nameof(HasIconCaption));
    }

    /// <summary>这个是自定义图（不是加载器默认图）才允许「恢复默认」。</summary>
    public bool HasCustomIcon => !string.IsNullOrWhiteSpace(Instance.IconPath);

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

    public string GameDir => _services.GameDirFor(Instance);

    /// <summary>游戏目录是不是本实例独占（导入实例可能指向整个 .minecraft，删除时要保护）。</summary>
    public bool GameDirIsShared
    {
        get
        {
            var target = Path.GetFullPath(GameDir).TrimEnd(Path.DirectorySeparatorChar);
            var baseDir = Path.GetFullPath(_services.BaseDir).TrimEnd(Path.DirectorySeparatorChar);
            return string.Equals(target, baseDir, StringComparison.OrdinalIgnoreCase)
                   || target.StartsWith(Path.Combine(baseDir, "versions") + Path.DirectorySeparatorChar,
                       StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---------- 概览：实例信息 ----------

    public string LaunchCountText => Instance.LaunchCount <= 0
        ? "还没启动过"
        : $"共 {Instance.LaunchCount} 次";

    public string LastPlayedText => Instance.LastPlayed == default
        ? "还没启动过"
        : Instance.LastPlayed.ToString("yyyy-MM-dd HH:mm");

    public string DescriptionText => string.IsNullOrWhiteSpace(Instance.Description)        ? "还没有描述。写两句话，方便以后认出这个整合包是干嘛的。"
        : Instance.Description!;

    // ==================== 左侧二级导航 ====================

    public List<NavItem> GameNav { get; }
    public List<NavItem> ContentNav { get; }

    /// <summary>裸原版实例（没有加载器）。</summary>
    public bool IsVanillaInstance { get; private set; }

    /// <summary>概览快捷方式里「模组」按钮是否显示。</summary>
    public bool ShowModShortcut => !IsVanillaInstance;

    [ObservableProperty] private DetailSection _section = DetailSection.Overview;

    public bool IsOverview => Section == DetailSection.Overview;
    public bool IsSettings => Section == DetailSection.Settings;
    public bool IsContent => Section == DetailSection.Content;

    partial void OnSectionChanged(DetailSection value)
    {
        OnPropertyChanged(nameof(IsOverview));
        OnPropertyChanged(nameof(IsSettings));
        OnPropertyChanged(nameof(IsContent));
    }

    /// <summary>点左侧导航时调用（View 的 SelectionChanged 里转过来）。</summary>
    public void SelectSection(NavItem item)
    {
        if (item.Area is { } area) CurrentArea = area;
        Section = item.Section;
        if (item.Section == DetailSection.Content) RefreshContent();
        if (item.Section == DetailSection.Overview) ReloadStats();
        // 落到内容页就自动核对一次（模组查更新、资源包/光影补图标）
        if (item.Section == DetailSection.Content) AutoEnrichIfNeeded();
    }

    // ==================== 概览：个性化 ====================

    [ObservableProperty] private bool _isFavorite;

    public string FavoriteText => IsFavorite ? "已收藏" : "收藏";

    partial void OnIsFavoriteChanged(bool value)
    {
        OnPropertyChanged(nameof(FavoriteText));
        Instance.IsFavorite = value;
        SaveToDisk();
    }

    [ObservableProperty] private string _description = "";

    /// <summary>保存描述（View 弹输入框，确认后调它）。</summary>
    public void ApplyDescription(string? text)
    {
        Instance.Description = string.IsNullOrWhiteSpace(text) ? null : text!.Trim();
        Description = Instance.Description ?? "";
        SaveToDisk();
        OnPropertyChanged(nameof(DescriptionText));
        StatusText = "描述已保存";
    }

    // ---------- 启动选项（每实例设置，2026-12-13 哥哥标注：不该挂在全局设置上） ----------

    /// <summary>启动后自动进入的服务器地址；空 = 只启动游戏。留空回退全局存量配置（GameLauncher 里兜底）。</summary>
    [ObservableProperty] private string _instanceServerAddress = "";

    /// <summary>实例级自定义 JVM 参数；空 = 只用内置调优组。</summary>
    [ObservableProperty] private string _instanceJvmArgs = "";

    partial void OnInstanceServerAddressChanged(string value)
    {
        Instance.ServerAddress = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        SaveToDisk();
    }

    partial void OnInstanceJvmArgsChanged(string value)
    {
        Instance.ExtraJvmArgs = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        SaveToDisk();
    }

    /// <summary>
    /// 重命名实例。返回空串表示成功，否则是给用户看的失败原因。
    /// <para>本启动器自己建的实例目录是 <c>games\&lt;名字&gt;</c>，改名要连目录一起搬；
    /// 从现成 .minecraft 导入的实例 <see cref="GameInstance.GameDir"/> 是写死的绝对路径，
    /// 名字只是标识，所以不动磁盘。</para>
    /// </summary>
    public string Rename(string? newName)
    {
        var wanted = (newName ?? "").Trim();
        if (wanted.Length == 0) return "名字不能为空。";
        if (wanted == Instance.Name) return "";
        if (wanted.IndexOfAny(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }) >= 0)
            return "名字里不能有 \\ / : * ? \" < > | 这些字符。";

        var all = InstanceStore.Load(_services.BaseDir);
        if (all.Any(i => !ReferenceEquals(i, Instance)
                         && string.Equals(i.Name, wanted, StringComparison.OrdinalIgnoreCase)))
        {
            return $"已经有叫「{wanted}」的实例了。";
        }

        var oldName = Instance.Name;
        try
        {
            // 只有「目录跟着名字走」的实例才需要搬文件夹
            if (string.IsNullOrEmpty(Instance.GameDir))
            {
                var oldDir = Path.Combine(_services.BaseDir, "games", oldName);
                var newDir = Path.Combine(_services.BaseDir, "games", wanted);
                if (Directory.Exists(oldDir) && !Directory.Exists(newDir))
                    Directory.Move(oldDir, newDir);
            }

            Instance.Name = wanted;
            var idx = all.FindIndex(i => i.Id == Instance.Id);
            if (idx >= 0) all[idx] = Instance;
            else all.Add(Instance);
            InstanceStore.Save(_services.BaseDir, all);

            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(SubtitleText));
            Helpers.DebugLog.Write($"实例改名: {oldName} → {wanted}");
            StatusText = $"已改名：{oldName} → {wanted}";
            return "";
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "InstanceDetailViewModel.Rename");
            return "改名失败: " + ex.Message;
        }
    }

    // ==================== 内容管理（七类共用） ====================

    [ObservableProperty] private ContentArea _currentArea = ContentArea.Mod;

    public ContentAreaInfo AreaInfo => ContentAreas.Get(CurrentArea);

    /// <summary>标题（模组管理 / 存档管理 …）。</summary>
    public string AreaTitle => AreaInfo.Title;

    public string AreaShortLabel => AreaInfo.ShortLabel;

    public string AreaDir => ContentScanner.Dir(GameDir, CurrentArea);

    [ObservableProperty] private string _areaCountText = "";

    [ObservableProperty] private string _areaEmptyHint = "";

    /// <summary>这一类能不能启用/禁用（只有模组 / 资源包 / 光影能）。</summary>
    public bool AreaCanToggle => AreaInfo.CanToggle;

    /// <summary>这一类能不能删（服务器列表只读，不给删）。</summary>
    public bool AreaCanDelete => CurrentArea != ContentArea.Server;

    /// <summary>删除是否进回收站（存档 / 截图 / 投影 是用户劳动成果，删错没法找回）。</summary>
    public bool AreaDeletesToRecycle =>
        CurrentArea is ContentArea.Save or ContentArea.Screenshot or ContentArea.Schematic;

    public ObservableCollection<ContentRow> Items { get; } = new();

    [ObservableProperty] private ContentRow? _selectedItem;

    public bool HasItems => Items.Count > 0;
    public bool HasNoItems => Items.Count == 0;

    partial void OnCurrentAreaChanged(ContentArea value)
    {
        OnPropertyChanged(nameof(AreaInfo));
        OnPropertyChanged(nameof(AreaTitle));
        OnPropertyChanged(nameof(AreaShortLabel));
        OnPropertyChanged(nameof(AreaDir));
        OnPropertyChanged(nameof(AreaCanToggle));
        OnPropertyChanged(nameof(AreaCanDelete));
        OnPropertyChanged(nameof(AreaDeletesToRecycle));
        OnPropertyChanged(nameof(AreaSupportsUpdate));
        RefreshContent();
    }

    /// <summary>
    /// 服务器页：后台逐个探测（PCL 同款 status 协议），把「在线人数 / 延迟」写到行上。
    /// 只是展示，失败就标离线，不打扰玩家。
    /// </summary>
    private async Task PingServersAsync()
    {
        var targets = Items
            .Where(r => r.Item.Path.EndsWith("servers.dat", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(r.Subtitle))
            .Select(r => (Row: r, Address: r.Subtitle))
            .ToList();
        if (targets.Count == 0) return;

        foreach (var target in targets) target.Row.PingText = "探测中…";

        await Task.WhenAll(targets.Select(async target =>
        {
            var status = await Core.ServerPing.PingAsync(target.Address).ConfigureAwait(false);
            var text = status.Ok
                ? $"在线 {status.Online}/{status.Max} · {status.LatencyMs} ms"
                  + (string.IsNullOrEmpty(status.VersionName) ? "" : $" · {status.VersionName}")
                : $"离线（{status.Error}）";
            _uiDispatcher?.TryEnqueue(() => target.Row.PingText = text);
        })).ConfigureAwait(false);
    }

    /// <summary>按当前类型重扫目录。切类型、增删改之后都要调。</summary>
    [RelayCommand]
    public void RefreshContent()
    {
        var keep = SelectedItem?.Item.Path;
        Items.Clear();
        foreach (var item in ContentScanner.Scan(GameDir, CurrentArea)) Items.Add(new ContentRow(item));
        SelectedItem = Items.FirstOrDefault(i => i.Item.Path == keep) ?? Items.FirstOrDefault();

        var info = AreaInfo;
        AreaEmptyHint = info.EmptyHint;
        var enabled = Items.Count(i => i.Item.Enabled);
        AreaCountText = Items.Count == 0
            ? $"还没有{info.ShortLabel}"
            : info.CanToggle
                ? $"共 {Items.Count} 个，启用 {enabled} 个"
                : $"共 {Items.Count} 个";
        if (CurrentArea == ContentArea.Server && Items.Count > 0)
            AreaCountText += "（只读，改服务器请进游戏里操作）";

        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(HasNoItems));

        if (CurrentArea == ContentArea.Server) _ = PingServersAsync();

        // 图标：先看本地缓存（纯读盘，很快）；jar / zip 自带图（模组 logoFile、资源包 pack.png）
        // 的顺便抽出来——放后台抽，一次要开上百个 zip，串在 UI 线程会明显卡一下
        var hasEmbedded = false;
        foreach (var row in Items)
        {
            row.PlaceholderGlyph = PlaceholderGlyphFor(CurrentArea);
            var cached = ModIconCache.TryGet(row.Item.CacheKey);
            if (cached != null)
            {
                row.SetIconFromFile(cached);
                continue;
            }
            if (!string.IsNullOrEmpty(row.Item.LogoEntry)) hasEmbedded = true;
        }
        if (hasEmbedded) ExtractEmbeddedIcons();
    }

    /// <summary>
    /// 没图标时列表里显示的占位字形（按内容类型）。影包这类 zip 里根本没有图，
    /// 与其留一个空洞把标题往左挤，不如给一个统一的图标位，列表看起来才整齐。
    /// </summary>
    private static string PlaceholderGlyphFor(ContentArea area) => area switch
    {
        ContentArea.Mod => "\uE74C",
        ContentArea.ResourcePack => "\uE7B8",
        ContentArea.ShaderPack => "\uE76C",
        ContentArea.Save => "\uE8B7",
        ContentArea.Screenshot => "\uE91B",
        ContentArea.Schematic => "\uE7C5",
        ContentArea.Server => "\uE774",
        _ => "\uE7C5",
    };

    /// <summary>
    /// 把「jar 自带图标」抽到缓存目录并在 UI 线程挂上去。
    /// <para>为什么放后台：一次刷新可能上百个 jar，每个都要开 zip 读中央目录，
    /// 串在 UI 线程上会明显卡一下。抽完再用 DispatcherQueue 回 UI 赋值。</para>
    /// </summary>
    private void ExtractEmbeddedIcons()
    {
        var pending = Items
            .Where(r => !r.HasIcon && !string.IsNullOrEmpty(r.Item.LogoEntry))
            .Select(r => (Row: r, r.Item.Path, Logo: r.Item.LogoEntry!, r.Item.CacheKey))
            .ToList();
        if (pending.Count == 0) return;

        _ = Task.Run(() =>
        {
            var done = new List<(ContentRow Row, string File)>();
            foreach (var p in pending)
            {
                var file = ModIconCache.EnsureFromJar(p.Path, p.Logo, p.CacheKey);
                if (file != null) done.Add((p.Row, file));
            }
            if (done.Count == 0) return;
            var queue = App.MainWindow?.DispatcherQueue;
            if (queue == null) return;
            queue.TryEnqueue(() =>
            {
                foreach (var (row, file) in done) row.SetIconFromFile(file);
            });
        });
    }

    /// <summary>切换启用/禁用（改 .disabled 后缀，游戏自己会忽略）。</summary>
    [RelayCommand]
    private void ToggleItem()
    {
        if (SelectedItem is not { } row) return;
        if (!AreaCanToggle)
        {
            StatusText = "这一类内容不支持启用/禁用。";
            return;
        }
        try
        {
            var wasEnabled = row.Item.Enabled;
            ContentScanner.SetEnabled(row.Item, !wasEnabled);
            RefreshContent();
            StatusText = (wasEnabled ? "已禁用 " : "已启用 ") + row.RawName;
        }
        catch (Exception ex)
        {
            ErrorRaised?.Invoke("切换失败: " + ex.Message);
        }
    }

    /// <summary>删除选中条目。确认框由 View 弹（VM 不碰 UI）。</summary>
    public void DeleteItem(ContentRow row)
    {
        if (CurrentArea == ContentArea.Server)
        {
            ErrorRaised?.Invoke("服务器列表是只读的，删服务器请进游戏「多人游戏」里操作。");
            return;
        }

        var target = row.Item.Path;
        try
        {
            if (AreaDeletesToRecycle)
            {
                if (!FileOps.DeleteToRecycleBin(target))
                    throw new IOException("移到回收站失败（可能文件被占用）。");
            }
            else if (row.Item.IsFolder) Directory.Delete(target, true);
            else File.Delete(target);

            RefreshContent();
            StatusText = (AreaDeletesToRecycle ? "已移到回收站：" : "已删除：") + row.RawName;
        }
        catch (Exception ex)
        {
            ErrorRaised?.Invoke("删除失败: " + ex.Message);
        }
    }

    /// <summary>打开这一类内容的目录（不存在就先建，玩家丢文件不用自己找路径）。</summary>
    [RelayCommand]
    private void OpenAreaDir()
    {
        try
        {
            Directory.CreateDirectory(AreaDir);
            Process.Start(new ProcessStartInfo(AreaDir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ErrorRaised?.Invoke("打开目录失败: " + ex.Message);
        }
    }

    /// <summary>在资源管理器里定位选中条目（双击列表项）。</summary>
    /// <summary>双击截图行：用系统默认看图程序打开这张图。</summary>
    public void OpenImage(ContentRow? row)
    {
        var path = row?.Item.Path;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "OpenImage " + path);
            ErrorRaised?.Invoke("打不开这张图: " + ex.Message);
        }
    }

    public void RevealItem(ContentRow? row)
    {
        var target = row?.Item.Path;
        if (string.IsNullOrEmpty(target)) return;
        try
        {
            if (File.Exists(target))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{target}\"") { UseShellExecute = true });
            else if (Directory.Exists(target))
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ErrorRaised?.Invoke("打开位置失败: " + ex.Message);
        }
    }

    // ==================== 模组：联网查图标 / 查更新 / 升级 ====================

    /// <summary>只有「模组」这一类能判断版本升级。</summary>
    public bool AreaSupportsUpdate => CurrentArea == ContentArea.Mod;

    /// <summary>
    /// 这一类可以联网补信息（图标）：模组 / 资源包 / 光影。
    /// <para>资源包大多自带 <c>pack.png</c>、光影包 zip 里根本没有图标文件，所以这两类也要联网补。</para>
    /// </summary>
    public bool AreaSupportsEnrich =>
        CurrentArea is ContentArea.Mod or ContentArea.ResourcePack or ContentArea.ShaderPack;

    /// <summary>本次打开页面已经自动核对过哪些类别（避免每次刷新都联网）。</summary>
    private readonly HashSet<ContentArea> _enriched = new();

    /// <summary>
    /// 切到模组/资源包/光影页时<b>自动</b>跑一次联网核对（哥哥 2026-12-13 要求「自动执行」）。
    /// <para>每类只自动跑一次：之后手点「刷新」不会再去联网，想重新核对按「联网核对」。</para>
    /// </summary>
    private void AutoEnrichIfNeeded()
    {
        if (IsCheckingMods || !AreaSupportsEnrich || Items.Count == 0) return;
        if (!_enriched.Add(CurrentArea)) return;
        Helpers.DebugLog.Write($"自动联网核对: area={CurrentArea} count={Items.Count}");
        ModCheckStatus = $"正在自动核对 {Items.Count} 个{AreaShortLabel}…";
        CheckModsCommand.Execute(null);
    }

    /// <summary>
    /// 来源下拉。<b>默认自动</b>：Modrinth 按文件指纹精确匹配、版本判断可靠，所以永远先它；
    /// 没匹配上的再交给 CurseForge 补（那部分多是作者只发在 CurseForge 的模组）。
    /// 两个站都不需要 Key：CurseForge 走公开镜像。
    /// </summary>
    public List<string> ModStations { get; } = new()
    {
        "自动（Modrinth 优先，缺的补 CurseForge）",
        "仅 Modrinth",
        "仅 CurseForge",
    };

    [ObservableProperty] private int _modStationIndex;

    [ObservableProperty] private bool _isCheckingMods;

    [ObservableProperty] private string _modCheckStatus = "";

    /// <summary>有没有能升级的（决定「全部升级」按钮亮不亮）。</summary>
    public bool HasAnyUpdate => Items.Any(r => r.CanUpdate);

    public string UpdateSummaryText
    {
        get
        {
            var updatable = Items.Count(r => r.CanUpdate);
            if (!IsCheckingMods && updatable == 0) return "";
            return updatable == 0 ? "没有可升级的模组" : $"{updatable} 个模组可以升级";
        }
    }

    /// <summary>核对/升级进行中时按钮要灰掉（防止连点把同一批文件替换两遍）。</summary>
    public bool IsNotCheckingMods => !IsCheckingMods;

    partial void OnIsCheckingModsChanged(bool value)
    {
        OnPropertyChanged(nameof(IsNotCheckingMods));
        OnPropertyChanged(nameof(HasAnyUpdate));
        OnPropertyChanged(nameof(UpdateSummaryText));
    }

    /// <summary>
    /// 联网核对：拿图标 + 看有没有新版本。
    /// <para>模组：Modrinth 按 jar 的 SHA-1 精确匹配，匹配不到的再用名字搜一次，CurseForge 补漏；
    /// 资源包 / 光影：只补图标和项目信息，不判版本（它们没有「加载器版本」这一说）。</para>
    /// </summary>
    [RelayCommand]
    private async Task CheckModsAsync()
    {
        if (IsCheckingMods) return;
        if (!AreaSupportsEnrich)
        {
            ModCheckStatus = "存档 / 截图 / 投影 / 服务器没有联网信息可核对。";
            return;
        }

        // 搜名字时优先用 modId（jar 里 mods.toml / fabric.mod.json 的 id，最准），
        // 没有元数据才退回显示名。文件名带 [中文名] 前缀的情况也能靠这个救回来。
        var jars = Items
            .Where(r => !r.IsFolder)
            .Select(r => (r.Item.Path, string.IsNullOrWhiteSpace(r.Item.ModId) ? r.DisplayTitle : r.Item.ModId!))
            .ToList();
        if (jars.Count == 0)
        {
            ModCheckStatus = $"这个实例还没有{AreaShortLabel}。";
            return;
        }

        var isModArea = CurrentArea == ContentArea.Mod;
        var useCurseForge = isModArea && ModStationIndex == 2;
        var useModrinthOnly = isModArea && ModStationIndex == 1;
        // CurseForge 默认走公开镜像（匿名可用），设置里填的 Key 只是镜像挂了之后的备用直连
        var apiKey = _services.Settings.CurseForgeApiKey ?? "";

        IsCheckingMods = true;
        ModCheckStatus = "开始联网核对…";
        try
        {
            var progress = new Progress<string>(s => ModCheckStatus = s);
            List<ModUpdateInfo> results;
            if (!isModArea)
            {
                // 资源包 / 光影：站上项目自带图标，直接按名字对过去就行
                results = await ModUpdateService.CheckPackIconsAsync(
                    jars, isShader: CurrentArea == ContentArea.ShaderPack, progress);
            }
            else if (useCurseForge)
            {
                results = await ModUpdateService.CheckCurseForgeAsync(
                    apiKey, jars, Instance.Loader, ResolveMcVersion(), progress);
            }
            else if (useModrinthOnly)
            {
                results = await ModUpdateService.CheckModrinthAsync(jars, Instance.Loader, progress);
            }
            else
            {
                // 自动：Modrinth 优先，它的指纹匹配更准；没匹配上的再让 CurseForge 补
                results = await ModUpdateService.CheckAutoAsync(
                    apiKey, jars, Instance.Loader, ResolveMcVersion(), progress);
            }

            var byPath = results
                .Where(r => !string.IsNullOrEmpty(r.LocalPath))
                .GroupBy(r => r.LocalPath, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var matched = 0;
            var withIcon = 0;
            foreach (var row in Items)
            {
                if (!byPath.TryGetValue(row.Item.Path, out var info)) continue;
                row.ApplyUpdate(info);
                if (info.Matched) matched++;

                // 图标：先看缓存，没有就下（失败就算了，不挡升级）
                if (string.IsNullOrEmpty(info.IconUrl)) continue;
                ModCheckStatus = $"下载图标 {row.PlainTitle}…";
                var local = await ModIconCache.EnsureAsync(row.Item.CacheKey, info.IconUrl);
                if (local == null) continue;
                row.SetIconFromFile(local);
                withIcon++;
            }

            var updatable = Items.Count(r => r.CanUpdate);
            var summary = isModArea
                ? $"核对完成：{matched} 个在 {(useCurseForge ? "CurseForge" : useModrinthOnly ? "Modrinth" : "Modrinth / CurseForge")} 上找到，" +
                  $"{withIcon} 个拿到图标，{updatable} 个可升级"
                : $"核对完成：{matched} 个在 Modrinth 上找到，{withIcon} 个拿到图标";
            ModCheckStatus = summary;
            StatusText = ModCheckStatus;
            OnPropertyChanged(nameof(HasAnyUpdate));
            OnPropertyChanged(nameof(UpdateSummaryText));
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "InstanceDetailViewModel.CheckMods");
            ModCheckStatus = "联网核对失败：" + ex.Message;
            ErrorRaised?.Invoke("联网核对失败：\n" + ex.Message);
        }
        finally
        {
            IsCheckingMods = false;
            OnPropertyChanged(nameof(HasAnyUpdate));
            OnPropertyChanged(nameof(UpdateSummaryText));
        }
    }

    /// <summary>当前实例的底座 MC 版本（CurseForge 按版本过滤要用；推不出来就不过滤）。</summary>
    private string? ResolveMcVersion()
    {
        try
        {
            var detail = _services.Versions.LoadLocalVersionDetail(Instance.VersionId);
            var resolved = Core.ModLoaders.BaseVersionResolver.Resolve(
                Instance.VersionId, detail.Str("inheritsFrom"));
            if (!string.IsNullOrWhiteSpace(resolved)) return resolved;

            if (Instance.Loader == "neoforge" && !string.IsNullOrWhiteSpace(Instance.LoaderVersion))
                return Core.ModLoaders.LoaderCatalog.McOfNeoForgeVersion(Instance.LoaderVersion!);

            if (Instance.Loader == "forge" && Instance.LoaderVersion?.StartsWith("1.") == true)
                return Instance.LoaderVersion.Split('-')[0];

            return null;
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "InstanceDetailViewModel.ResolveMcVersion");
            return null;
        }
    }

    /// <summary>升级选中的那一个。</summary>
    [RelayCommand]
    private async Task UpdateSelectedAsync()
    {
        if (SelectedItem is not { CanUpdate: true } row)
        {
            ModCheckStatus = "先选一个可升级的模组（列表里带「可升级」角标的那种）。";
            return;
        }
        await UpdateRowsAsync(new[] { row });
    }

    /// <summary>升级所有能升级的。</summary>
    [RelayCommand]
    private async Task UpdateAllAsync()
    {
        var targets = Items.Where(r => r.CanUpdate).ToList();
        if (targets.Count == 0)
        {
            ModCheckStatus = "现在没有可升级的模组，先点「联网核对」。";
            return;
        }
        await UpdateRowsAsync(targets);
    }

    /// <summary>
    /// 逐个替换：下载新版 → 旧文件进回收站 → 新文件落地。全程不删任何文件（旧版都留着能回退）。
    /// </summary>
    private async Task UpdateRowsAsync(IReadOnlyList<ContentRow> rows)
    {
        if (IsCheckingMods) return;
        IsCheckingMods = true;
        var ok = 0;
        var fail = new List<string>();
        try
        {
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var info = row.Update;
                if (info == null || !info.CanUpdate) continue;
                ModCheckStatus = $"升级 {i + 1}/{rows.Count}：{row.PlainTitle}…";
                try
                {
                    await ModUpdateService.InstallUpdateAsync(info);
                    ok++;
                }
                catch (Exception ex)
                {
                    Helpers.DebugLog.Write(ex, "模组升级失败 " + info.LocalFileName);
                    fail.Add($"{row.PlainTitle}：{ex.Message}");
                }
            }

            RefreshContent(); // 重新扫目录：新文件名不同，旧条目自然消失
            ModCheckStatus = fail.Count == 0
                ? $"升级完成：{ok} 个模组已替换（旧文件都在回收站）"
                : $"升级完成：成功 {ok} 个，失败 {fail.Count} 个";
            if (fail.Count > 0)
                ErrorRaised?.Invoke("下面这些没升成：\n\n" + string.Join("\n", fail));
            StatusText = ModCheckStatus;
        }
        finally
        {
            IsCheckingMods = false;
            OnPropertyChanged(nameof(HasAnyUpdate));
            OnPropertyChanged(nameof(UpdateSummaryText));
        }
    }

    // ==================== 服务器整合包（梦鱼托管） ====================

    [ObservableProperty] private bool _serverPackBusy;
    [ObservableProperty] private bool _hasServerPack;
    [ObservableProperty] private string _serverPackTitle = "未接入服务器整合包";
    [ObservableProperty] private string _serverPackStatus = "接入后，启动时会自动校验并补齐服务器发布的内容。";

    /// <summary>页面进来时读一次本地绑定（不发网络请求）。</summary>
    public void LoadServerPackInfo()
    {
        var binding = Core.ServerPack.PackBindService.LoadInstanceBinding(Instance.GameDir ?? "");
        HasServerPack = binding != null;
        ServerPackTitle = binding == null
            ? "未接入服务器整合包"
            : $"{binding.ProjectId} · {binding.BaseUrl}";
        ServerPackStatus = binding == null
            ? "接入后，启动时会自动校验并补齐服务器发布的内容。"
            : "已接入（点「检查更新」向服务器确认最新版本与签名）。";
        if (binding != null) _ = LoadServerPackGroupsAsync();
        else
        {
            ServerPackGroups.Clear();
            OnPropertyChanged(nameof(HasServerPackGroups));
        }
    }

    /// <summary>可选内容（光影 / 材质包…）的开关项。</summary>
    public ObservableCollection<ServerPackGroupItem> ServerPackGroups { get; } = new();

    public bool HasServerPackGroups => ServerPackGroups.Count > 0;

    /// <summary>拉一次清单，把可选组列出来（带玩家当前开关状态）。</summary>
    private async Task LoadServerPackGroupsAsync()
    {
        ServerPackGroups.Clear();
        OnPropertyChanged(nameof(HasServerPackGroups));
        if (string.IsNullOrWhiteSpace(Instance.GameDir)) return;

        var binding = Core.ServerPack.PackBindService.LoadInstanceBinding(Instance.GameDir);
        if (binding == null) return;

        var latest = await Core.ServerPack.PackManifestClient
            .FetchLatestAsync(binding, CancellationToken.None);
        if (!latest.Ok || latest.Manifest == null) return;

        var local = Core.ServerPack.PackLocalState.For(Instance.GameDir!, binding.PlayerHome);
        var optionPrefs = local.LoadOptionPreferences();
        foreach (var group in latest.Manifest.OptionalGroups)
        {
            var current = group;
            ServerPackGroups.Add(new ServerPackGroupItem(group, optionPrefs.IsEnabled(group), async enabled =>
            {
                // 与服主默认一致就删掉这条（回到"跟随默认"），否则记玩家选择
                local.SaveOptionChoice(current.Id,
                    enabled == current.DefaultInstall ? null : enabled);
                ServerPackStatus = enabled
                    ? $"已开启「{current.Title}」，下次更新会装上。"
                    : $"已关闭「{current.Title}」，下次更新会移除（自己改过的会保留）。";
                await CheckServerPackAsync();
            }));
        }
        OnPropertyChanged(nameof(HasServerPackGroups));
    }

    /// <summary>选完绑定文件后调用：验签通过才写进实例。</summary>
    public async Task BindServerPackAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(Instance.GameDir)) return;
        ServerPackBusy = true;
        ServerPackStatus = "正在校验签名…";
        try
        {
            var result = await Core.ServerPack.PackBindService
                .BindAsync(Instance.GameDir!, path, CancellationToken.None);
            ServerPackStatus = result.Ok
                ? result.Message
                : "接入失败：" + result.Message;
            if (result.Ok) LoadServerPackInfo();
            if (result.Ok) ServerPackStatus = result.Message;
        }
        finally
        {
            ServerPackBusy = false;
        }
    }

    /// <summary>向服务器确认最新版本（已接入才可用）。</summary>
    [RelayCommand]
    private async Task CheckServerPackAsync()
    {
        var binding = Core.ServerPack.PackBindService.LoadInstanceBinding(Instance.GameDir ?? "");
        if (binding == null)
        {
            ServerPackStatus = "还没接入绑定文件。";
            return;
        }

        ServerPackBusy = true;
        ServerPackStatus = "正在向服务器确认…";
        try
        {
            var result = await Core.ServerPack.PackUpdater
                .CheckAsync(Instance.GameDir!, CancellationToken.None);
            ServerPackStatus = result.Ok
                ? Core.ServerPack.PackBindService.Describe(result.Manifest!) + "\n" + result.Message
                : "检查失败：" + result.Message;
        }
        finally
        {
            ServerPackBusy = false;
        }
    }

    /// <summary>立即执行更新（下载 + 事务替换 + 落状态）。</summary>
    [RelayCommand]
    private async Task UpdateServerPackAsync()
    {
        if (string.IsNullOrWhiteSpace(Instance.GameDir)) return;
        ServerPackBusy = true;
        ServerPackStatus = "正在更新…";
        try
        {
            var progress = new Progress<Core.ServerPack.PackProgress>(p => ServerPackStatus = p.Message);
            var result = await Core.ServerPack.PackUpdater
                .UpdateAsync(Instance.GameDir!, progress, CancellationToken.None);
            ServerPackStatus = result.Ok ? result.Message : "更新失败：" + result.Message;
        }
        finally
        {
            ServerPackBusy = false;
        }
    }

    // ==================== 运行设置 ====================

    [ObservableProperty] private double _memoryMb;

    /// <summary>全屏启动（默认不勾；勾了记住）。关掉才显示窗口大小。</summary>
    [ObservableProperty] private bool _fullscreen;

    /// <summary>窗口大小输入框是否可见（全屏时不显示）。</summary>
    public bool WindowSizeVisible => !Fullscreen;

    partial void OnFullscreenChanged(bool value)
    {
        Instance.Fullscreen = value;
        SaveToDisk();
        OnPropertyChanged(nameof(WindowSizeVisible));
    }

    /// <summary>内存跟随全局：每次启动按系统内存 + 当前空闲现算（哥哥 2026-12-13 要求）。</summary>
    [ObservableProperty] private bool _memoryFollowGlobal = true;

    [ObservableProperty] private string _extraJvmArgs = "";

    /// <summary>手动内存滑条的可用性：跟随全局时禁用。</summary>
    public bool MemoryManual => !MemoryFollowGlobal;

    /// <summary>内存说明文字。</summary>
    public string MemoryText => MemoryFollowGlobal
        ? $"跟随全局 · 本次启动约 {MemoryPlan.AutoMb()} MB（本机 {MemoryPlan.TotalMb() / 1024} GB，"
          + $"空闲 {MemoryPlan.AvailableMb() / 1024} GB）"
        : $"手动 {Instance.MemoryMb} MB";

    partial void OnMemoryFollowGlobalChanged(bool value)
    {
        Instance.MemoryAuto = value;
        if (value) Instance.MemoryMb = MemoryPlan.AutoMb();
        SaveToDisk();
        OnPropertyChanged(nameof(MemoryManual));
        OnPropertyChanged(nameof(MemoryText));
    }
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

    partial void OnAutoJavaChanged(bool value)
    {
        OnPropertyChanged(nameof(JavaHint));
        OnPropertyChanged(nameof(IsJavaComboEnabled));
        if (!value && SelectedJava == null) SelectedJava = Javas.FirstOrDefault();
    }

    partial void OnSelectedJavaChanged(JavaInfo? value) => OnPropertyChanged(nameof(JavaHint));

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

    // ==================== 状态 / 事件 ====================

    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _isBusy;

    /// <summary>启动按钮可用性（启动中禁用，防连点开两个进程）。</summary>
    public bool IsNotBusy => !IsBusy;

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(IsNotBusy));

    public event Action<string>? ErrorRaised;
    public event Action<string>? InfoRaised;

    /// <summary>实例已被删除：View 应退回列表页。</summary>
    public event Action? Deleted;

    // ==================== 日志 ====================

    [ObservableProperty] private string _logText = "";
    [ObservableProperty] private string _logSourceText = "";

    /// <summary>把绝对路径折成「相对游戏根」的显示串（在根外面的就原样给出全路径）。</summary>
    private string RelativeToBase(string fullPath)
    {
        try
        {
            var rel = Path.GetRelativePath(_services.BaseDir, fullPath);
            return rel.StartsWith("..", StringComparison.Ordinal) ? fullPath : rel;
        }
        catch
        {
            return fullPath;
        }
    }

    [RelayCommand]
    private void RefreshLog()
    {
        // 游戏日志优先（<游戏目录>/logs/latest.log），没有就看启动器的 run.log
        var gameLog = Path.Combine(GameDir, "logs", "latest.log");
        if (File.Exists(gameLog))
        {
            LogText = ReadTail(gameLog, 400);
            // 别硬拼 "games\<名字>"：导入的实例日志在 versions\<id>\logs 下
            LogSourceText = RelativeToBase(gameLog);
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

    // ==================== 落盘 ====================

    /// <summary>把界面上能改的设置写回实例并落盘（离开页面、启动前都会调）。</summary>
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

        Instance.MemoryAuto = MemoryFollowGlobal;
        Instance.MemoryMb = MemoryFollowGlobal ? MemoryPlan.AutoMb() : (int)Math.Round(MemoryMb);
        Instance.ExtraJvmArgs = string.IsNullOrWhiteSpace(ExtraJvmArgs) ? null : ExtraJvmArgs.Trim();
        Instance.WindowWidth = (int)Math.Round(WindowWidth);
        Instance.WindowHeight = (int)Math.Round(WindowHeight);
        Instance.JavaPath = AutoJava ? null : SelectedJava?.JavaPath;
        SaveToDisk(quiet: false);
        StatusText = "设置已保存";
    }

    /// <summary>
    /// 只写这一条，别拿内存整表回写（instances.json 的老教训）。
    /// <para>⚠️ 启动次数 / 最后游玩时间是启动链路（<see cref="LaunchHelper"/>）在盘上改的，
    /// 页面里这份快照是旧的——写回前先把盘上的值读回来，否则「启动一次又被改回 0 次」。</para>
    /// </summary>
    private void SaveToDisk(bool quiet = true)
    {
        if (_deleted) return;
        var all = InstanceStore.Load(_services.BaseDir);
        var idx = all.FindIndex(i => i.Id == Instance.Id);
        if (idx < 0)
        {
            Helpers.DebugLog.Write($"InstanceDetail.Save: 列表中已无 {Instance.Name}，放弃写回");
            return;
        }
        Instance.LaunchCount = all[idx].LaunchCount;
        Instance.LastPlayed = all[idx].LastPlayed;
        all[idx] = Instance;
        InstanceStore.Save(_services.BaseDir, all);
        if (!quiet) OnPropertyChanged(nameof(Name));
    }

    /// <summary>启动次数 / 最后游玩时间变了以后，让概览页上的数字跟着变。</summary>
    private void ReloadStats()
    {
        var disk = InstanceStore.Load(_services.BaseDir).FirstOrDefault(i => i.Id == Instance.Id);
        if (disk == null) return;
        Instance.LaunchCount = disk.LaunchCount;
        Instance.LastPlayed = disk.LastPlayed;
        OnPropertyChanged(nameof(LaunchCountText));
        OnPropertyChanged(nameof(LastPlayedText));
    }

    // ==================== 启动 / 高级管理 ====================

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
            StatusText = "游戏已启动";
            InfoRaised?.Invoke($"游戏进程已拉起，存档目录：{GameDir}");
            ReloadStats();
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

    /// <summary>补全文件：按版本 JSON 把 libraries / assets / client.jar 缺的补上。</summary>
    [RelayCommand]
    private async Task RepairFilesAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusText = "正在检查并补全文件…";
        try
        {
            var progress = new Progress<LaunchProgressInfo>(p =>
                StatusText = $"补全文件：{p.Detail}");
            var (done, total) = await LaunchHelper.RepairFilesAsync(_services, Instance, progress);
            StatusText = total <= 0
                ? "补全文件完成：没有需要下载的东西"
                : $"补全文件完成：{done}/{total} 个文件已就绪";
            InfoRaised?.Invoke("文件已补全。如果启动还是报错，看看「日志」卡片里的末尾几十行。");
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "InstanceDetailViewModel.RepairFiles");
            StatusText = "";
            ErrorRaised?.Invoke("补全文件失败: " + ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 测试游戏：把账号、文件、启动参数全走一遍，但<b>不真的起进程</b>。
    /// 用来在「点启动前」确认参数能组装出来（缺 Java / 缺库 / 参数撞车都会在这里暴露）。
    /// </summary>
    [RelayCommand]
    private async Task TestLaunchAsync()
    {
        if (IsBusy) return;
        Save();
        IsBusy = true;
        StatusText = "正在组装启动参数…";
        try
        {
            var result = await LaunchHelper.PlanAsync(_services, Instance);
            StatusText = "测试通过：参数组装正常，没有真的启动游戏";
            InfoRaised?.Invoke(
                "测试通过，启动参数能正常组装出来。\n\n" +
                $"Java：{result.JavaPath}\n" +
                $"游戏目录：{result.GameDir}\n" +
                $"参数个数：{result.Command.Count - 1}\n\n" +
                "这一步不会真的开游戏，想玩就点右上角「启动游戏」。");
        }
        catch (JavaNotInstalledException ex)
        {
            StatusText = "";
            ErrorRaised?.Invoke($"测试没通过：找不到能跑这个版本的 Java（需要 Java {ex.RequiredMajor}）。");
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "InstanceDetailViewModel.TestLaunch");
            StatusText = "";
            ErrorRaised?.Invoke("测试没通过: " + ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>导出启动脚本（.bat）。保存路径由 View 的文件选择器给。</summary>
    public async Task ExportScriptAsync(string savePath)
    {
        try
        {
            StatusText = "正在生成启动脚本…";
            var result = await LaunchHelper.PlanAsync(_services, Instance, savePath);
            StatusText = "启动脚本已导出";
            InfoRaised?.Invoke(
                $"已导出到：\n{savePath}\n\n" +
                $"Java：{result.JavaPath}\n" +
                "双击这个 .bat 就能直接开游戏（参数和启动器里完全一致）。\n\n" +
                "⚠️ 换了 Java 或改了内存设置之后要重新导出。");
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "InstanceDetailViewModel.ExportScript");
            StatusText = "";
            ErrorRaised?.Invoke("导出启动脚本失败: " + ex.Message);
        }
    }

    /// <summary>重置设置：内存 / 窗口 / 额外参数 / Java 全部回到默认值。</summary>
    public void ResetSettings()
    {
        MemoryFollowGlobal = true;
        MemoryMb = MemoryPlan.AutoMb();
        WindowWidth = 854;
        WindowHeight = 480;
        ExtraJvmArgs = "";
        AutoJava = true;
        SelectedJava = Javas.FirstOrDefault();
        Save();
        StatusText = "设置已重置为默认";
    }

    // ==================== 目录 ====================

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
            "schematics" => "schematics",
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

    // ==================== 图标 ====================

    /// <summary>把图标选择落盘（null = 恢复默认）。路径由 View 侧的换图标对话框给。</summary>
    public void ApplyIcon(string? savedPath)
    {
        try
        {
            Instance.IconPath = savedPath;
            SaveToDisk();

            IconSource = savedPath != null && File.Exists(savedPath)
                ? new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(savedPath))
                : Helpers.AssetImages.LoaderDefault(Instance.Loader);
            OnPropertyChanged(nameof(HasCustomIcon));
            StatusText = savedPath == null ? "已恢复默认图标" : "图标已更换";
        }
        catch (Exception ex)
        {
            ErrorRaised?.Invoke("换图标失败: " + ex.Message);
        }
    }

    // ==================== 删除实例 ====================

    /// <summary>删除实例。keepDir = 保留目录（存档 / 模组 / 配置都不动，只从列表摘掉）。</summary>
    public void DeleteInstance(bool keepDir)
    {
        var all = InstanceStore.Load(_services.BaseDir);
        var removed = all.RemoveAll(i => i.Name == Instance.Name || i.Id == Instance.Id);
        InstanceStore.Save(_services.BaseDir, all);

        // 先立旗：之后无论页面怎么卸载，Save() 都不许再把这个实例写回去
        _deleted = true;

        // 回读校验，避免「提示已删除但条目还在」
        var still = InstanceStore.Load(_services.BaseDir).Any(i => i.Name == Instance.Name);
        Helpers.DebugLog.Write($"DeleteInstance: name={Instance.Name} removed={removed} still={still} keepDir={keepDir}");
        if (still)
        {
            _deleted = false;
            ErrorRaised?.Invoke($"「{Instance.Name}」没能从实例列表里移除，instances.json 可能被占用或只读。");
            return;
        }

        if (!keepDir)
        {
            // ⚠️ 不能无脑删：导入的实例 GameDir 可能是整个 .minecraft（非版本隔离）
            // 或 versions/<id>（版本隔离）——这两处都不是本实例独占，删掉会连带
            // 别的实例、存档甚至整个游戏根一起没。只有真正专属的目录才删。
            var target = Path.GetFullPath(GameDir).TrimEnd(Path.DirectorySeparatorChar);
            if (GameDirIsShared)
            {
                Helpers.DebugLog.Write($"DeleteInstance: 跳过删除共享目录 {target}");
                InfoRaised?.Invoke(
                    $"「{Instance.Name}」已从列表移除。它的目录 {target} 是共享的" +
                    "（整个游戏根或版本目录），已原样保留，没有删任何文件。");
            }
            else
            {
                // 整目录删除也走回收站——万一删错了还能捞回来
                if (!FileOps.DeleteToRecycleBin(target))
                    ErrorRaised?.Invoke("实例已移除，但游戏目录移到回收站失败（可能文件被占用）。");
            }
        }
        Deleted?.Invoke();
    }
}
