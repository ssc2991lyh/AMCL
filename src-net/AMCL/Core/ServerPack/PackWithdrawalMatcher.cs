using System.IO.Compression;
using System.Text.Json.Nodes;

namespace AMCL.Core.ServerPack;

/// <summary>
/// 撤回匹配：找出本地「被服主撤回的问题版本」副本。
/// <para>匹配规则照抄梦鱼：sha256 相等即命中；模组类条目（<c>componentId</c> 非空或
/// <c>mods/*.jar</c>）在整个 <c>mods/</c> 目录里按 **contentId + version** 也能认出改了名的副本。</para>
/// </summary>
public static class PackWithdrawalMatcher
{
    public sealed record Hit(string Path, PackWithdrawal Withdrawal, PackWithdrawalItem Item);

    /// <summary>扫描实例，返回命中的本地副本（path 为相对实例根、正斜杠）。</summary>
    public static List<Hit> FindHits(string instanceRoot, IReadOnlyList<PackWithdrawal> withdrawals)
    {
        var hits = new List<Hit>();
        if (withdrawals.Count == 0) return hits;

        foreach (var withdrawal in withdrawals)
        {
            foreach (var item in withdrawal.Items)
            {
                if (item.ModScoped)
                {
                    // 模组：整目录扫 jar，按 sha256 或 (componentId+version) 认
                    var modsDir = Path.Combine(instanceRoot, "mods");
                    if (!Directory.Exists(modsDir)) continue;
                    foreach (var jar in Directory.EnumerateFiles(modsDir, "*.jar", SearchOption.TopDirectoryOnly))
                    {
                        if (MatchesFile(jar, item, readMetadata: true))
                        {
                            var rel = "mods/" + Path.GetFileName(jar);
                            if (hits.All(h => !string.Equals(h.Path, rel, StringComparison.OrdinalIgnoreCase)))
                                hits.Add(new Hit(rel, withdrawal, item));
                        }
                    }
                    continue;
                }

                // 普通文件：只看这条路径
                var exact = Path.Combine(instanceRoot, item.Path.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(exact) && MatchesFile(exact, item, readMetadata: false))
                    hits.Add(new Hit(Normalize(item.Path), withdrawal, item));
            }
        }

        return hits;
    }

    private static bool MatchesFile(string file, PackWithdrawalItem item, bool readMetadata)
    {
        // 1. 内容哈希是硬证据
        if (!string.IsNullOrEmpty(item.Sha256)
            && string.Equals(PackObjectClient.Sha256Of(file), item.Sha256, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!readMetadata) return false;

        // 2. 模组还按 componentId + version 认（同一版本被改名/重下）
        var (id, version) = ReadModIdentity(file);
        if (string.IsNullOrEmpty(id)) return false;
        if (!string.IsNullOrEmpty(item.ComponentId)
            && !string.Equals(id, item.ComponentId, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.IsNullOrEmpty(item.Version)
            && !string.Equals(version, item.Version, StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    /// <summary>读模组 id/version：优先 fabric.mod.json，退而查 META-INF/mods.toml、quilt.mod.json。</summary>
    public static (string? Id, string? Version) ReadModIdentity(string jarPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(jarPath);
            var fabric = FindEntry(zip, "fabric.mod.json");
            if (fabric != null && ParseJson(fabric) is JsonObject f)
                return (f.Str("id"), f.Str("version"));

            var quilt = FindEntry(zip, "quilt.mod.json");
            if (quilt != null && ParseJson(quilt) is JsonObject q
                && q.At("quilt_loader") is JsonObject ql)
                return (ql.Str("id"), ql.At("version")?.ToString());

            var toml = FindEntry(zip, "META-INF/mods.toml");
            if (toml != null)
            {
                using var reader = new StreamReader(toml.Open());
                var text = reader.ReadToEnd();
                var modId = FirstMatch(text, "modId");
                var version = FirstMatch(text, "version");
                return (modId, version);
            }
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "PackWithdrawalMatcher.ReadModIdentity " + jarPath);
        }
        return (null, null);
    }

    private static ZipArchiveEntry? FindEntry(ZipArchive zip, string name)
        => zip.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/'), name, StringComparison.OrdinalIgnoreCase));

    private static JsonNode? ParseJson(ZipArchiveEntry entry)
    {
        using var reader = new StreamReader(entry.Open());
        return JsonNode.Parse(reader.ReadToEnd());
    }

    private static string? FirstMatch(string text, string key)
    {
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith(key, StringComparison.OrdinalIgnoreCase)) continue;
            var eq = trimmed.IndexOf('=');
            if (eq < 0) continue;
            return trimmed[(eq + 1)..].Trim().Trim('"', '\'');
        }
        return null;
    }

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');
}
