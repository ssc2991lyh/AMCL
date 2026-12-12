using System;
using System.Runtime.InteropServices;
using AMCL.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace AMCL.Views;

/// <summary>设置页。</summary>
public sealed partial class SettingsPage : Page
{
    public SettingsViewModel VM => App.SettingsVM;

    public SettingsPage()
    {
        InitializeComponent();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        VM.SaveCommand.Execute(null);
    }

    private void OpenJavaPage_Click(object sender, RoutedEventArgs e)
        => App.MainWindow?.NavigateTo("java");

    // picker 挂窗口句柄走 WinRT.Interop.InitializeWithWindow（老式 COM 强转在 CsWinRT 下必抛）

    private async void BrowseJava_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".exe");
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        var file = await picker.PickSingleFileAsync();
        if (file != null)
        {
            VM.ManualJavaPath = file.Path;
        }
    }

    private async void BrowseBackground_Click(object sender, RoutedEventArgs e)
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
        if (file != null)
        {
            VM.ChangeBackgroundImageCommand.Execute(file.Path);
        }
    }
}
