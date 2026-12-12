using System;
using AMCL.Core.ModLoaders;
using AMCL.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AMCL.Views;

/// <summary>
/// 版本安装页：从资源下载页的版本列表点进来，一次选好加载器再安装。
/// <para>替代原来「先建原版实例 → 回实例详情 → 再装加载器」那条绕路。</para>
/// </summary>
public sealed partial class VersionInstallPage : Page
{
    /// <summary>导航前先赋值（x:Bind 在 ctor 阶段就要读 VM）。</summary>
    public static string? PendingVersionId;

    public VersionInstallViewModel VM { get; }

    public VersionInstallPage()
    {
        var versionId = PendingVersionId ?? "";
        PendingVersionId = null;
        VM = new VersionInstallViewModel(App.Services, App.InstancesVM, versionId);
        InitializeComponent();
        Helpers.DebugLog.Write($"页面加载: VersionInstallPage(version={versionId})");

        VM.ErrorRaised += OnError;
        VM.InfoRaised += OnInfo;
        VM.Installed += OnInstalled;
        VM.VersionsLoaded += SyncCombo;
        Unloaded += OnUnloaded;

        // 默认选中「原版」，把下拉框对齐一次
        LoaderList.SelectedItem = VM.SelectedChoice;
        SyncCombo();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        VM.ErrorRaised -= OnError;
        VM.InfoRaised -= OnInfo;
        VM.Installed -= OnInstalled;
        VM.VersionsLoaded -= SyncCombo;
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack) Frame.GoBack();
        else App.MainWindow?.NavigateTo("download");
    }

    private void LoaderList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LoaderList.SelectedItem is not LoaderChoiceViewModel row) return;
        if (!ReferenceEquals(VM.SelectedChoice, row)) VM.SelectedChoice = row;
        SyncCombo();
    }

    /// <summary>把当前加载器的版本列表塞进下拉框（列表是 ObservableCollection，加载完自动补上）。</summary>
    private void SyncCombo()
    {
        if (VM.SelectedChoice is not { } row) return;
        if (!ReferenceEquals(VersionCombo.ItemsSource, row.Versions))
            VersionCombo.ItemsSource = row.Versions;
        VersionCombo.SelectedItem = row.SelectedVersion;
        VersionCombo.IsEnabled = !row.IsVanilla && row.Versions.Count > 0;
    }

    private void VersionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (VM.SelectedChoice is not { } row) return;
        if (VersionCombo.SelectedItem is LoaderVersionInfo v && !ReferenceEquals(row.SelectedVersion, v))
            row.SelectedVersion = v;
    }

    private void OnInstalled()
    {
        // 装完直奔实例列表，让用户看到新实例
        App.MainWindow?.NavigateTo("instances");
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
                MaxHeight = 380,
            },
            CloseButtonText = "知道了",
            XamlRoot = XamlRoot,
        };
        await dialog.ShowAsync();
    }
}
