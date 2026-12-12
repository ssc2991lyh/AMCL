using CommunityToolkit.Mvvm.ComponentModel;
using AMCL.Core;
using AMCL.Core.ModLoaders;
using Microsoft.UI;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AMCL.ViewModels;

/// <summary>实例列表项（包一层便于 UI 绑定）。</summary>
public partial class InstanceItemViewModel : ObservableObject
{
    public GameInstance Model { get; }

    public InstanceItemViewModel(GameInstance model)
    {
        Model = model;

        // 兜底色块：只在图标素材缺失时才会被看到（按加载器配色 + 两三个字符）。
        var kind = ModLoaderKinds.Parse(model.Loader);
        IconLabel = kind switch
        {
            ModLoaderKind.Fabric => "F",
            ModLoaderKind.Quilt => "Q",
            ModLoaderKind.NeoForge => "NF",
            ModLoaderKind.Forge => "FG",
            _ => "原",
        };
        IconBackground = new SolidColorBrush(kind switch
        {
            ModLoaderKind.Fabric => ColorHelper.FromArgb(255, 201, 162, 39),
            ModLoaderKind.Quilt => ColorHelper.FromArgb(255, 142, 107, 214),
            ModLoaderKind.NeoForge => ColorHelper.FromArgb(255, 232, 112, 58),
            ModLoaderKind.Forge => ColorHelper.FromArgb(255, 76, 127, 184),
            _ => ColorHelper.FromArgb(255, 90, 107, 124),
        });

        // 默认图标：优先用内嵌的加载器官方 logo（原版 / Forge / NeoForge / Fabric / Quilt），
        // 素材缺失才回落「色块 + 两三个字符」，保证不会出现一张空白卡片。
        if (!string.IsNullOrWhiteSpace(model.IconPath) && File.Exists(model.IconPath!))
        {
            try
            {
                IconSource = new BitmapImage(new Uri(model.IconPath!));
            }
            catch (Exception ex)
            {
                Helpers.DebugLog.Write(ex, "实例图标加载");
            }
        }
        IconSource ??= Helpers.AssetImages.LoaderDefault(model.Loader);
    }

    public string Name => Model.Name;

    /// <summary>收藏过的实例在卡片标题旁挂一颗星（详情页「个性化 → 收藏」开关它）。</summary>
    public bool IsFavorite => Model.IsFavorite;

    public string VersionId => Model.VersionId;

    public string MemoryText => $"{Model.MemoryMb} MB";

    /// <summary>自定义图标（null = 用默认色块）。</summary>
    public ImageSource? IconSource { get; }

    public bool HasIcon => IconSource != null;

    public bool ShowDefaultIcon => IconSource == null;

    /// <summary>默认色块上的字。</summary>
    public string IconLabel { get; }

    /// <summary>默认色块底色（按加载器）。</summary>
    public Brush IconBackground { get; }

    /// <summary>卡片副标题：一行塞下版本 / 内存 / 上次启动（x:Bind 对 Run 支持不稳，拼成整串）。</summary>
    public string MetaText => $"{VersionId}　·　内存 {Model.MemoryMb} MB　·　上次启动 {LastPlayedText}";

    public string LastPlayedText =>
        Model.LastPlayed == default ? "未启动过" : Model.LastPlayed.ToString("yyyy-MM-dd HH:mm");

    /// <summary>模组加载器徽标（原版实例为 null，UI 置空隐藏）。</summary>
    public string? LoaderBadge
    {
        get
        {
            var kind = ModLoaderKinds.Parse(Model.Loader);
            if (kind == ModLoaderKind.Vanilla) return null;
            return string.IsNullOrEmpty(Model.LoaderVersion)
                ? kind.Display()
                : $"{kind.Display()} {Model.LoaderVersion}";
        }
    }

    /// <summary>是否模组实例（控制「模组目录」按钮显隐）。</summary>
    public bool IsModded => ModLoaderKinds.Parse(Model.Loader) != ModLoaderKind.Vanilla;
}
