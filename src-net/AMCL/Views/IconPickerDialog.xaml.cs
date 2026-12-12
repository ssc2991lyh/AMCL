using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AMCL.Core.Mods;
using AMCL.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AMCL.Views;

/// <summary>
/// 换实例图标：预设（代码画的 MC 方块风）/ Modrinth 在线图标 / 本地文件。
/// 点选即关闭，结果挂在 <see cref="PickedPath"/>，由调用方复制进图标目录。
/// </summary>
public sealed partial class IconPickerDialog : ContentDialog
{
    private readonly string _instanceName;

    /// <summary>选中的本地图片路径（含下载到临时目录的在线图标）。null = 取消。</summary>
    public string? PickedPath { get; private set; }

    public IconPickerDialog(string instanceName)
    {
        InitializeComponent();
        _instanceName = instanceName;
        PresetGrid.ItemsSource = IconPresets.Load();
        QueryBox.Text = QueryOf(instanceName);
        HintText.Text = "点图标即应用；整合包图标可以按名字搜 Modrinth";
    }

    private void Preset_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not IconPreset p || string.IsNullOrEmpty(p.Path)) return;
        PickedPath = p.Path;
        Hide();
    }

    private void Online_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not IconPreset p || string.IsNullOrEmpty(p.Path)) return;
        PickedPath = p.Path;
        Hide();
    }

    private async void PickFile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            foreach (var ext in InstanceIconStore.Extensions) picker.FileTypeFilter.Add(ext);
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var file = await picker.PickSingleFileAsync();
            if (file == null) return;
            PickedPath = file.Path;
            Hide();
        }
        catch (Exception ex)
        {
            HintText.Text = "打开文件对话框失败：" + ex.Message;
        }
    }

    private async void SearchModrinth_Click(object sender, RoutedEventArgs e)
    {
        Busy.IsActive = true;
        ModrinthButton.IsEnabled = false;
        HintText.Text = "搜索中…";
        try
        {
            var query = QueryBox.Text?.Trim();
            if (string.IsNullOrEmpty(query)) query = QueryOf(_instanceName);

            // 整合包优先（整合包才有辨识度高的封面图），没有再放宽到模组
            var (hits, _) = await ModrinthClient.SearchAsync(
                query, "modpack", null, null, "relevance", 0, 12);
            if (hits.Count == 0)
                (hits, _) = await ModrinthClient.SearchAsync(
                    query, "mod", null, null, "relevance", 0, 12);

            var options = new List<IconPreset>();
            foreach (var hit in hits.Where(h => !string.IsNullOrEmpty(h.IconUrl)).Take(12))
            {
                try
                {
                    var bytes = await Core.Net.Client.GetByteArrayAsync(hit.IconUrl);
                    var path = Path.Combine(Path.GetTempPath(), $"amcl_icon_{hit.ProjectId}.png");
                    await File.WriteAllBytesAsync(path, bytes);
                    options.Add(new IconPreset
                    {
                        Id = hit.ProjectId,
                        Name = hit.Title,
                        Path = path,
                        Thumb = new BitmapImage(new Uri(path)),
                    });
                }
                catch (Exception ex)
                {
                    DebugLog.Write(ex, $"Modrinth 图标下载 {hit.Title}");
                }
            }

            OnlineGrid.ItemsSource = options;
            OnlineGrid.Visibility = options.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            HintText.Text = options.Count > 0
                ? $"找到 {options.Count} 个图标，点一下就用"
                : "没搜到带图标的项目：换个搜索词，或者「从文件选…」";
        }
        catch (Exception ex)
        {
            HintText.Text = "搜索失败：" + ex.Message;
        }
        finally
        {
            Busy.IsActive = false;
            ModrinthButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// 实例名 → 搜索词。导入的实例名往往就是版本目录名（如 <c>1.20-Fabric_0.19.2</c>），
    /// 拿它整串去搜只会搜出一堆加载器，先把下划线后面的尾巴削掉。
    /// </summary>
    private static string QueryOf(string name)
    {
        var q = name;
        var cut = q.IndexOfAny(new[] { '_', '·', '（', '(' });
        if (cut > 2) q = q[..cut];
        q = q.Trim();
        return q.Length == 0 ? name : q;
    }
}
