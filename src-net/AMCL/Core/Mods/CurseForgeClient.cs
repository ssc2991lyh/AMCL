using System.Text;
using System.Text.Json.Nodes;

namespace AMCL.Core.Mods;

/// <summary>CurseForge 搜索结果条目。</summary>
public sealed record CfMod(
    long Id,
    string Name,
    string Slug,
    string? IconUrl,
    long Downloads,
    string? Summary,
    string Author)
{
    public string DownloadsText => Downloads switch
    {
        >= 100_000_000 => $"{Downloads / 10_000_000.0:0.#} 亿",
        >= 10_000 => $"{Downloads / 10_000.0:0.#} 万",
        _ => Downloads.ToString(),
    };
}

/// <summary>CurseForge 某个模组的一个文件。</summary>
public sealed record CfFile(
    long Id,
    string FileName,
    string? DownloadUrl,
    DateTime FileDate,
    string DisplayName,
    IReadOnlyList<string> GameVersions)
{
    /// <summary>文件名的可读日期（CurseForge 的 FileDate 是 UTC）。</summary>
    public string DateText => FileDate == default ? "" : FileDate.ToLocalTime().ToString("yyyy-MM-dd");
}

/// <summary>
/// CurseForge 官方 API v1 客户端。
/// <para>⚠️ <b>必须有 API Key</b>：CurseForge 不允许把 key 随客户端分发，用户得自己去
/// <c>console.curseforge.com</c> 免费申请一个填进设置页。没填 key 时整个 CurseForge 通路
/// 直接不可用（UI 上会说明原因，不静默失败）。</para>
/// <para>网页版内部接口和 cfwidget 都试过：网页版被 Cloudflare 拦，
/// cfwidget 只有「按 slug 取单个项目」且单个响应能到 2.8MB，都没法按名字搜，所以走官方 API。</para>
/// </summary>
public static class CurseForgeClient
{
    private const string Base = "https://api.curseforge.com/v1";

    /// <summary>Minecraft 的 gameId。</summary>
    private const int GameMinecraft = 432;

    /// <summary>classId：6 = 模组。</summary>
    private const int ClassMods = 6;

    public static bool HasKey(string? apiKey) => !string.IsNullOrWhiteSpace(apiKey);

    /// <summary>
    /// 按名字搜模组。<paramref name="gameVersion"/> / <paramref name="loader"/> 为空表示不过滤。
    /// 返回按相关度排好序的候选（调用方自己挑最佳匹配）。
    /// </summary>
    public static async Task<List<CfMod>> SearchModsAsync(string apiKey, string query,
        string? gameVersion = null, string? loader = null, int pageSize = 10,
        CancellationToken ct = default)
    {
        var url = new StringBuilder(Base).Append("/mods/search?gameId=").Append(GameMinecraft);
        url.Append("&classId=").Append(ClassMods);
        url.Append("&searchFilter=").Append(Uri.EscapeDataString(query));
        url.Append("&sortField=2&sortOrder=desc"); // 2 = 下载量
        url.Append("&pageSize=").Append(pageSize);
        if (!string.IsNullOrEmpty(gameVersion)) url.Append("&gameVersion=").Append(Uri.EscapeDataString(gameVersion));
        if (LoaderType(loader) is { } lt) url.Append("&modLoaderType=").Append(lt);

        var json = await GetAsync(url.ToString(), apiKey, ct).ConfigureAwait(false);
        var root = JsonNode.Parse(json) as JsonObject ?? throw new IOException("CurseForge 搜索响应解析失败");

        var list = new List<CfMod>();
        foreach (var m in root.At("data") is JsonArray data ? data : new JsonArray())
        {
            var id = m.Long("id");
            var name = m.Str("name");
            if (id <= 0 || string.IsNullOrEmpty(name)) continue;
            list.Add(new CfMod(id, name!, m.Str("slug") ?? "", m.StrAt("logo.thumbnailUrl"),
                m.Long("downloadCount"), m.Str("summary"), JoinAuthors(m)));
        }
        return list;
    }

    /// <summary>列某个模组的文件（新→旧）。</summary>
    public static async Task<List<CfFile>> ListFilesAsync(string apiKey, long modId,
        string? gameVersion = null, string? loader = null, CancellationToken ct = default)
    {
        var url = new StringBuilder(Base).Append("/mods/").Append(modId).Append("/files?pageSize=50");
        if (!string.IsNullOrEmpty(gameVersion)) url.Append("&gameVersion=").Append(Uri.EscapeDataString(gameVersion));
        if (LoaderType(loader) is { } lt) url.Append("&modLoaderType=").Append(lt);

        var json = await GetAsync(url.ToString(), apiKey, ct).ConfigureAwait(false);
        var root = JsonNode.Parse(json) as JsonObject ?? throw new IOException("CurseForge 文件列表解析失败");

        var list = new List<CfFile>();
        foreach (var f in root.At("data") is JsonArray data ? data : new JsonArray())
        {
            var name = f.Str("fileName");
            if (string.IsNullOrEmpty(name)) continue;
            var gvs = new List<string>();
            foreach (var g in f.Arr("gameVersions"))
                if (g is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrEmpty(s))
                    gvs.Add(s!);
            list.Add(new CfFile(
                f.Long("id"), name!, f.Str("downloadUrl"),
                DateTime.TryParse(f.Str("fileDate"), out var d) ? d.ToUniversalTime() : default,
                f.Str("displayName") ?? name!, gvs));
        }
        return list;
    }

    /// <summary>下载链接可能为 null（作者关了第三方分发），单独问一次重定向地址。</summary>
    public static async Task<string?> GetDownloadUrlAsync(string apiKey, long modId, long fileId,
        CancellationToken ct = default)
    {
        try
        {
            var json = await GetAsync($"{Base}/mods/{modId}/files/{fileId}/download-url", apiKey, ct)
                .ConfigureAwait(false);
            return (JsonNode.Parse(json) as JsonObject)?.Str("data");
        }
        catch
        {
            return null;
        }
    }

    /// <summary>加载器短 id → CurseForge modLoaderType。</summary>
    private static int? LoaderType(string? loader) => (loader ?? "").ToLowerInvariant() switch
    {
        "forge" => 1,
        "fabric" => 4,
        "quilt" => 5,
        "neoforge" => 6,
        _ => null,
    };

    private static string JoinAuthors(JsonNode m)
    {
        var names = new List<string>();
        foreach (var a in m.Arr("authors"))
        {
            var n = a.Str("name");
            if (!string.IsNullOrEmpty(n)) names.Add(n!);
        }
        return names.Count == 0 ? "未知作者" : string.Join(", ", names.Take(2));
    }

    private static async Task<string> GetAsync(string url, string apiKey, CancellationToken ct)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(25));
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Add("x-api-key", apiKey);
                req.Headers.Accept.ParseAdd("application/json");
                using var resp = await Net.Client.SendAsync(req, cts.Token).ConfigureAwait(false);
                if (resp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                    throw new IOException("CurseForge 拒绝了请求：API Key 无效或没有权限");
                resp.EnsureSuccessStatusCode();
                return await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (IOException)
            {
                throw;
            }
            catch (Exception e)
            {
                last = e;
                if (attempt == 0) await Task.Delay(500, ct).ConfigureAwait(false);
            }
        }
        throw new IOException($"CurseForge 请求失败: {last?.Message}", last);
    }
}
