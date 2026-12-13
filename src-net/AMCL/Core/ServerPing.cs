using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace AMCL.Core;

/// <summary>
/// Minecraft 服务器状态探测（PCL 那套 status 协议的最小子集）。
/// <para>流程：TCP 连上 → 发 Handshake(protocol=760, next=1) → 发 Status Request →
/// 读回 JSON（motd / 在线人数 / 版本名）→ 顺便用耗时当延迟。</para>
/// <para>⚠️ 不做 SRV 查询（.NET 没有内置 SRV 解析）：遇到只配了 SRV 记录、A 记录指向别处的服，
/// 这里会连不上；需要在 PCL 那种"查 SRV"的场合再补。</para>
/// </summary>
public sealed record ServerStatus(
    bool Ok,
    string Address,
    string? Motd,
    int Online,
    int Max,
    string? VersionName,
    int LatencyMs,
    string? Error = null);

public static class ServerPing
{
    private const int ProtocolVersion = 760;      // 1.19.1+ 都吃这个
    private const int DefaultPort = 25565;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>解析 <c>host</c> / <c>host:port</c>。</summary>
    public static (string Host, int Port) SplitAddress(string address)
    {
        var text = address.Trim();
        var colon = text.LastIndexOf(':');
        if (colon > 0 && colon < text.Length - 1
            && int.TryParse(text[(colon + 1)..], out var port) && port > 0 && port <= 65535)
            return (text[..colon], port);
        return (text, DefaultPort);
    }

    public static async Task<ServerStatus> PingAsync(string address, CancellationToken ct = default)
    {
        var (host, port) = SplitAddress(address);
        if (string.IsNullOrWhiteSpace(host))
            return new ServerStatus(false, address, null, 0, 0, null, 0, "地址为空");

        var started = Environment.TickCount64;
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(Timeout);

            using var client = new TcpClient();
            await client.ConnectAsync(host, port, timeoutCts.Token).ConfigureAwait(false);
            var connected = Environment.TickCount64;

            await using var stream = client.GetStream();

            // Handshake
            var handshake = new MemoryStream();
            WriteVarInt(handshake, 0x00);
            WriteVarInt(handshake, ProtocolVersion);
            WriteString(handshake, host);
            WriteUInt16(handshake, (ushort)port);
            WriteVarInt(handshake, 1);
            await SendPacketAsync(stream, handshake.ToArray(), timeoutCts.Token).ConfigureAwait(false);

            // Status Request
            var request = new MemoryStream();
            WriteVarInt(request, 0x00);
            await SendPacketAsync(stream, request.ToArray(), timeoutCts.Token).ConfigureAwait(false);

            var payload = await ReadPacketAsync(stream, timeoutCts.Token).ConfigureAwait(false);
            var answered = Environment.TickCount64;
            if (payload == null || payload.Length < 2)
                return new ServerStatus(false, address, null, 0, 0, null,
                    (int)(answered - started), "服务器没有回状态包（可能只开了基岩端口或拒绝）");

            // 跳过 packetId + 字符串长度前缀，直接找 '{'
            var jsonStart = Array.IndexOf(payload, (byte)'{');
            if (jsonStart < 0)
                return new ServerStatus(false, address, null, 0, 0, null,
                    (int)(answered - started), "状态包不是 JSON");

            var json = JsonNode.Parse(Encoding.UTF8.GetString(payload, jsonStart, payload.Length - jsonStart));
            var version = json?.At("version")?.Str("name");
            var players = json?.At("players");
            var online = (int)(players?.Long("online") ?? 0);
            var max = (int)(players?.Long("max") ?? 0);
            var motd = ReadMotd(json?.At("description"));

            return new ServerStatus(true, address, motd, online, max, version,
                (int)(answered - started));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ServerStatus(false, address, null, 0, 0, null,
                (int)(Environment.TickCount64 - started), "连接超时");
        }
        catch (Exception ex)
        {
            return new ServerStatus(false, address, null, 0, 0, null,
                (int)(Environment.TickCount64 - started), ex.Message);
        }
    }

    /// <summary>MOTD 可能是字符串，也可能是带 extra 的复合对象（新版服务器这么做）。</summary>
    private static string? ReadMotd(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return null;
            case JsonValue value when value.TryGetValue(out string? text):
                return text;
            case JsonObject obj:
            {
                var sb = new StringBuilder();
                if (obj.Str("text") is { } t) sb.Append(t);
                foreach (var part in obj.Arr("extra")) sb.Append(ReadMotd(part));
                return sb.Length == 0 ? null : sb.ToString();
            }
            default:
                return node.ToString();
        }
    }

    // ---------- 协议小工具 ----------

    private static async Task SendPacketAsync(NetworkStream stream, byte[] body, CancellationToken ct)
    {
        var header = new MemoryStream();
        WriteVarInt(header, body.Length);
        var packet = header.ToArray().Concat(body).ToArray();
        await stream.WriteAsync(packet, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<byte[]?> ReadPacketAsync(NetworkStream stream, CancellationToken ct)
    {
        var length = await ReadVarIntAsync(stream, ct).ConfigureAwait(false);
        if (length <= 0 || length > 2_000_000) return null;

        var buffer = new byte[length];
        var offset = 0;
        while (offset < length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, length - offset), ct).ConfigureAwait(false);
            if (read <= 0) return null;
            offset += read;
        }
        return buffer;
    }

    private static async Task<int> ReadVarIntAsync(NetworkStream stream, CancellationToken ct)
    {
        var value = 0;
        var position = 0;
        var one = new byte[1];
        while (true)
        {
            var read = await stream.ReadAsync(one.AsMemory(0, 1), ct).ConfigureAwait(false);
            if (read <= 0) return 0;
            value |= (one[0] & 0x7F) << position;
            if ((one[0] & 0x80) == 0) return value;
            position += 7;
            if (position >= 32) return 0;
        }
    }

    private static void WriteVarInt(Stream stream, int value)
    {
        var v = (uint)value;
        do
        {
            var b = (byte)(v & 0x7F);
            v >>= 7;
            if (v != 0) b |= 0x80;
            stream.WriteByte(b);
        } while (v != 0);
    }

    private static void WriteString(Stream stream, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        WriteVarInt(stream, bytes.Length);
        stream.Write(bytes);
    }

    private static void WriteUInt16(Stream stream, ushort value)
    {
        Span<byte> buffer = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(buffer, value);
        stream.Write(buffer);
    }
}
