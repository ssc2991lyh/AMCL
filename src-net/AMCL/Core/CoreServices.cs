using System.Linq;

namespace AMCL.Core;

/// <summary>
/// Core 服务组装：数据目录、账号、版本、下载、启动、设置。
/// <para>⚠️ 有<b>两个</b>根，别混：</para>
/// <list type="bullet">
/// <item><see cref="AppDataDir"/>：固定 <c>%APPDATA%\AMCL</c>，放**跟人走**的东西——
/// 账号（accounts.json）、设置（settings.json）、Java 列表（javas.json）、背景图、皮肤缓存。</item>
/// <item><see cref="BaseDir"/>：**游戏目录**，用户可在实例管理页换（默认同 AppDataDir），
/// 放 versions / libraries / assets / instances.json / games / downloads。</item>
/// </list>
/// <para>2026-11-16 踩过：早先只有一个根，用户换实例文件夹后账号「飞了」——其实是
/// accounts.json 被当成游戏数据搬到新目录去了，新目录里读不到自然就空了。</para>
/// </summary>
public sealed class CoreServices
{
    /// <summary>固定根：账号 / 设置 / Java / 背景 / 皮肤缓存。</summary>
    public string AppDataDir { get; }

    /// <summary>游戏目录：可切换，只有游戏数据跟着它走。运行期可用 <see cref="SwitchGameRoot"/> 热切换。</summary>
    public string BaseDir { get; private set; }

    public AuthManager Auth { get; }

    public VersionManager Versions { get; }

    public DownloadManager Downloads { get; }

    public GameLauncher Launcher { get; }

    public AppSettings Settings { get; private set; }

    /// <param name="gameRoot">游戏目录；为空则与 <see cref="AppDataDir"/> 同一处（老行为）。</param>
    public CoreServices(string? gameRoot = null)
    {
        AppDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AMCL");
        BaseDir = string.IsNullOrWhiteSpace(gameRoot) ? AppDataDir : gameRoot!;
        Directory.CreateDirectory(AppDataDir);
        Directory.CreateDirectory(BaseDir);

        MigrateFromGameRoot("accounts.json");
        MigrateFromGameRoot("settings.json");
        MigrateFromGameRoot("javas.json");

        Settings = SettingsStore.Load(AppDataDir);
        Auth = new AuthManager(AppDataDir);
        Auth.Load();
        Versions = new VersionManager(BaseDir);
        Downloads = new DownloadManager(BaseDir);
        Launcher = new GameLauncher(BaseDir, Auth, Settings.ManualJavaPath) { Settings = Settings };
        ApplyJavaStore();
    }

    /// <summary>
    /// 兜底搬迁：旧版把账号/设置也挂在游戏目录上，换过文件夹的用户，这几份文件可能
    /// 被落在游戏目录里。AppData 那份不存在、游戏目录那份在 → 搬回来。
    /// </summary>
    private void MigrateFromGameRoot(string fileName)
    {
        try
        {
            if (string.Equals(BaseDir, AppDataDir, StringComparison.OrdinalIgnoreCase)) return;
            var dest = Path.Combine(AppDataDir, fileName);
            var src = Path.Combine(BaseDir, fileName);
            if (File.Exists(dest) || !File.Exists(src)) return;
            File.Copy(src, dest);
            Helpers.DebugLog.Write($"数据根拆分: 把 {fileName} 从游戏目录搬回 {AppDataDir}");
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, $"CoreServices.MigrateFromGameRoot({fileName})");
        }
    }

    public void SaveSettings() => SettingsStore.Save(AppDataDir, Settings);

    /// <summary>把 Java 管理页的默认项 / 自定义路径挂到启动器上（热更新，不用重启）。</summary>
    private void ApplyJavaStore()
    {
        var javas = JavaStore.Load(AppDataDir);
        Launcher.PreferredJavaPath = javas.DefaultPath ?? "";
        Launcher.ExtraJavaPaths = javas.Entries.Select(e => e.Path).ToList();
    }

    /// <summary>设置变更后刷新依赖项（手动 Java 路径 / 默认 Java / 服务器地址 / 自定义 JVM 参数热更新生效）。</summary>
    public void ApplySettings()
    {
        SaveSettings();
        Launcher.ManualJavaPath = Settings.ManualJavaPath;
        Launcher.Settings = Settings;
        ApplyJavaStore();
    }

    /// <summary>
    /// 运行期热切换游戏目录（哥哥 2026-12-13：「不要做重启才能换文件夹的操作」）。
    /// <para>PCL 的做法就是「当前目录是一个随时可查的值」（ModFolder.mcFolderSelected 静态可变），
    /// 换了以后受影响的页面重扫一遍即可，从不重建服务、从不重启。这里同理：
    /// 子组件都是同一实例（事件订阅不丢），只把它们的根指针拨过去。</para>
    /// <para>账号 / 设置 / Java 列表固定在 <see cref="AppDataDir"/>，不受影响。
    /// 返回是否真的换了。</para>
    /// </summary>
    public bool SwitchGameRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (GameRoot.Same(BaseDir, trimmed)) return false;

        Directory.CreateDirectory(trimmed);
        GameRoot.Remember(trimmed);
        var old = BaseDir;
        BaseDir = trimmed;

        // 若散落的账号/设置还躺在新目录里（老版本遗留），幂等搬回固定根
        MigrateFromGameRoot("accounts.json");
        MigrateFromGameRoot("settings.json");
        MigrateFromGameRoot("javas.json");

        Versions.SetRoot(BaseDir);
        Downloads.SetRoot(BaseDir);
        Launcher.SetRoot(BaseDir);
        ApplyJavaStore();

        Helpers.DebugLog.Write($"实例文件夹热切换: {old} -> {BaseDir}（无需重启）");
        return true;
    }

    /// <summary>游戏目录（实例存档所在）。</summary>
    public string GameDir(string instanceName) => Path.Combine(BaseDir, "games", instanceName);

    /// <summary>
    /// 实例实际使用的游戏目录。
    /// <para>⚠️ 别再用 <see cref="GameDir(string)"/> 硬拼：从现成 .minecraft 导入的实例
    /// 把 <c>GameDir</c> 写成了绝对路径（版本隔离的整合包 mods/saves 就在 <c>versions/&lt;id&gt;</c> 里），
    /// 忽略这个字段会去 <c>games/&lt;名字&gt;</c> 找一个空目录 —— 表现为「模组页永远显示还没有模组」
    /// （2026-12-12 哥哥指出）。</para>
    /// </summary>
    public string GameDirFor(GameInstance instance) =>
        string.IsNullOrEmpty(instance.GameDir) ? GameDir(instance.Name) : instance.GameDir!;

    /// <summary>按实例名找它的实际游戏目录（找不到实例则退回 games/&lt;name&gt;）。</summary>
    public string GameDirFor(string instanceName)
    {
        var inst = InstanceStore.Load(BaseDir)
            .FirstOrDefault(i => string.Equals(i.Name, instanceName, StringComparison.OrdinalIgnoreCase));
        return inst == null ? GameDir(instanceName) : GameDirFor(inst);
    }

    /// <summary>日志文件。</summary>
    public string RunLogFile => Path.Combine(BaseDir, "run.log");
}
