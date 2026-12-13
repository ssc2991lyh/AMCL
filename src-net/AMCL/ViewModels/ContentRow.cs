using AMCL.Core;
using AMCL.Core.Mods;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AMCL.ViewModels;

/// <summary>
/// 内容列表里的一行——把 Core 的 <see cref="ContentItem"/> 包一层，
/// 再挂上「联网查到的图标」和「能不能升级」这两件 UI 才关心的事。
/// <para>为什么不在 Core 里放 ImageSource：Core 不该碰 UI 类型（缩略图解码要 UI 线程）。</para>
/// </summary>
public sealed partial class ContentRow : ObservableObject
{
    public ContentRow(ContentItem item)
    {
        Item = item;
        SetIconFromFile(item.IconFile);
    }

    public ContentItem Item { get; }

    public string Title => Item.DisplayTitle;
    public string Subtitle => Item.Subtitle;
    public bool IsDisabled => Item.IsDisabled;

    /// <summary>服务器探测结果（MOTD/在线/延迟），只有「服务器」页会填。</summary>
    [ObservableProperty] private string _pingText = "";

    public bool HasPingText => !string.IsNullOrEmpty(PingText);

    partial void OnPingTextChanged(string value) => OnPropertyChanged(nameof(HasPingText));
    public string RawName => Item.Name;
    public bool IsFolder => Item.IsFolder;

    // ==================== 图标 ====================

    [ObservableProperty] private ImageSource? _icon;

    public bool HasIcon => Icon != null;

    /// <summary>没有图标时显示占位字形（按内容类型给），让每行左边的图标位宽度一致。</summary>
    [ObservableProperty] private string _placeholderGlyph = "\uE7C5";

    public bool ShowPlaceholder => Icon == null;

    partial void OnIconChanged(ImageSource? value)
    {
        OnPropertyChanged(nameof(HasIcon));
        OnPropertyChanged(nameof(ShowPlaceholder));
    }

    /// <summary>
    /// 从本地图片文件换图标（存档 icon.png / 截图本身 / 模组 logo / 资源包 pack.png 都走这里）。
    /// 图坏了就当没有，退回占位字形，不影响列表。
    /// </summary>
    public void SetIconFromFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            Icon = null;
            return;
        }
        try
        {
            Icon = new BitmapImage
            {
                // 列表里只有三十几像素，按原尺寸解码纯属浪费内存
                DecodePixelWidth = 96,
                UriSource = new Uri(path),
            };
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "ContentRow.SetIconFromFile(" + path + ")");
            Icon = null;
        }
    }

    // ==================== 联网查到的信息 / 升级 ====================

    /// <summary>联网核对出来的结果（没查过就是 null）。</summary>
    public ModUpdateInfo? Update { get; private set; }

    /// <summary>站上的项目名（比本地文件名好看，列表标题会改用它）。</summary>
    [ObservableProperty] private string? _projectTitle;

    public string DisplayTitle => string.IsNullOrWhiteSpace(ProjectTitle) ? Title : ProjectTitle!;

    /// <summary>剥掉 § 格式码的纯文本（弹窗、状态栏这类不支持富文本的地方用）。</summary>
    public string PlainTitle => McFormat.Strip(DisplayTitle);

    partial void OnProjectTitleChanged(string? value) => OnPropertyChanged(nameof(DisplayTitle));

    [ObservableProperty] private bool _hasUpdate;

    /// <summary>「1.2.0 → 1.3.0」这种升级说明，或者「已是最新」。</summary>
    [ObservableProperty] private string _updateText = "";

    public bool HasUpdateText => !string.IsNullOrEmpty(UpdateText);

    partial void OnUpdateTextChanged(string value) => OnPropertyChanged(nameof(HasUpdateText));

    /// <summary>
    /// 联网核对完之后把结果挂上来（图标另算，要异步下载）。
    /// <para>⚠️ <b>不覆盖本地标题</b>：中文整合包的 mods.toml 里 displayName 常是中文
    /// （「农夫乐事」「森罗物语」），换成 Modrinth 的英文名反而更认不出来。
    /// 只有本地压根读不到元数据、标题等于文件名时才用站上的名字顶一下。</para>
    /// </summary>
    public void ApplyUpdate(ModUpdateInfo info)
    {
        Update = info;
        ProjectTitle = info.Matched && Item.Title == Item.Name ? info.ProjectTitle : null;
        HasUpdate = info.CanUpdate;
        UpdateText = info.ListNote;
        OnPropertyChanged(nameof(UpdateTooltip));
        OnPropertyChanged(nameof(CanUpdate));
    }

    /// <summary>鼠标悬停显示完整状态（列表里只显示一行小字）。</summary>
    public string UpdateTooltip => Update == null
        ? ""
        : $"{Update.StationLabel}：{Update.ProjectTitle ?? Title}\n状态：{Update.StateText}";

    /// <summary>能不能点「升级」。</summary>
    public bool CanUpdate => Update?.CanUpdate == true;

    /// <summary>核对完把「没有可升级」也刷一遍按钮可用性。</summary>
    public void RefreshUpdateState()
    {
        HasUpdate = Update?.CanUpdate == true;
        UpdateText = Update?.ListNote ?? "";
        OnPropertyChanged(nameof(CanUpdate));
    }
}
