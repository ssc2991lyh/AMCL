using System.Collections.ObjectModel;
using AMCL.Core;
using AMCL.Helpers;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace AMCL.ViewModels;

/// <summary>
/// 主页 VM：背景图 / 玩家卡片（账号+头像）/ 启动栏（选中实例）。
/// 页面每次导航到主页时调 RefreshCommand 刷新。
/// </summary>
public partial class HomeViewModel : ObservableObject
{
    private readonly CoreServices _services;
    private List<GameInstance> _instances = new();
    private GameInstance? _selected;

    /// <summary>
    /// UI 线程的 dispatcher，构造时抓住（VM 在 App 启动时于 UI 线程创建）。
    /// ⚠️ 绝不能把 DispatcherQueue.GetForCurrentThread() 放到 ConfigureAwait(false) 之后调——
    /// 那时续跑在线程池上，返回 null，NRE 被 fire-and-forget 的 `_ =` 吞掉，
    /// 表现为皮肤下载成功了但头像永远不显示（2026-10-24 实测踩坑）。
    /// </summary>
    private readonly DispatcherQueue? _dispatcher;

    public HomeViewModel(CoreServices services)
    {
        _services = services;
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        DebugLog.Write($"HomeViewModel ctor: dispatcher={(_dispatcher != null ? "ok" : "NULL")}");
    }

    // ---------- 背景 ----------

    [ObservableProperty] private ImageSource? _backgroundImage;

    public bool HasBackground => BackgroundImage != null;
    public bool HasNoBackground => BackgroundImage == null;

    partial void OnBackgroundImageChanged(ImageSource? value)
    {
        OnPropertyChanged(nameof(HasBackground));
        OnPropertyChanged(nameof(HasNoBackground));
    }

    // ---------- 玩家卡片 ----------

    [ObservableProperty] private bool _isLoggedIn;
    [ObservableProperty] private string _playerName = "未登录";
    [ObservableProperty] private string _loginBadge = "点击头像登录 / 切换账号";
    [ObservableProperty] private SoftwareBitmapSource? _avatarSource;
    [ObservableProperty] private string _avatarLetter = "?";
    [ObservableProperty] private SolidColorBrush _avatarBrush = new(Windows.UI.Color.FromArgb(255, 92, 133, 214));

    public bool HasAvatar => AvatarSource != null;
    public bool NoAvatar => AvatarSource == null;

    partial void OnAvatarSourceChanged(SoftwareBitmapSource? value)
    {
        OnPropertyChanged(nameof(HasAvatar));
        OnPropertyChanged(nameof(NoAvatar));
    }

    /// <summary>账号切换 flyout 的账号列表。</summary>
    public ObservableCollection<AccountItemViewModel> Accounts { get; } = new();

    // ---------- 启动栏 ----------

    [ObservableProperty] private string _instanceName = "还没有实例";
    [ObservableProperty] private string _instanceSub = "去实例管理创建一个吧";
    [ObservableProperty] private bool _canLaunch;
    [ObservableProperty] private bool _isBusy;

    // ---------- 事件（View 订阅） ----------

    public event Action? LoginRequested;
    public event Action<string>? ErrorRaised;
    public event Action<string>? InfoRaised;
    public event Action? LaunchSucceeded;
    public event Action? InstancesRequested;

    /// <summary>刷新账号 / 头像 / 选中实例 / 背景（进主页与登录后调用）。</summary>
    [RelayCommand]
    private void Refresh()
    {
        RefreshAccount();
        RefreshInstance();
        RefreshBackground();
    }

    private void RefreshAccount()
    {
        var acc = _services.Auth.Current;
        IsLoggedIn = acc != null;
        PlayerName = acc?.Name ?? "未登录";
        LoginBadge = acc != null ? acc.LoginTypeText : "点击头像登录 / 切换账号";
        AvatarLetter = AvatarFactory.LetterFor(acc?.Name);
        AvatarBrush = AvatarFactory.BrushFor(acc?.Uuid);

        Accounts.Clear();
        foreach (var a in _services.Auth.Accounts)
        {
            var item = new AccountItemViewModel(a) { IsCurrent = ReferenceEquals(a, acc) };
            Accounts.Add(item);
            // flyout 行内也渲染真皮肤头像（与主卡片共用 skins/ 缓存，命中即出）
            if (a.SkinUrl is { } itemSkinUrl)
                _ = item.LoadHeadAsync(_services);
        }

        AvatarSource = null;
        if (acc?.SkinUrl is { } skinUrl)
            _ = LoadAvatarAsync(acc.Uuid, skinUrl);
        else if (acc != null && acc.LoginType == LoginType.Offline)
            // 离线账号无皮肤站：按 UUID 奇偶渲染 Steve/Alex 默认头像（照搬 PCL McSkinSex）
            _ = LoadDefaultAvatarAsync(acc.Uuid);
    }

    private async Task LoadDefaultAvatarAsync(string uuid)
    {
        SoftwareBitmapSource? source = null;
        try
        {
            source = await SkinStore.LoadDefaultHeadAsync(_dispatcher, uuid).ConfigureAwait(false);
            DebugLog.Write($"default avatar {uuid}: {(source != null ? "ok" : "null")}");
        }
        catch (Exception ex)
        {
            // 默认皮肤渲染失败退首字母，不抛
            DebugLog.Write(ex, $"default avatar {uuid}");
        }
        _dispatcher?.TryEnqueue(() => AvatarSource = source);
    }

    private async Task LoadAvatarAsync(string uuid, string skinUrl)
    {
        SoftwareBitmapSource? source = null;
        try
        {
            source = await SkinStore.LoadHeadAsync(_dispatcher, _services.AppDataDir, skinUrl, uuid)
                .ConfigureAwait(false);
            DebugLog.Write($"avatar {uuid}: {(source != null ? "ok" : "null")}");
        }
        catch (Exception ex)
        {
            // 下载 / 渲染失败退首字母头像，不打断账号刷新
            DebugLog.Write(ex, $"avatar {uuid}");
        }
        // 回 UI 线程用构造时抓住的 dispatcher（详见字段注释）
        _dispatcher?.TryEnqueue(() => AvatarSource = source);
    }

    /// <summary>启动栏右侧箭头弹出的实例菜单（图标 + 名称），只切换不启动（哥哥 2026-12-14）。</summary>
    public ObservableCollection<HomeInstanceOption> InstanceOptions { get; } = new();

    private void RefreshInstanceOptions()
    {
        InstanceOptions.Clear();
        foreach (var inst in _instances.Where(i => i.Kind == InstanceKind.Java)
                     .OrderByDescending(i => i.LastPlayed))
        {
            var id = inst.Id;
            var option = new HomeInstanceOption(inst.Name, inst.IconPath, inst.Id == _selected?.Id,
                () => SwitchInstance(id));
            InstanceOptions.Add(option);
        }
    }

    /// <summary>切到另一个实例：只改「当前要启动哪个」，不动游戏进程。</summary>
    public void SwitchInstance(string instanceId)
    {
        var target = _instances.FirstOrDefault(i => i.Id == instanceId);
        if (target == null) return;
        _services.Settings.SelectedInstanceId = instanceId;
        SettingsStore.Save(_services.AppDataDir, _services.Settings);
        RefreshInstance();
        RefreshInstanceOptions();
    }

    private void RefreshInstance()
    {
        _instances = InstanceStore.Load(_services.BaseDir);
        var selId = _services.Settings.SelectedInstanceId;
        var sel = _instances.FirstOrDefault(i => i.Id == selId)
                  ?? _instances.Where(i => i.Kind == InstanceKind.Java)
                       .OrderByDescending(i => i.LastPlayed).FirstOrDefault();
        if (sel != null)
        {
            _selected = sel;
            InstanceName = sel.Name;
            InstanceSub = $"{sel.VersionId} · {sel.MemoryMb} MB";
            CanLaunch = true;
        }
        else
        {
            _selected = null;
            InstanceName = "还没有实例";
            InstanceSub = "去实例管理创建一个吧";
            CanLaunch = false;
        }
        RefreshInstanceOptions();
    }

    private void RefreshBackground()
    {
        var bgPath = _services.Settings.BackgroundImagePath;
        if (!string.IsNullOrEmpty(bgPath) && File.Exists(bgPath))
        {
            try
            {
                BackgroundImage = new BitmapImage(new Uri(bgPath));
                return;
            }
            catch
            {
                // 损坏的图退默认
            }
        }
        // 没换过 / 换的图丢了 → 用内嵌的默认背景（art-dreamhaven，2026-12-13 哥哥指定）；
        // 连内嵌资源都缺才退渐变
        BackgroundImage = Helpers.DefaultBackground.Load();
    }

    [RelayCommand]
    private async Task LaunchSelectedAsync()
    {
        if (_selected == null) return;
        if (!IsLoggedIn)
        {
            LoginRequested?.Invoke();
            return;
        }
        IsBusy = true;
        try
        {
            var result = await App.LaunchVM.RunAsync(_services, _selected).ConfigureAwait(true);
            // 只改最后游玩时间，并且重新读盘再写：拿内存快照整表覆盖会把已删实例复活
            InstanceStore.TouchLastPlayed(_services.BaseDir, _selected.Id, _selected.Name, DateTime.Now);
            InfoRaised?.Invoke($"游戏进程已启动，存档目录：{result.GameDir}");
            LaunchSucceeded?.Invoke();
            RefreshInstance();
        }
        catch (JavaNotInstalledException ex)
        {
            Helpers.DebugLog.Write($"Home: 启动缺 Java {ex.RequiredMajor}");
            ErrorRaised?.Invoke($"未检测到 Java {ex.RequiredMajor}，请先安装 JDK，或到设置页手动指定 java.exe");
        }
        catch (GameExitedException ex)
        {
            Helpers.DebugLog.Write($"Home: 游戏提前退出 code={ex.ExitCode}");
            ErrorRaised?.Invoke(ex.ToUserMessage());
        }
        catch (GameWindowTimeoutException ex)
        {
            Helpers.DebugLog.Write("Home: 等窗口超时");
            ErrorRaised?.Invoke(ex.ToUserMessage());
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write($"Home: 启动失败 {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
            ErrorRaised?.Invoke("启动失败: " + ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void OpenInstances() => InstancesRequested?.Invoke();

    [RelayCommand]
    private void AddAccount() => LoginRequested?.Invoke();

    [RelayCommand]
    private void SwitchAccount(string? id)
    {
        if (id != null && _services.Auth.Switch(id)) Refresh();
    }

    [RelayCommand]
    private void RemoveAccount(string? id)
    {
        if (id != null && _services.Auth.Remove(id)) Refresh();
    }

    /// <summary>View 直接抛错误（如背景图格式校验失败）。</summary>
    public void RaiseError(string message) => ErrorRaised?.Invoke(message);

    /// <summary>View 拿到用户选的文件后调用：复制到 backgrounds 并落设置。</summary>
    public void SetBackgroundImage(string pickedPath)
    {
        var dest = BackgroundStore.Install(_services.AppDataDir, pickedPath);
        if (dest == null)
        {
            ErrorRaised?.Invoke("背景图复制失败（格式不支持或磁盘问题）");
            return;
        }
        _services.Settings.BackgroundImagePath = dest;
        _services.SaveSettings();
        RefreshBackground();
        InfoRaised?.Invoke("背景图已更换");
    }

    [RelayCommand]
    private void ResetBackground()
    {
        BackgroundStore.Reset(_services.AppDataDir);
        _services.Settings.BackgroundImagePath = "";
        _services.SaveSettings();
        RefreshBackground();
    }
}
