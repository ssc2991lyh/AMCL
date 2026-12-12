using Microsoft.UI.Xaml;

namespace AMCL.ViewModels;

/// <summary>
/// 一行「实例文件夹」选项：实例管理页的下拉框和文件夹管理页共用。
/// <para>三个特殊行：默认目录（<see cref="IsDefault"/>）、已选中（<see cref="IsActive"/>）、
/// 下拉框末尾的「＋ 添加文件夹…」（<see cref="IsAdd"/>）。用同一个模型是为了让 ComboBox
/// 只认一种类型——混着传字符串和对象，<c>SelectedItem</c> 的比较会翻车。</para>
/// <para>⚠️ <see cref="IsActive"/>（已选中 / 重启后生效）和 <see cref="IsRunning"/>
/// （本进程真正在用的）**不是一回事**：切换根目录要重启才生效，所以刚切完的一瞬间
/// 两者会指向不同目录，UI 必须分别标出来，不然用户会以为没切成功。</para>
/// </summary>
public sealed class GameFolderOption
{
    public string Path { get; init; } = "";

    /// <summary>显示名（目录最后一级；默认目录显示「默认」）。</summary>
    public string Name { get; init; } = "";

    /// <summary>副标题：完整路径，或「文件夹不存在」提示。</summary>
    public string Detail { get; init; } = "";

    public bool IsDefault { get; init; }

    /// <summary>已选中（下次启动会用这个）。</summary>
    public bool IsActive { get; init; }

    /// <summary>本进程当前真的在用这个目录。</summary>
    public bool IsRunning { get; init; }

    public bool IsAdd { get; init; }

    /// <summary>目录已经不在了（换过硬盘 / 拔了移动盘）。</summary>
    public bool IsMissing { get; init; }

    /// <summary>行首图标：文件夹 E8B7 / 加号 E710 / 警告 E7BA。</summary>
    public string Glyph => IsAdd ? "\uE710" : IsMissing ? "\uE7BA" : "\uE8B7";

    /// <summary>状态小标签：使用中 / 重启后生效 / 缺失。空字符串 = 不显示。</summary>
    public string BadgeText =>
        IsAdd ? ""
        : IsRunning ? "使用中"
        : IsActive ? "重启后生效"
        : IsMissing ? "找不到"
        : "";

    /// <summary>
    /// ⚠️ 这一批可见性属性**故意暴露成 bool** 而不是 <see cref="Visibility"/>：    /// x:Bind 绑到 Visibility 类型的属性会让 XAML 编译器内部崩掉（WMC9999「未能找到资源」，
    /// 2026-12-12 实测二分定位到这里）；绑 bool 时 x:Bind 自带 bool → Visibility 转换，能过。
    /// </summary>
    public bool IsBadgeVisible => BadgeText.Length > 0;

    /// <summary>「切换到此」按钮：已经是选中项 / 是「添加」行时藏起来。</summary>
    public bool IsSwitchVisible => !IsAdd && !IsActive;

    /// <summary>管理页的真·按钮组：只在真实目录行显示。</summary>
    public bool IsRowVisible => !IsAdd;

    /// <summary>默认目录不能删（删了就没兜底了）。</summary>
    public bool IsRemoveVisible => !IsDefault && !IsAdd;

    public static GameFolderOption ForRoot(string path, string defaultRoot, string activeRoot, string runningRoot)
    {
        var isDefault = Core.GameRoot.Same(path, defaultRoot);
        var missing = !Directory.Exists(path);
        return new GameFolderOption
        {
            Path = path,
            Name = isDefault ? "默认" : SafeName(path),
            Detail = missing ? path + "（文件夹不存在）" : path,
            IsDefault = isDefault,
            IsActive = Core.GameRoot.Same(path, activeRoot),
            IsRunning = Core.GameRoot.Same(path, runningRoot),
            IsMissing = missing,
        };
    }

    public static GameFolderOption AddRow() => new()
    {
        IsAdd = true,
        Name = "添加文件夹…",
        Detail = "把另一个 .minecraft（或启动器数据目录）加进列表",
    };

    /// <summary>取最后一级目录名；根盘符（<c>D:\</c>）取不到名字就退回整串。</summary>
    private static string SafeName(string path)
    {
        try
        {
            var n = System.IO.Path.GetFileName(path.TrimEnd('\\', '/'));
            return string.IsNullOrEmpty(n) ? path : n;
        }
        catch
        {
            return path;
        }
    }
}
