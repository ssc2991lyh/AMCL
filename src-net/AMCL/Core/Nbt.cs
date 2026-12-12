using System.IO.Compression;
using System.Text;

namespace AMCL.Core;

/// <summary>
/// 极简 NBT 读取器——够读 <c>servers.dat</c>（服务器列表）和
/// <c>saves/&lt;世界&gt;/level.dat</c>（取 Data.LevelName），不做写入。
/// <para>返回值用 <c>Dictionary&lt;string, object?&gt;</c>（Compound）、
/// <c>List&lt;object?&gt;</c>（List）、byte/short/int/long/float/double/string（标量）。
/// 数组类标签（ByteArray/IntArray/LongArray）跳过内容不进结果——图标、地图数据动辄几十 KB，
/// 启动器用不到，跳过还省内存。</para>
/// <para>⚠️ <b>NBT 是大端字节序</b>，而 BinaryReader 全是小端——名字长度 <c>0x0007</c>
/// 用 ReadUInt16 读会变成 0x0700，整个文件直接错位（2026-12-13 哥哥的 servers.dat
/// 实测「服务器列表全空」就是这么来的）。所以所有多字节读取都自己拼。</para>
/// <para>⚠️ GZip 与裸 NBT 都要认：老版本的 servers.dat / level.dat 是 gzip 的，
/// 但 MC 26.x 写出来的 servers.dat 是<b>未压缩</b>的（头两个字节就是 0x0A 0x00）。</para>
/// </summary>
public static class Nbt
{
    /// <summary>读一个 .dat（自动识别 GZip 与裸 NBT）。文件不存在/格式不对返回 null。</summary>
    public static Dictionary<string, object?>? TryReadFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = File.OpenRead(path);
            using var buffered = new BufferedStream(fs);
            // 1F 8B = GZip 魔数；不是就走裸 NBT（MC 26.x 的 servers.dat 是未压缩的）
            Stream stream = buffered;
            var b1 = buffered.ReadByte();
            var b2 = buffered.ReadByte();
            buffered.Position = 0;
            if (b1 == 0x1F && b2 == 0x8B) stream = new GZipStream(buffered, CompressionMode.Decompress);
            using var _ = stream == buffered ? null : stream;
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            return ReadRoot(reader);
        }
        catch (Exception ex)
        {
            // 静默吞掉会让「服务器列表是空的」变成悬案——至少把原因记下来
            Helpers.DebugLog.Write(ex, "Nbt.TryReadFile(" + path + ")");
            return null;
        }
    }

    private static Dictionary<string, object?>? ReadRoot(BinaryReader r)
    {
        var type = r.ReadByte();
        if (type != 10) return null;                 // 根必须是 TAG_Compound
        _ = ReadString(r);                            // 根名（通常空）
        return ReadCompound(r);
    }

    private static Dictionary<string, object?> ReadCompound(BinaryReader r)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        while (true)
        {
            var type = r.ReadByte();
            if (type == 0) return map;                // TAG_End
            var name = ReadString(r);
            map[name] = ReadPayload(r, type);
        }
    }

    private static object? ReadPayload(BinaryReader r, byte type) => type switch
    {
        1 => r.ReadByte(),                                     // Byte
        2 => ReadInt16Be(r),                                   // Short
        3 => ReadInt32Be(r),                                   // Int
        4 => ReadInt64Be(r),                                   // Long
        5 => BitConverter.Int32BitsToSingle(ReadInt32Be(r)),   // Float
        6 => BitConverter.Int64BitsToDouble(ReadInt64Be(r)),   // Double
        7 => Skip(r, ReadInt32Be(r)),                          // ByteArray
        8 => ReadString(r),                                    // String
        9 => ReadList(r),                                      // List
        10 => ReadCompound(r),                                 // Compound
        11 => Skip(r, ReadInt32Be(r) * 4),                     // IntArray
        12 => Skip(r, ReadInt32Be(r) * 8),                     // LongArray
        _ => throw new InvalidDataException("未知 NBT 标签: " + type),
    };

    private static List<object?> ReadList(BinaryReader r)
    {
        var itemType = r.ReadByte();
        var count = ReadInt32Be(r);
        if (count < 0) throw new InvalidDataException("NBT List 长度为负: " + count);
        var list = new List<object?>(Math.Clamp(count, 0, 4096));
        for (var i = 0; i < count; i++) list.Add(itemType == 0 ? null : ReadPayload(r, itemType));
        return list;
    }

    /// <summary>跳过数组内容。长度异常（超过文件剩余量）直接抛，别静默吞出个错位流。</summary>
    private static byte[] Skip(BinaryReader r, long count)
    {
        if (count <= 0) return Array.Empty<byte>();
        var bytes = r.ReadBytes((int)Math.Min(count, int.MaxValue));
        if (bytes.Length < count) throw new InvalidDataException("NBT 数组越界: 要 " + count + " 只剩 " + bytes.Length);
        return bytes;
    }

    /// <summary>NBT 字符串是「2 字节大端长度 + UTF8」。</summary>
    private static string ReadString(BinaryReader r)
    {
        var len = (r.ReadByte() << 8) | r.ReadByte();
        if (len == 0) return "";
        var bytes = r.ReadBytes(len);
        if (bytes.Length < len) throw new InvalidDataException("NBT 字符串越界");
        return Encoding.UTF8.GetString(bytes);
    }

    private static short ReadInt16Be(BinaryReader r) => (short)((r.ReadByte() << 8) | r.ReadByte());

    private static int ReadInt32Be(BinaryReader r) =>
        (r.ReadByte() << 24) | (r.ReadByte() << 16) | (r.ReadByte() << 8) | r.ReadByte();

    private static long ReadInt64Be(BinaryReader r)
    {
        var hi = ReadInt32Be(r);
        var lo = ReadInt32Be(r);
        return ((long)hi << 32) | (uint)lo;
    }

    // ---------- 业务便捷方法 ----------

    /// <summary>读 <c>saves/&lt;世界&gt;/level.dat</c> 里的 LevelName（读不到返回 null）。</summary>
    public static string? ReadLevelName(string levelDatPath)
    {
        var root = TryReadFile(levelDatPath);
        if (root?.TryGetValue("Data", out var data) == true
            && data is Dictionary<string, object?> d
            && d.TryGetValue("LevelName", out var name)
            && name is string s && !string.IsNullOrWhiteSpace(s))
        {
            return s;
        }
        return null;
    }
}
