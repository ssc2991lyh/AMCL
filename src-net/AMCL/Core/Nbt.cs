using System.IO.Compression;
using System.Text;

namespace AMCL.Core;

/// <summary>
/// 极简 NBT 读取器——只够读 <c>servers.dat</c>（GZip 压缩的根 Compound）和
/// <c>saves/&lt;世界&gt;/level.dat</c>（取 Data.LevelName），不做写入、不管全部标签语义。
/// <para>返回值用 <c>Dictionary&lt;string, object?&gt;</c>（Compound）、
/// <c>List&lt;object?&gt;</c>（List）、byte/short/int/long/float/double/string（标量）。
/// 数组类标签（ByteArray/IntArray/LongArray）直接跳过内容只保留长度为 0 的空数组，
/// 本启动器用不到，跳过还省内存。</para>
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
            // 1F 8B = GZip 魔数；servers.dat / level.dat 都是压缩过的，但留个裸 NBT 兜底
            Stream stream = buffered;
            var b1 = buffered.ReadByte();
            var b2 = buffered.ReadByte();
            buffered.Position = 0;
            if (b1 == 0x1F && b2 == 0x8B) stream = new GZipStream(buffered, CompressionMode.Decompress);
            using var _ = stream == buffered ? null : stream;
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            return ReadRoot(reader);
        }
        catch
        {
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
        2 => r.ReadInt16(),                                    // Short
        3 => r.ReadInt32(),                                    // Int
        4 => r.ReadInt64(),                                    // Long
        5 => r.ReadSingle(),                                   // Float
        6 => r.ReadDouble(),                                   // Double
        7 => Skip(r, r.ReadInt32()),                           // ByteArray
        8 => ReadString(r),                                    // String
        9 => ReadList(r),                                      // List
        10 => ReadCompound(r),                                 // Compound
        11 => Skip(r, r.ReadInt32() * 4),                      // IntArray
        12 => Skip(r, r.ReadInt32() * 8),                      // LongArray
        _ => throw new InvalidDataException("未知 NBT 标签: " + type),
    };

    private static List<object?> ReadList(BinaryReader r)
    {
        var itemType = r.ReadByte();
        var count = r.ReadInt32();
        var list = new List<object?>(Math.Clamp(count, 0, 4096));
        for (var i = 0; i < count; i++) list.Add(itemType == 0 ? null : ReadPayload(r, itemType));
        return list;
    }

    private static byte[] Skip(BinaryReader r, int count)
    {
        if (count <= 0) return Array.Empty<byte>();
        return r.ReadBytes(count);
    }

    /// <summary>NBT 字符串是「2 字节长度 + UTF8」。</summary>
    private static string ReadString(BinaryReader r)
    {
        var len = r.ReadUInt16();
        if (len == 0) return "";
        var bytes = r.ReadBytes(len);
        return Encoding.UTF8.GetString(bytes);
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
