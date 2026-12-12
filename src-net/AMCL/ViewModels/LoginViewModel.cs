using System.Collections.ObjectModel;
using AMCL.Core;
using AMCL.Core.Auth;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AMCL.ViewModels;

/// <summary>Yggdrasil 认证服务器预设（内置地址）。</summary>
public sealed class YggdrasilPreset
{
    public YggdrasilPreset(string name, string? root)
    {
        Name = name;
        Root = root; // null = 自定义（用户自填）
    }

    public string Name { get; }
    public string? Root { get; }
}

/// <summary>登录对话框当前所在的标签页。</summary>
public enum LoginTab
{
    Offline = 0,
    Yggdrasil = 1,
    Microsoft = 2,
}

/// <summary>登录对话框 VM：离线 / Yggdrasil(外置登录) / 微软正版(预留)。</summary>
public partial class LoginViewModel : ObservableObject
{
    private readonly CoreServices _services;
    private YggdrasilSession? _pending;

    [ObservableProperty] private string _nickname = "";
    [ObservableProperty] private string _email = "";
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _errorText = "";
    [ObservableProperty] private string _statusText = "";

    /// <summary>多角色选择区（登录成功后角色 &gt; 1 时出现）。</summary>
    [ObservableProperty] private bool _showProfilePicker;
    public ObservableCollection<YggdrasilProfile> Profiles { get; } = new();
    [ObservableProperty] private YggdrasilProfile? _selectedProfile;

    // ---- Yggdrasil 预设地址 ----

    /// <summary>内置预设：LittleSkin / MSLskin / 自定义。</summary>
    public ObservableCollection<YggdrasilPreset> YggdrasilPresets { get; } = new()
    {
        new YggdrasilPreset("LittleSkin", YggdrasilClient.LittleSkinRoot),
        new YggdrasilPreset("MSLskin", YggdrasilClient.MslSkinRoot),
        new YggdrasilPreset("自定义", null),
    };

    [ObservableProperty] private YggdrasilPreset _selectedPreset;

    /// <summary>自定义模式下手动输入的地址（选预设时同步为该预设地址）。</summary>
    [ObservableProperty] private string _customRoot = "";

    /// <summary>当前生效的 Yggdrasil API 根（预设地址或自定义输入）。</summary>
    public string YggdrasilRoot =>
        SelectedPreset?.Root ?? YggdrasilClient.NormalizeRoot(CustomRoot);

    /// <summary>是否为自定义模式（控制自定义地址输入框显隐）。</summary>
    public bool IsCustomPreset => SelectedPreset?.Root == null;

    // ---- 标签页 ----

    /// <summary>当前标签页（底部「登录」按钮据此分发）。</summary>
    [ObservableProperty] private LoginTab _currentTab = LoginTab.Offline;

    /// <summary>正版登录是否可用（Azure 应用注册完成后置 true）。</summary>
    public bool MicrosoftAvailable => MicrosoftAuth.IsAvailable;

    /// <summary>登录/切换成功（对话框据此关闭）。</summary>
    public event Action? LoginSucceeded;

    public LoginViewModel(CoreServices services)
    {
        _services = services;
        // 地址是「每个账号自带」的属性（存在 account.YggdrasilRoot），不进全局设置。
        // 这里只负责给对话框一个默认值：LittleSkin。
        _selectedPreset = YggdrasilPresets[0];
        _customRoot = YggdrasilClient.LittleSkinRoot;
    }

    /// <summary>对话框每次打开前重置一次性状态。</summary>
    public void Reset()
    {
        ShowProfilePicker = false;
        ErrorText = "";
        StatusText = "";
    }

    partial void OnSelectedPresetChanged(YggdrasilPreset value)
    {
        OnPropertyChanged(nameof(IsCustomPreset));
        OnPropertyChanged(nameof(YggdrasilRoot));
    }

    partial void OnCustomRootChanged(string value)
        => OnPropertyChanged(nameof(YggdrasilRoot));

    [RelayCommand]
    private void LoginOffline()
    {
        ErrorText = "";
        try
        {
            _services.Auth.LoginOffline(Nickname);
            LoginSucceeded?.Invoke();
        }
        catch (Exception ex)
        {
            ErrorText = ex.Message;
        }
    }

    [RelayCommand]
    private async Task LoginYggdrasilAsync()
    {
        if (IsBusy) return;
        ErrorText = "";
        IsBusy = true;
        StatusText = "正在连接认证服务器...";
        try
        {
            var root = YggdrasilRoot;
            // 复用同账号历史 clientToken（刷新更稳）
            var existing = _services.Auth.Accounts.FirstOrDefault(a =>
                a.LoginType == LoginType.Yggdrasil
                && string.Equals(a.YggdrasilRoot, root, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.Email, Email.Trim(), StringComparison.OrdinalIgnoreCase));
            var session = await YggdrasilClient.AuthenticateAsync(root, Email, Password, existing?.ClientToken);
            _pending = session;
            if (session.AvailableProfiles.Count > 1)
            {
                Profiles.Clear();
                foreach (var p in session.AvailableProfiles) Profiles.Add(p);
                SelectedProfile = session.SelectedProfile ?? session.AvailableProfiles[0];
                ShowProfilePicker = true;
                StatusText = "该账号有多个角色，请选择一个";
                return;
            }
            await FinishYggdrasilAsync(session, session.AvailableProfiles[0], root);
        }
        catch (Exception ex)
        {
            ErrorText = ex.Message;
            StatusText = "";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ConfirmProfile()
    {
        if (_pending == null || SelectedProfile == null) return;
        try
        {
            await FinishYggdrasilAsync(_pending, SelectedProfile, YggdrasilRoot);
        }
        catch (Exception ex)
        {
            ErrorText = ex.Message;
        }
    }

    /// <summary>
    /// 完成 Yggdrasil 登录：① 带角色 refresh 换取「已绑定角色」的令牌
    /// （LittleSkin 新版 authenticate 下发的令牌未绑定角色，不进 online-mode 服务器、也无法续期）；
    /// ② 拉公开角色档案拿皮肤 URL（authenticate/refresh 响应均不带 properties）；
    /// ③ 建档。① 失败不阻断登录（老服兼容），② 失败退首字母头像。
    /// </summary>
    private async Task FinishYggdrasilAsync(YggdrasilSession session, YggdrasilProfile profile, string root)
    {
        var accessToken = session.AccessToken;
        var clientToken = session.ClientToken;
        try
        {
            var bound = await YggdrasilClient.RefreshAsync(root, accessToken, clientToken, profile);
            accessToken = bound.AccessToken;
            clientToken = bound.ClientToken;
        }
        catch
        {
            // 个别服务端不支持带角色 refresh：保留原令牌，不阻断登录
        }

        string? skinUrl = null;
        try
        {
            var full = await YggdrasilClient.FetchProfileAsync(root, profile.Id);
            skinUrl = YggdrasilClient.ExtractSkinUrl(full) ?? YggdrasilClient.ExtractSkinUrl(profile);
        }
        catch
        {
            // 皮肤档案拉取失败退首字母头像，不阻断登录
        }

        var boundSession = new YggdrasilSession
        {
            AccessToken = accessToken,
            ClientToken = clientToken,
            AvailableProfiles = session.AvailableProfiles,
            SelectedProfile = profile,
        };
        // 登录成功后地址随账号一起存（account.YggdrasilRoot），不再写全局设置
        _services.Auth.LoginYggdrasil(boundSession, profile, root, Email.Trim(), skinUrl);
        ShowProfilePicker = false;
        LoginSucceeded?.Invoke();
    }

    // ---- 微软正版（设备码流）----

    /// <summary>正在等网页登录（轮询中）。UI 据此显示/收起进度。</summary>
    [ObservableProperty] private bool _msWaiting;
    /// <summary>要让用户去网页输的那串码。</summary>
    [ObservableProperty] private string _msUserCode = "";
    [ObservableProperty] private string _msVerificationUri = "https://www.microsoft.com/link";
    [ObservableProperty] private string _msStatus = "";

    public bool MsHasCode => !string.IsNullOrEmpty(MsUserCode);

    private CancellationTokenSource? _msCts;

    partial void OnMsUserCodeChanged(string value) => OnPropertyChanged(nameof(MsHasCode));

    /// <summary>
    /// 开始正版登录：申请设备码 → 自动开浏览器 → 轮询直到用户在网页上登完。
    /// 中途可以取消（按钮或关闭对话框），取消时轮询立刻停，不留在后台空转。
    /// </summary>
    [RelayCommand]
    private async Task StartMicrosoftLoginAsync()
    {
        if (MsWaiting) return;
        ErrorText = "";
        MsUserCode = "";
        MsStatus = "正在申请设备码…";
        MsWaiting = true;
        _msCts = new CancellationTokenSource();
        try
        {
            var code = await MicrosoftAuth.RequestDeviceCodeAsync(_msCts.Token);
            MsUserCode = code.UserCode;
            MsVerificationUri = code.VerificationUri;

            // 用户下一步就得去这个网页，直接替他打开，省一次复制粘贴
            await OpenMsLinkAsync();

            MsStatus = "已打开登录页：把上面的代码填进去并登录";
            var progress = new Progress<string>(s => MsStatus = s);
            var session = await MicrosoftAuth.WaitForLoginAsync(code, progress, _msCts.Token);

            _services.Auth.LoginMicrosoft(session);
            MsStatus = $"登录成功：{session.Name}";
            LoginSucceeded?.Invoke();
        }
        catch (OperationCanceledException)
        {
            MsStatus = "已取消登录";
        }
        catch (Exception ex)
        {
            ErrorText = ex.Message;
            MsStatus = "";
        }
        finally
        {
            MsWaiting = false;
            _msCts?.Dispose();
            _msCts = null;
        }
    }

    /// <summary>对话框关闭 / 切页时掐掉轮询。</summary>
    [RelayCommand]
    public void CancelMicrosoftLogin()
    {
        try { _msCts?.Cancel(); } catch { /* 已释放 */ }
    }

    [RelayCommand]
    private async Task OpenMsLinkAsync()
    {
        try { await Windows.System.Launcher.LaunchUriAsync(new Uri(MsVerificationUri)); }
        catch (Exception ex) { Helpers.DebugLog.Write(ex, "打开微软登录页失败"); }
    }

    /// <summary>对话框底部「登录」按钮：按当前标签页分发。</summary>
    [RelayCommand]
    private async Task PrimaryLoginAsync()
    {
        switch (CurrentTab)
        {
            case LoginTab.Yggdrasil:
                await LoginYggdrasilAsync();
                break;
            case LoginTab.Microsoft:
                await StartMicrosoftLoginAsync();
                break;
            default:
                LoginOffline();
                break;
        }
    }
}
