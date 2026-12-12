using System.Globalization;
using System.Text.Json.Nodes;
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
    string? FileName)
{
    /// <summary>能不能导出 jar（决定按钮可用性）。</summary>
    public bool CanExport => !string.IsNullOrEmpty(DownloadUrl);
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
    private const string QuiltInstallerLatest =
        "https://quiltmc.org/api/v1/download-latest-installer/java-universal";
    private const string CleanroomReleases =
        "https://api.github.com/repos/CleanroomMC/Cleanroom/releases?per_page=30";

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
    public static bool HasInstallerJar(string id) => id is not (LiteLoader or LabyMod);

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
    /// 网络失败抛 IOException，调用方直接把 Message 展示给用户。
    /// </summary>
    public static async Task<List<LoaderVersionInfo>> ListAsync(
        string loaderId, string gameVersion, CancellationToken ct = default)
    {
        return loaderId switch
        {
            Forge => await ListForgeAsync(gameVersion, ct).ConfigureAwait(false),
            NeoForge => await ListNeoForgeAsync(gameVersion, ct).ConfigureAwait(false),
            Fabric => await ListFabricAsync(gameVersion, ct).ConfigureAwait(false),
            Quilt => await ListQuiltAsync(gameVersion, ct).ConfigureAwait(false),
            OptiFine => await ListOptiFineAsync(gameVersion, ct).ConfigureAwait(false),
            Cleanroom => await ListCleanroomAsync(ct).ConfigureAwait(false),
            LiteLoader => new List<LoaderVersionInfo>(),
            LabyMod => new List<LoaderVersionInfo>(),
            _ => throw new ArgumentException("未知加载器: " + loaderId),
        };
    }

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
                $"forge-{full}-installer.jar")));
        }

        return list
            .OrderByDescending(x => x.Build)
            .Select(x => x.Info)
            .ToList();
    }

    // ---------- NeoForge ----------

    private static async Task<List<LoaderVersionInfo>> ListNeoForgeAsync(string gameVersion, CancellationToken ct)
    {
        string json;
        try
        {
            json = await MetaHttp.GetStringAsync(ForgeClient.NeoForgeMetaUrl, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new IOException(
                "NeoForge 版本源（maven.neoforged.net）连接失败——该域名在国内可能被 DNS 污染，" +
                "需要代理 / WARP 才能列版本。", ex);
        }

        var versions = (JsonNode.Parse(json) as JsonObject)?.At("versioning.versions") as JsonArray;
        if (versions == null) throw new IOException("NeoForge 版本列表解析失败");

        var prefix = NeoForgePrefix(gameVersion);
        var list = new List<LoaderVersionInfo>();
        foreach (var v in versions)
        {
            if (v is not JsonValue jv || !jv.TryGetValue(out string? version)) continue;
            if (string.IsNullOrEmpty(version)) continue;
            if (!version.StartsWith(prefix, StringComparison.Ordinal)) continue;

            list.Add(new LoaderVersionInfo(
                version,
                null,
                null,
                version.Contains("-beta", StringComparison.OrdinalIgnoreCase),
                $"{NeoForgeMaven}{version}/neoforge-{version}-installer.jar",
                $"neoforge-{version}-installer.jar"));
        }

        list.Sort((a, b) => VersionCompare.Compare(b.Version, a.Version));
        return list;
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
        var loaderJson = await MetaHttp.GetStringAsync($"{FabricMeta}/loader/{gameVersion}", ct)
            .ConfigureAwait(false);
        var loaderArr = JsonNode.Parse(loaderJson) as JsonArray
                        ?? throw new IOException($"Fabric 加载器列表解析失败（{gameVersion}）");

        var (installerUrl, installerVer) = await FabricInstallerAsync(ct).ConfigureAwait(false);

        var list = new List<LoaderVersionInfo>();
        foreach (var item in loaderArr)
        {
            var version = item.StrAt("loader.version");
            if (string.IsNullOrEmpty(version)) continue;
            var stable = item.At("loader")?.Bool("stable") ?? false;
            list.Add(new LoaderVersionInfo(
                version,
                null,
                stable ? "稳定版" : "预览版",
                !stable,
                installerUrl,
                $"fabric-installer-{installerVer}.jar"));
        }

        list.Sort((a, b) => VersionCompare.Compare(b.Version, a.Version));
        return list;
    }

    /// <summary>Fabric 通用安装器：取最新稳定版的直链。</summary>
    private static async Task<(string Url, string Version)> FabricInstallerAsync(CancellationToken ct)
    {
        var json = await MetaHttp.GetStringAsync($"{FabricMeta}/installer", ct).ConfigureAwait(false);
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
                prerelease ? "预览版" : "稳定版",
                prerelease,
                QuiltInstallerLatest,
                "quilt-installer.jar"));
        }

        list.Sort((a, b) => VersionCompare.Compare(b.Version, a.Version));
        return list;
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
                fileName ?? $"OptiFine_{gameVersion}_{display}.jar"));
        }

        return list;
    }

    // ---------- Cleanroom（GitHub Releases） ----------

    private static readonly Regex XmlVersionRegex = new("<version>([^<]+)</version>", RegexOptions.Compiled);

    private static async Task<List<LoaderVersionInfo>> ListCleanroomAsync(CancellationToken ct)
    {
        string json;
        try
        {
            json = await MetaHttp.GetStringAsync(CleanroomReleases, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new IOException("Cleanroom 版本源（GitHub Releases）连接失败，可能需要代理后重试。", ex);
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
                    name));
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
