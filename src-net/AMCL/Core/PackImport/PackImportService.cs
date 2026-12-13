using System.IO.Compression;
using System.Text.Json.Nodes;

namespace AMCL.Core.PackImport;

public enum PackKind
{
    /// <summary>梦鱼（DreamingFish）玩家端首次部署包。</summary>
    DfsDeployment,

    /// <summary>Modrinth 整合包（modrinth.index.json）。</summary>
    Modrinth,

    /// <summary>CurseForge 整合包（manifest.json，manifestType=minecraftModpack）。</summary>
    CurseForge,

    /// <summary>就是个 .minecraft 目录结构的压缩包 / 文件夹（PCL 最常见那种）。</summary>
    PlainInstance,

    Unknown,
}

/// <summary>探测结果：给用户看的摘要 + 导入需要的信息。</summary>
public sealed record PackProbe(
    PackKind Kind,
    string Title,
    string? McVersion,
    string? LoaderId,
    string? LoaderVersion,
    int FileCount,
    long TotalBytes,
    string Detail)
{
    public bool CanImport => Kind != PackKind.Unknown;
}

/// <summary>
/// 「导入整合包」的统一入口（2026-12-13 哥哥：PCL 怎么玩就怎么玩）。
/// <para>按内容识别四种包，分别走：梦鱼部署包 / Modrinth 包 / CurseForge 包 / 普通实例压缩包。</para>
/// </summary>
public static class PackImportService
{
    private static readonly string[] ZipExts = { ".zip", ".mrpack" };

    public static bool IsSupportedPath(string path)
        => Directory.Exists(path)
           || ZipExts.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>识别包里是什么，不落盘。</summary>
    public static PackProbe Probe(string path)
    {
        try
        {
            if (Directory.Exists(path)) return ProbeFolder(path);
            if (!File.Exists(path))
                return new PackProbe(PackKind.Unknown, "", null, null, null, 0, 0, "文件不存在");

            // 1) 梦鱼部署包
            var dfs = ServerPack.DeploymentPackage.Inspect(path);
            if (dfs != null)
            {
                return new PackProbe(PackKind.DfsDeployment,
                    dfs.Manifest.ProductName ?? dfs.Binding.ProjectId,
                    null, "fabric", null,
                    dfs.ManagedFiles.Count, dfs.ManagedBytes,
                    dfs.VerifySignature()
                        ? $"梦鱼托管整合包 · {dfs.Manifest.DisplayVersion}（签名已校验）"
                        : "梦鱼托管整合包（⚠️ 签名校验失败）");
            }

            using var zip = ZipFile.OpenRead(path);
            var entries = zip.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name))
                .Select(e => e.FullName.Replace('\\', '/'))
                .ToList();

            // 2) Modrinth
            var mrIndex = FindEntry(entries, "modrinth.index.json");
            if (mrIndex != null)
                return ProbeModrinth(path, entries);

            // 3) CurseForge
            var cfManifest = FindEntry(entries, "manifest.json");
            if (cfManifest != null)
            {
                var probe = ProbeCurseForge(zip, cfManifest);
                if (probe != null) return probe;
            }

            // 4) 普通实例压缩包
            return ProbePlainZip(path, zip, entries);
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "PackImportService.Probe " + path);
            return new PackProbe(PackKind.Unknown, "", null, null, null, 0, 0, "无法读取: " + ex.Message);
        }
    }

    // ---------------- Modrinth ----------------

    private static PackProbe ProbeModrinth(string path, List<string> entries)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.Entries.First(e =>
            e.FullName.Replace('\\', '/').EndsWith("modrinth.index.json", StringComparison.OrdinalIgnoreCase));
        using var reader = new StreamReader(entry.Open());
        var json = JsonNode.Parse(reader.ReadToEnd());
        var deps = json?.At("dependencies");

        var mc = deps?.Str("minecraft");
        string? loaderId = null, loaderVer = null;
        if (deps?.Str("fabric-loader") is { } f) { loaderId = "fabric"; loaderVer = f; }
        else if (deps?.Str("quilt-loader") is { } q) { loaderId = "quilt"; loaderVer = q; }
        else if (deps?.Str("neoforge") is { } n) { loaderId = "neoforge"; loaderVer = n; }
        else if (deps?.Str("forge") is { } fo) { loaderId = "forge"; loaderVer = fo; }

        var files = json?.Arr("files");
        long bytes = 0;
        foreach (var entryNode in files)
            bytes += entryNode.Long("fileSize");

        var name = json?.Str("name") ?? Path.GetFileNameWithoutExtension(path);
        return new PackProbe(PackKind.Modrinth, name, mc, loaderId, loaderVer,
            files?.Count ?? 0, bytes,
            $"Modrinth 整合包 · MC {mc} · {loaderId ?? "无加载器"} {loaderVer}");
    }

    // ---------------- CurseForge ----------------

    private static PackProbe? ProbeCurseForge(ZipArchive zip, string manifestPath)
    {
        var entry = zip.Entries.First(e =>
            e.FullName.Replace('\\', '/').Equals(manifestPath, StringComparison.OrdinalIgnoreCase));
        using var reader = new StreamReader(entry.Open());
        if (JsonNode.Parse(reader.ReadToEnd()) is not JsonObject o) return null;

        // 只认 CurseForge 整合包（别的软件也可能叫 manifest.json）
        if (!string.Equals(o.Str("manifestType"), "minecraftModpack", StringComparison.OrdinalIgnoreCase))
            return null;

        var mc = o.At("minecraft")?.Str("version");
        string? loaderId = null, loaderVer = null;
        foreach (var l in o.At("minecraft")?.Arr("modLoaders") ?? new JsonArray())
        {
            if (!l.Bool("primary")) continue;
            var id = l.Str("id") ?? "";      // 形如 forge-47.4.16 / fabric-0.19.4 / neoforge-21.1.80
            var dash = id.IndexOf('-');
            if (dash <= 0) continue;
            loaderId = id[..dash].ToLowerInvariant();
            loaderVer = id[(dash + 1)..];
        }

        var mods = o.Arr("files");
        return new PackProbe(PackKind.CurseForge, o.Str("name") ?? Path.GetFileNameWithoutExtension(manifestPath),
            mc, loaderId, loaderVer, mods.Count, 0,
            $"CurseForge 整合包 · MC {mc} · {loaderId ?? "无加载器"} {loaderVer}");
    }

    // ---------------- 普通实例包 ----------------

    private static PackProbe ProbePlainZip(string path, ZipArchive zip, List<string> entries)
    {
        var (versionId, mcVersion, loaderId) = SniffVersionFromEntries(entries);
        var mods = entries.Count(e => e.StartsWith("mods/", StringComparison.OrdinalIgnoreCase)
                                      && e.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));
        long bytes = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).Sum(e => e.Length);
        var name = Path.GetFileNameWithoutExtension(path);

        return new PackProbe(PackKind.PlainInstance, name, mcVersion ?? versionId, loaderId, null,
            entries.Count, bytes,
            versionId == null
                ? $"普通整合包 · 未包含版本信息（{entries.Count} 个文件，{mods} 个模组）"
                : $"普通整合包 · 版本 {versionId}（{entries.Count} 个文件，{mods} 个模组）");
    }

    private static PackProbe ProbeFolder(string path)
    {
        var files = Directory.EnumerateFiles(path, "*", SearchOption.TopDirectoryOnly).Select(Path.GetFileName).ToList();
        var hasMods = Directory.Exists(Path.Combine(path, "mods"))
                      || Directory.Exists(Path.Combine(path, "config"));
        var versionsDir = Path.Combine(path, "versions");
        string? versionId = null, mcVersion = null, loader = null;
        if (Directory.Exists(versionsDir))
        {
            foreach (var json in Directory.EnumerateFiles(versionsDir, "*.json", SearchOption.AllDirectories))
            {
                var dir = Path.GetFileName(Path.GetDirectoryName(json));
                if (!string.Equals(dir, Path.GetFileNameWithoutExtension(json), StringComparison.OrdinalIgnoreCase))
                    continue;
                versionId = dir;
                (mcVersion, loader) = SniffVersionJson(json);
                break;
            }
        }

        return new PackProbe(PackKind.PlainInstance, Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar)),
            mcVersion ?? versionId, loader, null, files.Count, 0,
            versionId == null
                ? (hasMods ? "普通整合包目录（未含版本信息）" : "目录里没看到 mods/config/versions，可能不是整合包")
                : $"普通整合包目录 · 版本 {versionId}");
    }

    /// <summary>从 zip 条目里嗅版本目录（versions/&lt;id&gt;/&lt;id&gt;.json）。</summary>
    private static (string? VersionId, string? McVersion, string? Loader) SniffVersionFromEntries(List<string> entries)
    {
        foreach (var e in entries)
        {
            var parts = e.Split('/');
            for (var i = 0; i + 2 < parts.Length; i++)
            {
                if (!string.Equals(parts[i], "versions", StringComparison.OrdinalIgnoreCase)) continue;
                var id = parts[i + 1];
                if (!string.Equals(parts[i + 2], id + ".json", StringComparison.OrdinalIgnoreCase)) continue;
                var lower = id.ToLowerInvariant();
                var loader = lower.Contains("fabric") ? "fabric"
                    : lower.Contains("neoforge") ? "neoforge"
                    : lower.Contains("forge") ? "forge"
                    : lower.Contains("quilt") ? "quilt" : null;
                return (id, id, loader);
            }
        }
        return (null, null, null);
    }

    private static (string? McVersion, string? Loader) SniffVersionJson(string jsonPath)
    {
        try
        {
            var json = JsonNode.Parse(File.ReadAllText(jsonPath));
            var id = json?.Str("id") ?? "";
            var main = json?.Str("mainClass")?.ToLowerInvariant() ?? "";
            var loader = id.Contains("fabric", StringComparison.OrdinalIgnoreCase) || main.Contains("fabric") ? "fabric"
                : id.Contains("neoforge", StringComparison.OrdinalIgnoreCase) || main.Contains("neoforge") ? "neoforge"
                : id.Contains("forge", StringComparison.OrdinalIgnoreCase) || main.Contains("forge") ? "forge"
                : id.Contains("quilt", StringComparison.OrdinalIgnoreCase) || main.Contains("quilt") ? "quilt" : null;
            var inherits = json?.Str("inheritsFrom");
            return (inherits ?? id, loader);
        }
        catch
        {
            return (null, null);
        }
    }

    private static string? FindEntry(List<string> entries, string fileName)
        => entries.FirstOrDefault(e =>
            e.EndsWith("/" + fileName, StringComparison.OrdinalIgnoreCase)
            || e.Equals(fileName, StringComparison.OrdinalIgnoreCase));
}
