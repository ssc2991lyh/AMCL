using AMCL.Core;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AMCL.ViewModels;

/// <summary>
/// 内容列表里的一行——把 Core 的 <see cref="ContentItem"/> 包一层，
/// 多带一个可直接绑给 <c>Image.Source</c> 的缩略图。
/// <para>为什么不在 Core 里放 ImageSource：Core 不该碰 UI 类型（截图缩略图解码要 UI 线程）。
/// 条目建出来就不变了，所以这里不需要 ObservableObject。</para>
/// </summary>
public sealed class ContentRow
{
    public ContentRow(ContentItem item)
    {
        Item = item;
        if (!item.HasIcon) return;
        try
        {
            // DecodePixelWidth：截图动辄 1920 宽，按原尺寸解码再缩到 48px 纯粹浪费内存
            Icon = new BitmapImage { DecodePixelWidth = 96, UriSource = new Uri(item.IconFile!) };
        }
        catch
        {
            // 图坏了就当没有缩略图，不影响列表
        }
    }

    public ContentItem Item { get; }

    public string Title => Item.DisplayTitle;
    public string Subtitle => Item.Subtitle;
    public bool IsDisabled => Item.IsDisabled;
    public ImageSource? Icon { get; }
    public bool HasIcon => Icon != null;

    /// <summary>文件名/文件夹名（删除确认框里给用户看清楚到底删的是哪个）。</summary>
    public string RawName => Item.Name;

    public bool IsFolder => Item.IsFolder;
}
