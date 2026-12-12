namespace AMCL.Core;

/// <summary>
/// 数据根目录（versions / libraries / assets / instances.json / games 都挂在它下面）的解析。
/// <para>默认 <c>%APPDATA%\AMCL</c>；用户在「实例管理」里选过别的文件夹，就把路径记在
/// <c>%APPDATA%\AMCL\root.txt</c>。</para>
/// <para>⚠️ 这个记录文件的位置必须固定、**不能放在数据根里面**——否则换根之后就再也找不到它了
/// （换了根，读的已经是新目录里的 settings，标记文件留在旧目录）。</para>
/// </summary>
public static class GameRoot
{
    /// <summary>默认根目录。</summary>
    public static string Default { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AMCL");

    private static string Marker => Path.Combine(Default, "root.txt");

    /// <summary>
    /// 改名遗留：BJMCL → AMCL（2026-12-12）。旧的数据目录里躺着账号、设置、
    /// Java 列表、图标、皮肤缓存、root.txt，不搬过来等于「账号全飞了」。
    /// 规则：新目录空 + 旧目录在 → 整个复制一份（**复制不移动**，旧目录留着当保险）；
    /// 新目录已经有东西就不动，绝不用旧数据覆盖新数据。
    /// </summary>
    private static void MigrateLegacyAppData()
    {
        try
        {
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var oldDir = Path.Combine(roaming, "BJMCL");
            if (string.Equals(oldDir, Default, StringComparison.OrdinalIgnoreCase)) return;
            if (!Directory.Exists(oldDir)) return;
            if (Directory.Exists(Default) && Directory.EnumerateFileSystemEntries(Default).Any()) return;

            foreach (var src in Directory.EnumerateFiles(oldDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(oldDir, src);
                var dst = Path.Combine(Default, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(src, dst, overwrite: false);
            }
            Helpers.DebugLog.Write($"改名迁移: %APPDATA%\\BJMCL → AMCL 完成（旧目录保留）");
        }
        catch (Exception ex)
        {
            // 迁移失败不能挡启动：最坏情况就是回到「没登录」状态，用户重新登录即可
            Helpers.DebugLog.Write(ex, "GameRoot.MigrateLegacyAppData");
        }
    }

    /// <summary>当前生效的根：记过且目录还在就用它，否则回退默认。</summary>
    public static string Resolve()
    {
        // 必须在读 root.txt 之前搬好，否则 marker 还在旧目录里，读到的是「没记录」→ 回退默认
        MigrateLegacyAppData();
        try
        {
            if (File.Exists(Marker))
            {
                var p = File.ReadAllText(Marker).Trim();
                if (!string.IsNullOrEmpty(p))
                {
                    var norm = Normalize(p);
                    if (Directory.Exists(norm)) return norm;
                }
            }
        }
        catch
        {
            // 记录损坏 → 静默回退默认，不能让启动失败
        }
        return Default;
    }

    /// <summary>
    /// 归一化用户选的目录。Minecraft 的标准布局是 <c>&lt;某目录&gt;\.minecraft</c>
    /// （versions / libraries / assets / saves 全在里面），而玩家嘴里的「Minecraft 文件夹」
    /// 通常指外面那层（D:\Minecraft 里放 .minecraft、PCL2.exe……）。
    /// 选到外层时自动下沉一层，否则 versions 扫不到、实例列表永远空。
    /// 2026-11-16 哥哥指出：「默认都是 .minecraft 呀」。
    /// </summary>
    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;
        var p = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (p.Length == 0) return path;
        // 本身就叫 .minecraft → 就是它
        if (string.Equals(Path.GetFileName(p), ".minecraft", StringComparison.OrdinalIgnoreCase)) return p;
        var inner = Path.Combine(p, ".minecraft");
        return Directory.Exists(inner) ? inner : p;
    }

    /// <summary>记住新的根（下次启动生效）。传默认目录 = 清除记录。</summary>
    public static void Remember(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            Directory.CreateDirectory(Default);
            var same = string.Equals(path.TrimEnd('\\'), Default.TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase);
            File.WriteAllText(Marker, same ? "" : path.TrimEnd('\\'));
        }
        catch
        {
            // 记录失败不影响本次会话
        }
    }
}
