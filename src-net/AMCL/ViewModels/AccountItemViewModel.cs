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

    public string Subtitle => Model.Email != null
        ? $"{Model.LoginTypeText} · {Model.Email}"
        : Model.LoginTypeText;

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
