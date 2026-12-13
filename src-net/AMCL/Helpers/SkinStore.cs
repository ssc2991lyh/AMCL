using System.Net;
using AMCL.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;

namespace AMCL.Helpers;

/// <summary>
/// 皮肤 / 披风贴图缓存与渲染。
/// 缓存位置：&lt;baseDir&gt;\skins\&lt;uuid&gt;.png、&lt;baseDir&gt;\capes\&lt;uuid&gt;.png。
/// 下载内容必须过 PNG 魔数校验才写盘——否则一次网络事故（返回错误页）会永久毒化该账号，
/// 之后"文件存在"导致永不重下，表现为头像/皮肤永远空白。
/// </summary>
public static class SkinStore
{
    // ---------- 头像 ----------

    /// <summary>头像位图源；无皮肤 / 下载失败 / 渲染失败均返回 null（调用方退首字母）。</summary>
    public static async Task<SoftwareBitmapSource?> LoadHeadAsync(
        DispatcherQueue? queue, string baseDir, string? skinUrl, string uuid, int size = 128)
    {
        var png = await EnsurePngAsync(baseDir, "skins", skinUrl, uuid).ConfigureAwait(false);
        if (png == null) return null;
        var bmp = await SkinRenderer.RenderHeadAsync(png, size).ConfigureAwait(false);
        if (bmp == null)
        {
            DebugLog.Write($"head {uuid}: render failed size={size}");
            return null;
        }
        return await ToSourceAsync(queue, bmp, $"head {uuid}").ConfigureAwait(false);
    }

    // ---------- 本地皮肤文件（离线账户自定义，2026-12-13 哥哥标注） ----------

    /// <summary>从本地 png 渲染头像（离线账户自定义皮肤）。</summary>
    public static async Task<SoftwareBitmapSource?> LoadHeadFromLocalAsync(
        DispatcherQueue? queue, string skinPath, int size = 128)
    {
        var png = File.ReadAllBytes(skinPath);
        var bmp = await SkinRenderer.RenderHeadAsync(png, size).ConfigureAwait(false);
        return bmp == null ? null : await ToSourceAsync(queue, bmp, "local head").ConfigureAwait(false);
    }

    /// <summary>从本地 png 渲染全身立绘（离线账户自定义皮肤）。</summary>
    public static async Task<SoftwareBitmapSource?> LoadBodyFromLocalAsync(
        DispatcherQueue? queue, string skinPath, int scale = 10)
    {
        var png = File.ReadAllBytes(skinPath);
        var bmp = await SkinRenderer.RenderBodyAsync(png, scale).ConfigureAwait(false);
        return bmp == null ? null : await ToSourceAsync(queue, bmp, "local body").ConfigureAwait(false);
    }

    /// <summary>离线账号默认头像（内嵌 Steve/Alex，按 UUID 奇偶选，规则同 PCL McSkinSex）。</summary>
    public static async Task<SoftwareBitmapSource?> LoadDefaultHeadAsync(
        DispatcherQueue? queue, string uuid, int size = 128)
    {
        var png = DefaultSkins.SkinBytes(uuid);
        if (png == null)
        {
            DebugLog.Write($"default head {uuid}: embedded skin missing");
            return null;
        }
        var bmp = await SkinRenderer.RenderHeadAsync(png, size).ConfigureAwait(false);
        return bmp == null ? null : await ToSourceAsync(queue, bmp, $"default head {uuid}").ConfigureAwait(false);
    }

    // ---------- 全身立绘 ----------

    /// <summary>全身正面立绘（16×32 格，放大 scale 倍）。</summary>
    public static async Task<SoftwareBitmapSource?> LoadBodyAsync(
        DispatcherQueue? queue, string baseDir, string? skinUrl, string uuid, int scale = 10)
    {
        var png = await EnsurePngAsync(baseDir, "skins", skinUrl, uuid).ConfigureAwait(false);
        if (png == null) return null;
        var bmp = await SkinRenderer.RenderBodyAsync(png, scale).ConfigureAwait(false);
        if (bmp == null)
        {
            DebugLog.Write($"body {uuid}: render failed");
            return null;
        }
        return await ToSourceAsync(queue, bmp, $"body {uuid}").ConfigureAwait(false);
    }

    /// <summary>离线账号默认全身（Steve/Alex）。</summary>
    public static async Task<SoftwareBitmapSource?> LoadDefaultBodyAsync(
        DispatcherQueue? queue, string uuid, int scale = 10)
    {
        var png = DefaultSkins.SkinBytes(uuid);
        if (png == null) return null;
        var bmp = await SkinRenderer.RenderBodyAsync(png, scale).ConfigureAwait(false);
        return bmp == null ? null : await ToSourceAsync(queue, bmp, $"default body {uuid}").ConfigureAwait(false);
    }

    // ---------- 披风 ----------

    /// <summary>披风预览（裁出正面图案再放大）；无披风返回 null（UI 显示"未设置披风"）。</summary>
    public static async Task<SoftwareBitmapSource?> LoadCapeAsync(
        DispatcherQueue? queue, string baseDir, string? capeUrl, string uuid, int scale = 10)
    {
        var png = await EnsurePngAsync(baseDir, "capes", capeUrl, uuid).ConfigureAwait(false);
        if (png == null) return null;
        var bmp = await SkinRenderer.RenderCapeAsync(png, scale).ConfigureAwait(false);
        if (bmp == null)
        {
            DebugLog.Write($"cape {uuid}: render failed");
            return null;
        }
        return await ToSourceAsync(queue, bmp, $"cape {uuid}").ConfigureAwait(false);
    }

    // ---------- 缓存 ----------

    /// <summary>
    /// 取贴图字节：缓存命中先验 PNG 魔数，坏了就删了重下；
    /// 下载结果不是 PNG 一律不落盘。下载失败返回 null。
    /// </summary>
    private static async Task<byte[]?> EnsurePngAsync(string baseDir, string subdir, string? url, string uuid)
    {
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(uuid)) return null;
        try
        {
            var dir = Path.Combine(baseDir, subdir);
            Directory.CreateDirectory(dir);
            var cache = Path.Combine(dir, uuid + ".png");

            var cacheState = "miss";
            byte[]? bytes = null;
            if (File.Exists(cache))
            {
                var cached = File.ReadAllBytes(cache);
                if (IsPng(cached)) { bytes = cached; cacheState = "hit"; }
                else TryDelete(cache);
            }
            if (bytes == null)
            {
                var png = await DownloadAsync(url).ConfigureAwait(false);
                if (png == null || !IsPng(png))
                {
                    DebugLog.Write($"{subdir} {uuid}: download failed (null or not PNG) url={url}");
                    return null;
                }
                File.WriteAllBytes(cache, png);
                bytes = png;
            }
            DebugLog.Write($"{subdir} {uuid}: cache={cacheState} bytes={bytes.Length}");
            return bytes;
        }
        catch (Exception ex)
        {
            DebugLog.Write(ex, $"{subdir} {uuid} load");
            return null;
        }
    }

    /// <summary>PNG 魔数校验（\x89PNG\r\n\x1a\n）。</summary>
    private static bool IsPng(byte[] d)
        => d.Length > 24 && d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47;

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { /* 占用中下次再清 */ }
    }

    private static async Task<byte[]?> DownloadAsync(string url)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var resp = await Net.Client.GetAsync(url).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.NotFound) return null;
                resp.EnsureSuccessStatusCode();
                return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }
            catch when (attempt < 2)
            {
                await Task.Delay(300 * (attempt + 1)).ConfigureAwait(false);
            }
        }
        DebugLog.Write($"skin download: 3 attempts failed url={url}");
        return null;
    }

    /// <summary>删贴图缓存（换皮肤 / 刷新档案后强制重拉），皮肤与披风一起清。</summary>
    public static void Invalidate(string baseDir, string uuid)
    {
        TryDelete(Path.Combine(baseDir, "skins", uuid + ".png"));
        TryDelete(Path.Combine(baseDir, "capes", uuid + ".png"));
    }

    /// <summary>
    /// SoftwareBitmap → SoftwareBitmapSource，且必须在 UI 线程上调 SetBitmapAsync。
    /// ⚠️ SoftwareBitmapSource 是 XAML 类型、有线程亲和性：在 ConfigureAwait(false) 后的
    /// 线程池上直接调会抛线程亲和异常（2026-10-24 实测踩坑，异常被上层 catch 吞掉后
    /// 表现为"下载成功但头像永远不显示"）。用 TCS 把这一步搬回 dispatcher。
    /// </summary>
    private static async Task<SoftwareBitmapSource?> ToSourceAsync(
        DispatcherQueue? queue, SoftwareBitmap bmp, string label)
    {
        var tcs = new TaskCompletionSource<SoftwareBitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = queue?.TryEnqueue(async () =>
        {
            try
            {
                var source = new SoftwareBitmapSource();
                await source.SetBitmapAsync(bmp).AsTask().ConfigureAwait(false);
                tcs.TrySetResult(source);
            }
            catch (Exception ex)
            {
                DebugLog.Write(ex, $"{label} SetBitmapAsync");
                tcs.TrySetResult(null);
            }
        }) ?? false;

        if (!queued)
        {
            // 没有 dispatcher（理论上不会）：退化为当前线程直试，失败即 null
            try
            {
                var source = new SoftwareBitmapSource();
                await source.SetBitmapAsync(bmp).AsTask().ConfigureAwait(false);
                return source;
            }
            catch (Exception ex)
            {
                DebugLog.Write(ex, $"{label} SetBitmapAsync(no queue)");
                return null;
            }
        }
        return await tcs.Task.ConfigureAwait(false);
    }
}
