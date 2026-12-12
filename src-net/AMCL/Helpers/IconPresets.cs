namespace AMCL.Helpers;

/// <summary>
/// 一个可选图标（内置预设 或 Modrinth 在线结果，两者共用这个模型）。
/// </summary>
public sealed class IconPreset
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>落盘后的绝对路径（在线结果下载到临时文件，再走 InstanceIconStore 装进图标目录）。</summary>
    public string Path { get; init; } = "";
    /// <summary>缩略图（构造时在 UI 线程上创建）。</summary>
    public Microsoft.UI.Xaml.Media.ImageSource? Thumb { get; init; }
}

/// <summary>
/// 内置预设图标：不下载、不内嵌素材，**代码画**出来的一批 MC 方块风 16×16 像素图
/// （红石块 / 红石灯 / 草方块 / 钻石块 …），首次用时生成成 64×64 的 bmp 落在
/// <c>%APPDATA%\AMCL\icons\_presets\</c>。
/// <para>为什么自己画：单文件发布没有 Assets 目录，MC 官方贴图也不该随程序分发；
/// 方块级配色 + 噪点已经能一眼认出，够当图标用。</para>
/// </summary>
public static class IconPresets
{
    private const int Grid = 16;   // 逻辑尺寸（像素画）
    private const int Out = 64;    // 输出尺寸（最近邻放大，保持硬边）

    public static string Dir => System.IO.Path.Combine(InstanceIconStore.Dir, "_presets");

    /// <summary>预设清单（id, 中文名）。顺序即 UI 显示顺序。</summary>
    public static readonly (string Id, string Name)[] Catalog =
    {
        ("redstone_block", "红石块"),
        ("redstone_lamp", "红石灯"),
        ("grass_block", "草方块"),
        ("diamond_block", "钻石块"),
        ("gold_block", "金块"),
        ("emerald_block", "绿宝石块"),
        ("iron_block", "铁块"),
        ("stone", "石头"),
        ("dirt", "泥土"),
        ("oak_log", "橡木"),
        ("obsidian", "黑曜石"),
        ("end_stone", "末地石"),
    };

    /// <summary>把全部预设铺到磁盘（已存在的跳过），返回带缩略图的列表。必须在 UI 线程调。</summary>
    public static List<IconPreset> Load()
    {
        var list = new List<IconPreset>();
        try
        {
            System.IO.Directory.CreateDirectory(Dir);
        }
        catch (Exception ex)
        {
            DebugLog.Write(ex, "IconPresets.Load");
            return list;
        }

        foreach (var (id, name) in Catalog)
        {
            var path = System.IO.Path.Combine(Dir, id + ".bmp");
            try
            {
                if (!File.Exists(path)) File.WriteAllBytes(path, Build(id));
                list.Add(new IconPreset
                {
                    Id = id,
                    Name = name,
                    Path = path,
                    Thumb = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(path)),
                });
            }
            catch (Exception ex)
            {
                DebugLog.Write(ex, $"IconPresets.{id}");
            }
        }
        return list;
    }

    /// <summary>按 id 生成 bmp 字节（16×16 画好后最近邻放大到 64×64）。</summary>
    private static byte[] Build(string id)
    {
        var small = new byte[Grid * Grid * 3];
        // ⚠️ 别用 string.GetHashCode()：.NET 的字符串哈希每个进程都不一样，
        // 会变成每次启动生成的花纹都不相同。用字符和当种子，结果是确定的。
        uint seed = 17;
        foreach (var ch in id) seed = seed * 31 + ch;
        var rnd = new Lcg(seed | 1u);

        for (var y = 0; y < Grid; y++)
        {
            for (var x = 0; x < Grid; x++)
            {
                var (r, g, b) = Paint(id, x, y, rnd);
                var i = (y * Grid + x) * 3;
                small[i] = r; small[i + 1] = g; small[i + 2] = b;
            }
        }

        // 最近邻放大：像素风不能给双线性糊掉
        var big = new byte[Out * Out * 3];
        for (var y = 0; y < Out; y++)
        {
            var sy = y * Grid / Out;
            for (var x = 0; x < Out; x++)
            {
                var sx = x * Grid / Out;
                var s = (sy * Grid + sx) * 3;
                var d = (y * Out + x) * 3;
                big[d] = small[s]; big[d + 1] = small[s + 1]; big[d + 2] = small[s + 2];
            }
        }
        return ToBmp(big, Out);
    }

    /// <summary>逐像素上色。边框一律压暗，好让图标在卡片上有"块"的感觉。</summary>
    private static (byte R, byte G, byte B) Paint(string id, int x, int y, Lcg rnd)
    {
        // 边框：外两圈压暗
        var edge = x < 1 || y < 1 || x > Grid - 2 || y > Grid - 2;
        var d = (byte)(edge ? 38 : 0);   // 边框暗化量

        (int R, int G, int B) c = id switch
        {
            "redstone_block" => Noise(rnd, 150, 28, 28, 46),
            "dirt" => Noise(rnd, 134, 96, 67, 30),
            "oak_log" => (x % 5) switch
            {
                0 or 4 => (108, 78, 46),
                2 => (168, 124, 72),
                _ => Noise(rnd, 148, 110, 64, 22),
            },
            "obsidian" => rnd.Next(100) < 12 ? (72, 48, 104) : Noise(rnd, 26, 18, 38, 16),
            "iron_block" => Noise(rnd, 214, 214, 214, 18),
            "stone" => Noise(rnd, 138, 138, 138, 34),
            "end_stone" => Noise(rnd, 222, 222, 168, 26),
            "gold_block" => Noise(rnd, 246, 208, 60, 26),
            "emerald_block" => Noise(rnd, 40, 190, 96, 34),
            "diamond_block" => ((x + y) % 9 == 0) ? (168, 250, 240) : Noise(rnd, 74, 226, 208, 26),
            "redstone_lamp" => (x % 5 is 1 or 2) && (y % 5 is 1 or 2)
                ? (255, 176, 40)
                : Noise(rnd, 118, 64, 32, 22),
            // 草方块：上 4 行草皮，往下渐变成土
            "grass_block" => y < 4
                ? Noise(rnd, 106, 190, 48, 34)
                : y < 6 && rnd.Next(100) < 45
                    ? Noise(rnd, 106, 190, 48, 34)
                    : Noise(rnd, 134, 96, 67, 30),
            _ => (128, 128, 128),
        };

        return (Clamp(c.R - d), Clamp(c.G - d), Clamp(c.B - d));
    }

    private static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);

    /// <summary>基色 + 正负噪点，方块贴图那种颗粒感。</summary>
    private static (int, int, int) Noise(Lcg rnd, int r, int g, int b, int amp)
        => (r + rnd.Next(-amp, amp + 1), g + rnd.Next(-amp, amp + 1), b + rnd.Next(-amp, amp + 1));

    /// <summary>24 位 BMP（自底向上，行按 4 字节对齐）。自己拼比引 BitmapEncoder 少一堆异步/流 API。</summary>
    private static byte[] ToBmp(byte[] rgb, int size)
    {
        var rowBytes = size * 3;
        var stride = (rowBytes + 3) / 4 * 4;
        var dataSize = stride * size;
        var buf = new byte[54 + dataSize];

        buf[0] = (byte)'B'; buf[1] = (byte)'M';
        BitConverter.GetBytes(buf.Length).CopyTo(buf, 2);
        BitConverter.GetBytes(54).CopyTo(buf, 10);
        BitConverter.GetBytes(40).CopyTo(buf, 14);
        BitConverter.GetBytes(size).CopyTo(buf, 18);
        BitConverter.GetBytes(size).CopyTo(buf, 22);
        BitConverter.GetBytes((short)1).CopyTo(buf, 26);
        BitConverter.GetBytes((short)24).CopyTo(buf, 28);
        BitConverter.GetBytes(dataSize).CopyTo(buf, 34);

        for (var y = 0; y < size; y++)
        {
            var src = (size - 1 - y) * size * 3; // BMP 自底向上
            var dst = 54 + y * stride;
            for (var x = 0; x < size; x++)
            {
                buf[dst + x * 3 + 0] = rgb[src + x * 3 + 2]; // B
                buf[dst + x * 3 + 1] = rgb[src + x * 3 + 1]; // G
                buf[dst + x * 3 + 2] = rgb[src + x * 3 + 0]; // R
            }
        }
        return buf;
    }

    /// <summary>小型线性同余随机数（固定种子 = 每次生成的噪点完全一样）。</summary>
    private sealed class Lcg
    {
        private uint _s;
        public Lcg(uint seed) => _s = seed;
        public int Next(int lo, int hi) => lo + (int)(NextU() % (uint)Math.Max(1, hi - lo));
        public int Next(int maxExclusive) => (int)(NextU() % (uint)Math.Max(1, maxExclusive));
        private uint NextU() => _s = _s * 1664525u + 1013904223u;
    }
}
