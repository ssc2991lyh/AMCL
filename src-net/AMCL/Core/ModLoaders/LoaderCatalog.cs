using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AMCL.Core.ModLoaders;

/// <summary>
/// 资源下载页里的一条加载器记录。
/// <para><see cref="DownloadUrl"/> 非空 = 能导出安装器 jar；空 = 该加载器只提供官网入口（LiteLoader / LabyMod）。</para>
/// <para>Fabric / Quilt 的安装器是与 MC 版本无关的「通用安装器」，所以同一页所有条目的 DownloadUrl 相同，
/// 真正被用户选中并写进命令行提示的是 <see cref="Version"/>（加载器版本）。</para>
/// </summary>
public sealed record LoaderVersionInfo(
    string Version,
    string? Build,
    string? Note,
    bool IsPreview,
    string? DownloadUrl,
    string? FileName,
    string? McRange = null)
{
    /// <summary>能不能导出 jar（决定按钮可用性）。</summary>
    [JsonIgnore]
    public bool CanExport => !string.IsNullOrEmpty(DownloadUrl);

    /// <summary>
    /// 列表主标题：<c>加载器版本 (适配的 MC 版本)</c>，例如 <c>0.16.10 (全版本)</c>、
    /// <c>1.20.1-47.4.28 (1.20.1)</c>。没有范围信息时退化为纯版本号。
    /// </summary>
    [JsonIgnore]
    public string VersionText => string.IsNullOrEmpty(McRange) ? Version : $"{Version} ({McRange})";

    /// <summary>单独一列显示适配范围时用（空串 = 没这个信息，UI 自行隐藏）。</summary>
    [JsonIgnore]
    public string McRangeText => McRange ?? "";

    /// <summary>第二行的补充说明（日期 / 需某个 Forge 版本 / 推荐版本…），没有就不显示。</summary>
    [JsonIgnore]
    public string NoteText => Note ?? "";

    [JsonIgnore]
    public bool HasNote => !string.IsNullOrEmpty(Note);
}

/// <summary>
/// 各模组加载器的「版本目录」——只负责列版本 + 给安装器直链，不碰安装流程。
/// <para>数据源（2026-10-24 实测）：</para>
/// <list type="bullet">
/// <item>Forge：BMCLAPI <c>/forge/minecraft/{mc}</c>（比官方 promotions_slim 全，含历史全部 build）</item>
/// <item>NeoForge：官方 maven-metadata.json（国内 DNS 污染，失败会抛明确提示）</item>
/// <item>Fabric：meta.fabricmc.net 加载器列表 + 通用安装器版本表</item>
/// <item>Quilt：meta.quiltmc.org 加载器列表 + 官网 latest-installer 直链</item>
/// <item>OptiFine：BMCLAPI <c>/optifine/{mc}</c>（含 preview）</item>
/// <item>Cleanroom：GitHub Releases（官方只发 jar，没有版本 API）</item>
/// </list>
/// </summary>
public static class LoaderCatalog
{
    public const string Forge = "forge";
    public const string NeoForge = "neoforge";
    public const string Fabric = "fabric";
    public const string Quilt = "quilt";
    public const string OptiFine = "optifine";
    public const string Cleanroom = "cleanroom";
    public const string LiteLoader = "liteloader";
    public const string LabyMod = "labymod";

    /// <summary>资源下载页「安装包」分组的展示顺序（与原版并列，不含原版自身）。</summary>
    public static readonly string[] InstallerIds =
    {
        Forge, NeoForge, Fabric, Quilt, OptiFine, Cleanroom, LiteLoader, LabyMod,
    };

    private const string BmclApi = "https://bmclapi2.bangbang93.com";
    private const string FabricMeta = "https://meta.fabricmc.net/v2/versions";
    private const string QuiltMeta = "https://meta.quiltmc.org/v3/versions";
    private const string ForgeMaven = "https://maven.minecraftforge.net/net/minecraftforge/forge/";
    private const string NeoForgeMaven = "https://maven.neoforged.net/releases/net/neoforged/neoforge/";
    private const string NeoForgeMetaXml = NeoForgeMaven + "maven-metadata.xml";

    /// <summary>NeoForge 1.20.1 那代的旧坐标 <c>net.neoforged:forge</c>。</summary>
    private const string NeoForgeLegacyMaven = "https://maven.neoforged.net/releases/net/neoforged/forge/";
    private const string QuiltInstallerLatest =
        "https://quiltmc.org/api/v1/download-latest-installer/java-universal";
    private const string CleanroomReleases =
        "https://api.github.com/repos/CleanroomMC/Cleanroom/releases?per_page=30";

    /// <summary>
    /// NeoForge 版本清单的多源地址，按顺序试。
    /// <para>BMCLAPI 放第一个：它把 <c>/maven/</c> 反代到官方 maven 并缓存，
    /// 国内直连 <c>maven.neoforged.net</c> 会被 DNS 污染（实测解析到 Facebook 的 31.13.x.x 段，
    /// 连接直接超时），而 BMCLAPI 这条实测能拉到 1900+ 个版本、也能下到 installer jar。</para>
    /// </summary>
    private static readonly string[] NeoForgeMetaSources =
    {
        $"{BmclApi}/maven/net/neoforged/neoforge/maven-metadata.xml",
        NeoForgeMetaXml,
    };

    /// <summary>Forge 全量版本清单（maven-metadata 一次给全 5000+ 个版本，比逐 MC 版本请求省事也更全）。</summary>
    private static readonly string[] ForgeMetaSources =
    {
        $"{ForgeMaven}maven-metadata.xml",
        $"{BmclApi}/maven/net/minecraftforge/forge/maven-metadata.xml",
    };

    /// <summary>
    /// NeoForge 1.20.1 那一代用的是旧坐标 <c>net.neoforged:forge</c>（版本串带 MC 前缀
    /// <c>1.20.1-47.1.106</c>），从 1.20.2 起才换到 <c>net.neoforged:neoforge</c>。
    /// 只查新坐标会得到「1.20.1 一个版本都没有」，所以两条都要拉。
    /// </summary>
    private static readonly string[] NeoForgeLegacyMetaSources =
    {
        $"{BmclApi}/maven/net/neoforged/forge/maven-metadata.xml",
        "https://maven.neoforged.net/releases/net/neoforged/forge/maven-metadata.xml",
    };

    /// <summary>
    /// 全量目录缓存。
    /// <para>BMCLAPI 的 <c>/maven/</c> 会 302 到一个带签名的直链，那条隧道偶尔抽风
    /// （实测同一地址三次里能失败一次）。拉成功一次就记 10 分钟，切分类 / 回页面不必再赌网络。</para>
    /// </summary>
    private static readonly Dictionary<string, (DateTime At, List<LoaderVersionInfo> List)> AllCache = new();
    private static readonly object CacheGate = new();
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);

    public static string Display(string id) => id switch
    {
        Forge => "Forge",
        NeoForge => "NeoForge",
        Fabric => "Fabric",
        Quilt => "Quilt",
        OptiFine => "OptiFine",
        Cleanroom => "Cleanroom",
        LiteLoader => "LiteLoader",
        LabyMod => "LabyMod",
        _ => id,
    };

    /// <summary>该加载器是否需要先选一个 Minecraft 版本（通用安装器 / 单一底座版本的不需要）。</summary>
    public static bool NeedsGameVersion(string id) => id switch
    {
        LiteLoader => false,
        LabyMod => false,
        // Cleanroom 是 1.12.2 的 Forge 分支，只有一条底座线，选 MC 版本反而误导
        Cleanroom => false,
        _ => true,
    };

    /// <summary>该加载器是否有可导出的安装器 jar（false = 只能给官网链接）。</summary>
    // LiteLoader 现在走 BMCLAPI 镜像拿 jar（官网停更但镜像有），只有 LabyMod 没有安装器
    public static bool HasInstallerJar(string id) => id != LabyMod;

    /// <summary>页面上给用户看的一句话说明，讲清楚「导出的是什么、怎么用」。</summary>
    public static string Hint(string id) => id switch
    {
        Forge => "导出 Forge 官方安装器 jar。双击或在命令行执行 java -jar 后，图形界面会让你选安装到哪个 .minecraft 目录。",
        NeoForge => "导出 NeoForge 官方安装器 jar。用法同 Forge：java -jar 后按图形界面指引安装。",
        Fabric => "Fabric 的安装器与 MC 版本无关（一个 jar 装所有版本）。导出后执行 java -jar fabric-installer.jar，" +
                  "在界面里选 Minecraft 版本和加载器版本即可。",
        Quilt => "导出 Quilt 通用安装器 jar。用法同 Fabric：java -jar 后按图形界面选择版本。",
        OptiFine => "导出 OptiFine 安装器 jar。执行 java -jar OptiFine_xxx.jar 后点 Install 即可；" +
                    "如需与 Forge 共存，请先在目标目录装好对应 Forge 版本再运行。",
        Cleanroom => "导出 Cleanroom 安装器 jar（1.12.2 的 Forge 分支，自带 Mixin/性能改进）。" +
                     "官方推荐配合 MultiMC/Prism 使用；本启动器侧还需额外装 Forge 1.12.2 作为底座。",
        LiteLoader => "LiteLoader 已停止维护（最后支持到 1.12.2），官方不再提供可脚本化的安装器。这里只提供官网入口。",
        LabyMod => "LabyMod 现在改为自家独立启动器（Laby Launcher），不提供可导出的安装器 jar。这里只提供官网入口。",
        _ => "",
    };

    /// <summary>官网 / 下载页地址（LiteLoader、LabyMod 的唯一动作）。</summary>
    public static string? Website(string id) => id switch
    {
        LiteLoader => "https://www.liteloader.com/download",
        LabyMod => "https://www.labymod.net/en/download",
        Forge => "https://files.minecraftforge.net/",
        NeoForge => "https://neoforged.net/",
        Fabric => "https://fabricmc.net/use/installer/",
        Quilt => "https://quiltmc.org/en/install/",
        OptiFine => "https://optifine.net/downloads",
        Cleanroom => "https://github.com/CleanroomMC/Cleanroom/releases",
        _ => null,
    };

    /// <summary>
    /// 列出某加载器在指定 MC 版本下可用的版本（新→旧）。
    /// <paramref name="gameVersion"/> 为空 → 直接给「全部版本」目录（见 <see cref="ListAllAsync"/>）。
    /// 网络失败抛 IOException，调用方直接把 Message 展示给用户。
    /// </summary>
    public static async Task<List<LoaderVersionInfo>> ListAsync(
        string loaderId, string gameVersion, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(gameVersion)) return await ListAllAsync(loaderId, ct).ConfigureAwait(false);

        return loaderId switch
        {
            Forge => await ListForgeAsync(gameVersion, ct).ConfigureAwait(false),
            NeoForge => await ListNeoForgeAsync(gameVersion, ct).ConfigureAwait(false),
            Fabric => await ListFabricAsync(gameVersion, ct).ConfigureAwait(false),
            Quilt => await ListQuiltAsync(gameVersion, ct).ConfigureAwait(false),
            OptiFine => await ListOptiFineAsync(gameVersion, ct).ConfigureAwait(false),
            Cleanroom => await ListCleanroomAsync(ct).ConfigureAwait(false),
            LiteLoader => await ListLiteLoaderAsync(gameVersion, ct).ConfigureAwait(false),
            LabyMod => new List<LoaderVersionInfo>(),
            _ => throw new ArgumentException("未知加载器: " + loaderId),
        };
    }

    /// <summary>
    /// 列某加载器的**全部**版本（不限 MC 版本），每条都带 <see cref="LoaderVersionInfo.McRange"/>。
    /// <para>资源下载页「导出加载器」默认走这条：用户不用先挑 MC 版本，
    /// 列表里直接就能看到「加载器版本 (适配的 MC 版本)」。</para>
    /// </summary>
    public static async Task<List<LoaderVersionInfo>> ListAllAsync(string loaderId, CancellationToken ct = default)
    {
        lock (CacheGate)
        {
            if (AllCache.TryGetValue(loaderId, out var hit) && DateTime.UtcNow - hit.At < CacheTtl)
                return hit.List;
        }

        // 磁盘缓存（6 小时内直接用）：BMCLAPI 的 maven 反代是「302 到签名直链」的实现，
        // 实测同一地址五次里能挂两三次（25s 超时或 TLS 握手失败）。
        // NeoForge 官方 maven 又被 DNS 污染，所以「拉成功一次就落盘」是让列表稳定的关键。
        var disk = ReadDiskCache(loaderId);
        if (disk is { } cached && DateTime.UtcNow - cached.At < DiskTtl)
        {
            lock (CacheGate) AllCache[loaderId] = (DateTime.UtcNow, cached.List);
            return cached.List;
        }

        List<LoaderVersionInfo> list;
        try
        {
            list = await FetchAllAsync(loaderId, ct).ConfigureAwait(false);
        }
        catch
        {
            // 网络挂了但有旧缓存 → 宁可用旧数据，也别让整个页面报错
            if (disk is { } stale)
            {
                lock (CacheGate) AllCache[loaderId] = (DateTime.UtcNow, stale.List);
                return stale.List;
            }
            throw;
        }

        lock (CacheGate) AllCache[loaderId] = (DateTime.UtcNow, list);
        WriteDiskCache(loaderId, list);
        return list;
    }

    /// <summary>「刷新」按钮用：连磁盘缓存一起丢掉，下一次请求真的走网络。</summary>
    public static void ClearCache()
    {
        lock (CacheGate) AllCache.Clear();
        try
        {
            if (Directory.Exists(CacheDir))
            {
                foreach (var file in Directory.GetFiles(CacheDir, "*.json")) File.Delete(file);
            }
        }
        catch
        {
            // 删不掉就让它继续用旧缓存，不影响主流程
        }
    }

    private static readonly TimeSpan DiskTtl = TimeSpan.FromHours(6);

    private static string CacheDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AMCL", "cache", "loaders");

    private static string CacheFile(string loaderId) => Path.Combine(CacheDir, loaderId + ".json");

    private sealed record DiskEntry(DateTime At, List<LoaderVersionInfo> List);

    private static DiskEntry? ReadDiskCache(string loaderId)
    {
        try
        {
            var path = CacheFile(loaderId);
            if (!File.Exists(path)) return null;
            var list = JsonSerializer.Deserialize<List<LoaderVersionInfo>>(File.ReadAllText(path));
            if (list == null || list.Count == 0) return null;
            return new DiskEntry(File.GetLastWriteTimeUtc(path), list);
        }
        catch
        {
            return null;   // 缓存坏了就当没有
        }
    }

    private static void WriteDiskCache(string loaderId, List<LoaderVersionInfo> list)
    {
        try
        {
            Directory.CreateDirectory(CacheDir);
            File.WriteAllText(CacheFile(loaderId), JsonSerializer.Serialize(list));
        }
        catch
        {
            // 写不进去不影响主流程
        }
    }

    private static async Task<List<LoaderVersionInfo>> FetchAllAsync(string loaderId, CancellationToken ct)
    {
        return loaderId switch
        {
            Forge => await ForgeAllAsync(ct).ConfigureAwait(false),
            NeoForge => await NeoForgeAllAsync(ct).ConfigureAwait(false),
            Fabric => await FabricAllAsync(ct).ConfigureAwait(false),
            Quilt => await QuiltAllAsync(ct).ConfigureAwait(false),
            OptiFine => await OptiFineAllAsync(ct).ConfigureAwait(false),
            Cleanroom => await ListCleanroomAsync(ct).ConfigureAwait(false),
            LiteLoader => await LiteLoaderAllAsync(ct).ConfigureAwait(false),
            LabyMod => new List<LoaderVersionInfo>(),
            _ => throw new ArgumentException("未知加载器: " + loaderId),
        };
    }

    /// <summary>
    /// LiteLoader：官网（dl.liteloader.com）早就停更，BMCLAPI 有镜像（哥哥 2026-12-13 提供的文档）。
    /// <para><c>/liteloader/list</c> 列出全部条目（16 个 MC 版本，RELEASE/SNAPSHOT 各半）；
    /// jar 直拼 BMCLAPI 文档给的规则：</para>
    /// <para>RELEASE → <c>/maven/com/mumfrey/liteloader/{mcversion}/liteloader-{version}.jar</c>
    /// SNAPSHOT → <c>/maven/com/mumfrey/liteloader/{version}/liteloader-{version}.jar</c></para>
    /// </summary>
    private static async Task<List<LoaderVersionInfo>> LiteLoaderAllAsync(CancellationToken ct)
    {
        var json = await MetaHttp.GetStringAsync($"{BmclApi}/liteloader/list", ct).ConfigureAwait(false);
        var arr = JsonNode.Parse(json) as JsonArray
                  ?? throw new IOException("LiteLoader 镜像列表解析失败");

        var list = new List<LoaderVersionInfo>();
        foreach (var item in arr)
        {
            var mc = item.Str("mcversion");
            var version = item.StrAt("build.version");
            var stream = item.StrAt("build.stream") ?? "RELEASE";
            if (string.IsNullOrEmpty(mc) || string.IsNullOrEmpty(version)) continue;

            var folder = stream == "SNAPSHOT" ? version : mc;
            var url = $"{BmclApi}/maven/com/mumfrey/liteloader/{folder}/liteloader-{version}.jar";
            var pre = stream != "RELEASE";
            list.Add(new LoaderVersionInfo(
                version, mc, pre ? "SNAPSHOT" : null, pre,
                url, $"liteloader-{version}.jar", mc));
        }

        // 按 MC 版本从新到旧
        return list
            .OrderByDescending(x => x.McRange, VersionComparer.Instance)
            .ToList();
    }

    /// <summary>按 MC 版本筛 LiteLoader（全量列表很短，直接筛）。</summary>
    private static async Task<List<LoaderVersionInfo>> ListLiteLoaderAsync(
        string gameVersion, CancellationToken ct)
        => (await LiteLoaderAllAsync(ct).ConfigureAwait(false))
            .Where(x => string.Equals(x.McRange, gameVersion, StringComparison.OrdinalIgnoreCase))
            .ToList();

    /// <summary>MC 版本号比较（1.21.11 > 1.21.9 > 1.7.10）；解析不了的不参与排序。</summary>
    private sealed class VersionComparer : IComparer<string>
    {
        public static readonly VersionComparer Instance = new();
        public int Compare(string? a, string? b) => Score(b).CompareTo(Score(a));
        private static long Score(string? v)
        {
            if (string.IsNullOrEmpty(v)) return 0;
            long score = 0;
            foreach (var part in v.Split('.', '-', '_'))
                if (int.TryParse(part, out var n)) score = score * 1000 + n;
            return score;
        }
    }

    // ---------- 全量目录（不限 MC 版本） ----------

    /// <summary>
    /// Forge：maven-metadata.xml 里每个版本串自带 MC 版本（<c>1.20.1-47.4.28</c>、
    /// 旧版 <c>1.7.10-10.13.4.1614-1.7.10</c>），一次请求就拿到全部 5000+ 条。
    /// </summary>
    private static async Task<List<LoaderVersionInfo>> ForgeAllAsync(CancellationToken ct)
    {
        var xml = await FirstOkAsync(ForgeMetaSources, "Forge 版本源（maven.minecraftforge.net）连接失败", ct)
            .ConfigureAwait(false);

        var list = new List<LoaderVersionInfo>();
        foreach (var full in ParseMavenVersions(xml))
        {
            // 前缀 = MC 版本。1.5.2 之前的 Forge 只有 universal zip，没有 installer jar，列出来点了必失败
            var mc = BeforeFirstDash(full);
            if (mc == null || VersionCompare.Compare(mc, "1.5.2") < 0) continue;

            list.Add(new LoaderVersionInfo(
                full, null, null, false,
                $"{ForgeMaven}{full}/forge-{full}-installer.jar",
                $"forge-{full}-installer.jar",
                mc));
        }
        SortByMcThenVersion(list);
        return list;
    }

    /// <summary>
    /// NeoForge：版本号本身编码了 MC 版本（<c>21.4.10</c> → 1.21.4，<c>20.2.x</c> → 1.20.2，
    /// <c>47.1.x</c> 是 1.20.1 的历史特例），所以不需要逐个 MC 版本去问。
    /// </summary>
    private static async Task<List<LoaderVersionInfo>> NeoForgeAllAsync(CancellationToken ct)
    {
        var list = new List<LoaderVersionInfo>();
        Exception? last = null;

        // 新坐标（1.20.2+）：版本号自己编码 MC 版本
        try
        {
            var xml = await FirstOkAsync(NeoForgeMetaSources,
                "NeoForge 版本源连接失败（官方 maven 与 BMCLAPI 镜像都没通）——" +
                "请检查网络或挂上代理后重试", ct, attempts: 4).ConfigureAwait(false);

            foreach (var version in ParseMavenVersions(xml))
            {
                var mc = McOfNeoForgeVersion(version);
                if (mc == null) continue;

                var pre = version.Contains("beta", StringComparison.OrdinalIgnoreCase);
                list.Add(new LoaderVersionInfo(
                    version, null, pre ? "预览版" : null, pre,
                    $"{NeoForgeMaven}{version}/neoforge-{version}-installer.jar",
                    $"neoforge-{version}-installer.jar",
                    mc));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            last = ex;
        }

        // 旧坐标（1.20.1）：版本串自带 MC 前缀，直接按前缀取
        try
        {
            var xml = await FirstOkAsync(NeoForgeLegacyMetaSources,
                "NeoForge（1.20.1 旧坐标）版本源连接失败", ct).ConfigureAwait(false);

            foreach (var version in ParseMavenVersions(xml))
            {
                // 旧坐标里绝大多数是 1.20.1-47.1.106，但也混着不带 MC 前缀的裸 build 号（47.1.82），
                // 那类没法反推 MC 版本，直接跳过
                var mc = BeforeFirstDash(version);
                if (mc == null || mc == version || !mc.StartsWith("1.", StringComparison.Ordinal)) continue;

                list.Add(new LoaderVersionInfo(
                    version, null, "1.20.1 专线", false,
                    $"{NeoForgeLegacyMaven}{version}/forge-{version}-installer.jar",
                    $"forge-{version}-installer.jar",
                    mc));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            last ??= ex;
        }

        if (list.Count == 0)
        {
            throw new IOException(
                "NeoForge 版本源连接失败（官方 maven.neoforged.net 与 BMCLAPI 镜像都没通）——" +
                "该域名在国内常被 DNS 污染，请挂代理 / WARP 后重试", last);
        }

        SortByMcThenVersion(list);
        return list;
    }

    /// <summary>
    /// Fabric：一个 loader 版本对所有 MC 版本通用，所以范围就是「全版本」。
    /// <para>⚠️ <b>Fabric 的 stable 标记不可信</b>（2026-12-13 哥哥实测「只剩 0.20.1 了?」）：
    /// /loader 返回 255 个版本里只有 0.20.1 标了 stable——社区早就弃用这个标志，
    /// 后续版本全是 stable:false。所以<b>全部列出</b>，按版本名模式识别预览
    /// （-beta/-pre/-alpha），推荐标记给最新的正式版。</para>
    /// </summary>

    /// <summary>
    /// Fabric meta 请求：官方直连失败（国内偶发连不上 meta.fabricmc.net）自动换 BMCLAPI 的
    /// <c>/fabric-meta</c> 镜像（BMCLAPI 文档给的映射）。302 签名直链不稳时这条路径是救命的。
    /// </summary>
    private static async Task<string> FabricGetAsync(string path, CancellationToken ct)
    {
        try
        {
            return await MetaHttp.GetStringAsync($"{FabricMeta}{path}", ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Helpers.DebugLog.Write($"Fabric meta 直连失败，走 BMCLAPI 镜像: {path}（{ex.Message}）");
            return await MetaHttp.GetStringAsync($"{BmclApi}/fabric-meta{path}", ct).ConfigureAwait(false);
        }
    }

        private static async Task<List<LoaderVersionInfo>> FabricAllAsync(CancellationToken ct)
    {
        var json = await FabricGetAsync("/loader", ct).ConfigureAwait(false);
        var arr = JsonNode.Parse(json) as JsonArray
                  ?? throw new IOException("Fabric 加载器列表解析失败");

        var (installerUrl, installerVer) = await FabricInstallerAsync(ct).ConfigureAwait(false);

        var list = new List<LoaderVersionInfo>();
        var recommendedMarked = false;
        foreach (var item in arr)
        {
            // ⚠️ 两种返回结构：/loader/{mc} 是 {loader:{version,stable}}，
            // 不限版本的 /loader 是扁平的 {version,stable} —— 只认前者会得到空列表
            var version = item.StrAt("loader.version") ?? item.Str("version");
            if (string.IsNullOrEmpty(version)) continue;
            var prerelease = ModLoaderClient.IsPrerelease(version);
            string? label;
            if (prerelease) label = "预览版";
            else if (!recommendedMarked)
            {
                label = "推荐版本";
                recommendedMarked = true;
            }
            else label = null;
            list.Add(new LoaderVersionInfo(
                version, null, label, prerelease,
                installerUrl, $"fabric-installer-{installerVer}.jar", "全版本"));
        }

        return list;
    }

    /// <summary>
    /// Quilt：同 Fabric，一个 loader 版本通吃，范围记「全版本」。
    /// <para>⚠️ Quilt meta 的 stable 标记同样不可信（310 个版本里 0 个 stable），
    /// 处理方式和 Fabric 一致：全部列出，按版本名识别预览，推荐标记给最新正式版。</para>
    /// </summary>
    private static async Task<List<LoaderVersionInfo>> QuiltAllAsync(CancellationToken ct)
    {
        var json = await MetaHttp.GetStringAsync($"{QuiltMeta}/loader", ct).ConfigureAwait(false);
        var arr = JsonNode.Parse(json) as JsonArray
                  ?? throw new IOException("Quilt 加载器列表解析失败");

        var list = new List<LoaderVersionInfo>();
        var recommendedMarked = false;
        foreach (var item in arr)
        {
            var version = item.StrAt("loader.version") ?? item.Str("version");
            if (string.IsNullOrEmpty(version)) continue;
            var pre = ModLoaderClient.IsPrerelease(version);
            string? label;
            if (pre) label = "预览版";
            else if (!recommendedMarked)
            {
                label = "推荐版本";
                recommendedMarked = true;
            }
            else label = null;
            list.Add(new LoaderVersionInfo(
                version, null, label, pre,
                QuiltInstallerLatest, "quilt-installer.jar", "全版本"));
        }

        return list;
    }

    /// <summary>OptiFine：BMCLAPI 的 versionlist 一次给全部 MC 版本的所有补丁。</summary>
    private static async Task<List<LoaderVersionInfo>> OptiFineAllAsync(CancellationToken ct)
    {
        var json = await MetaHttp.GetStringAsync($"{BmclApi}/optifine/versionlist", ct).ConfigureAwait(false);
        var arr = JsonNode.Parse(json) as JsonArray
                  ?? throw new IOException("OptiFine 版本列表解析失败");

        var list = new List<LoaderVersionInfo>();
        foreach (var item in arr)
        {
            var mc = item.Str("mcversion");
            var type = item.Str("type");
            var patch = item.Str("patch");
            var fileName = item.Str("filename");
            if (string.IsNullOrEmpty(mc) || string.IsNullOrEmpty(type) || string.IsNullOrEmpty(patch)) continue;

            var display = $"{type}_{patch}";
            var isPre = display.Contains("pre", StringComparison.OrdinalIgnoreCase)
                        || (fileName?.StartsWith("preview_", StringComparison.OrdinalIgnoreCase) ?? false);
            var forgeHint = item.Str("forge");

            list.Add(new LoaderVersionInfo(
                display, null,
                string.IsNullOrEmpty(forgeHint) || forgeHint.Contains("N/A")
                    ? (isPre ? "预览版" : null)
                    : $"需 {forgeHint}",
                isPre,
                $"{BmclApi}/optifine/{mc}/{type}/{patch}",
                fileName ?? $"OptiFine_{mc}_{display}.jar",
                mc));
        }
        SortByMcThenVersion(list);
        return list;
    }

    /// <summary>按顺序试多个源，返回第一个拿到的文本；全失败抛带说明的 IOException。</summary>
    private static async Task<string> FirstOkAsync(
        string[] urls, string failMessage, CancellationToken ct, int attempts = 3)
    {
        Exception? last = null;
        foreach (var url in urls)
        {
            try
            {
                return await MetaHttp.GetStringAsync(url, ct, attempts).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
            }
        }
        throw new IOException(failMessage, last);
    }

    /// <summary>
    /// NeoForge 版本号 → MC 版本。
    /// <list type="bullet">
    /// <item><c>21.4.10</c> → 1.21.4；<c>21.0.5</c> → 1.21；<c>20.2.30</c> → 1.20.2（老「1.x」版本号）</item>
    /// <item><c>26.4.0.19-beta</c> → 26.4；<c>26.1.2.x</c> → 26.1.2（MC 从 26.1 起改用 年.月 版本号，
    /// NeoForge 跟着变成四段，第三段是 MC 的补丁号、补丁为 0 时省略）</item>
    /// <item><c>47.1.106</c> → 1.20.1（当年沿用 Forge 编号的历史特例）</item>
    /// </list>
    /// </summary>
    internal static string? McOfNeoForgeVersion(string version)
    {
        var core = version;
        var dash = core.IndexOf('-');
        if (dash > 0) core = core[..dash];

        var parts = core.Split('.');
        if (parts.Length < 2) return null;
        if (!int.TryParse(parts[0], out var major) || !int.TryParse(parts[1], out var minor)) return null;

        if (major >= 47) return "1.20.1";          // 47.1.x 是 1.20.1 的专线
        if (major >= 26)                            // MC 26.x：年.月（.补丁）
        {
            var mc = $"{major}.{minor}";
            if (parts.Length >= 3 && int.TryParse(parts[2], out var patch) && patch != 0) mc += "." + patch;
            return mc;
        }
        if (major < 20) return null;                // 20 之前没有 NeoForge（那时还在 Forge 分支里）
        return minor == 0 ? $"1.{major}" : $"1.{major}.{minor}";
    }

    private static string? BeforeFirstDash(string s)
    {
        var i = s.IndexOf('-');
        var head = i > 0 ? s[..i] : s;
        // 必须像 1.20.1 这种，过滤掉 maven 里混着的非版本条目
        return head.Length >= 3 && head.Contains('.') && char.IsDigit(head[0]) ? head : null;
    }

    private static string McKey(LoaderVersionInfo info) => info.McRange ?? "";

    /// <summary>
    /// 只保留「最新正式版 + 排在它前面的预览版」这一截（入参必须已经是新→旧）。
    /// <para>Fabric / Quilt 的 meta 里一个 MC 版本能列出两百多条 loader build，全塞进列表就是
    /// 一屏「预览」标签（用户反馈「Fabric 这个预览列了一堆」）。但只留正式版又会把刚发的预览藏掉，
    /// 所以截到第一个正式版为止，通常 1~7 条。</para>
    /// </summary>
    private static List<LoaderVersionInfo> CutAfterFirstRelease(List<LoaderVersionInfo> newestFirst)
    {
        // meta 的排列是「发布顺序」，不一定是版本号顺序（Quilt 的 beta 就出现过乱序），
        // 先按版本号排好再截，列表才对得上眼
        newestFirst.Sort((a, b) => VersionCompare.Compare(b.Version, a.Version));
        var cut = newestFirst.FindIndex(v => !v.IsPreview);
        return cut < 0 ? newestFirst : newestFirst.Take(cut + 1).ToList();
    }

    /// <summary>先按适配的 MC 版本从新到旧，同一 MC 版本内再按加载器版本从新到旧。</summary>
    private static void SortByMcThenVersion(List<LoaderVersionInfo> list) =>
        list.Sort((a, b) =>
        {
            var byMc = VersionCompare.Compare(McKey(b), McKey(a));
            return byMc != 0 ? byMc : VersionCompare.Compare(b.Version, a.Version);
        });

    // ---------- Forge ----------

    private static async Task<List<LoaderVersionInfo>> ListForgeAsync(string gameVersion, CancellationToken ct)
    {
        var json = await MetaHttp.GetStringAsync($"{BmclApi}/forge/minecraft/{gameVersion}", ct)
            .ConfigureAwait(false);
        var arr = JsonNode.Parse(json) as JsonArray
                  ?? throw new IOException($"Forge 版本列表解析失败（{gameVersion}）");

        var list = new List<(long Build, LoaderVersionInfo Info)>();
        foreach (var node in arr)
        {
            var build = node.Str("version");
            if (string.IsNullOrEmpty(build)) continue;

            // 现代版本串是纯 build（47.4.28），旧版自带 MC 前缀（10.13.4.1614-1.7.10）
            var full = build.Contains('-') ? build : $"{gameVersion}-{build}";
            var modified = node.Str("modified");
            var note = FormatDate(modified);

            list.Add((node.Long("build"), new LoaderVersionInfo(
                full,
                build,
                note,
                false,
                $"{ForgeMaven}{full}/forge-{full}-installer.jar",
                $"forge-{full}-installer.jar",
                gameVersion)));
        }

        return list
            .OrderByDescending(x => x.Build)
            .Select(x => x.Info)
            .ToList();
    }

    // ---------- NeoForge ----------

    private static async Task<List<LoaderVersionInfo>> ListNeoForgeAsync(string gameVersion, CancellationToken ct)
    {
        // 直接复用全量目录再按 MC 版本过滤：官方 maven 只有一个 maven-metadata.xml，
        // 没有「按 MC 列版本」的接口（老代码打的是 /api/maven/versions 那个 JSON，国内拉不到）
        var all = await NeoForgeAllAsync(ct).ConfigureAwait(false);
        return all.Where(v => v.McRange == gameVersion).ToList();
    }

    /// <summary>
    /// NeoForge 版本前缀：1.21.4 → "21.4."，1.21 → "21.0."。
    /// ⚠️ 1.20.1 是历史特例——NeoForge 当年沿用 Forge 的 47.1.x 编号，不是 20.1.x。
    /// </summary>
    internal static string NeoForgePrefix(string gameVersion)
    {
        if (gameVersion.Trim() == "1.20.1") return "47.1.";
        return ForgeClient.NeoForgePrefix(gameVersion);
    }

    // ---------- Fabric ----------

    private static async Task<List<LoaderVersionInfo>> ListFabricAsync(string gameVersion, CancellationToken ct)
    {
        var loaderJson = await FabricGetAsync($"/loader/{gameVersion}", ct)
            .ConfigureAwait(false);
        var loaderArr = JsonNode.Parse(loaderJson) as JsonArray
                        ?? throw new IOException($"Fabric 加载器列表解析失败（{gameVersion}）");

        var (installerUrl, installerVer) = await FabricInstallerAsync(ct).ConfigureAwait(false);

        var list = new List<LoaderVersionInfo>();
        foreach (var item in loaderArr)
        {
            var version = item.StrAt("loader.version");
            if (string.IsNullOrEmpty(version)) continue;
            var recommended = item.At("loader")?.Bool("stable") ?? false;
            var prerelease = ModLoaderClient.IsPrerelease(version);
            list.Add(new LoaderVersionInfo(
                version,
                null,
                recommended ? "推荐版本" : (prerelease ? "预览版" : null),
                prerelease,
                installerUrl,
                $"fabric-installer-{installerVer}.jar",
                gameVersion));
        }

        return CutAfterFirstRelease(list);
    }

    /// <summary>Fabric 通用安装器：取最新稳定版的直链。</summary>
    private static async Task<(string Url, string Version)> FabricInstallerAsync(CancellationToken ct)
    {
        var json = await FabricGetAsync("/installer", ct).ConfigureAwait(false);
        var arr = JsonNode.Parse(json) as JsonArray
                  ?? throw new IOException("Fabric 安装器版本表解析失败");

        string? url = null, ver = null;
        foreach (var item in arr)
        {
            var stable = item.Bool("stable");
            var u = item.Str("url");
            if (string.IsNullOrEmpty(u)) continue;
            if (!stable) continue;
            url = u;
            ver = item.Str("version");
            break; // 列表本身按新→旧排列
        }
        if (url == null) throw new IOException("Fabric 没有可用的稳定版安装器");
        return (url, ver ?? "latest");
    }

    // ---------- Quilt ----------

    private static async Task<List<LoaderVersionInfo>> ListQuiltAsync(string gameVersion, CancellationToken ct)
    {
        var json = await MetaHttp.GetStringAsync($"{QuiltMeta}/loader/{gameVersion}", ct).ConfigureAwait(false);
        var arr = JsonNode.Parse(json) as JsonArray
                  ?? throw new IOException($"Quilt 加载器列表解析失败（{gameVersion}）");

        var list = new List<LoaderVersionInfo>();
        foreach (var item in arr)
        {
            var version = item.StrAt("loader.version");
            if (string.IsNullOrEmpty(version)) continue;
            var prerelease = ModLoaderClient.IsPrerelease(version);
            list.Add(new LoaderVersionInfo(
                version,
                null,
                prerelease ? "预览版" : null,
                prerelease,
                QuiltInstallerLatest,
                "quilt-installer.jar",
                gameVersion));
        }

        return CutAfterFirstRelease(list);
    }

    // ---------- OptiFine ----------

    private static async Task<List<LoaderVersionInfo>> ListOptiFineAsync(string gameVersion, CancellationToken ct)
    {
        var json = await MetaHttp.GetStringAsync($"{BmclApi}/optifine/{gameVersion}", ct).ConfigureAwait(false);
        var arr = JsonNode.Parse(json) as JsonArray
                  ?? throw new IOException($"OptiFine 版本列表解析失败（{gameVersion}）");

        var list = new List<LoaderVersionInfo>();
        foreach (var item in arr)
        {
            var type = item.Str("type");       // HD_U / HD_U_J3
            var patch = item.Str("patch");     // I5 / pre4
            var fileName = item.Str("filename");
            if (string.IsNullOrEmpty(type) || string.IsNullOrEmpty(patch)) continue;

            var display = $"{type}_{patch}";
            var isPre = display.Contains("pre", StringComparison.OrdinalIgnoreCase)
                        || (fileName?.StartsWith("preview_", StringComparison.OrdinalIgnoreCase) ?? false);
            var forgeHint = item.Str("forge");

            list.Add(new LoaderVersionInfo(
                display,
                null,
                string.IsNullOrEmpty(forgeHint) || forgeHint.Contains("N/A")
                    ? (isPre ? "预览版" : null)
                    : $"需 {forgeHint}",
                isPre,
                $"{BmclApi}/optifine/{gameVersion}/{type}/{patch}",
                fileName ?? $"OptiFine_{gameVersion}_{display}.jar",
                gameVersion));
        }

        return list;
    }

    // ---------- Cleanroom（GitHub Releases） ----------

    private static readonly Regex XmlVersionRegex = new("<version>([^<]+)</version>", RegexOptions.Compiled);

    /// <summary>Atom 的 &lt;entry&gt; / &lt;title&gt;（release 标签）。</summary>
    private static readonly Regex AtomEntryRegex =
        new("<entry>([\\s\\S]*?)</entry>", RegexOptions.Compiled);
    private static readonly Regex TagRegex = new("<title>([^<]+)</title>", RegexOptions.Compiled);

    private const string CleanroomAtom = "https://github.com/CleanroomMC/Cleanroom/releases.atom";
    private const string CleanroomDownloadRoot =
        "https://github.com/CleanroomMC/Cleanroom/releases/download/";

    /// <summary>
    /// Cleanroom 只发 jar、没有版本 API。
    /// <para>⚠️ 不能只靠 api.github.com：未登录 60 次/小时，超了直接 403（这句
    /// 「rate limit exceeded」以前会原样弹给用户，看着就是「CR 无法连接」）。
    /// 改成先读 releases.atom（不限流、国内也通），失败才退回 API。</para>
    /// <para>资产命名实测各版本一致：<c>cleanroom-&lt;tag&gt;-installer.jar</c>，
    /// 因此从 tag 就能拼出直链，不用逐个 release 再查一次资产列表。</para>
    /// </summary>
    private static async Task<List<LoaderVersionInfo>> ListCleanroomAsync(CancellationToken ct)
    {
        try
        {
            var atom = await MetaHttp.GetStringAsync(CleanroomAtom, ct).ConfigureAwait(false);
            var list = new List<LoaderVersionInfo>();
            foreach (Match entry in AtomEntryRegex.Matches(atom))
            {
                var title = TagRegex.Match(entry.Groups[1].Value);
                if (!title.Success) continue;
                var tag = title.Groups[1].Value.Trim();
                if (tag.Length == 0 || tag.StartsWith("Release notes", StringComparison.Ordinal)) continue;

                var pre = tag.Contains("alpha", StringComparison.OrdinalIgnoreCase)
                          || tag.Contains("beta", StringComparison.OrdinalIgnoreCase)
                          || tag.Contains("pre", StringComparison.OrdinalIgnoreCase);
                list.Add(new LoaderVersionInfo(
                    tag, null, pre ? "预览版" : "稳定版", pre,
                    $"{CleanroomDownloadRoot}{tag}/cleanroom-{tag}-installer.jar",
                    $"cleanroom-{tag}-installer.jar",
                    "1.12.2"));
            }
            if (list.Count > 0) return list;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 落到下面的 GitHub API 兜底
        }

        return await ListCleanroomViaApiAsync(ct).ConfigureAwait(false);
    }

    private static async Task<List<LoaderVersionInfo>> ListCleanroomViaApiAsync(CancellationToken ct)
    {
        string json;
        try
        {
            json = await MetaHttp.GetStringAsync(CleanroomReleases, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var rateLimited = ex.ToString().Contains("rate limit", StringComparison.OrdinalIgnoreCase);
            throw new IOException(rateLimited
                ? "Cleanroom 版本源被 GitHub 限流（未登录的 API 每小时只有 60 次），" +
                  "等一会儿再试，或直接去 GitHub Releases 页面下载。"
                : "Cleanroom 版本源（GitHub Releases）连接失败，可能需要代理后重试。", ex);
        }

        var arr = JsonNode.Parse(json) as JsonArray
                  ?? throw new IOException("Cleanroom Releases 解析失败");

        var list = new List<LoaderVersionInfo>();
        foreach (var release in arr)
        {
            var tag = release.Str("tag_name");
            if (string.IsNullOrEmpty(tag)) continue;
            var pre = release.Bool("prerelease");

            foreach (var asset in release.Arr("assets"))
            {
                var name = asset.Str("name");
                var url = asset.Str("browser_download_url");
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url)) continue;
                if (!name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) continue;
                if (!name.Contains("installer", StringComparison.OrdinalIgnoreCase)) continue;

                list.Add(new LoaderVersionInfo(
                    tag,
                    null,
                    pre ? "预览版" : "稳定版",
                    pre,
                    url,
                    name,
                    "1.12.2"));   // Cleanroom 是 1.12.2 的 Forge 分支，只有这一条底座线
                break;
            }
        }

        return list;
    }

    /// <summary>Maven 的 maven-metadata.xml → version 列表（备用解析，Cleanroom maven 用得上）。</summary>
    internal static List<string> ParseMavenVersions(string xml) =>
        XmlVersionRegex.Matches(xml).Select(m => m.Groups[1].Value).ToList();

    private static string? FormatDate(string? iso)
    {
        if (string.IsNullOrEmpty(iso)) return null;
        return DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var dto)
            ? dto.ToLocalTime().ToString("yyyy-MM-dd")
            : null;
    }
}
