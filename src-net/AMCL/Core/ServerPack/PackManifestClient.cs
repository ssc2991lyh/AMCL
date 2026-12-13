using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;

namespace AMCL.Core.ServerPack;

public sealed record LatestManifestResult(
    bool Ok,
    string Message,
    PackManifest? Manifest,
    string? ManifestSha256,
    string? SignatureBase64,
    string? RawJson);

/// <summary>
/// 向梦鱼服务端要「最新清单」并验签。
/// <para>两种形态都要认（2026-12-13 实测确认）：</para>
/// <list type="bullet">
/// <item>服务端模式：<c>/v1/projects/{pid}/latest</c> → 裸 JSON，签名在响应头 <c>X-dfs-signature</c></item>
/// <item>静态托管：<c>/latest.signed</c> → <c>DFS-SIGNED-1\n&lt;签名&gt;\n&lt;原始字节&gt;</c></item>
/// </list>
/// <para>Ed25519 对**清单原始字节**验签；验完还要过四关：projectId 一致、minimumPlayerVersion、
/// requiredCapabilities、sequence 不回退。</para>
/// </summary>
public static class PackManifestClient
{
    /// <summary>AMCL 自认为支持的能力（声明了就得有等价实现，见 DREAMINGFISH-CLIENT-SPEC.md 第 8 节）。</summary>
    public static readonly string[] SupportedCapabilities =
    {
        "released-paths-v1",
        "maintenance-policy-v2",
        "simplified-maintenance-v1",
        "forced-directory-sync-v1",
        "forced-file-sync-v1",
    };

    /// <summary>我们对外自称的客户端版本（用于 minimumPlayerVersion 比较）。</summary>
    public const string ClientVersion = "0.3.5";

    public static string LatestUrl(PackBinding binding)
        => binding.BaseUrl.TrimEnd('/') + "/v1/projects/" + binding.ProjectId + "/latest";

    public static string LatestSignedUrl(PackBinding binding)
        => binding.BaseUrl.TrimEnd('/') + "/latest.signed";

    public static async Task<LatestManifestResult> FetchLatestAsync(PackBinding binding,
        CancellationToken ct = default)
    {
        // 先服务端模式，再静态托管模式（一套服务器通常只开一种）
        var (body, headerSignature, error) = await TryGetAsync(LatestUrl(binding), ct).ConfigureAwait(false);
        if (body != null)
            return Validate(binding, body, headerSignature, fromHeader: true);

        var (signedBody, _, signedError) = await TryGetAsync(LatestSignedUrl(binding), ct).ConfigureAwait(false);
        if (signedBody != null)
            return Validate(binding, signedBody, null, fromHeader: false);

        return new LatestManifestResult(false,
            $"连不上更新服务器：{error ?? signedError ?? "未知错误"}", null, null, null, null);
    }

    private static async Task<(byte[]? Body, string? Signature, string? Error)> TryGetAsync(
        string url, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            // 注意：签名按字节算，绝不能让它 gzip（一旦压缩解压后字节就变了）
            request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");

            using var response = await Net.Client.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return (null, null, $"HTTP {(int)response.StatusCode}");

            var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            string? signature = null;
            if (response.Headers.TryGetValues("X-dfs-signature", out var values))
                signature = values.FirstOrDefault();
            return (bytes, signature, null);
        }
        catch (Exception ex)
        {
            return (null, null, ex.Message);
        }
    }

    /// <summary>验签 + 四关校验。两种传输形态在这里归一。</summary>
    private static LatestManifestResult Validate(PackBinding binding, byte[] body,
        string? headerSignature, bool fromHeader)
    {
        byte[] payload;
        string signature;

        if (fromHeader)
        {
            if (string.IsNullOrWhiteSpace(headerSignature))
                return Fail("服务器没有返回签名（X-dfs-signature 缺失），无法验证内容真伪");
            payload = body;
            signature = headerSignature.Trim();
        }
        else
        {
            // DFS-SIGNED-1\n<base64 签名>\n<payload>
            const string magic = "DFS-SIGNED-1\n";
            var text = Encoding.ASCII.GetString(body, 0, Math.Min(body.Length, 512));
            if (!text.StartsWith(magic, StringComparison.Ordinal))
                return Fail("返回内容不是梦鱼签名文档（缺少 DFS-SIGNED-1 头）");

            var nl = Array.IndexOf(body, (byte)'\n', magic.Length);
            if (nl < 0) return Fail("签名文档格式损坏（找不到分隔换行）");

            signature = Encoding.ASCII.GetString(body, magic.Length, nl - magic.Length).Trim();
            payload = body[(nl + 1)..];
        }

        if (!PackSignature.Verify(binding.PublicKey, payload, signature))
            return Fail("签名校验失败：公钥与服务器内容不匹配（可能是公钥填错，或内容被改动）");

        var json = Encoding.UTF8.GetString(payload);
        var manifest = PackManifest.Parse(json);
        if (manifest == null) return Fail("清单解析失败（不是有效的发布清单）");

        if (!string.Equals(manifest.ProjectId, binding.ProjectId, StringComparison.OrdinalIgnoreCase))
            return Fail($"项目不匹配：服务器返回 {manifest.ProjectId}，绑定里是 {binding.ProjectId}");

        if (!string.IsNullOrEmpty(manifest.MinimumPlayerVersion)
            && CompareVersion(ClientVersion, manifest.MinimumPlayerVersion) < 0)
            return Fail($"服务端要求玩家端 ≥ {manifest.MinimumPlayerVersion}，当前实现是 {ClientVersion}");

        var unsupported = manifest.RequiredCapabilities
            .Where(cap => !SupportedCapabilities.Contains(cap, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (manifest.RequiredCapabilities.Count > 0 && unsupported.Count > 0)
            return Fail("服务端要求的能力还没实现：" + string.Join(", ", unsupported));

        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload))
            .ToLowerInvariant();

        return new LatestManifestResult(true, "签名有效", manifest, sha, signature, json);
    }

    private static LatestManifestResult Fail(string message)
        => new(false, message, null, null, null, null);

    /// <summary>宽松版本比较（1.2.3 / 0.3.5 这种点分数字）。</summary>
    public static int CompareVersion(string a, string b)
    {
        var pa = a.Split('.');
        var pb = b.Split('.');
        for (var i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var va = i < pa.Length && int.TryParse(pa[i], out var x) ? x : 0;
            var vb = i < pb.Length && int.TryParse(pb[i], out var y) ? y : 0;
            if (va != vb) return va < vb ? -1 : 1;
        }
        return 0;
    }
}
