using System.Text.Json;
using System.Text.Json.Serialization;

namespace AMCL.Core;

/// <summary>实例类型。</summary>
public enum InstanceKind
{
    /// <summary>Java 版实例（当前主线）。</summary>
    Java,

    /// <summary>Bedrock 实例（后期施工：协议唤起官方副本）。</summary>
    Bedrock,
}

/// <summary>
/// 一个游戏实例。Java 实例：版本文件（versions/&lt;id&gt;）多实例共享，游戏目录（games/&lt;Name&gt;）各自独立。
/// </summary>
public sealed class GameInstance
{
    /// <summary>
    /// 实例唯一 id（必须持久化！）。
    /// ⚠️ 曾经标成 [JsonIgnore]，每次 Load 都生成新 Guid → 删除后再回读、以及
    /// 「主页最近实例」这类按 id 定位的地方全都对不上，表现为「删了还是删不掉」。2026-10-25 修。
    /// </summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = "";

    public string VersionId { get; set; } = "";

    public InstanceKind Kind { get; set; } = InstanceKind.Java;

    /// <summary>
    /// 分配给这个实例的内存（MB）。<see cref="MemoryAuto"/> 为 true 时启动用的是
    /// <see cref="MemoryPlan.AutoMb"/> 现算值，这里的数字只当「玩家手动指定」的备份。
    /// </summary>
    public int MemoryMb { get; set; } = MemoryPlan.AutoMb();

    /// <summary>这个实例是否全屏启动（哥哥 2026-12-14：默认不勾，勾了就记住）。</summary>
    public bool Fullscreen { get; set; }

    /// <summary>
    /// 内存是否「跟随全局」（默认是）。跟随 = 每次启动按 <see cref="MemoryPlan.AutoMb"/>
    /// 现算（系统内存 + 当前空闲）；玩家在实例设置里手填数字才转手动。
    /// </summary>
    public bool MemoryAuto { get; set; } = true;

    public DateTime LastPlayed { get; set; }

    /// <summary>模组加载器短 id：vanilla / fabric / quilt / neoforge / forge（null = 老实例，按 vanilla）。</summary>
    public string? Loader { get; set; }

    /// <summary>加载器版本号（展示用，如 fabric-loader 0.15.7 / forge 1.20.1-47.4.28）。</summary>
    public string? LoaderVersion { get; set; }

    /// <summary>实例级指定的 java.exe（空 = 用设置页手动路径 / 自动检测）。</summary>
    public string? JavaPath { get; set; }

    /// <summary>实例级额外 JVM 参数（空格分隔，叠加在全局自定义参数之后）。</summary>
    public string? ExtraJvmArgs { get; set; }

    /// <summary>实例级「启动后自动进入服务器」地址（哥哥 2026-12-13：这是每实例设置，不是全局）。
    /// 留空回退全局设置里的值（老用户存量配置）。</summary>
    public string? ServerAddress { get; set; }

    /// <summary>游戏窗口宽（0 = 用版本 JSON 里的默认值）。</summary>
    public int WindowWidth { get; set; }

    /// <summary>游戏窗口高（0 = 用版本 JSON 里的默认值）。</summary>
    public int WindowHeight { get; set; }

    /// <summary>创建时间（列表排序兜底用）。</summary>
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    /// <summary>
    /// 固定游戏目录（存档 / mods / 配置所在）。空 = 用本启动器的 &lt;游戏根&gt;\games\&lt;实例名&gt;。
    /// 从现成 .minecraft 导入的实例必须写死绝对路径——否则「版本隔离」的整合包
    /// （mods 和 saves 在 versions/&lt;id&gt; 里）启动后找不到模组和存档。
    /// </summary>
    public string? GameDir { get; set; }

    /// <summary>
    /// 自定义图标文件的绝对路径（空 = 用按加载器配色的默认色块）。
    /// 图存在 <c>%APPDATA%\AMCL\icons\&lt;Id&gt;.png</c>，这里只记路径。
    /// </summary>
    public string? IconPath { get; set; }

    /// <summary>Bedrock 实例占位字段：官方副本可执行文件路径（后期使用）。</summary>
    public string? BedrockExePath { get; set; }

    /// <summary>实例描述（概览页「个性化」里可编辑，纯展示用）。</summary>
    public string? Description { get; set; }

    /// <summary>是否收藏（列表里置顶显示）。</summary>
    public bool IsFavorite { get; set; }

    /// <summary>累计启动次数（概览页「启动次数」，每次成功拉起游戏 +1）。</summary>
    public int LaunchCount { get; set; }
}

/// <summary>实例列表持久化（&lt;baseDir&gt;/instances.json）。</summary>
public static class InstanceStore
{
    public static List<GameInstance> Load(string baseDir)
    {
        var file = Path.Combine(baseDir, "instances.json");
        try
        {
            if (!File.Exists(file)) return new List<GameInstance>();
            // 源生成 JSON（AOT 兼容），勿改回反射版 JsonSerializer
            var list = JsonSerializer.Deserialize(File.ReadAllText(file), AppJsonContext.Default.ListGameInstance)
                       ?? new List<GameInstance>();
            // 老文件没有 Id：补一个并落盘，之后 id 才稳定（否则每次启动都变）
            var needFix = false;
            foreach (var inst in list)
            {
                if (!string.IsNullOrEmpty(inst.Id)) continue;
                inst.Id = Guid.NewGuid().ToString("N");
                needFix = true;
            }
            if (needFix) Save(baseDir, list);
            return list;
        }
        catch
        {
            return new List<GameInstance>();
        }
    }

    public static void Save(string baseDir, List<GameInstance> instances)
    {
        var file = Path.Combine(baseDir, "instances.json");
        Directory.CreateDirectory(baseDir);
        File.WriteAllText(file, JsonSerializer.Serialize(instances, AppJsonContext.Default.ListGameInstance));
    }

    /// <summary>
    /// 只更新「最后游玩时间」。
    /// ⚠️ 必须重新读盘再写回——拿内存里的旧快照整表覆盖，会把用户已删除的实例**复活**（2026-10-25 修）。
    /// </summary>
    public static void TouchLastPlayed(string baseDir, string? id, string? name, DateTime when)
    {
        var list = Load(baseDir);
        var target = list.FirstOrDefault(i => !string.IsNullOrEmpty(id) && i.Id == id)
                     ?? list.FirstOrDefault(i => !string.IsNullOrEmpty(name) && i.Name == name);
        if (target == null) return; // 已经不在盘上（比如刚被删）→ 什么都没发生，别写回
        target.LastPlayed = when;
        Save(baseDir, list);
    }

    /// <summary>
    /// 记一次成功启动：最后游玩时间 + 启动次数 +1。
    /// <para>⚠️ 和 <see cref="TouchLastPlayed"/> 一样必须「读盘 → 改这一条 → 写回」，
    /// 不能拿页面里那份内存快照整表覆盖（会把别处删掉的实例复活）。</para>
    /// </summary>
    public static void TouchLaunch(string baseDir, string? id, string? name, DateTime when)
    {
        var list = Load(baseDir);
        var target = list.FirstOrDefault(i => !string.IsNullOrEmpty(id) && i.Id == id)
                     ?? list.FirstOrDefault(i => !string.IsNullOrEmpty(name) && i.Name == name);
        if (target == null) return;
        target.LastPlayed = when;
        target.LaunchCount++;
        Save(baseDir, list);
    }
}
