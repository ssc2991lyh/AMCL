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
        VM.CurrentTab = (LoginTab)LoginPivot.SelectedIndex;
        // 微软页未开放：主按钮置灰
        if (VM.CurrentTab == LoginTab.Microsoft)
            IsPrimaryButtonEnabled = false;
        else if (!VM.IsBusy)
            IsPrimaryButtonEnabled = true;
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
        VM.LoginSucceeded -= OnLoginSucceeded;
        VM.PropertyChanged -= OnVmPropertyChanged;
    }
}
