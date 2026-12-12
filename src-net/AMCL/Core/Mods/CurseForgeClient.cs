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
/// <para><b>默认不需要 Key</b>：先走公开镜像 <c>mod.mcimirror.top/curseforge</c>
/// （PCL 的 ModDownload.DlSourceModGet 用的同一个镜像），镜像挂了才用用户自填的
/// API Key 打官方域名。CurseForge 的内容是公众资源，查个图标/版本号不该先让人去注册 Key。</para>
/// <para>⚠️ 官方 API 本身确实要 <c>x-api-key</c>，PCL 是**编译期把 key 注进二进制**
/// （Secrets.CurseForgeAPIKey ← EnvironmentInteropGenerator 生成的 SecretDictionary）。
/// 我们不能照搬：key 不允许随客户端分发，抄别人的更不行，所以走镜像 + 用户自备。</para>
/// <para>网页版内部接口被 Cloudflare 拦、cfwidget 只支持按 slug 取单个项目（单响应能到 2.8MB
/// 还会被截断），都试过不可用，镜像是目前唯一「匿名可用」的通路。</para>
/// </summary>
public static class CurseForgeClient
{
    /// <summary>公开镜像（匿名，无需 Key）。</summary>
    private const string MirrorBase = "https://mod.mcimirror.top/curseforge/v1";

    /// <summary>官方域名（需要 Key）。</summary>
    private const string OfficialBase = "https://api.curseforge.com/v1";

    /// <summary>Minecraft 的 gameId。</summary>
    private const int GameMinecraft = 432;

    /// <summary>classId：6 = 模组。</summary>
    private const int ClassMods = 6;

    public static bool HasKey(string? apiKey) => !string.IsNullOrWhiteSpace(apiKey);

    /// <summary>
    /// 按名字搜模组。<paramref name="gameVersion"/> / <paramref name="loader"/> 为空表示不过滤。
    /// 返回按相关度排好序的候选（调用方自己挑最佳匹配）。
    /// </summary>
    public static async Task<List<CfMod>> SearchModsAsync(string? apiKey, string query,
        string? gameVersion = null, string? loader = null, int pageSize = 10,
        CancellationToken ct = default)
    {
        var url = new StringBuilder("/mods/search?gameId=").Append(GameMinecraft);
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
    public static async Task<List<CfFile>> ListFilesAsync(string? apiKey, long modId,
        string? gameVersion = null, string? loader = null, CancellationToken ct = default)
    {
        var url = new StringBuilder("/mods/").Append(modId).Append("/files?pageSize=50");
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
    public static async Task<string?> GetDownloadUrlAsync(string? apiKey, long modId, long fileId,
        CancellationToken ct = default)
    {
        try
        {
            var json = await GetAsync($"/mods/{modId}/files/{fileId}/download-url", apiKey, ct)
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

    /// <summary>
    /// 发请求：<b>先镜像（匿名）→ 再官方（有 Key 才试）</b>。
    /// <paramref name="pathAndQuery"/> 是以 <c>/mods/...</c> 开头的相对路径。
    /// </summary>
    private static async Task<string> GetAsync(string pathAndQuery, string? apiKey, CancellationToken ct)
    {
        var errors = new List<string>();
        for (var round = 0; round < 2; round++)
        {
            // 0 = 镜像；1 = 官方（只在有 Key 时）
            var useMirror = round == 0;
            if (!useMirror && !HasKey(apiKey)) break;
            var baseUrl = useMirror ? MirrorBase : OfficialBase;

            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(25));
                    using var req = new HttpRequestMessage(HttpMethod.Get, baseUrl + pathAndQuery);
                    if (!useMirror && HasKey(apiKey)) req.Headers.Add("x-api-key", apiKey);
                    req.Headers.Accept.ParseAdd("application/json");
                    using var resp = await Net.Client.SendAsync(req, cts.Token).ConfigureAwait(false);
                    if (resp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                        throw new IOException(useMirror
                            ? "镜像拒绝了请求"
                            : "CurseForge 拒绝了请求：API Key 无效或没有权限");
                    resp.EnsureSuccessStatusCode();
                    return await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception e)
                {
                    if (attempt == 1)
                        errors.Add($"{(useMirror ? "镜像" : "官方")}: {e.Message}");
                    else
                        await Task.Delay(400, ct).ConfigureAwait(false);
                }
            }
        }

        throw new IOException(
            "CurseForge 查询失败（镜像和官方都不通）: " + string.Join("；", errors));
    }
}
