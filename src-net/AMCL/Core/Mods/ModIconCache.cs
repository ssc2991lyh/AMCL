using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace AMCL.Core.Mods;

/// <summary>模组图标在本地缓存成文件（BitmapImage 从文件建，重启后还在，不用每次联网）。</summary>
public static class ModIconCache
{
    /// <summary>缓存目录：<c>%APPDATA%\AMCL\cache\modicons</c>。</summary>
    public static string RootDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AMCL", "cache", "modicons");

    /// <summary>缓存键 → 本地文件路径（不同项目、不同来源用不同 key）。</summary>
    private static string PathFor(string key, string? url)
    {
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
        // 扩展名照抄 URL：Modrinth 给的是 .webp（CDN 只出 webp），Win11 的 WIC 能解
        var ext = ".img";
        if (!string.IsNullOrEmpty(url))
        {
            var dot = url.LastIndexOf('.');
            var q = url.IndexOf('?');
            if (dot > 0)
            {
                var raw = url[(dot + 1)..(q > dot ? q : url.Length)].ToLowerInvariant();
                if (raw is "png" or "jpg" or "jpeg" or "webp" or "gif" or "bmp") ext = "." + raw;
            }
        }
        return Path.Combine(RootDir, hash + ext);
    }

    /// <summary>已经缓存过就返回本地路径，否则 null。<b>同步</b>——列表刷新时直接取。</summary>
    public static string? TryGet(string key, string? url = null)
    {
        var path = PathFor(key, url);
        if (File.Exists(path)) return path;
        // 扩展名可能和上次记录的不一样（URL 变了），扫一遍同 hash 前缀
        try
        {
            if (!Directory.Exists(RootDir)) return null;
            var hash = Path.GetFileNameWithoutExtension(path);
            foreach (var f in Directory.EnumerateFiles(RootDir, hash + ".*"))
                return f;
        }
        catch
        {
            // 目录不可读就当没有
        }
        return null;
    }

    /// <summary>没有就下载。返回本地路径；失败返回 null（不抛，图标缺一个不影响列表）。</summary>
    public static async Task<string?> EnsureAsync(string key, string? url, CancellationToken ct = default)    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var cached = TryGet(key, url);
        if (cached != null) return cached;

        var dest = PathFor(key, url);
        try
        {
            Directory.CreateDirectory(RootDir);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            using var resp = await Net.Client.GetAsync(url, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
            if (bytes.Length == 0) return null;
            await File.WriteAllBytesAsync(dest, bytes, cts.Token).ConfigureAwait(false);
            return dest;
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "ModIconCache.EnsureAsync(" + url + ")");
            return null;
        }
    }

    /// <summary>
    /// 从 jar 里把 mod 自己的那张图标抽出来（<c>mods.toml</c> 的 logoFile /
    /// <c>fabric.mod.json</c> 的 icon）。<b>不联网</b>，而且一定是这个模组的图。
    /// <para>PCL 也是这么干的（ModLocalComp：<c>jar.GetEntry(logoFile)</c> 后写进缓存）。</para>
    /// </summary>
    public static string? EnsureFromJar(string jarPath, string? entryName, string key)
    {
        var hit = TryGet(key);
        if (hit != null) return hit;
        if (string.IsNullOrWhiteSpace(entryName)) return null;

        try
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(jarPath);
            var entry = zip.GetEntry(entryName!)
                        ?? zip.Entries.FirstOrDefault(e => string.Equals(
                            e.FullName, entryName, StringComparison.OrdinalIgnoreCase));
            if (entry == null || entry.Length == 0) return null;

            Directory.CreateDirectory(RootDir);
            var dest = PathFor(key, entryName);
            using (var src = entry.Open())
            using (var fs = File.Create(dest))
                src.CopyTo(fs);
            Helpers.DebugLog.Write($"图标: 从 jar 抽出 {entryName} → {Path.GetFileName(dest)}");
            return dest;
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "ModIconCache.EnsureFromJar(" + jarPath + ", " + entryName + ")");
            return null;
        }
    }

    /// <summary>
    /// 服务器图标：servers.dat 里存的 base64（就是 PNG 的字节），解码落缓存。
    /// <para>PCL 的做法一致（ImageLoaderHelper.SetServerLogoAsync → 解 base64）。</para>
    /// </summary>
    public static string? EnsureFromBase64(string key, string? base64)
    {
        var hit = TryGet(key);
        if (hit != null) return hit;
        if (string.IsNullOrWhiteSpace(base64)) return null;

        try
        {
            // 可能带 data URI 前缀（"data:image/png;base64,..."），剥掉
            var payload = base64.Contains(',')
                ? base64[(base64.IndexOf(',') + 1)..]
                : base64;
            var bytes = Convert.FromBase64String(payload);
            if (bytes.Length == 0) return null;

            Directory.CreateDirectory(RootDir);
            var dest = PathFor(key, ".png");
            File.WriteAllBytes(dest, bytes);
            return dest;
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "ModIconCache.EnsureFromBase64(" + key + ")");
            return null;
        }
    }

    /// <summary>
    /// 内置的默认服务器图标（MC 多人游戏菜单那张草山图，PCL 也内置了同一张）。
    /// 服务器没设图标 / base64 解不出来时兜底——总比一个空洞好看。
    /// </summary>
    public static string DefaultServerIcon
    {
        get
        {
            var dest = Path.Combine(RootDir, "default-server.png");
            if (File.Exists(dest)) return dest;
            try
            {
                using var stream = typeof(ModIconCache).Assembly
                    .GetManifestResourceStream("AMCL.Assets.DefaultServer.png");
                if (stream == null)
                {
                    Helpers.DebugLog.Write("默认服务器图标资源缺失（AMCL.Assets.DefaultServer.png）");
                    return "";
                }
                Directory.CreateDirectory(RootDir);
                using var file = File.Create(dest);
                stream.CopyTo(file);
                return dest;
            }
            catch (Exception ex)
            {
                Helpers.DebugLog.Write(ex, "ModIconCache.DefaultServerIcon");
                return "";
            }
        }
    }
}
