using System.Collections.ObjectModel;
using System.Diagnostics;
using AMCL.Core;
using AMCL.Core.Auth;
using AMCL.Helpers;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;

namespace AMCL.ViewModels;

/// <summary>
/// 账户管理页 VM：左侧账号列表 + 右侧详情（UUID / 皮肤全身 / 披风 / 账号操作）。
/// 详情图走 SkinStore 缓存，切账号只重渲染不重下；「刷新」才会重新拉档案。
/// </summary>
public partial class AccountsViewModel : ObservableObject
{
    private readonly CoreServices _services;

    /// <summary>UI 线程 dispatcher，构造时抓住（VM 在页面构造时于 UI 线程创建）。</summary>
    private readonly DispatcherQueue? _dispatcher;

    /// <summary>详情加载令牌：快速切账号时丢弃迟到的旧结果，避免图串号。</summary>
    private int _loadToken;

    public AccountsViewModel(CoreServices services)
    {
        _services = services;
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        Refresh();
    }

    /// <summary>左侧列表。</summary>
    public ObservableCollection<AccountItemViewModel> Accounts { get; } = new();

    [ObservableProperty] private AccountItemViewModel? _selected;

    // ---------- 详情字段 ----------

    [ObservableProperty] private string _playerName = "";
    [ObservableProperty] private string _accountSubtitle = "";
    
    /// <summary>UUID 默认不明文显示（2026-12-13 哥哥标注），点眼睛按钮切换。</summary>
    [ObservableProperty] private bool _uuidVisible;

    public string UuidDisplay => UuidVisible ? Uuid : "········-····-····-····-············";

    partial void OnUuidVisibleChanged(bool value) => OnPropertyChanged(nameof(UuidDisplay));

    partial void OnUuidChanged(string value) => OnPropertyChanged(nameof(UuidDisplay));
[ObservableProperty] private string _uuid = "";
    [ObservableProperty] private bool _isCurrent;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _isRefreshing;

    [ObservableProperty] private SoftwareBitmapSource? _avatarSource;
    [ObservableProperty] private string _avatarLetter = "?";
    [ObservableProperty] private SolidColorBrush _avatarBrush = new(Windows.UI.Color.FromArgb(255, 92, 133, 214));

    [ObservableProperty] private SoftwareBitmapSource? _bodySource;
    [ObservableProperty] private string _skinHint = "";
    [ObservableProperty] private SoftwareBitmapSource? _capeSource;
    [ObservableProperty] private string _capeHint = "";

    public bool HasSelection => Selected != null;
    public bool NoSelection => Selected == null;
    public bool HasAvatar => AvatarSource != null;
    public bool NoAvatar => AvatarSource == null;
    public bool HasBody => BodySource != null;
    public bool NoBody => BodySource == null;
    public bool HasCape => CapeSource != null;
    public bool NoCape => CapeSource == null;

    /// <summary>离线账号没有皮肤站，重新登录/打开皮肤站无意义。</summary>
    public bool IsServiceAccount => Selected?.Model.LoginType != LoginType.Offline;

    /// <summary>刷新按钮可用性：有选中且没在刷新（离线账号也允许，用于重算默认皮肤）。</summary>
    public bool CanRefreshSkin => Selected != null && !IsRefreshing;

    /// <summary>已经是当前账号时不用再点"设为当前"。</summary>
    public bool CanSetCurrent => Selected != null && !IsCurrent;

    public event Action? LoginRequested;
    public event Action<string>? ErrorRaised;
    public event Action<string>? InfoRaised;
    /// <summary>账号被移除时通知 View 关掉残留的确认框/清空状态。</summary>
    public event Action? AccountRemoved;

    partial void OnSelectedChanged(AccountItemViewModel? value)
    {
        NotifyDetailFlags();
        if (value == null)
        {
            ClearDetail();
            return;
        }
        FillDetail(value.Model);
    }

    partial void OnIsCurrentChanged(bool value) => NotifyDetailFlags();

    partial void OnIsRefreshingChanged(bool value) => NotifyDetailFlags();

    /// <summary>选中/当前/刷新状态变化时统一刷新派生可见性与可用性。</summary>
    private void NotifyDetailFlags()
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(NoSelection));
        OnPropertyChanged(nameof(IsServiceAccount));
        OnPropertyChanged(nameof(CanRefreshSkin));
        OnPropertyChanged(nameof(CanSetCurrent));
        OnPropertyChanged(nameof(CanEditSkin));
    }

    partial void OnAvatarSourceChanged(SoftwareBitmapSource? value)
    {
        OnPropertyChanged(nameof(HasAvatar));
        OnPropertyChanged(nameof(NoAvatar));
    }

    partial void OnBodySourceChanged(SoftwareBitmapSource? value)
    {
        OnPropertyChanged(nameof(HasBody));
        OnPropertyChanged(nameof(NoBody));
    }

    partial void OnCapeSourceChanged(SoftwareBitmapSource? value)
    {
        OnPropertyChanged(nameof(HasCape));
        OnPropertyChanged(nameof(NoCape));
    }

    // ---------- 列表 ----------

    /// <summary>重建账号列表并保持原选中项（按 Id 找回）。</summary>
    [RelayCommand]
    private void Refresh()
    {
        var keepId = Selected?.Id ?? _services.Auth.Current?.Id;
        Accounts.Clear();
        var current = _services.Auth.Current;
        foreach (var a in _services.Auth.Accounts)
        {
            var item = new AccountItemViewModel(a) { IsCurrent = current?.Id == a.Id };
            Accounts.Add(item);
            _ = item.LoadHeadAsync(_services);
        }
        Selected = Accounts.FirstOrDefault(i => i.Id == keepId) ?? Accounts.FirstOrDefault();
    }

    private void ClearDetail()
    {
        PlayerName = "";
        AccountSubtitle = "";
        Uuid = "";
        UuidVisible = false;
        IsCurrent = false;
        AvatarSource = null;
        BodySource = null;
        CapeSource = null;
        SkinHint = "";
        CapeHint = "";
        StatusText = "";
    }

    private void FillDetail(Account model)
    {
        _loadToken++; // 作废上一轮详情加载
        PlayerName = model.Name;
        AccountSubtitle = DescribeAccount(model);
        Uuid = model.Uuid;
        UuidVisible = false;
        IsCurrent = _services.Auth.Current?.Id == model.Id;
        StatusText = "";
        AvatarLetter = AvatarFactory.LetterFor(model.Name);
        AvatarBrush = AvatarFactory.BrushFor(model.Uuid);
        OnPropertyChanged(nameof(IsServiceAccount));
        OnPropertyChanged(nameof(OpenProfileLabel));
        _ = LoadImagesAsync(model);
    }

    /// <summary>"第三方账户 · LittleSkin" / "离线账户" / "微软账户"。</summary>
    private static string DescribeAccount(Account model)
    {
        return model.LoginType switch
        {
            LoginType.Yggdrasil => $"第三方账户 · {AccountItemViewModel.SiteLabel(model.YggdrasilRoot)}",
            LoginType.Microsoft => "微软账户",
            _ => "离线账户",
        };
    }

    /// <summary>从 API 根取站点名：https://littleskin.cn/api/yggdrasil → LittleSkin。</summary>
    private static string SiteName(string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return "外置登录";
        try
        {
            var host = new Uri(root).Host;
            return host switch
            {
                var h when h.Contains("littleskin", StringComparison.OrdinalIgnoreCase) => "LittleSkin",
                var h when h.Contains("mslmc", StringComparison.OrdinalIgnoreCase) => "MSL Skin",
                _ => host,
            };
        }
        catch
        {
            return "外置登录";
        }
    }

    // ---------- 详情图 ----------

    private async Task LoadImagesAsync(Account model)
    {
        var token = _loadToken;
        var q = _dispatcher;
        var baseDir = _services.AppDataDir; // 皮肤缓存跟账号走，不跟游戏目录走

        AvatarSource = null;
        BodySource = null;
        CapeSource = null;
        SkinHint = "";
        CapeHint = model.CapeUrl == null ? "未设置披风" : "加载中…";

        SoftwareBitmapSource? head = null, body = null, cape = null;
        if (model.LoginType == LoginType.Offline
            && !string.IsNullOrWhiteSpace(model.OfflineSkinPath)
            && File.Exists(model.OfflineSkinPath))
        {
            // 离线自定义皮肤：渲染本地 png（哥哥 2026-12-13 要求支持选预设/上传）
            head = await SkinStore.LoadHeadFromLocalAsync(q, model.OfflineSkinPath, 96);
            body = await SkinStore.LoadBodyFromLocalAsync(q, model.OfflineSkinPath, 10);
        }
        else if (model.SkinUrl is { } skinUrl)
        {
            head = await SkinStore.LoadHeadAsync(q, baseDir, skinUrl, model.Uuid, 96);
            body = await SkinStore.LoadBodyAsync(q, baseDir, skinUrl, model.Uuid, 10);
        }
        else if (model.LoginType == LoginType.Offline)
        {
            head = await SkinStore.LoadDefaultHeadAsync(q, model.Uuid, 96);
            body = await SkinStore.LoadDefaultBodyAsync(q, model.Uuid, 10);
        }

        if (model.CapeUrl is { } capeUrl)
        {
            cape = await SkinStore.LoadCapeAsync(q, baseDir, capeUrl, model.Uuid, 10);
        }
        else if (model.LoginType == LoginType.Yggdrasil
                 && !string.IsNullOrWhiteSpace(model.YggdrasilRoot))
        {
            // 披风缺失时自动补拉一次档案（哥哥 2026-12-13：「这个平台的披风怎么也没了」——
            // 登录时档案可能还没带披风，后续皮肤站上装备了也不会自己出现）
            try
            {
                var profile = await YggdrasilClient.FetchProfileAsync(model.YggdrasilRoot, model.Uuid);
                var capeUrl2 = YggdrasilClient.ExtractCapeUrl(profile);
                if (capeUrl2 != null)
                {
                    _services.Auth.UpdateSkinInfo(model.Id, null, capeUrl2);
                    cape = await SkinStore.LoadCapeAsync(q, baseDir, capeUrl2, model.Uuid, 10);
                }
            }
            catch (Exception ex)
            {
                DebugLog.Write(ex, "自动补拉披风失败 " + model.Name);
            }
        }

        if (token != _loadToken) return; // 已切到别的账号，丢弃

        AvatarSource = head;
        BodySource = body;
        CapeSource = cape;
        SkinHint = body == null
            ? model.LoginType == LoginType.Offline ? "默认皮肤渲染失败" : "该账号没有可用的皮肤贴图"
            : model.LoginType == LoginType.Offline && model.OfflineSkinPath != null
                ? "自定义皮肤"
                : "";
        CapeHint = model.CapeUrl != null && cape == null ? "披风加载失败，可点刷新重试" : "";

        DebugLog.Write($"account page {model.Name}: head={head != null} body={body != null} cape={cape != null}");
    }

    // ---------- 命令 ----------

    [RelayCommand]
    private void AddAccount() => LoginRequested?.Invoke();

    [RelayCommand]
    private void ReLogin() => LoginRequested?.Invoke();

    [RelayCommand]
    private void SetCurrent()
    {
        if (Selected is not { } item) return;
        if (!_services.Auth.Switch(item.Id))
        {
            ErrorRaised?.Invoke("切换失败：该账号已不存在");
            return;
        }
        IsCurrent = true;
        Refresh();
        InfoRaised?.Invoke($"已切换到「{item.Name}」");
    }

    /// <summary>移除账号（View 侧先弹确认）。</summary>
    [RelayCommand]
    private void RemoveAccount()
    {
        if (Selected is not { } item) return;
        if (!_services.Auth.Remove(item.Id))
        {
            ErrorRaised?.Invoke("移除失败：该账号已不存在");
            return;
        }
        Selected = null;
        Refresh();
        AccountRemoved?.Invoke();
        InfoRaised?.Invoke($"已移除「{item.Name}」");
    }

    [RelayCommand]
    private void CopyUuid()
    {
        if (string.IsNullOrEmpty(Uuid)) return;
        try
        {
            var package = new DataPackage();
            package.SetText(Uuid);
            Clipboard.SetContent(package);
            StatusText = "UUID 已复制";
        }
        catch (Exception ex)
        {
            ErrorRaised?.Invoke("复制失败: " + ex.Message);
        }
    }

    /// <summary>
    /// 重新拉角色档案里的皮肤 / 披风地址，清缓存后重渲染。
    /// 离线账号没有档案可拉，只是重算 Steve/Alex。
    /// </summary>
    [RelayCommand]
    private async Task RefreshSkinAsync()
    {
        if (Selected is not { } item || IsRefreshing) return;
        var model = item.Model;
        IsRefreshing = true;
        StatusText = "正在刷新贴图…";
        try
        {
            if (model.LoginType == LoginType.Microsoft)
            {
                // 正版：靠 refresh_token 重走一遍档案查询，顺手把「当前装备的披风」这种会变的东西刷新掉
                var updated = await _services.Auth.RefreshMicrosoftAsync(model.Id);
                if (updated == null)
                    throw new InvalidOperationException("这个正版账号缺少刷新令牌（或已失效），请重新登录一次。");
                SkinStore.Invalidate(_services.AppDataDir, model.Uuid);
                var keepId = model.Id;
                Refresh();
                Selected = Accounts.FirstOrDefault(i => i.Id == keepId);
                StatusText = "贴图已刷新";
            }
            else if (model.LoginType != LoginType.Offline && !string.IsNullOrWhiteSpace(model.YggdrasilRoot))
            {
                var profile = await YggdrasilClient.FetchProfileAsync(model.YggdrasilRoot!, model.Uuid);
                if (profile == null)
                    throw new YggdrasilException("角色档案未公开（皮肤站里把角色设为公开才能读取皮肤）");
                var skinUrl = YggdrasilClient.ExtractSkinUrl(profile);
                var capeUrl = YggdrasilClient.ExtractCapeUrl(profile);
                var updated = _services.Auth.UpdateSkinInfo(model.Id, skinUrl, capeUrl);
                SkinStore.Invalidate(_services.AppDataDir, model.Uuid);
                if (updated != null)
                {
                    // 重建列表项（Model 是快照，换了 URL 必须换实例）
                    var keepId = model.Id;
                    Refresh();
                    Selected = Accounts.FirstOrDefault(i => i.Id == keepId);
                }
                StatusText = "贴图已刷新";
            }
            else
            {
                SkinStore.Invalidate(_services.AppDataDir, model.Uuid);
                FillDetail(model);
                StatusText = "已重新渲染默认皮肤";
            }
        }
        catch (Exception ex)
        {
            StatusText = "";
            ErrorRaised?.Invoke("刷新失败: " + ex.Message);
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    /// <summary>打开按钮文案：正版 = 档案编辑（minecraft.net），第三方 = 皮肤站（2026-12-13 哥哥标注）。</summary>
    public string OpenProfileLabel => Selected?.Model.LoginType == LoginType.Microsoft
        ? "打开档案编辑"
        : "打开皮肤站";

    /// <summary>跳皮肤站的皮肤管理页（上传/换肤仍在站上做，启动器只读）。</summary>
    /// <summary>离线账户可以自定义皮肤（预设 / 上传）。</summary>
    public bool CanEditSkin => Selected?.Model.LoginType == LoginType.Offline;

    /// <summary>应用离线自定义皮肤：path 为 png 全路径，null = 清除回默认。</summary>
    public async Task ApplyOfflineSkinAsync(string? path)
    {
        if (Selected is not { } item) return;
        var model = item.Model;
        var dest = System.IO.Path.Combine(
            _services.AppDataDir, "skins", "offline", model.Uuid + ".png");
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
            if (path == null)
            {
                _services.Auth.SetOfflineSkin(model.Id, null);
                if (File.Exists(dest)) File.Delete(dest);
                SkinStore.Invalidate(_services.AppDataDir, model.Uuid);
                StatusText = "已恢复默认皮肤";
            }
            else
            {
                // 验一下是不是 png（8 字节签名），别把 jpg 塞进去让渲染器炸
                var head = new byte[8];
                using (var fs = File.OpenRead(path))
                {
                    if (await fs.ReadAsync(head) < 8) throw new InvalidOperationException("文件太小");
                }
                if (head[0] != 0x89 || head[1] != 0x50 || head[2] != 0x4E || head[3] != 0x47)
                    throw new InvalidOperationException("只支持 png 格式的皮肤文件");
                File.Copy(path, dest, overwrite: true);
                _services.Auth.SetOfflineSkin(model.Id, dest);
                StatusText = "皮肤已更新（进游戏时通过本机 profile 服务注入）";
            }

            var keepId = model.Id;
            Refresh();
            Selected = Accounts.FirstOrDefault(i => i.Id == keepId);
        }
        catch (Exception ex)
        {
            StatusText = "";
            ErrorRaised?.Invoke("换肤失败: " + ex.Message);
        }
    }

    /// <summary>跳皮肤站的皮肤管理页（上传/换肤仍在站上做，启动器只读）。</summary>
    [RelayCommand]
    private void OpenProfilePage()
    {
        if (Selected is not { } item) return;
        if (item.Model.LoginType == LoginType.Microsoft)
        {
            Process.Start(new ProcessStartInfo("https://www.minecraft.net/msaprofile/mygames/editprofile")
            {
                UseShellExecute = true,
            });
            return;
        }
        var root = item.Model.YggdrasilRoot;
        if (string.IsNullOrWhiteSpace(root))
        {
            ErrorRaised?.Invoke("该账号没有对应的皮肤站");
            return;
        }
        try
        {
            var uri = new Uri(root);
            var site = $"{uri.Scheme}://{uri.Host}";
            Process.Start(new ProcessStartInfo(site) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ErrorRaised?.Invoke("打开皮肤站失败: " + ex.Message);
        }
    }
}
