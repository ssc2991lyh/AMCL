using AMCL.Core;
using AMCL.Helpers;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AMCL.ViewModels;

/// <summary>账号切换 flyout 列表项（带头像：真皮肤 or 首字母）。</summary>
public partial class AccountItemViewModel : ObservableObject
{
    /// <summary>UI 线程 dispatcher，构造时抓住（条目在 RefreshAccount 里于 UI 线程创建）。</summary>
    private readonly DispatcherQueue? _dispatcher;

    public Account Model { get; }

    public AccountItemViewModel(Account model)
    {
        Model = model;
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _avatarLetter = AvatarFactory.LetterFor(model.Name);
        _avatarBrush = AvatarFactory.BrushFor(model.Uuid);
    }

    public string Id => Model.Id;

    public string Name => Model.Name;

    /// <summary>列表副标题：第三方登录直接写站点名（2026-12-13 哥哥标注：邮箱标在这里不太好）。</summary>
    public string Subtitle => Model.LoginType switch
    {
        LoginType.Yggdrasil => "第三方登录 · " + SiteLabel(Model.YggdrasilRoot),
        _ => Model.LoginTypeText,
    };

    /// <summary>皮肤站简称（LittleSkin / MSL Skin / 域名）。</summary>
    public static string SiteLabel(string? root)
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

    [ObservableProperty] private bool _isCurrent;

    [ObservableProperty] private SoftwareBitmapSource? _avatarSource;
    [ObservableProperty] private string _avatarLetter;
    [ObservableProperty] private SolidColorBrush _avatarBrush;

    public bool HasAvatar => AvatarSource != null;
    public bool NoAvatar => AvatarSource == null;

    partial void OnAvatarSourceChanged(SoftwareBitmapSource? value)
    {
        OnPropertyChanged(nameof(HasAvatar));
        OnPropertyChanged(nameof(NoAvatar));
    }

    /// <summary>加载头像（真皮肤 or 离线默认 Steve/Alex）；均失败则保持首字母。</summary>
    public async Task LoadHeadAsync(CoreServices services)
    {
        SoftwareBitmapSource? source = null;
        try
        {
            if (Model.SkinUrl is { } url)
                source = await SkinStore.LoadHeadAsync(_dispatcher, services.AppDataDir, url, Model.Uuid, 64)
                    .ConfigureAwait(false);
            else if (Model.LoginType == LoginType.Offline)
                source = await SkinStore.LoadDefaultHeadAsync(_dispatcher, Model.Uuid, 64).ConfigureAwait(false);
            DebugLog.Write($"account item {Model.Name}: avatar={(source != null ? "ok" : "null")}");
        }
        catch (Exception ex)
        {
            // 忽略，退首字母
            DebugLog.Write(ex, $"account item {Model.Name}");
        }
        _dispatcher?.TryEnqueue(() => AvatarSource = source);
    }
}
