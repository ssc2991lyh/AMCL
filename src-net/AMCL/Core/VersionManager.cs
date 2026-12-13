using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace AMCL.Core;

/// <summary>
/// 版本清单拉取 / 版本 JSON 解析 / 本地版本目录。
/// 下载源调度由 MirrorManager 负责：BMCLAPI 健康时优先，探测/请求失败自动回退 Mojang 官方。
/// </summary>
public class VersionManager
{
    public sealed record VersionEntry(string Id, string Type, string Url);

    private const string ManifestMojang = "https://launchermeta.mojang.com/mc/game/version_manifest.json";

    private string _baseDir;

    public VersionManager(string baseDir) => _baseDir = baseDir;

    /// <summary>运行期换根（实例文件夹热切换）。同一实例，外部引用不丢。</summary>
    public void SetRoot(string baseDir) => _baseDir = baseDir;

    /// <summary>拉取版本清单，返回 manifest 中的版本列表。</summary>
    public List<VersionEntry> FetchVersionManifest()
    {
        // 只传官方地址，镜像优先/探测/回退由 MirrorManager 内部完成
        var json = FetchAuto(ManifestMojang)
                   ?? throw new IOException("版本清单拉取失败（BMCLAPI 与 Mojang 均不可用）");
        var root = JsonNode.Parse(json) as JsonObject
                   ?? throw new IOException("版本清单解析失败（根节点不是对象）");
        var result = new List<VersionEntry>();
        foreach (var v in root.Arr("versions"))
        {
            if (v is not JsonObject o) continue;
            result.Add(new VersionEntry(
                o.Str("id") ?? "",
                o.Str("type") ?? "release",
                o.Str("url") ?? ""));
        }
        return result;
    }

    /// <summary>拉取并缓存版本 JSON 到 versions/&lt;id&gt;/&lt;id&gt;.json；本地已有缓存直接复用。</summary>
    public JsonObject FetchVersionDetail(string id)
    {
        var cached = LoadLocalVersionDetail(id);
        if (cached != null) return cached;

        var manifest = FetchVersionManifest();
        var target = manifest.Find(e => e.Id == id)
                     ?? throw new IOException("清单中未找到版本: " + id);
        if (string.IsNullOrWhiteSpace(target.Url))
            throw new IOException("清单中未找到版本: " + id);

        var detail = FetchAuto(target.Url) ?? throw new IOException("版本详情拉取失败: " + id);
        var map = JsonNode.Parse(detail) as JsonObject
                  ?? throw new IOException("版本详情解析失败: " + id);
        var dir = VersionDir(id);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, id + ".json"), detail, Encoding.UTF8);
        return map;
    }

    /// <summary>返回本地版本 JSON（未缓存返回 null）。</summary>
    public JsonObject? LoadLocalVersionDetail(string id)
    {
        var json = Path.Combine(VersionDir(id), id + ".json");
        if (!File.Exists(json)) return null;
        try
        {
            return JsonNode.Parse(File.ReadAllText(json, Encoding.UTF8)) as JsonObject;
        }
        catch
        {
            return null;
        }
    }

    public string VersionDir(string id) => Path.Combine(_baseDir, "versions", id);

    public string ClientJar(string id) => Path.Combine(VersionDir(id), id + ".jar");

    public string AssetsDir() => Path.Combine(_baseDir, "assets");

    public string LibrariesDir() => Path.Combine(_baseDir, "libraries");

    /// <summary>
    /// 经镜像管理器拉取字符串：镜像健康走镜像；镜像请求失败立即熔断并回退官方原地址重试。
    /// </summary>
    private static string? FetchAuto(string url)
    {
        var primary = MirrorManager.Pick(url);
        try
        {
            return FetchString(primary);
        }
        catch (IOException)
        {
            if (primary != url)
            {
                MirrorManager.MarkDead();
                return FetchString(url);
            }
            throw;
        }
    }

    /// <summary>带重试的字符串拉取：应对瞬时网络故障，最多 3 次尝试，退避 300ms / 600ms。</summary>
    private static string FetchString(string url)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                return FetchStringOnce(url);
            }
            catch (Exception e)
            {
                last = e;
                if (attempt < 2) Thread.Sleep(300 * (attempt + 1));
            }
        }
        throw new IOException("拉取失败: " + url + " -> " + last?.Message, last);
    }

    private static string FetchStringOnce(string url)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var resp = Net.Client
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token)
            .GetAwaiter().GetResult();
        resp.EnsureSuccessStatusCode();
        return resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
    }
}
