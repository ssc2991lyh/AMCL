using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace AMCL.Helpers;

/// <summary>解码后的皮肤像素（BGRA8 预乘，行优先）。</summary>
public readonly record struct SkinPixels(byte[] Data, int Width, int Height);

/// <summary>
/// Minecraft 皮肤渲染：头部头像 + 全身正面立绘。
/// 全部按「格」为坐标单位（原版皮肤 64×64 = 8×8 格/面），HD 皮肤（128×128 等）
/// 用 <c>g = 宽 / 64</c> 放大源坐标，因此同一套坐标对 64/128/256 都成立。
/// 覆盖层（帽子/外套/袖子/裤腿）一律整块 source-over 合成，透明像素自然透出底层。
///
/// 像素拼装拆成纯函数（<see cref="TryCompositeHead"/> / <see cref="TryCompositeBody"/>）：
/// 只吃 byte[]、不碰 WinRT，冒烟里可以直接断言坐标与像素，不必起 GUI。
/// </summary>
public static class SkinRenderer
{
    /// <summary>全身立绘的格尺寸（16 格宽 × 32 格高，正面视角）。</summary>
    public const int BodyGridWidth = 16;
    public const int BodyGridHeight = 32;

    // ---------- 对外：渲染成位图 ----------

    /// <summary>渲染头像（8×8 头部 + 帽子层），最近邻放大到 size×size。</summary>
    public static async Task<SoftwareBitmap?> RenderHeadAsync(byte[] skinPng, int size = 128)
    {
        if (size <= 0 || size > 512) size = 128;
        var skin = await DecodeAsync(skinPng).ConfigureAwait(false);
        if (skin is not { } s) return null;
        var pixels = TryCompositeHead(s, size);
        if (pixels == null)
        {
            DebugLog.Write($"SkinRenderer head: invalid skin size {s.Width}x{s.Height}");
            return null;
        }
        return await EncodeAsync(pixels, size, size).ConfigureAwait(false);
    }

    /// <summary>渲染全身正面立绘（16×32 格），最近邻放大 scale 倍（默认 10 → 160×320）。</summary>
    public static async Task<SoftwareBitmap?> RenderBodyAsync(byte[] skinPng, int scale = 10)
    {
        if (scale < 1 || scale > 40) scale = 10;
        var skin = await DecodeAsync(skinPng).ConfigureAwait(false);
        if (skin is not { } s) return null;
        var pixels = TryCompositeBody(s, scale);
        if (pixels == null)
        {
            DebugLog.Write($"SkinRenderer body: invalid skin size {s.Width}x{s.Height}");
            return null;
        }
        return await EncodeAsync(pixels, BodyGridWidth * scale, BodyGridHeight * scale)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 渲染披风预览：标准披风贴图（64×32 / 46×22）内容在 (1,1) 起 10×16 的正面区域，
    /// 裁这块再放大，画面里就不会有一圈透明留白；非标准图（尺寸不够）退化为整张显示。
    /// </summary>
    public static async Task<SoftwareBitmap?> RenderCapeAsync(byte[] capePng, int scale = 10)
    {
        if (scale < 1 || scale > 20) scale = 10;
        var cape = await DecodeAsync(capePng).ConfigureAwait(false);
        if (cape is not { } c) return null;
        var pixels = TryCompositeCape(c, scale, out var w, out var h);
        if (pixels == null)
        {
            DebugLog.Write($"SkinRenderer cape: invalid cape image {c.Width}x{c.Height}");
            return null;
        }
        return await EncodeAsync(pixels, w, h).ConfigureAwait(false);
    }

    /// <summary>解码 PNG 为 BGRA8 预乘像素；失败返回 null。</summary>
    public static async Task<SkinPixels?> DecodeAsync(byte[] png)
    {
        try
        {
            using var ms = new InMemoryRandomAccessStream();
            await ms.WriteAsync(png.AsBuffer()).AsTask().ConfigureAwait(false);
            ms.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(ms).AsTask().ConfigureAwait(false);
            var bmp = await decoder
                .GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied)
                .AsTask().ConfigureAwait(false);
            var w = bmp.PixelWidth;
            var h = bmp.PixelHeight;
            var data = new byte[w * h * 4];
            bmp.CopyToBuffer(data.AsBuffer());
            return new SkinPixels(data, w, h);
        }
        catch (Exception ex)
        {
            DebugLog.Write(ex, "SkinRenderer.DecodeAsync");
            return null;
        }
    }

    private static async Task<SoftwareBitmap?> EncodeAsync(byte[] pixels, int width, int height)
    {
        try
        {
            // 经 PNG 编解码往返产出 SoftwareBitmap（CreateCopyFromBuffer 的投影重载签名不稳，绕开）
            using var ms = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, ms)
                .AsTask().ConfigureAwait(false);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)width, (uint)height, 96, 96, pixels);
            await encoder.FlushAsync().AsTask().ConfigureAwait(false);
            ms.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(ms).AsTask().ConfigureAwait(false);
            return await decoder
                .GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied)
                .AsTask().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            DebugLog.Write(ex, "SkinRenderer.EncodeAsync");
            return null;
        }
    }

    // ---------- 纯像素：头部 ----------

    /// <summary>8×8 头部 + 帽子层，最近邻放大为 size×size。皮肤小于 64×32 返回 null。</summary>
    public static byte[]? TryCompositeHead(SkinPixels skin, int size)
    {
        if (size <= 0) return null;
        var g = GridScale(skin);
        if (g < 1) return null;

        var side = 8 * g;
        var head = new byte[side * side * 4];
        Blit(head, side, side, 0, 0, skin, X(8, g), Y(8, g), side, side, false);
        // 帽子层：现代皮肤才有（64×32 旧格式该区域是全透明，坐标越界会被 Blit 跳过）
        Blit(head, side, side, 0, 0, skin, X(40, g), Y(8, g), side, side, false);

        return ResizeNearest(head, side, side, size, size);
    }

    // ---------- 纯像素：全身 ----------

    /// <summary>
    /// 16×32 格正面立绘：头 / 身体 / 双臂 / 双腿，各叠一层覆盖层（帽子/外套/袖子/裤腿）。
    /// 64×32 旧格式没有独立的左肢贴图和覆盖层：左臂左腿按右肢水平镜像补出来。
    /// </summary>
    public static byte[]? TryCompositeBody(SkinPixels skin, int scale)
    {
        if (scale < 1) return null;
        var g = GridScale(skin);
        if (g < 1) return null;

        // 现代格式判定：有下半张（hat/lower）才有 64×64 的覆盖层与独立左肢
        var modern = skin.Height >= 64 * g;

        var mw = BodyGridWidth * g;
        var mh = BodyGridHeight * g;
        var mid = new byte[mw * mh * 4]; // 全 0 = 透明

        // 头（4,0）+ 帽子覆盖
        Blit(mid, mw, mh, X(4, g), Y(0, g), skin, X(8, g), Y(8, g), X(8, g), Y(8, g), false);
        if (modern)
            Blit(mid, mw, mh, X(4, g), Y(0, g), skin, X(40, g), Y(8, g), X(8, g), Y(8, g), false);

        // 右臂（0,8）+ 右袖。正面贴图在 (44,20)，覆盖层在 (44,36)
        // ⚠️ 四肢的「正面」都在各肢块 4×16 区块的 (4,4) 起 —— 早前写成 (40,16)，
        //    取到的是顶面与侧面的交界，渲染出来是一块错位的杂色（2026-11-13 修）。
        Blit(mid, mw, mh, X(0, g), Y(8, g), skin, X(44, g), Y(20, g), X(4, g), Y(12, g), false);
        if (modern)
            Blit(mid, mw, mh, X(0, g), Y(8, g), skin, X(44, g), Y(36, g), X(4, g), Y(12, g), false);

        // 身体（4,8）+ 外套
        Blit(mid, mw, mh, X(4, g), Y(8, g), skin, X(20, g), Y(20, g), X(8, g), Y(12, g), false);
        if (modern)
            Blit(mid, mw, mh, X(4, g), Y(8, g), skin, X(20, g), Y(36, g), X(8, g), Y(12, g), false);

        // 左臂（12,8）+ 左袖；正面贴图在 (36,52)，覆盖层在 (52,52)。旧格式镜像右臂
        if (modern)
        {
            Blit(mid, mw, mh, X(12, g), Y(8, g), skin, X(36, g), Y(52, g), X(4, g), Y(12, g), false);
            Blit(mid, mw, mh, X(12, g), Y(8, g), skin, X(52, g), Y(52, g), X(4, g), Y(12, g), false);
        }
        else
        {
            Blit(mid, mw, mh, X(12, g), Y(8, g), skin, X(44, g), Y(20, g), X(4, g), Y(12, g), true);
        }

        // 右腿（4,20）+ 右裤；正面贴图在 (4,20)，覆盖层在 (4,36)
        Blit(mid, mw, mh, X(4, g), Y(20, g), skin, X(4, g), Y(20, g), X(4, g), Y(12, g), false);
        if (modern)
            Blit(mid, mw, mh, X(4, g), Y(20, g), skin, X(4, g), Y(36, g), X(4, g), Y(12, g), false);

        // 左腿（8,20）+ 左裤；正面贴图在 (20,52)，覆盖层在 (4,52)。旧格式镜像右腿
        if (modern)
        {
            Blit(mid, mw, mh, X(8, g), Y(20, g), skin, X(20, g), Y(52, g), X(4, g), Y(12, g), false);
            Blit(mid, mw, mh, X(8, g), Y(20, g), skin, X(4, g), Y(52, g), X(4, g), Y(12, g), false);
        }
        else
        {
            Blit(mid, mw, mh, X(8, g), Y(20, g), skin, X(4, g), Y(20, g), X(4, g), Y(12, g), true);
        }

        return ResizeNearest(mid, mw, mh, BodyGridWidth * scale, BodyGridHeight * scale);
    }

    // ---------- 纯像素：披风 ----------

    /// <summary>
    /// 披风预览像素：标准图裁 (1,1) 起 10×16 的正面区域后放大；尺寸不够就整张放大。
    /// 输出过大（>1024px）返回 null，避免异常大图把内存撑爆。
    /// </summary>
    public static byte[]? TryCompositeCape(SkinPixels cape, int scale, out int outW, out int outH)
    {
        outW = 0;
        outH = 0;
        if (scale < 1) return null;

        var crop = cape.Width >= 22 && cape.Height >= 17;
        var sw = crop ? 10 : cape.Width;
        var sh = crop ? 16 : cape.Height;
        var sx = crop ? 1 : 0;
        var sy = crop ? 1 : 0;
        if (sw <= 0 || sh <= 0) return null;

        var w = sw * scale;
        var h = sh * scale;
        if (w > 1024 || h > 1024) return null;

        var tmp = new byte[sw * sh * 4];
        for (var y = 0; y < sh; y++)
        for (var x = 0; x < sw; x++)
        {
            var s = ((sy + y) * cape.Width + (sx + x)) * 4;
            var d = (y * sw + x) * 4;
            tmp[d] = cape.Data[s];
            tmp[d + 1] = cape.Data[s + 1];
            tmp[d + 2] = cape.Data[s + 2];
            tmp[d + 3] = cape.Data[s + 3];
        }

        outW = w;
        outH = h;
        return ResizeNearest(tmp, sw, sh, w, h);
    }

    // ---------- 基础操作 ----------

    /// <summary>皮肤缩放倍率：宽 / 64（64→1、128→2）。小于 64 宽视为非法，返回 0。</summary>
    public static int GridScale(SkinPixels skin)
    {
        if (skin.Width < 64 || skin.Height < 32) return 0;
        return Math.Max(1, skin.Width / 64);
    }

    private static int X(int grid, int g) => grid * g;
    private static int Y(int grid, int g) => grid * g;

    /// <summary>
    /// 把源皮肤的一块区域合成到目标画布。坐标为像素；越界部分自动跳过
    /// （旧格式没有下半张，覆盖层坐标落在图外也不会炸）。
    /// 预乘 BGRA 的 source-over：a=0 跳过、a=255 直接覆盖、其余按 alpha 加权。
    /// </summary>
    private static void Blit(byte[] dst, int dstW, int dstH, int dx, int dy,
        SkinPixels src, int sx, int sy, int bw, int bh, bool mirror)
    {
        for (var y = 0; y < bh; y++)
        {
            var ty = dy + y;
            if (ty < 0 || ty >= dstH) continue;
            var srow = sy + y;
            if (srow < 0 || srow >= src.Height) continue;
            for (var x = 0; x < bw; x++)
            {
                var tx = dx + x;
                if (tx < 0 || tx >= dstW) continue;
                var scol = mirror ? sx + (bw - 1 - x) : sx + x;
                if (scol < 0 || scol >= src.Width) continue;

                var sIdx = (srow * src.Width + scol) * 4;
                var dIdx = (ty * dstW + tx) * 4;
                var a = src.Data[sIdx + 3];
                if (a == 0) continue;
                if (a == 255)
                {
                    Array.Copy(src.Data, sIdx, dst, dIdx, 4);
                    continue;
                }
                var inv = 255 - a;
                dst[dIdx] = (byte)(src.Data[sIdx] + dst[dIdx] * inv / 255);
                dst[dIdx + 1] = (byte)(src.Data[sIdx + 1] + dst[dIdx + 1] * inv / 255);
                dst[dIdx + 2] = (byte)(src.Data[sIdx + 2] + dst[dIdx + 2] * inv / 255);
                dst[dIdx + 3] = (byte)(a + dst[dIdx + 3] * inv / 255);
            }
        }
    }

    /// <summary>最近邻放大（保留像素风），不让 GDI 做平滑把皮肤糊掉。</summary>
    private static byte[] ResizeNearest(byte[] src, int srcW, int srcH, int dstW, int dstH)
    {
        var dst = new byte[dstW * dstH * 4];
        for (var y = 0; y < dstH; y++)
        {
            var sy = y * srcH / dstH;
            for (var x = 0; x < dstW; x++)
            {
                var sx = x * srcW / dstW;
                Array.Copy(src, (sy * srcW + sx) * 4, dst, (y * dstW + x) * 4, 4);
            }
        }
        return dst;
    }
}
