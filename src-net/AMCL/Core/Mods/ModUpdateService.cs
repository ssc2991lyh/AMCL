using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AMCL.Core.Mods;

/// <summary>去哪个站查。</summary>
public enum ModStation
{
    Modrinth,
    CurseForge,
}

/// <summary>
/// 一个已装模组联网核对出来的信息：图标、当前版本、最新版本、能不能升。
/// <para>三种状态：<see cref="Matched"/> = false 就是站上没找到（图标和升级都没有）；
/// 找到但 <see cref="HasUpdate"/> = false 说明已是最新。</para>
/// </summary>
public sealed record ModUpdateInfo
{
    public required string LocalPath { get; init; }
    public required string LocalFileName { get; init; }

    public ModStation Station { get; init; }
    public string? ProjectId { get; init; }
    public string? ProjectTitle { get; init; }
    public string? IconUrl { get; init; }
    public string? CurrentVersion { get; init; }
    public string? LatestVersion { get; init; }
    public string? DownloadUrl { get; init; }
    public string? LatestFileName { get; init; }
    public bool HasUpdate { get; init; }

    /// <summary>给用户看的一句话说明（没找到 / 已最新 / 可升级 / 为什么不能升）。</summary>
    public string? Note { get; init; }

    public bool Matched => !string.IsNullOrEmpty(ProjectId);

    public bool CanUpdate => HasUpdate && !string.IsNullOrEmpty(DownloadUrl) && !string.IsNullOrEmpty(LatestFileName);

    /// <summary>
    /// 值不值得在列表里多显示一行：能升级，或者「有新版但被挡住了」（跨 MC 版本 / 换加载器 / 没直链）。
    /// 「已是最新」和「没找到」都不占地方——不然每行都多一行灰字，列表会变得很吵。
    /// </summary>
    public bool IsNoteworthy => CanUpdate
                                || (Matched && !HasUpdate && Note is { } n
                                    && n is not "已是最新" and not "按名字匹配到（不判断版本）");

    public string StationLabel => Station == ModStation.Modrinth ? "Modrinth" : "CurseForge";

    /// <summary>列表里那一行小字（可升级 = 「旧 → 新」，被挡住 = 一句原因）。</summary>
    public string ListNote => CanUpdate
        ? $"{CurrentVersion ?? "?"} → {LatestVersion ?? "?"}"
        : IsNoteworthy ? Note ?? "" : "";

    public string StateText
    {
        get
        {
            if (!Matched) return Note ?? "没在站上找到";
            if (CanUpdate) return $"{CurrentVersion ?? "?"} → {LatestVersion ?? "?"}";
            if (HasUpdate) return "有新版本但没有下载地址";
            return Note ?? "已是最新";
        }
    }
}

/// <summary>
/// 模组「联网找图标 + 查更新 + 一键替换」。
/// <para><b>Modrinth</b>：按 jar 的 SHA-1 精确匹配（先 <c>/version_files</c> 拿当前版本，
/// 再 <c>/version_files/update</c> 拿同加载器/同 MC 版本下的最新版本），再批量
/// <c>/projects?ids=[]</c> 取图标。hash 匹配不到的退回「按名字搜一次」——只用来补图标，
/// 不据此升级（名字搜出来的可能不是同一个项目）。</para>
/// <para><b>CurseForge</b>：只能按名字搜（官方 API 无 hash 查询），挑名字最像的那个，
/// 再用它的文件列表里「文件名不同 &amp;&amp; 日期更新」判可升级。需要用户自备 API Key。</para>
/// <para>升级只做一件事：下载新 jar → <b>旧 jar 移到回收站</b> → 新 jar 落到同目录。
/// 旧文件绝不直接删（换下来的版本玩家可能还想回退）。</para>
/// </summary>
public static class ModUpdateService
{
    private const string ModrinthBase = "https://api.modrinth.com/v2";

    /// <summary>一次最多核对多少个（防止有人扔 300 个模组时把接口打爆）。</summary>
    public const int MaxCheck = 120;

    // ==================== 计算 / 匹配 ====================

    /// <summary>jar 的 SHA-1（Modrinth 用它认文件）。</summary>
    public static string Sha1Of(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(SHA1.HashData(fs)).ToLowerInvariant();
    }

    /// <summary>名字归一化：只留字母数字并小写，用来做「名字像不像」的判断。</summary>
    internal static string Normalize(string? name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    /// <summary>
    /// 两个名字算不算同一个项目：
    /// 归一化后相等 → 有一个词完全相同（"JEI" vs "Just Enough Items (JEI)"）→
    /// 短名是长名子串且够长（≥4，避免 "abc" 乱配）。
    /// </summary>
    internal static bool NameMatches(string? local, string? remote)
    {
        var a = Normalize(local);
        var b = Normalize(remote);
        if (a.Length == 0 || b.Length == 0) return false;
        if (a == b) return true;

        // 词级别：把 "Just Enough Items (JEI)" 拆成 just/enough/items/jei
        var tokensA = Tokens(local);
        var tokensB = Tokens(remote);
        foreach (var t in tokensA)
        {
            if (t.Length < 2) continue;
            if (tokensB.Contains(t)) return true;
        }

        var shorter = a.Length <= b.Length ? a : b;
        var longer = a.Length <= b.Length ? b : a;
        return shorter.Length >= 4 && longer.Contains(shorter, StringComparison.Ordinal);
    }

    /// <summary>
    /// 从 jar 文件名里猜「搜索关键词」：砍掉前缀的 <c>[中文名]</c>、版本号和加载器后缀。
    /// <para>整合包常把文件改成 <c>[垃圾槽] trashslot-neoforge-1.21.1-21.1.11.jar</c> 这种样式，
    /// 带着中文括号去搜 Modrinth 一定搜不到——所以前缀方括号/圆括号组要先剥掉。</para>
    /// <para>betterlockon-2.0.8-neoforge → betterlockon；
    /// 1.21-damage_number-2.0.3 → damage_number；
    /// Re-Avaritia-neoforge-1.21.1-1.3.9.9-release → Re-Avaritia。</para>
    /// </summary>
    internal static string GuessQueryName(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(StripDisabled(fileName));

        // 1. 反复剥掉开头的 [..] / (..) / 【..】（最多剥 3 层，避免病态名字死循环）
        for (var i = 0; i < 3; i++)
        {
            var stripped = Regex.Replace(name, @"^\s*[\[\(【（][^\]\)】）]*[\]\)】）]\s*", "");
            if (stripped == name) break;
            name = stripped;
        }

        // 2. 前缀版本号（1.21-xxx / 1.20.1_xxx）
        name = Regex.Replace(name, @"^[\d.]*[-_ ]*", "");

        // 3. 从「-数字」处截断（betterlockon-2.0.8 → betterlockon）
        var m = Regex.Match(name, @"^(?<base>.+?)[-_ ](?:mc)?v?\d", RegexOptions.IgnoreCase);
        if (m.Success && m.Groups["base"].Value.Length >= 3) name = m.Groups["base"].Value;

        // 4. 去掉结尾的加载器/发布类型后缀
        name = Regex.Replace(name, @"[-_ ](neoforge|forge|fabric|quilt|mc|release|beta|alpha|full)$",
            "", RegexOptions.IgnoreCase);
        return name.Trim(' ', '-', '_', '.');
    }

    /// <summary>按非字母数字切词并小写（名字匹配的辅助）。</summary>
    internal static HashSet<string> Tokens(string? name)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(name)) return set;
        var sb = new StringBuilder();
        foreach (var c in name!)
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
                continue;
            }
            if (sb.Length > 0) set.Add(sb.ToString());
            sb.Clear();
        }
        if (sb.Length > 0) set.Add(sb.ToString());
        return set;
    }

    // ==================== Modrinth ====================

    /// <summary>
    /// Modrinth 批量核对。<paramref name="jars"/> 是 (文件路径, 搜索用名字)——名字只给兜底搜索用。
    /// <para><paramref name="checkUpdates"/> = false 时只补图标/项目信息，不查最新版本
    /// （资源包、光影包没有「加载器版本」这一说，只需要图）。</para>
    /// <para><paramref name="projectType"/> 决定兜底搜索的项目类型：mod / resourcepack / shader。</para>
    /// </summary>
    public static async Task<List<ModUpdateInfo>> CheckModrinthAsync(
        IReadOnlyList<(string Path, string Name)> jars, string? loader,
        IProgress<string>? progress = null, CancellationToken ct = default,
        bool checkUpdates = true, string projectType = "mod")
    {
        var result = new List<ModUpdateInfo>();
        var targets = jars.Take(MaxCheck).ToList();
        if (targets.Count == 0) return result;

        progress?.Report($"计算 {targets.Count} 个模组的指纹…");
        var hashes = new Dictionary<string, (string Path, string Name)>(StringComparer.OrdinalIgnoreCase);
        foreach (var jar in targets)
        {
            try
            {
                var sha1 = Sha1Of(jar.Path);
                hashes[sha1] = jar;
            }
            catch (Exception ex)
            {
                Helpers.DebugLog.Write(ex, "ModUpdateService.Sha1Of(" + jar.Path + ")");
                result.Add(new ModUpdateInfo
                {
                    LocalPath = jar.Path,
                    LocalFileName = Path.GetFileName(jar.Path),
                    Station = ModStation.Modrinth,
                    Note = "读不了文件（可能被占用）",
                });
            }
        }
        if (hashes.Count == 0) return result;

        var loaderId = (loader ?? "").ToLowerInvariant() is "fabric" or "forge" or "neoforge" or "quilt"
            ? loader!.ToLowerInvariant()
            : null;

        // 1. 当前版本：hash → version（含 project_id / version_number / game_versions / loaders）
        progress?.Report("向 Modrinth 核对文件指纹…");
        var current = new JsonObject();
        foreach (var chunk in Chunk(hashes.Keys.ToList(), 100))
        {
            var body = new JsonObject
            {
                ["hashes"] = new JsonArray(chunk.Select(h => (JsonNode)JsonValue.Create(h)!).ToArray()),
                ["algorithm"] = "sha1",
            };
            var resp = await PostAsync($"{ModrinthBase}/version_files", body.ToJsonString(), ct)
                .ConfigureAwait(false);
            if (resp is JsonObject o)
                foreach (var kv in o) current[kv.Key] = kv.Value?.DeepClone();
        }

        // 2. 最新版本（只补图标的调用跳过：资源包/光影没有加载器版本这一说）
        var latest = new JsonObject();
        if (checkUpdates && current.Count > 0)
        {
            progress?.Report("查询是否有新版本…");
            foreach (var chunk in Chunk(current.Select(kv => kv.Key).ToList(), 100))
            {
                var body = new JsonObject
                {
                    ["hashes"] = new JsonArray(chunk.Select(h => (JsonNode)JsonValue.Create(h)!).ToArray()),
                    ["algorithm"] = "sha1",
                };
                if (loaderId != null)
                    body["loaders"] = new JsonArray(JsonValue.Create(loaderId)!);
                var resp = await PostAsync($"{ModrinthBase}/version_files/update", body.ToJsonString(), ct)
                    .ConfigureAwait(false);
                if (resp is JsonObject o)
                    foreach (var kv in o) latest[kv.Key] = kv.Value?.DeepClone();
            }
        }

        // 3. 项目信息（图标 / 标题）
        progress?.Report("获取项目信息…");
        var projectIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in current)
        {
            var pid = kv.Value?.Str("project_id");
            if (!string.IsNullOrEmpty(pid)) projectIds.Add(pid);
        }
        var projects = new Dictionary<string, (string Title, string? Icon)>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in Chunk(projectIds.ToList(), 40))
        {
            var ids = "[" + string.Join(",", chunk.Select(id => "\"" + id + "\"")) + "]";
            try
            {
                var json = await GetAsync($"{ModrinthBase}/projects?ids={Uri.EscapeDataString(ids)}", ct)
                    .ConfigureAwait(false);
                if (JsonNode.Parse(json) is not JsonArray arr) continue;
                foreach (var p in arr)
                {
                    var id = p.Str("id");
                    if (string.IsNullOrEmpty(id)) continue;
                    projects[id] = (p.Str("title") ?? "", p.Str("icon_url"));
                }
            }
            catch (Exception ex)
            {
                Helpers.DebugLog.Write(ex, "ModUpdateService 取项目信息失败");
            }
        }

        // 4. 组装
        foreach (var (sha1, jar) in hashes)
        {
            var localName = Path.GetFileName(jar.Path);
            var cur = current[sha1] as JsonObject;
            if (cur == null)
            {
                result.Add(new ModUpdateInfo
                {
                    LocalPath = jar.Path,
                    LocalFileName = localName,
                    Station = ModStation.Modrinth,
                    Note = "Modrinth 上没有这个文件",
                });
                continue;
            }

            var pid = cur.Str("project_id") ?? "";
            var title = projects.TryGetValue(pid, out var info) && !string.IsNullOrWhiteSpace(info.Title)
                ? info.Title
                : cur.Str("name") ?? localName;
            var iconUrl = projects.TryGetValue(pid, out var inf2) ? inf2.Icon : null;

            if (!checkUpdates)
            {
                // 只补图标：不判断版本，也不要给出「已是最新」这种会误导的结论
                result.Add(new ModUpdateInfo
                {
                    LocalPath = jar.Path, LocalFileName = localName, Station = ModStation.Modrinth,
                    ProjectId = pid, ProjectTitle = title, IconUrl = iconUrl,
                    CurrentVersion = cur.Str("version_number") ?? cur.Str("name"),
                    Note = "只补图标（不判断版本）",
                });
                continue;
            }

            var info2 = await BuildModrinthUpdateAsync(
                jar.Path, localName, pid, title, iconUrl, cur, latest[sha1] as JsonObject, ct)
                .ConfigureAwait(false);
            result.Add(info2);
        }

        // 5. hash 没匹配上的，按名字搜一次只补图标（不据此升级）
        var unmatched = result.Where(r => !r.Matched && r.Note == "Modrinth 上没有这个文件").ToList();
        if (unmatched.Count > 0)
        {
            progress?.Report($"用名字给 {unmatched.Count} 个未匹配的条目补图标…");
            var nameByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in targets) nameByPath[t.Path] = t.Name;

            var done = 0;
            foreach (var miss in unmatched)
            {
                ct.ThrowIfCancellationRequested();
                done++;
                progress?.Report($"按名字匹配图标 {done}/{unmatched.Count}…");

                // 先用文件名猜的关键词（英文 mod id 命中率高），不行再用显示名（可能是中文）
                var query = GuessQueryName(miss.LocalFileName);
                var found = query.Length >= 2
                    ? await TrySearchModrinthByNameAsync(query, projectType, ct).ConfigureAwait(false)
                    : null;
                if (found == null && nameByPath.TryGetValue(miss.LocalPath, out var display)
                                  && !string.IsNullOrWhiteSpace(display)
                                  && Normalize(display) != Normalize(query))
                {
                    found = await TrySearchModrinthByNameAsync(display, projectType, ct).ConfigureAwait(false);
                }
                if (found == null) continue;
                var index = result.IndexOf(miss);
                if (index >= 0) result[index] = miss with
                {
                    ProjectId = found.Value.Id,
                    ProjectTitle = found.Value.Title,
                    IconUrl = found.Value.Icon,
                    CurrentVersion = null,
                    Note = "按名字匹配到（不判断版本）",
                };
            }
        }

        progress?.Report("核对完成");
        return result;
    }

    /// <summary>
    /// 按「当前文件声明的 MC 版本 + 加载器」筛出该项目最新的适配版本（新→旧取第一条）。
    /// 查不到返回空 JsonObject（调用方据此静默）。
    /// </summary>
    private static async Task<JsonObject> FetchCompatibleVersionAsync(
        string projectId, List<string> gameVersions, List<string> loaders, CancellationToken ct)
    {
        try
        {
            var q = new List<string>();
            if (gameVersions.Count > 0)
                q.Add("game_versions=" + Uri.EscapeDataString(
                    "[" + string.Join(",", gameVersions.Select(g => "\"" + g + "\"")) + "]"));
            if (loaders.Count > 0)
                q.Add("loaders=" + Uri.EscapeDataString(
                    "[" + string.Join(",", loaders.Select(l => "\"" + l + "\"")) + "]"));
            var url = $"{ModrinthBase}/project/{projectId}/version"
                      + (q.Count > 0 ? "?" + string.Join("&", q) : "");
            var json = await GetAsync(url, ct).ConfigureAwait(false);
            if (JsonNode.Parse(json) is JsonArray arr && arr.Count > 0 && arr[0] is JsonObject first)
                return first;
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "更新检查: 查适配版本失败 " + projectId);
        }
        return new JsonObject();
    }

    private static async Task<ModUpdateInfo> BuildModrinthUpdateAsync(
        string path, string localName, string projectId, string title, string? iconUrl,
        JsonObject cur, JsonObject? latest, CancellationToken ct)
    {
        var curId = cur.Str("id") ?? "";
        var curVer = cur.Str("version_number") ?? cur.Str("name");
        var curGames = Strings(cur, "game_versions");
        var curLoaders = Strings(cur, "loaders");

        if (latest == null)
            return new ModUpdateInfo
            {
                LocalPath = path, LocalFileName = localName, Station = ModStation.Modrinth,
                ProjectId = projectId, ProjectTitle = title, IconUrl = iconUrl,
                CurrentVersion = curVer, Note = "已是最新",
            };

        var latestId = latest.Str("id") ?? "";
        var latestVer = latest.Str("version_number") ?? latest.Str("name");
        var latestGames = Strings(latest, "game_versions");
        var latestLoaders = Strings(latest, "loaders");

        // 跨 MC 版本不升：只认当前版本支持的 MC 版本集合里还有的交集
        var sameGame = curGames.Count == 0 || latestGames.Count == 0
                       || latestGames.Intersect(curGames, StringComparer.OrdinalIgnoreCase).Any();
        var sameLoader = curLoaders.Count == 0 || latestLoaders.Count == 0
                         || latestLoaders.Intersect(curLoaders, StringComparer.OrdinalIgnoreCase).Any();

        var fileUrl = latest.At("files") is JsonArray files && files.Count > 0 ? files[0] : null;
        var download = fileUrl.Str("url");
        var fileName = fileUrl.Str("filename");

        if (latestId == curId || string.IsNullOrEmpty(latestId))
            return new ModUpdateInfo
            {
                LocalPath = path, LocalFileName = localName, Station = ModStation.Modrinth,
                ProjectId = projectId, ProjectTitle = title, IconUrl = iconUrl,
                CurrentVersion = curVer, LatestVersion = latestVer, Note = "已是最新",
            };

        if (!sameGame || !sameLoader)
        {
            // 2026-12-13 哥哥：兼容性判断是启动器该自己处理的事，玩家只看「能不能升」。
            // 站上「全站最新」不适配本实例时，按当前文件声明的 MC 版本 + 加载器再筛一次——
            // 适配的版本有就正常提示升级，没有才静默（不把内部原因甩给玩家）。
            var compatible = await FetchCompatibleVersionAsync(projectId, curGames, curLoaders, ct)
                .ConfigureAwait(false);
            var cId = compatible.Str("id");
            if (compatible.At("files") is JsonArray cFiles && cFiles.Count > 0
                && !string.IsNullOrEmpty(cId) && cId != curId)
            {
                var cFile = cFiles[0];
                var cUrl = cFile.Str("url");
                var cName = cFile.Str("filename");
                return new ModUpdateInfo
                {
                    LocalPath = path, LocalFileName = localName, Station = ModStation.Modrinth,
                    ProjectId = projectId, ProjectTitle = title, IconUrl = iconUrl,
                    CurrentVersion = curVer,
                    LatestVersion = compatible.Str("version_number") ?? compatible.Str("name"),
                    DownloadUrl = cUrl, LatestFileName = cName,
                    HasUpdate = !string.IsNullOrEmpty(cUrl),
                    Note = string.IsNullOrEmpty(cUrl) ? null : null,
                };
            }
            Helpers.DebugLog.Write(
                $"更新检查: 「{title}」没有适配本实例 MC 版本/加载器的更新（game={sameGame} loader={sameLoader}），不提示");
            return new ModUpdateInfo
            {
                LocalPath = path, LocalFileName = localName, Station = ModStation.Modrinth,
                ProjectId = projectId, ProjectTitle = title, IconUrl = iconUrl,
                CurrentVersion = curVer, LatestVersion = null, Note = null,
            };
        }

        return new ModUpdateInfo
        {
            LocalPath = path, LocalFileName = localName, Station = ModStation.Modrinth,
            ProjectId = projectId, ProjectTitle = title, IconUrl = iconUrl,
            CurrentVersion = curVer, LatestVersion = latestVer,
            DownloadUrl = download, LatestFileName = fileName,
            HasUpdate = !string.IsNullOrEmpty(download),
            Note = string.IsNullOrEmpty(download) ? "最新版没有直链（作者关了分发）" : null,
        };
    }

    /// <summary>按名字搜一次，返回「名字确实像」的第一个项目（只用来补图标）。</summary>
    private static async Task<(string Id, string Title, string? Icon)?> TrySearchModrinthByNameAsync(
        string name, string projectType, CancellationToken ct)
    {
        try
        {
            var q = Uri.EscapeDataString(name);
            var facets = Uri.EscapeDataString($"[[\"project_type:{projectType}\"]]");
            var json = await GetAsync(
                $"{ModrinthBase}/search?query={q}&facets={facets}&limit=5", ct).ConfigureAwait(false);
            if (JsonNode.Parse(json) is not JsonObject root) return null;
            foreach (var h in root.Arr("hits"))
            {
                var title = h.Str("title");
                var id = h.Str("project_id");
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(title)) continue;
                if (!NameMatches(name, title)) continue;
                return (id!, title!, h.Str("icon_url"));
            }
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "ModUpdateService 名字搜索失败 " + name);
        }
        return null;
    }

    // ==================== 资源包 / 光影包：只补图标 ====================

    /// <summary>
    /// 资源包 / 光影包联网补图标与项目信息（<b>不判断版本</b>）。
    /// <para>光影包的 zip 里根本没有图标文件（实测 BSL 只有 <c>shaders/tex/*.png</c>），
    /// 资源包虽然大多带 <c>pack.png</c> 但常有缺的——这两类只能靠站上的项目图标兜底。</para>
    /// </summary>
    public static Task<List<ModUpdateInfo>> CheckPackIconsAsync(
        IReadOnlyList<(string Path, string Name)> files, bool isShader,
        IProgress<string>? progress = null, CancellationToken ct = default)
        => CheckModrinthAsync(files, null, progress, ct,
            checkUpdates: false, projectType: isShader ? "shader" : "resourcepack");

    // ==================== CurseForge ====================
    /// <summary>
    /// CurseForge 批量核对。<b>不需要 API Key</b>：请求走公开镜像（匿名），
    /// 设置里填了 Key 只是镜像挂了之后的备用直连。
    /// <para>流程：按名字搜 → 挑名字最像的 → 拉文件列表 → 文件名不同且有直链就算可升级。
    /// 官方没有指纹（hash）查询接口，所以只能靠名字，这也是它不如 Modrinth 准的原因。</para>
    /// </summary>
    public static async Task<List<ModUpdateInfo>> CheckCurseForgeAsync(
        string? apiKey, IReadOnlyList<(string Path, string Name)> jars, string? loader,
        string? gameVersion = null, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var targets = jars.Take(MaxCheck).ToList();
        if (targets.Count == 0) return new List<ModUpdateInfo>();

        // 每个模组要两次请求（搜索 + 文件列表），串行跑一百多个要两分钟，
        // 所以开 4 个并发——镜像自己有缓存，并发压力不大。
        var slots = new System.Collections.Concurrent.ConcurrentDictionary<string, ModUpdateInfo>(
            StringComparer.OrdinalIgnoreCase);
        var done = 0;
        progress?.Report($"CurseForge 核对 {targets.Count} 个模组…");

        using var gate = new SemaphoreSlim(4);
        var tasks = targets.Select(async jar =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var info = await CheckOneCurseForgeAsync(apiKey, jar, loader, gameVersion, ct)
                    .ConfigureAwait(false);
                slots[jar.Path] = info;
                var n = Interlocked.Increment(ref done);
                if (n % 5 == 0) progress?.Report($"CurseForge 已核对 {n}/{targets.Count}…");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Helpers.DebugLog.Write(ex, "ModUpdateService CurseForge " + jar.Path);
                slots[jar.Path] = new ModUpdateInfo
                {
                    LocalPath = jar.Path,
                    LocalFileName = Path.GetFileName(jar.Path),
                    Station = ModStation.CurseForge,
                    Note = "查询失败：" + ex.Message,
                };
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks).ConfigureAwait(false);

        progress?.Report("核对完成");
        // 保持和传入顺序一致，列表看起来才不会跳
        return targets
            .Select(t => slots.TryGetValue(t.Path, out var i) ? i : null)
            .Where(i => i != null)
            .Select(i => i!)
            .ToList();
    }

    /// <summary>
    /// 从文件名里抠 MC 版本（<c>trashslot-1.21.1-21.1.11.jar → 1.21.1</c>）。
    /// <para>只认两种形态，否则会跟模组/加载器自己的版本号打架：</para>
    /// <list type="bullet">
    /// <item><c>1.7</c> ~ <c>1.29</c>（装模组的 MC 版本区间，不会把 <c>1.0.0</c> 这种模组版本号当 MC）</item>
    /// <item><c>26.x</c> ~ <c>29.x</c>（MC 改制后的年.月版本号；<c>21.15.8</c> 是 NeoForge 版本，不匹配）</item>
    /// </list>
    /// </summary>
    internal static string? ExtractMcVersion(string fileName)
    {
        var core = LocalCoreName(fileName);
        var m = Regex.Match(core,
            @"(?:^|[-_+ ])(?:mc)?(?<v>1\.(?:[789]|1\d|2\d)(?:\.\d{1,2})?|2[6-9]\.\d{1,2}(?:\.\d)?)(?=[-_+ .]|$)",
            RegexOptions.IgnoreCase);
        return m.Success ? m.Groups["v"].Value : null;
    }

    /// <summary>站上这个文件是否声明支持某个 MC 版本。</summary>
    private static bool FileSupports(CfFile file, string? mcVersion)
    {
        if (string.IsNullOrEmpty(mcVersion) || file.GameVersions.Count == 0) return false;
        return file.GameVersions.Any(g => string.Equals(g, mcVersion, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>单个模组：搜名字 → 挑最像的 → 比文件名。</summary>
    private static async Task<ModUpdateInfo> CheckOneCurseForgeAsync(string? apiKey,
        (string Path, string Name) jar, string? loader, string? gameVersion, CancellationToken ct)
    {
        var localName = Path.GetFileName(jar.Path);

        // 搜索词：modId / 文件名都先过一遍「砍版本号、剥 [中文名]」，
        // 再把下划线换成空格——CurseForge 搜 "ars_nouveau" 一条都没有，搜 "ars nouveau" 才中。
        var raw = string.IsNullOrWhiteSpace(jar.Name) ? localName : jar.Name;
        var query = GuessQueryName(raw.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ? raw : raw + ".jar");
        if (query.Length < 2) query = GuessQueryName(localName);
        if (query.Length < 2) query = Path.GetFileNameWithoutExtension(StripDisabled(localName));
        query = query.Replace('_', ' ').Replace('-', ' ').Trim();
        if (query.Length == 0) query = raw;

        var hits = await CurseForgeClient.SearchModsAsync(apiKey, query, gameVersion, loader, 8, ct)
            .ConfigureAwait(false);
        var best = hits.FirstOrDefault(h => NameMatches(query, h.Name))
                   ?? hits.FirstOrDefault(h => NameMatches(query, h.Slug));
        if (best == null)
        {
            return new ModUpdateInfo
            {
                LocalPath = jar.Path, LocalFileName = localName,
                Station = ModStation.CurseForge, Note = "CurseForge 上没有这个名字",
            };
        }

        var files = await CurseForgeClient.ListFilesAsync(apiKey, best.Id, gameVersion, loader, ct)
            .ConfigureAwait(false);

        // ⚠️ 版本兜底：官方接口的 gameVersion 过滤是「尽力而为」，镜像也不一定严格执行。
        // 实测不校验的话，1.21.1 的 trashslot 会被判成「可升到 neoforge-26.4」——MC 26.4 是另一个大版本，
        // 装上去直接崩。所以这里自己对一遍：文件必须声明支持这个 MC 版本。
        var targetMc = gameVersion;
        if (string.IsNullOrEmpty(targetMc)) targetMc = ExtractMcVersion(localName);

        var sameVersionFiles = files
            .Where(f => FileSupports(f, targetMc))
            .OrderByDescending(f => f.FileDate)
            .ToList();
        // 一个都声明支持不了：宁可不说能升级，也不给个会崩的版本
        var newest = sameVersionFiles.FirstOrDefault();
        if (newest == null)
        {
            // 2026-12-13 哥哥：兼容性判断是启动器的事，玩家只看「能不能升」。
            // 站上没有适配当前 MC 版本的文件 = 没有可升级版本，静默，不解释原因。
            Helpers.DebugLog.Write(
                $"更新检查: 「{best.Name}」没有适配 {targetMc ?? "?"} 的文件，不提示升级");
            return new ModUpdateInfo
            {
                LocalPath = jar.Path, LocalFileName = localName,
                Station = ModStation.CurseForge, ProjectId = best.Id.ToString(),
                ProjectTitle = best.Name, IconUrl = best.IconUrl,
                CurrentVersion = LocalCoreName(localName),
                LatestVersion = null, Note = null,
            };
        }

        // 比文件名时要去掉 .disabled 和整合包的 [中文名] 前缀，
        // 不然「[机械动力] create-6.0.10.jar」和「create-6.0.10.jar」会被当成两个版本
        var localCore = LocalCoreName(localName);
        var sameName = string.Equals(localCore, newest.FileName, StringComparison.OrdinalIgnoreCase);
        var download = newest.DownloadUrl;
        if (string.IsNullOrEmpty(download))
            download = await CurseForgeClient
                .GetDownloadUrlAsync(apiKey, best.Id, newest.Id, ct).ConfigureAwait(false);

        return new ModUpdateInfo
        {
            LocalPath = jar.Path, LocalFileName = localName,
            Station = ModStation.CurseForge,
            ProjectId = best.Id.ToString(), ProjectTitle = best.Name, IconUrl = best.IconUrl,
            CurrentVersion = localCore,
            LatestVersion = newest.FileName,
            DownloadUrl = download, LatestFileName = newest.FileName,
            HasUpdate = !sameName && !string.IsNullOrEmpty(download),
            Note = sameName ? "已是最新"
                : string.IsNullOrEmpty(download) ? "最新文件没有直链（作者关了分发）" : null,
        };
    }

    // ==================== 安装（替换） ====================

    /// <summary>
    /// 升级一个模组：下载新文件 → <b>旧文件移到回收站</b> → 新文件落到同目录。
    /// 原来被禁用（<c>.disabled</c>）的，新文件也保持禁用状态。
    /// 返回新文件的最终路径。
    /// </summary>
    public static async Task<string> InstallUpdateAsync(ModUpdateInfo info, CancellationToken ct = default)
    {
        if (!info.CanUpdate)
            throw new IOException("这个模组没有可下载的新版本");

        var dir = Path.GetDirectoryName(info.LocalPath)!;
        var disabled = info.LocalFileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
        var targetName = info.LatestFileName! + (disabled ? ".disabled" : "");
        var target = Path.Combine(dir, targetName);
        var temp = Path.Combine(dir, ".amcl-update-" + Guid.NewGuid().ToString("N")[..8] + ".part");

        try
        {
            await DownloadToFileAsync(info.DownloadUrl!, temp, ct).ConfigureAwait(false);
            if (!File.Exists(temp) || new FileInfo(temp).Length == 0)
                throw new IOException("下载下来的文件是空的");

            // 旧文件进回收站：换下来的版本玩家可能想回退，绝不直删
            if (!FileOps.DeleteToRecycleBin(info.LocalPath) && File.Exists(info.LocalPath))
                throw new IOException("旧文件移到回收站失败（可能被游戏占用）");

            File.Move(temp, target, overwrite: true);
            Helpers.DebugLog.Write($"模组升级: {info.LocalFileName} → {Path.GetFileName(target)}（旧文件已进回收站）");
            return target;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 临时文件删不掉无所谓 */ }
        }
    }

    /// <summary>
    /// CurseForge 的文件直链（edge.forgecdn.net）在国内经常拉不动，
    /// 失败后回落到公开镜像 —— PCL 的 DlSourceModDownloadGet 也是这么换的。
    /// </summary>
    internal static string MirrorizeDownload(string url) => url
        .Replace("https://edge.forgecdn.net", "https://mod.mcimirror.top")
        .Replace("https://mediafilez.forgecdn.net", "https://mod.mcimirror.top")
        .Replace("https://cdn.modrinth.com", "https://mod.mcimirror.top");

    private static async Task DownloadToFileAsync(string url, string dest, CancellationToken ct)
    {
        Exception? last = null;
        // 第一轮原址，第二轮换镜像
        var candidates = new List<string> { url };
        var mirrored = MirrorizeDownload(url);
        if (mirrored != url) candidates.Add(mirrored);

        foreach (var candidate in candidates)
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromMinutes(5));
                using var resp = await Net.Client
                    .GetAsync(candidate, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
                await using var fs = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
                await src.CopyToAsync(fs, cts.Token).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                last = e;
                if (attempt < 2) await Task.Delay(600 * (attempt + 1), ct).ConfigureAwait(false);
            }
        }
        throw new IOException("下载失败（原址与镜像都试过）: " + last?.Message, last);
    }

    // ==================== 小工具 ====================

    internal static string StripDisabled(string fileName) =>
        fileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
            ? fileName[..^".disabled".Length]
            : fileName;

    /// <summary>
    /// 去掉 <c>.disabled</c> 和整合包加的 <c>[中文名] </c> 前缀，只剩真正的文件名。
    /// <para>整合包会把 <c>create-6.0.10.jar</c> 改成 <c>[机械动力] create-6.0.10.jar</c>，
    /// 不剥前缀直接和站上的文件名比，会得出「文件名不同 → 可升级」的假结论
    /// （实测把 66 个模组误判成可升级，真正常年更新的只有 20 多个）。</para>
    /// </summary>
    internal static string LocalCoreName(string fileName)
    {
        var name = StripDisabled(fileName);
        for (var i = 0; i < 3; i++)
        {
            var stripped = Regex.Replace(name, @"^\s*[\[\(【（][^\]\)】）]*[\]\)】）]\s*", "");
            if (stripped == name) break;
            name = stripped;
        }
        return name;
    }

    /// <summary>
    /// 自动模式：<b>Modrinth 优先，没匹配上的再交给 CurseForge</b>。
    /// <para>Modrinth 按 SHA-1 精确匹配、版本判断可靠，所以永远先它；
    /// CurseForge 只能按名字搜、容易误判，只用来补「Modrinth 上没有」的那部分
    /// （中文整合包里这类通常是作者只发在 CurseForge 的模组）。</para>
    /// </summary>
    public static async Task<List<ModUpdateInfo>> CheckAutoAsync(
        string? apiKey, IReadOnlyList<(string Path, string Name)> jars, string? loader,
        string? gameVersion = null, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var modrinth = await CheckModrinthAsync(jars, loader, progress, ct).ConfigureAwait(false);

        // 需要 CurseForge 补的：完全没匹配上，或者只按名字补了个图标（拿不到版本号 → 判不了更新）
        var missingPaths = new HashSet<string>(
            modrinth.Where(r => !r.Matched || r.CurrentVersion == null).Select(r => r.LocalPath),
            StringComparer.OrdinalIgnoreCase);
        var missingJars = jars.Where(j => missingPaths.Contains(j.Path)).ToList();
        if (missingJars.Count == 0) return modrinth;

        progress?.Report($"Modrinth 差 {missingJars.Count} 个，交给 CurseForge 补…");
        List<ModUpdateInfo> cf;
        try
        {
            cf = await CheckCurseForgeAsync(apiKey, missingJars, loader, gameVersion, progress, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "ModUpdateService.CheckAuto CurseForge 补充失败");
            progress?.Report("CurseForge 补充失败，只用 Modrinth 的结果");
            return modrinth;
        }

        var cfByPath = cf.Where(c => c.Matched)
            .GroupBy(c => c.LocalPath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        return modrinth.Select(r =>
            cfByPath.TryGetValue(r.LocalPath, out var better) ? better : r).ToList();
    }

    private static List<string> Strings(JsonNode? node, string key)
    {
        var list = new List<string>();
        foreach (var v in node.Arr(key))
            if (v is JsonValue jv && jv.TryGetValue(out string? s) && !string.IsNullOrEmpty(s))
                list.Add(s!);
        return list;
    }

    private static IEnumerable<List<T>> Chunk<T>(List<T> source, int size)
    {
        for (var i = 0; i < source.Count; i += size)
            yield return source.GetRange(i, Math.Min(size, source.Count - i));
    }

    private static async Task<JsonNode?> PostAsync(string url, string body, CancellationToken ct)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(30));
                using var content = new StringContent(body, Encoding.UTF8, "application/json");
                using var resp = await Net.Client.PostAsync(url, content, cts.Token).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                var text = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                return JsonNode.Parse(text);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                last = e;
                if (attempt < 2) await Task.Delay(500 * (attempt + 1), ct).ConfigureAwait(false);
            }
        }
        throw new IOException($"Modrinth 请求失败: {last?.Message}", last);
    }

    private static async Task<string> GetAsync(string url, CancellationToken ct)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(25));
                using var resp = await Net.Client.GetAsync(url, cts.Token).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                return await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                last = e;
                if (attempt < 2) await Task.Delay(500 * (attempt + 1), ct).ConfigureAwait(false);
            }
        }
        throw new IOException($"Modrinth 请求失败: {last?.Message}", last);
    }
}
