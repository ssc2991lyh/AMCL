using System;
using AMCL.Core.ModLoaders;
using AMCL.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AMCL.Views;

/// <summary>
/// 实例内「安装模组加载器」页（实例详情页的二级页）。
/// 每行一个加载器 + 状态（可以添加 / 无可用版本 / 仅支持导出安装器）。
/// ⚠️ 与资源下载页的区别：这里真的把加载器装进当前实例并改写它的 VersionId。
/// </summary>
public sealed partial class InstanceLoaderPage : Page
{
    /// <summary>导航前先赋值（同 InstanceDetailPage：x:Bind 在 ctor 阶段就要读 VM）。</summary>
    public static string? PendingInstanceName;

    public InstanceLoaderViewModel VM { get; }

    public InstanceLoaderPage()
    {
        var name = PendingInstanceName ?? "";
        PendingInstanceName = null;
        VM = new InstanceLoaderViewModel(App.Services, name);
        InitializeComponent();
        Helpers.DebugLog.Write($"页面加载: InstanceLoaderPage(name={name})");

        VM.ErrorRaised += OnError;
        VM.InfoRaised += OnInfo;
        VM.Installed += OnInstalled;
        Unloaded += OnUnloaded;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        VM.ErrorRaised -= OnError;
        VM.InfoRaised -= OnInfo;
        VM.Installed -= OnInstalled;
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack) Frame.GoBack();
        else
        {
            InstanceDetailPage.PendingInstanceName = VM.Instance.Name;
            Frame.Navigate(typeof(InstanceDetailPage));
        }
    }

    /// <summary>
    /// 选中行 → 把它的版本列表塞进下拉框。
    /// 不走 x:Bind：SelectedRow 可空，嵌套路径的 OneWay 在切行时容易出现「保留上一个列表」。
    /// </summary>
    private void LoaderList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LoaderList.SelectedItem is not LoaderRowViewModel row) return;
        if (!ReferenceEquals(VM.SelectedRow, row)) VM.SelectedRow = row;

        VersionCombo.ItemsSource = row.Versions;
        VersionCombo.SelectedItem = row.SelectedVersion;
        VersionCombo.IsEnabled = row.CanInstall;
    }

    private void VersionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (VM.SelectedRow is not { } row) return;
        if (VersionCombo.SelectedItem is LoaderVersionInfo v && !ReferenceEquals(row.SelectedVersion, v))
            row.SelectedVersion = v;
    }

    private void OnInstalled()
    {
        // 装完回实例详情。⚠️ 不能用 GoBack：栈里那一页是「装之前」的快照，VM 里还是旧加载器。
        // 重新 Navigate 一次，让 InstanceDetailPage 按 PendingInstanceName 重新读实例。
        InstanceDetailPage.PendingInstanceName = VM.Instance.Name;
        Frame.Navigate(typeof(InstanceDetailPage));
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
