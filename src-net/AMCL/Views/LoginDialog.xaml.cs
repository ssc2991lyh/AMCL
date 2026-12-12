using AMCL.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace AMCL.Views;

/// <summary>登录 / 添加账户对话框（离线 / Yggdrasil 外置登录 / 微软正版预留）。</summary>
public sealed partial class LoginDialog : ContentDialog
{
    public LoginViewModel VM => App.LoginVM;

    /// <summary>本次主按钮点击是否已登录成功（失败则拦住关闭）。</summary>
    private bool _loginOk;

    public LoginDialog()
    {
        InitializeComponent();
        VM.Reset();
        VM.LoginSucceeded += OnLoginSucceeded;
        VM.PropertyChanged += OnVmPropertyChanged;
        Closed += OnClosed;
    }

    private void OnLoginSucceeded()
    {
        _loginOk = true;
        Hide();
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // 登录中禁用主按钮，防重复点击
        if (e.PropertyName == nameof(LoginViewModel.IsBusy))
            IsPrimaryButtonEnabled = !VM.IsBusy;
    }

    private void Pivot_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 切页时把上一页的微软轮询停掉，别让它继续在后台转
        if (VM.CurrentTab == LoginTab.Microsoft) VM.CancelMicrosoftLogin();
        VM.CurrentTab = (LoginTab)LoginPivot.SelectedIndex;
        // 微软页要等用户点了才开始，不拦主按钮（PrimaryLoginAsync 里分发到设备码流程）
        IsPrimaryButtonEnabled = !VM.IsBusy;
        VM.Reset();
    }

    /// <summary>昵称 / 密码框回车 = 点底部登录。</summary>
    private void InputBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter || VM.IsBusy) return;
        e.Handled = true;
        _ = VM.PrimaryLoginCommand.ExecuteAsync(null);
    }

    /// <summary>底部「登录」：按当前标签页分发；未登录成功则拦住对话框关闭。</summary>
    private async void PrimaryButton_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (VM.IsBusy)
        {
            args.Cancel = true;
            return;
        }
        _loginOk = false;
        var deferral = args.GetDeferral();
        try
        {
            await VM.PrimaryLoginCommand.ExecuteAsync(null);
            if (!_loginOk) args.Cancel = true;
        }
        catch
        {
            args.Cancel = true;
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void OnClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        VM.CancelMicrosoftLogin(); // 关窗 = 放弃这次正版登录，别留后台轮询
        VM.LoginSucceeded -= OnLoginSucceeded;
        VM.PropertyChanged -= OnVmPropertyChanged;
    }
}
