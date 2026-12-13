using System.Text;
using System.Text.Json.Nodes;

namespace AMCL.Core.Mods;

/// <summary>社区资源搜索结果条目（Modrinth 原始字段的裁剪版）。</summary>
public sealed record ModrinthHit(
    string ProjectId,
    string Slug,
    string Title,
    string Description,
    string? IconUrl,
    long Downloads,
    string Author,
    string ProjectType,
    IReadOnlyList<string> Categories)
{
    /// <summary>下载量的人类可读形式：12.3 万 / 4567。</summary>
    public string DownloadsText => Downloads switch
    {
        >= 100_000_000 => $"{Downloads / 10_000_000.0:0.#} 亿",
        >= 10_000 => $"{Downloads / 10_000.0:0.#} 万",
        _ => Downloads.ToString(),
    };

    public string AuthorText => "by " + Author;

    public string CategoryText => Categories.Count == 0 ? "" : string.Join(" · ", Categories.Take(4));
}

/// <summary>某个资源版本里的一个可下载文件。</summary>
/// <param name="Dependencies">这条<b>版本</b>声明的依赖（(project_id, dependency_type)）。
/// ⚠️ 依赖挂在版本上而不是文件上，解析版本 JSON 时顺手带出来。</param>
public sealed record ModrinthFile(
    string Url, string FileName, long Size, bool Primary,
    IReadOnlyList<(string ProjectId, string Type)>? Dependencies = null)
{
    public string SizeText => Size switch
    {
        >= 1024L * 1024 * 1024 => $"{Size / 1024.0 / 1024 / 1024:0.#} GB",
        >= 1024 * 1024 => $"{Size / 1024.0 / 1024:0.#} MB",
        >= 1024 => $"{Size / 1024.0:0.#} KB",
        _ => Size + " B",
    };

    /// <summary>必须装 else 主资源跑不起来的依赖（embedded = 已经打在 jar 里，忽略）。</summary>
    public IEnumerable<string> RequiredDependencyIds => Dependencies?
        .Where(d => d.Type == "required" && !string.IsNullOrEmpty(d.ProjectId))
        .Select(d => d.ProjectId)
        .Distinct() ?? Enumerable.Empty<string>();
}

/// <summary>
/// Modrinth 公共 API 客户端（无需 API Key，只要 UA）。
/// CurseForge 需要注册的 x-api-key 且不允许随客户端分发，所以社区资源先只接 Modrinth；
/// CurseForge 留成「设置里填 key 再启用」的后续项。
/// <para>文档：https://docs.modrinth.com/api-spec/</para>
/// </summary>
public static class ModrinthClient
{
    private const string Base = "https://api.modrinth.com/v2";

    /// <summary>项目类型（Modrinth 的 project_type 取值）。</summary>
    public static readonly (string Id, string Label)[] ProjectTypes =
    {
        ("mod", "模组"),
        ("modpack", "整合包"),
        ("resourcepack", "资源包"),
        ("shader", "光影"),
        ("datapack", "数据包"),
    };

    /// <summary>加载器过滤（Modrinth 的 categories 取值）。</summary>
    public static readonly (string Id, string Label)[] Loaders =
    {
        ("", "不限"),
        ("fabric", "Fabric"),
        ("forge", "Forge"),
        ("neoforge", "NeoForge"),
        ("quilt", "Quilt"),
    };

    /// <summary>排序方式（Modrinth 的 index 取值）。</summary>
    public static readonly (string Id, string Label)[] SortOrders =
    {
        ("relevance", "相关度"),
        ("downloads", "下载量"),
        ("newest", "最新发布"),
        ("updated", "最近更新"),
        ("follows", "收藏数"),
    };

    /// <summary>
    /// 搜索资源。<paramref name="projectType"/> 见 <see cref="ProjectTypes"/>；
    /// <paramref name="gameVersion"/>/<paramref name="loader"/> 为空表示不过滤。
    /// </summary>
    public static async Task<(List<ModrinthHit> Hits, int Total)> SearchAsync(
        string? query, string projectType, string? gameVersion, string? loader,
        string sortIndex = "relevance", int offset = 0, int limit = 20,
        CancellationToken ct = default)
    {
        var facets = new List<string> { $"[\"project_type:{projectType}\"]" };
        if (!string.IsNullOrEmpty(gameVersion)) facets.Add($"[\"versions:{gameVersion}\"]");
        // 资源包/光影/数据包不吃加载器维度，加了反而搜不到东西
        if (!string.IsNullOrEmpty(loader) && projectType is "mod" or "modpack")
            facets.Add($"[\"categories:{loader}\"]");

        var url = new StringBuilder(Base).Append("/search?");
        url.Append("query=").Append(Uri.EscapeDataString(query ?? ""));
        url.Append("&facets=").Append(Uri.EscapeDataString("[" + string.Join(",", facets) + "]"));
        url.Append("&index=").Append(sortIndex);
        url.Append("&offset=").Append(offset);
        url.Append("&limit=").Append(limit);

        var json = await GetAsync(url.ToString(), ct).ConfigureAwait(false);
        var root = JsonNode.Parse(json) as JsonObject
                   ?? throw new IOException("Modrinth 搜索响应解析失败");

        var hits = new List<ModrinthHit>();
        foreach (var h in root.Arr("hits"))
        {
            var id = h.Str("project_id");
            var title = h.Str("title");
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(title)) continue;

            var cats = new List<string>();
            foreach (var c in h.Arr("categories"))
            {
                if (c is JsonValue cv && cv.TryGetValue(out string? s) && !string.IsNullOrEmpty(s))
                    cats.Add(s);
            }

            hits.Add(new ModrinthHit(
                id,
                h.Str("slug") ?? "",
                title,
                h.Str("description") ?? "",
                h.Str("icon_url"),
                h.Long("downloads"),
                h.Str("author") ?? "未知作者",
                h.Str("project_type") ?? projectType,
                cats));
        }

        var total = (int)root.Long("total_hits");
        return (hits, total);
    }

    /// <summary>列某个项目在指定 MC 版本 / 加载器下的可下载文件（新→旧）。</summary>
    public static async Task<List<ModrinthFile>> ListFilesAsync(
        string projectId, string? gameVersion, string? loader, CancellationToken ct = default)
    {
        var url = new StringBuilder(Base).Append("/project/").Append(projectId).Append("/version");
        var q = new List<string>();
        if (!string.IsNullOrEmpty(gameVersion))
            q.Add("game_versions=" + Uri.EscapeDataString($"[\"{gameVersion}\"]"));
        if (!string.IsNullOrEmpty(loader))
            q.Add("loaders=" + Uri.EscapeDataString($"[\"{loader}\"]"));
        if (q.Count > 0) url.Append('?').Append(string.Join("&", q));

        var json = await GetAsync(url.ToString(), ct).ConfigureAwait(false);
        if (JsonNode.Parse(json) is not JsonArray versions) return new List<ModrinthFile>();
        return ParseVersions(versions);
    }

    /// <summary>从版本数组里解析出文件（每个版本取 primary 第一个）+ 依赖。拆出来供冒烟测试喂 JSON。</summary>
    internal static List<ModrinthFile> ParseVersions(JsonArray versions)
    {
        var files = new List<ModrinthFile>();
        foreach (var v in versions)
        {
            // 依赖挂在版本上：[{"project_id":"AABBCC","dependency_type":"required"}]
            var deps = new List<(string, string)>();
            foreach (var d in v.Arr("dependencies"))
            {
                var pid = d.Str("project_id");
                var dtype = d.Str("dependency_type");
                if (!string.IsNullOrEmpty(pid) && !string.IsNullOrEmpty(dtype))
                    deps.Add((pid, dtype!));
            }

            foreach (var f in v.Arr("files"))
            {
                var fileUrl = f.Str("url");
                var name = f.Str("filename");
                if (string.IsNullOrEmpty(fileUrl) || string.IsNullOrEmpty(name)) continue;
                files.Add(new ModrinthFile(fileUrl, name, f.Long("size"), f.Bool("primary"), deps));
                break; // 每个版本只取第一个文件（Modrinth 保证 primary 排第一）
            }
            if (files.Count >= 20) break;
        }
        return files;
    }

    /// <summary>
    /// 解析某个依赖项目在当前筛选下的最新文件（装主资源时一起带上依赖用）。
    /// 过滤条件下没有适配版本就返回 null——宁可不装也别给一个会崩的组合。
    /// </summary>
    public static async Task<(string Title, ModrinthFile File)?> ResolveDependencyAsync(
        string depProjectId, string? gameVersion, string? loader, CancellationToken ct = default)
    {
        try
        {
            var title = await GetProjectTitleAsync(depProjectId, ct).ConfigureAwait(false);
            var files = await ListFilesAsync(depProjectId, gameVersion, loader, ct).ConfigureAwait(false);
            var file = files.FirstOrDefault(f => f.Primary) ?? files.FirstOrDefault();
            return file == null ? null : (title, file);
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "ModrinthClient.ResolveDependencyAsync(" + depProjectId + ")");
            return null;
        }
    }

    /// <summary>项目标题（依赖确认对话框里要显示人话名字，不能甩一串 project_id）。</summary>
    public static async Task<string> GetProjectTitleAsync(string projectId, CancellationToken ct = default)
    {
        try
        {
            var json = await GetAsync($"{Base}/project/{projectId}", ct).ConfigureAwait(false);
            return (JsonNode.Parse(json) as JsonObject)?.Str("title") ?? projectId;
        }
        catch
        {
            return projectId;
        }
    }

    /// <summary>
    /// 项目类型 → 实例内应放入的子目录。
    /// 数据包必须落到 saves/&lt;世界名&gt;/datapacks，无法自动判断世界，故返回 null（由用户手动放）；
    /// 整合包是整目录替换，同样不做一键安装。
    /// </summary>
    public static string? TargetSubDir(string projectType) => projectType switch
    {
        "mod" => "mods",
        "resourcepack" => "resourcepacks",
        "shader" => "shaderpacks",
        _ => null,
    };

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
                if (attempt < 2) await Task.Delay(400 * (attempt + 1), ct).ConfigureAwait(false);
            }
        }
        throw new IOException($"Modrinth 请求失败: {last?.Message}", last);
    }
}
