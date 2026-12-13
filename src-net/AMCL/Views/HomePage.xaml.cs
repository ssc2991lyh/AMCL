using System;
using System.Linq;
using System.Runtime.InteropServices;
using AMCL.Helpers;
using AMCL.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage.Pickers;

namespace AMCL.Views;

/// <summary>主页：背景图 / 玩家卡片 / 启动栏。</summary>
public sealed partial class HomePage : Page
{
    public HomeViewModel VM => App.HomeVM;

    public HomePage()
    {
        Helpers.DebugLog.Write("HomePage ctor: begin");
        try
        {
            InitializeComponent();
        }
        catch (Exception ex)
        {
            // XAML 装配失败会直接被 WinUI 包成 0xc000027b 吞掉，现场只剩"闪退"
            Helpers.DebugLog.Write($"HomePage InitializeComponent 失败: {ex}");
            throw;
        }
        Helpers.DebugLog.Write("HomePage ctor: xaml ok");
        VM.ErrorRaised += OnError;
        VM.InfoRaised += OnInfo;
        VM.LoginRequested += OnLoginRequested;
        VM.InstancesRequested += OnInstancesRequested;
        VM.LaunchSucceeded += OnLaunchSucceeded;
        App.LoginVM.LoginSucceeded += OnAnyLoginSucceeded;
        Unloaded += OnUnloaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        VM.RefreshCommand.Execute(null);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        VM.ErrorRaised -= OnError;
        VM.InfoRaised -= OnInfo;
        VM.LoginRequested -= OnLoginRequested;
        VM.InstancesRequested -= OnInstancesRequested;
        VM.LaunchSucceeded -= OnLaunchSucceeded;
        App.LoginVM.LoginSucceeded -= OnAnyLoginSucceeded;
    }

    private void OnAnyLoginSucceeded()
    {
        VM.RefreshCommand.Execute(null);
        App.InstancesVM.RefreshAccount();
    }

    private void OnInstancesRequested() => App.MainWindow?.NavigateTo("instances");

    private async void OnLoginRequested()
    {
        await new LoginDialog { XamlRoot = XamlRoot }.ShowAsync();
    }

    private async void OnError(string message) => await ShowMessage("出错了", message);

    private async void OnInfo(string message) => await ShowMessage("提示", message);

    /// <summary>点启动栏右侧的 ↑：弹实例菜单（只切换，不启动。哥哥 2026-12-14）。</summary>
    private void InstancePicker_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Flyout: { } flyout }) flyout.ShowAt(sender as Button);
    }

    private void OpenInstancesFromPicker_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Parent: Panel panel })
        {
            var flyout = FindParentFlyout(panel);
            flyout?.Hide();
        }
        VM.OpenInstancesCommand.Execute(null);
    }

    private static Flyout? FindParentFlyout(DependencyObject start)
    {
        var current = start;
        while (current != null)
        {
            if (current is FlyoutPresenter presenter && presenter.Parent is Flyout f) return f;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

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

    // ---------- 账号 flyout ----------

    private void AccountList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AccountList.SelectedItem is AccountItemViewModel item)
        {
            VM.SwitchAccountCommand.Execute(item.Id);
            AccountList.SelectedItem = null; // 允许再次点同一项
        }
    }

    private async void AddAccount_Click(object sender, RoutedEventArgs e)
    {
        AccountFlyout.Hide();
        await new LoginDialog { XamlRoot = XamlRoot }.ShowAsync();
    }

    /// <summary>玩家卡片 / flyout 里的「管理账户」：进账户管理页。</summary>
    private void OpenAccounts_Click(object sender, RoutedEventArgs e)
    {
        AccountFlyout.Hide();
        App.MainWindow?.NavigateTo("accounts");
    }

    // ---------- 启动后最小化 ----------

    private void OnLaunchSucceeded()
    {
        if (App.Services.Settings.MinimizeOnLaunch && App.MainWindow != null)
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
            ShowWindow(hwnd, SW_MINIMIZE);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private const int SW_MINIMIZE = 6;

    // ---------- 背景图 ----------

    private async void ChangeBackground_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".png");
        picker.FileTypeFilter.Add(".jpg");
        picker.FileTypeFilter.Add(".jpeg");
        picker.FileTypeFilter.Add(".webp");
        picker.FileTypeFilter.Add(".bmp");
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        var file = await picker.PickSingleFileAsync();
        if (file == null) return;
        if (!BackgroundStore.IsSupported(file.Path))
        {
            VM.RaiseError("不支持的图片格式（支持 png / jpg / webp / bmp）");
            return;
        }
        VM.SetBackgroundImage(file.Path);
    }

    private void ResetBackground_Click(object sender, RoutedEventArgs e)
        => VM.ResetBackgroundCommand.Execute(null);

    // picker 挂窗口句柄走 WinRT.Interop.InitializeWithWindow
    // ⚠️ 别改回 `(IInitializeWithWindow)(object)picker` 那种老式 COM 强转：
    // CsWinRT 下必然抛 InvalidCastException（"Invalid cast from 'FolderPicker' to
    // '...IInitializeWithWindow'"），六个页面同一个病根，2026-11-16 全部改掉。
}
