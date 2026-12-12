using System;
using System.Runtime.InteropServices;
using AMCL.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace AMCL.Views;

/// <summary>Java 管理页：列出所有可用 Java，可添加 / 设默认 / 从列表移除。</summary>
public sealed partial class JavaPage : Page
{
    public JavaPageViewModel VM { get; }

    public JavaPage()
    {
        VM = new JavaPageViewModel(App.Services);
        InitializeComponent();
        Helpers.DebugLog.Write("页面加载: JavaPage");
        VM.ErrorRaised += OnError;
        VM.InfoRaised += OnInfo;
        Unloaded += OnUnloaded;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        VM.ErrorRaised -= OnError;
        VM.InfoRaised -= OnInfo;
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
                MaxHeight = 360,
            },
            CloseButtonText = "知道了",
            XamlRoot = XamlRoot,
        };
        await dialog.ShowAsync();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
        => VM.OpenFolderCommand.Execute(null);

    /// <summary>列表选中 → 回写 VM（x:Bind TwoWay 对 object/JavaInfo 的类型转换不可靠，走事件）。</summary>
    private void JavaList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (JavaList.SelectedItem is Core.JavaInfo info) VM.Selected = info;
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (VM.Selected is not { } item) return;
        var dialog = new ContentDialog
        {
            Title = "从列表移除",
            Content = new TextBlock
            {
                Text = $"把 {item.MajorText}（{item.JavaPath}）从列表里移除？\n只是不在启动器里显示，磁盘上的 Java 不会被卸载。",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "移除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            VM.RemoveCommand.Execute(null);
    }

    private async void AddExe_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".exe");
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        var file = await picker.PickSingleFileAsync();
        if (file == null) return;
        await AddJavaAsync(file.Path);
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        var folder = await picker.PickSingleFolderAsync();
        if (folder == null) return;
        await AddJavaAsync(folder.Path);
    }

    private async System.Threading.Tasks.Task AddJavaAsync(string path)
    {
        var error = await VM.AddJavaAsync(path);
        if (error != null) await ShowMessage("添加失败", error);
    }

    // picker 挂窗口句柄走 WinRT.Interop.InitializeWithWindow（老式 COM 强转在 CsWinRT 下必抛）
}
