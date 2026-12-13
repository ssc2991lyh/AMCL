using System;
using AMCL.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AMCL.Views;

/// <summary>账户管理页：左侧账号列表 + 右侧详情（UUID / 皮肤全身 / 披风 / 账号操作）。</summary>
public sealed partial class AccountsPage : Page
{
    public AccountsViewModel VM { get; }

    public AccountsPage()
    {
        // VM 先于 InitializeComponent：x:Bind 在加载时就会取 VM 属性
        VM = new AccountsViewModel(App.Services);
        InitializeComponent();
        Helpers.DebugLog.Write("页面加载: AccountsPage");

        VM.LoginRequested += OnLoginRequested;
        VM.ErrorRaised += OnError;
        VM.InfoRaised += OnInfo;
        App.LoginVM.LoginSucceeded += OnAnyLoginSucceeded;
        Unloaded += OnUnloaded;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        VM.LoginRequested -= OnLoginRequested;
        VM.ErrorRaised -= OnError;
        VM.InfoRaised -= OnInfo;
        App.LoginVM.LoginSucceeded -= OnAnyLoginSucceeded;
    }

    /// <summary>登录成功后：本页重建列表，主页与实例页的账号快照也一起刷新。</summary>
    private void OnAnyLoginSucceeded()
    {
        VM.RefreshCommand.Execute(null);
        App.HomeVM.RefreshCommand.Execute(null);
        App.InstancesVM.RefreshAccount();
    }

    private async void OnLoginRequested()
    {
        await new LoginDialog { XamlRoot = XamlRoot }.ShowAsync();
    }

    private async void OnError(string message) => await ShowMessage("出错了", message);

    private async void OnInfo(string message) => await ShowMessage("提示", message);

    private async System.Threading.Tasks.Task ShowMessage(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new ScrollViewer
            {
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                MaxHeight = 400,
            },
            CloseButtonText = "知道了",
            XamlRoot = XamlRoot,
        };
        await dialog.ShowAsync();
    }

    private void AddAccount_Click(object sender, RoutedEventArgs e)
        => VM.AddAccountCommand.Execute(null);

    private void CopyUuid_Click(object sender, RoutedEventArgs e)
        => VM.CopyUuidCommand.Execute(null);

    private void SetCurrent_Click(object sender, RoutedEventArgs e)
        => VM.SetCurrentCommand.Execute(null);

    private void ReLogin_Click(object sender, RoutedEventArgs e)
        => VM.ReLoginCommand.Execute(null);

    private void OpenProfile_Click(object sender, RoutedEventArgs e)
        => VM.OpenProfilePageCommand.Execute(null);

    private async void PresetSkin_Click(object sender, RoutedEventArgs e)
    {
        // 预设 = 内嵌 Steve/Alex 里挑一张（按当前 UUID 奇偶取反，保证和默认不同）
        var item = VM.Selected;
        if (item == null) return;
        var png = Helpers.DefaultSkins.SkinBytes(item.Model.Uuid);
        var tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "amcl-preset-skin.png");
        await System.IO.File.WriteAllBytesAsync(tmp, png ?? Array.Empty<byte>());
        await VM.ApplyOfflineSkinAsync(tmp);
    }

    private async void UploadSkin_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary,
        };
        picker.FileTypeFilter.Add(".png");
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        var file = await picker.PickSingleFileAsync();
        if (file != null) await VM.ApplyOfflineSkinAsync(file.Path);
    }

    private async void ClearSkin_Click(object sender, RoutedEventArgs e)
        => await VM.ApplyOfflineSkinAsync(null);

    private void ToggleUuid_Click(object sender, RoutedEventArgs e)
        => VM.UuidVisible = !VM.UuidVisible;

    private async void RefreshSkin_Click(object sender, RoutedEventArgs e)
        => await VM.RefreshSkinCommand.ExecuteAsync(null);

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (VM.Selected is not { } item) return;
        var dialog = new ContentDialog
        {
            Title = "移除账户",
            Content = new TextBlock
            {
                Text = $"确定移除「{item.Name}」吗？\n只会从这个启动器里移除，皮肤站上的角色和皮肤不受影响。",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "移除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            VM.RemoveAccountCommand.Execute(null);
    }
}
