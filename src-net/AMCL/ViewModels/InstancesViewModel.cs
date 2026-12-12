using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using AMCL.Core;
using AMCL.Core.ModLoaders;

namespace AMCL.ViewModels;

/// <summary>
/// 实例管理页 VM：登录 / 实例列表 / 新建（下载）/ 启动 / 删除。
/// 所有网络与磁盘操作走 Task.Run，进度经 DispatcherQueue 回 UI 线程。
/// </summary>
public partial class InstancesViewModel : ObservableObject
{
    private readonly CoreServices _services;
    private List<GameInstance> _allInstances = new();

    /// <summary>
    /// UI 线程的 dispatcher，构造时抓住（VM 在 App 启动时于 UI 线程创建）。
    /// ⚠️ 下载进度事件跑在后台线程，绝不能在这里现调 GetForCurrentThread()——返回 null 直接 NRE，
    /// 且事件在下载任务里同步触发，NRE 会冒泡成「创建实例失败」（2026-10-24 修）。
    /// </summary>
    private readonly DispatcherQueue? _dispatcher;

    [ObservableProperty] private string _nickname = "";
    [ObservableProperty] private string _accountLabel = "未登录";
    [ObservableProperty] private bool _isLoggedIn;

    /// <summary>当前实例文件夹（数据根目录）的完整路径，供列表页顶部展示。</summary>
    public string GameRootText => _services.BaseDir;

    [ObservableProperty] private ObservableCollection<InstanceItemViewModel> _javaInstances = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _showProgress;
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private string _progressLabel = "";

    /// <summary>新建实例对话框用的版本列表（release）。</summary>
    [ObservableProperty] private List<VersionManager.VersionEntry> _releaseVersions = new();
    [ObservableProperty] private bool _manifestLoading;

    /// <summary>新建实例对话框选中的版本。</summary>
    [ObservableProperty] private VersionManager.VersionEntry? _selectedVersion;

    /// <summary>Java 实例列表是否为空（控制空列表提示显隐）。</summary>
    public bool IsJavaListEmpty => JavaInstances.Count == 0;

    /// <summary>View 订阅：需要弹 Java 安装引导。</summary>
    public event Action<int>? JavaMissing;

    /// <summary>View 订阅：错误提示。</summary>
    public event Action<string>? ErrorRaised;

    /// <summary>View 订阅：提示类信息（非错误）。</summary>
    public event Action<string>? InfoRaised;

    public InstancesViewModel(CoreServices services)
    {
        _services = services;
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _services.Downloads.Progress += OnDownloadProgress;
        RefreshAccount();
        RefreshInstances();
    }

    private void OnDownloadProgress(int done, int total, string current)
    {
        // 进度事件可能在后台线程触发：用构造时抓住的 dispatcher 回 UI 线程
        _dispatcher?.TryEnqueue(() =>
        {
            if (total > 0)
            {
                ShowProgress = true;
                ProgressValue = (double)done / total;
                ProgressLabel = $"{done}/{total}  {current}";
            }
        });
    }

    public void RefreshAccount()
    {
        var acc = _services.Auth.Current;
        IsLoggedIn = acc != null;
        AccountLabel = acc != null ? $"已登录：{acc.Name}（{acc.LoginTypeText}）" : "未登录";
        if (acc != null) Nickname = acc.Name;
    }

    /// <summary>从磁盘重读实例列表并重建 UI 集合（其他页面改动过 instances.json 后要调）。</summary>
    public void RefreshInstances()
    {
        _allInstances = InstanceStore.Load(_services.BaseDir);
        // 指到现成 .minecraft 时，versions/ 里的版本要能看见（新增过才落盘）
        var dirty = ImportExistingVersions();
        // 老实例（含整合包被改名的情况）按版本 JSON 补正加载器信息
        if (RepairLoaderInfo()) dirty = true;
        if (dirty) SaveInstances();
        JavaInstances.Clear();
        // 收藏的置顶 → 最近玩过的 → 没玩过的按创建顺序垫底（PCL/HSL 同款心智模型）
        foreach (var (inst, _) in _allInstances
            .Select((v, i) => (v, i))
            .Where(x => x.v.Kind == InstanceKind.Java)
            .OrderByDescending(x => x.v.IsFavorite)
            .ThenByDescending(x => x.v.LastPlayed)
            .ThenBy(x => x.i))
        {
            JavaInstances.Add(new InstanceItemViewModel(inst));
        }
        OnPropertyChanged(nameof(IsJavaListEmpty));
    }

    private void SaveInstances() => InstanceStore.Save(_services.BaseDir, _allInstances);

    /// <summary>
    /// 把游戏目录 <c>versions/</c> 下已有、但清单里没有的版本补成实例卡片。
    /// <para>场景：玩家把「实例文件夹」指到一个现成的 .minecraft（PCL2 / 官方启动器留下的
    /// 几十个版本、整合包），结果列表空空如也——因为本启动器只认自己的 instances.json。
    /// 2026-11-16 哥哥指出「实例列表该有的实例不显示」。</para>
    /// <para>名称与 VersionId 都用目录名；加载器按目录名猜；游戏目录按「版本隔离」判断：
    /// <c>versions/&lt;id&gt;</c> 里有 mods / saves / options.txt 就是隔离的（存档与模组都在
    /// 里面），否则整个 .minecraft 根就是它的游戏目录。</para>
    /// </summary>
    /// <returns>是否新增了条目（有新增才需要落盘）。</returns>
    private bool ImportExistingVersions()
    {
        var versionsDir = Path.Combine(_services.BaseDir, "versions");
        if (!Directory.Exists(versionsDir)) return false;

        var known = new HashSet<string>(
            _allInstances.Select(i => i.VersionId), StringComparer.OrdinalIgnoreCase);
        var ignored = new HashSet<string>(
            _services.Settings.IgnoredVersions, StringComparer.OrdinalIgnoreCase);
        var added = 0;

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(versionsDir))
            {
                var id = Path.GetFileName(dir);
                if (id.Length == 0 || known.Contains(id) || ignored.Contains(id)) continue;
                // 没有 <id>/<id>.json 的不是可玩版本（半成品 / 残留目录）
                if (!File.Exists(Path.Combine(dir, id + ".json"))) continue;

                var isolated = File.Exists(Path.Combine(dir, "options.txt"))
                               || Directory.Exists(Path.Combine(dir, "mods"))
                               || Directory.Exists(Path.Combine(dir, "saves"));

                var detected = DetectLoader(id);

                _allInstances.Add(new GameInstance
                {
                    Name = id,
                    VersionId = id,
                    Kind = InstanceKind.Java,
                    Loader = detected.Kind.Id(),
                    LoaderVersion = detected.Version,
                    MemoryMb = _services.Settings.DefaultMemoryMb,
                    GameDir = isolated ? dir : _services.BaseDir,
                });
                known.Add(id);
                added++;
            }
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "实例自动导入");
        }

        if (added > 0) Helpers.DebugLog.Write($"实例: 从 versions/ 自动导入 {added} 个版本");
        return added > 0;
    }

    /// <summary>
    /// 按版本 JSON 把「加载器 / 加载器版本」补正。
    /// <para>场景：整合包的版本目录常被改名成 <c>EaseCation</c>、<c>零柒茶馆-07Tea</c> 这种，
    /// 按名字猜一律是原版 → 列表没有加载器徽标、也拿不到「模组目录」。版本 JSON 里有
    /// fabric-loader / fmlloader / net.neoforged 这些坐标，认得很准。</para>
    /// <para>只补不覆盖：已经写对（比如本启动器自己装的）的原样留着。</para>
    /// </summary>
    /// <returns>是否有改动（有才需要落盘）。</returns>
    private bool RepairLoaderInfo()
    {
        var changed = false;
        foreach (var inst in _allInstances.Where(i => i.Kind == InstanceKind.Java))
        {
            var detected = DetectLoader(inst.VersionId);
            if (!detected.IsModded) continue;

            var kindId = detected.Kind.Id();
            if (!string.Equals(inst.Loader, kindId, StringComparison.OrdinalIgnoreCase))
            {
                inst.Loader = kindId;
                changed = true;
            }
            if (string.IsNullOrEmpty(inst.LoaderVersion) && !string.IsNullOrEmpty(detected.Version))
            {
                inst.LoaderVersion = detected.Version;
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>读 versions/&lt;id&gt;/&lt;id&gt;.json 判定加载器（读不到就按目录名猜）。</summary>
    private DetectedLoader DetectLoader(string versionId)
    {
        try
        {
            return LoaderDetector.Detect(_services.Versions.LoadLocalVersionDetail(versionId), versionId);
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, $"实例加载器探测失败: {versionId}");
            return LoaderDetector.GuessFromName(versionId);
        }
    }

    [RelayCommand]
    private void Login()
    {
        try
        {
            _services.Auth.LoginOffline(Nickname);
            RefreshAccount();
            StatusText = "登录成功（离线模式）";
        }
        catch (Exception ex)
        {
            ErrorRaised?.Invoke(ex.Message);
        }
    }

    [RelayCommand]
    private async Task LoadManifestAsync()
    {
        if (ReleaseVersions.Count > 0 || ManifestLoading) return;
        ManifestLoading = true;
        try
        {
            var manifest = await Task.Run(_services.Versions.FetchVersionManifest);
            // 语义化版本号排序（字符串 Ordinal 序会把 1.9.4 排到 1.20.1 前面）
            ReleaseVersions = manifest
                .Where(v => v.Type == "release")
                .OrderByDescending(v => v.Id, Comparer<string>.Create((a, b) => VersionCompare.Compare(a, b)))
                .ToList();
        }
        catch (Exception ex)
        {
            ErrorRaised?.Invoke("版本清单拉取失败: " + ex.Message);
        }
        finally
        {
            ManifestLoading = false;
        }
    }

    /// <summary>
    /// 新建实例请求。
    /// <paramref name="LoaderVersion"/> 为空 = 装该 MC 版本下最新；非空 = 精确指定
    /// （版本安装页勾好版本后走这条）。
    /// <paramref name="InstanceName"/> 为空 = 用默认命名。
    /// </summary>
    public sealed record NewInstanceRequest(
        string VersionId,
        ModLoaderKind Loader,
        string? LoaderVersion = null,
        string? InstanceName = null);

    /// <summary>新建 Java 实例：原版拉版本详情下载；模组加载器先装加载器再下载。</summary>
    [RelayCommand]
    private async Task CreateInstanceAsync(NewInstanceRequest? request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.VersionId)) return;
        var versionId = request.VersionId;
        var loader = request.Loader;
        if (!IsLoggedIn)
        {
            ErrorRaised?.Invoke("请先登录（输入离线昵称）");
            return;
        }
        if (loader == ModLoaderKind.Vanilla)
        {
            var existing = _allInstances.FirstOrDefault(i => i.VersionId == versionId && i.Kind == InstanceKind.Java);
            if (existing != null)
            {
                ErrorRaised?.Invoke($"版本 {versionId} 已有实例「{existing.Name}」");
                return;
            }
        }

        IsBusy = true;
        ShowProgress = true;
        ProgressValue = 0;
        ProgressLabel = loader == ModLoaderKind.Vanilla
            ? "正在获取版本信息..."
            : $"正在安装 {loader.Display()}（{versionId}）...";
        StatusText = $"正在准备 {versionId}";
        try
        {
            GameInstance inst;
            if (loader == ModLoaderKind.Vanilla)
            {
                var detail = await Task.Run(() => _services.Versions.FetchVersionDetail(versionId));
                await Task.Run(() => _services.Downloads.DownloadVersionAsync(versionId, detail).GetAwaiter().GetResult());
                inst = new GameInstance
                {
                    Name = string.IsNullOrWhiteSpace(request.InstanceName)
                        ? $"{versionId} 实例" : request.InstanceName!.Trim(),
                    VersionId = versionId,
                    Kind = InstanceKind.Java,
                    MemoryMb = _services.Settings.DefaultMemoryMb,
                    Loader = ModLoaderKind.Vanilla.Id(),
                };
            }
            else
            {
                var result = await Task.Run(() =>
                    ModLoaderInstaller.InstallAsync(_services, versionId, loader, request.LoaderVersion)
                        .GetAwaiter().GetResult());
                inst = new GameInstance
                {
                    Name = string.IsNullOrWhiteSpace(request.InstanceName)
                        ? $"{versionId} · {loader.Display()} 实例" : request.InstanceName!.Trim(),
                    VersionId = result.VersionId,
                    Kind = InstanceKind.Java,
                    MemoryMb = _services.Settings.DefaultMemoryMb,
                    Loader = loader.Id(),
                    LoaderVersion = result.LoaderVersion,
                };
            }
            // 以磁盘为准追加，不拿内存快照整表回写（否则会复活别处已删的实例）
            var disk = InstanceStore.Load(_services.BaseDir);
            disk.Add(inst);
            InstanceStore.Save(_services.BaseDir, disk);
            RefreshInstances();
            StatusText = $"实例「{inst.Name}」就绪";
            InfoRaised?.Invoke(loader == ModLoaderKind.Vanilla
                ? $"{versionId} 下载完成，可以启动了"
                : $"{versionId} + {loader.Display()} {inst.LoaderVersion} 安装完成，可以启动了");
        }
        catch (Exception ex)
        {
            StatusText = "";
            ErrorRaised?.Invoke("创建实例失败: " + ex.Message);
        }
        finally
        {
            IsBusy = false;
            ShowProgress = false;
        }
    }

    [RelayCommand]
    private async Task LaunchAsync(InstanceItemViewModel? item)
    {
        if (item == null) return;
        if (!IsLoggedIn)
        {
            ErrorRaised?.Invoke("请先登录（输入离线昵称）");
            return;
        }
        IsBusy = true;
        StatusText = $"正在启动 {item.Model.Name}...";
        try
        {
            // 公共启动流程（与主页启动栏共用），带主窗口级别进度遮罩
            var result = await App.LaunchVM.RunAsync(_services, item.Model);
            // 只改「最后游玩时间」，且重新读盘再写：整表覆盖会把已删实例复活
            InstanceStore.TouchLastPlayed(_services.BaseDir, item.Model.Id, item.Model.Name, DateTime.Now);
            RefreshInstances();
            StatusText = $"已拉起 {item.Model.Name}（日志：{result.LogFile}）";
            InfoRaised?.Invoke($"游戏进程已启动，存档目录：{result.GameDir}");
        }
        catch (JavaNotInstalledException ex)
        {
            Helpers.DebugLog.Write($"Instances: 启动缺 Java {ex.RequiredMajor} name={item.Model.Name}");
            JavaMissing?.Invoke(ex.RequiredMajor);
            StatusText = "";
        }
        catch (GameExitedException ex)
        {
            Helpers.DebugLog.Write($"Instances: 游戏提前退出 code={ex.ExitCode} name={item.Model.Name}");
            StatusText = "";
            ErrorRaised?.Invoke(ex.ToUserMessage());
        }
        catch (GameWindowTimeoutException ex)
        {
            Helpers.DebugLog.Write($"Instances: 等窗口超时 name={item.Model.Name}");
            StatusText = "";
            ErrorRaised?.Invoke(ex.ToUserMessage());
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(
                $"Instances: 启动失败 {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
            StatusText = "";
            ErrorRaised?.Invoke("启动失败: " + ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 从启动器列表移除实例（游戏目录与版本文件保留）。
    /// ⚠️ 三个坑都在这儿修过（2026-10-25）：
    /// 1. 旧实现拿内存里的 <c>_allInstances</c> 整表回写 → 快照过期就会「删了又回来」；
    ///    现在一律「读盘 → 改 → 写盘」。
    /// 2. <c>GameInstance.Id</c> 以前是 [JsonIgnore]，Load 出来的 id 每次都不一样 → 按 id 删不掉。
    /// 3. 旧实现不看结果就提示成功 → 现在写完回读校验，残留就报错，不再假成功。
    /// </summary>
    [RelayCommand]
    private void Delete(InstanceItemViewModel? item)
    {
        if (item == null) return;
        var name = item.Model.Name;
        var id = item.Model.Id;
        try
        {
            var disk = InstanceStore.Load(_services.BaseDir);
            disk.RemoveAll(i => (!string.IsNullOrEmpty(id) && i.Id == id) || i.Name == name);
            InstanceStore.Save(_services.BaseDir, disk);

            // 版本目录还留着的话，记进黑名单：不然 RefreshInstances 会当成「未导入的版本」
            // 又把它补回来，用户看到的就是「删了还在」（2026-11-16 修）
            var versionId = item.Model.VersionId;
            if (!string.IsNullOrEmpty(versionId)
                && Directory.Exists(Path.Combine(_services.BaseDir, "versions", versionId))
                && !_services.Settings.IgnoredVersions.Contains(versionId, StringComparer.OrdinalIgnoreCase))
            {
                _services.Settings.IgnoredVersions.Add(versionId);
                _services.SaveSettings();
            }

            RefreshInstances();
            var still = _allInstances.Any(i => i.Name == name);

            // 主页启动栏正指向它的话顺手清掉，免得启动一个已经不存在的实例
            if (!string.IsNullOrEmpty(id) && _services.Settings.SelectedInstanceId == id)
            {
                _services.Settings.SelectedInstanceId = "";
                _services.SaveSettings();
            }

            if (still)
            {
                StatusText = "";
                Helpers.DebugLog.Write($"Delete: 仍残留 name={name} id={id}");
                ErrorRaised?.Invoke(
                    $"删除失败：「{name}」还在实例列表里。instances.json 可能被占用或只读，请检查后重试。");
                return;
            }

            StatusText = $"已移除实例「{name}」（版本文件保留，可再次添加）";
            Helpers.DebugLog.Write($"Delete: ok name={name} id={id} 剩余 {_allInstances.Count}");
        }
        catch (Exception ex)
        {
            StatusText = "";
            Helpers.DebugLog.Write($"Delete: 异常 {ex.GetType().Name}: {ex.Message}");
            ErrorRaised?.Invoke("删除实例失败: " + ex.Message);
        }
    }

    [RelayCommand]
    private void OpenGameDir(InstanceItemViewModel? item)
    {
        if (item == null) return;
        var dir = _services.GameDirFor(item.Model);
        Directory.CreateDirectory(dir);
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ErrorRaised?.Invoke("打开目录失败: " + ex.Message);
        }
    }

    /// <summary>打开实例的 mods 目录（不存在则创建，放 jar 进去重启游戏即加载）。</summary>
    [RelayCommand]
    private void OpenModsDir(InstanceItemViewModel? item)
    {
        if (item == null) return;
        var dir = Path.Combine(_services.GameDirFor(item.Model), "mods");
        Directory.CreateDirectory(dir);
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ErrorRaised?.Invoke("打开目录失败: " + ex.Message);
        }
    }
}
