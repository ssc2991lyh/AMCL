using System.IO.Compression;
using System.Security.Cryptography;

namespace AMCL.Core.ServerPack;

/// <summary>
/// 从梦鱼对象服务器按内容寻址下载单个文件：<c>{baseUrl}/v1/objects/sha256/{sha256}</c>。
/// <para>落地必须原子：先写 <c>.part</c>，校验 size + sha256 通过才 rename——半截文件被当有效
/// jar 用是唯一会真出事的地方（2026-12-13）。</para>
/// </summary>
public static class PackObjectClient
{
    public const string ObjectsPrefix = "/v1/objects/sha256/";

    public static string UrlFor(string baseUrl, string sha256)
        => baseUrl.TrimEnd('/') + ObjectsPrefix + sha256;

    /// <summary>下载并校验到 <paramref name="targetPath"/>（父目录自动创建）。</summary>
    public static async Task DownloadAsync(string baseUrl, PackFile file, string targetPath,
        IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
        var part = targetPath + ".part";

        try
        {
            using var response = await Net.Client
                .GetAsync(UrlFor(baseUrl, file.Sha256), HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var target = File.Create(part))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    total += read;
                    if (file.Size > 0)
                        progress?.Report(Math.Min(1d, (double)total / file.Size));
                }
            }

            var info = new FileInfo(part);
            if (file.Size > 0 && info.Length != file.Size)
                throw new IOException($"文件大小不符：{file.Path}（期望 {file.Size}，实际 {info.Length}）");

            var actual = await Sha256Async(part, ct).ConfigureAwait(false);
            if (!string.Equals(actual, file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"校验失败：{file.Path}（sha256 不匹配）");

            File.Move(part, targetPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { /* 忽略 */ }
            throw;
        }
    }

    public static async Task<string> Sha256Async(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string Sha256Of(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
