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
    /// 已知的根目录清单（多文件夹管理，2026-12-12 哥哥要求「可以添加的下拉框，多文件夹管理」）。
    /// 一行一个绝对路径，纯文本好手改；**当前生效的那个**仍然记在 <see cref="Marker"/> 里，
    /// 这样清单和「现在是哪个」两件事互不干扰——加目录不会顺手把当前根切走。
    /// 默认目录不进清单文件（它恒定存在，写进去反而删不掉）。
    /// </summary>
    private static string RootsFile => Path.Combine(Default, "roots.txt");

    /// <summary>两个路径是不是同一个目录（忽略结尾分隔符与大小写）。</summary>
    public static bool Same(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        var x = a.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var y = b.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>root.txt 里记的原始路径（没记 / 记坏 → null）。</summary>
    private static string? ReadMarker()
    {
        try
        {
            if (!File.Exists(Marker)) return null;
            var p = File.ReadAllText(Marker).Trim();
            return p.Length == 0 ? null : p;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 已知根目录清单，**第一项永远是默认目录**，后面按添加顺序。
    /// 单根时代留下的 <c>root.txt</c> 记录也会并进来，老用户不会看到空列表。
    /// </summary>
    public static List<string> List()
    {
        var list = new List<string>();

        void AddOne(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            var n = Normalize(p.Trim());
            if (!list.Any(x => Same(x, n))) list.Add(n);
        }

        AddOne(Default);
        try
        {
            if (File.Exists(RootsFile))
                foreach (var line in File.ReadAllLines(RootsFile))
                    AddOne(line.Trim());
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "GameRoot.List");
        }

        // 老记录（单根）也得算一个，否则下拉框里看不到「我正在用的这个」
        AddOne(ReadMarker());
        return list;
    }

    private static void SaveList(IEnumerable<string> roots)
    {
        try
        {
            Directory.CreateDirectory(Default);
            var lines = roots
                .Where(p => !string.IsNullOrWhiteSpace(p) && !Same(p, Default))
                .Select(p => p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                .Distinct(StringComparer.OrdinalIgnoreCase);
            File.WriteAllLines(RootsFile, lines);
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "GameRoot.SaveList");
        }
    }

    /// <summary>加一个目录进清单（已存在则只归一化，不重复）。返回是否新加。</summary>
    public static bool Add(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var n = Normalize(path.Trim());
        var list = List();
        if (list.Any(x => Same(x, n))) return false;
        list.Add(n);
        SaveList(list);
        Helpers.DebugLog.Write($"实例文件夹清单: 添加 {n}");
        return true;
    }

    /// <summary>
    /// 从清单里删掉。删的正好是当前根就回退默认（否则下次启动 Resolve 会指向一个
    /// 「已经不在清单里」的目录，UI 下拉框选不中任何一项）。
    /// </summary>
    public static void Remove(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Same(path, Default)) return;
        var list = List().Where(x => !Same(x, path)).ToList();
        SaveList(list);
        if (Same(Resolve(), path)) Remember(Default);
        Helpers.DebugLog.Write($"实例文件夹清单: 移除 {path}");
    }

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
            var p = ReadMarker();
            if (p != null)
            {
                var norm = Normalize(p);
                if (Directory.Exists(norm)) return norm;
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
        var same = Same(path, Default);
        try
        {
            Directory.CreateDirectory(Default);
            File.WriteAllText(Marker, same ? "" : path.TrimEnd('\\'));
        }
        catch
        {
            // 记录失败不影响本次会话
        }
        if (!same) Add(path);
    }
}
