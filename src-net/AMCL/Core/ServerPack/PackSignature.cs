using System.Text;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace AMCL.Core.ServerPack;

/// <summary>
/// 梦鱼发布签名校验：Ed25519。
/// <para>公钥在 project-binding.json 里是 **SPKI DER 的 base64**（<c>MCowBQYDK2VwAyEA…</c>），
/// 签名是 64 字节的 base64，签的是 **清单 JSON 的原始字节**——不是重新序列化过的 JSON，
/// 空白或字段顺序变了就验不过（2026-12-13 实测确认）。</para>
/// </summary>
public static class PackSignature
{
    /// <summary>校验清单字节与签名是否匹配；公钥格式不对 / 签名长度不对都返回 false。</summary>
    public static bool Verify(string publicKeyBase64, byte[] payload, string signatureBase64)
    {
        try
        {
            var der = Convert.FromBase64String(publicKeyBase64.Trim());
            var signature = Convert.FromBase64String(signatureBase64.Trim());
            if (signature.Length != 64) return false;

            var key = PublicKeyFactory.CreateKey(der) as Ed25519PublicKeyParameters;
            if (key == null) return false;

            var verifier = new Ed25519Signer();
            verifier.Init(false, key);
            verifier.BlockUpdate(payload, 0, payload.Length);
            return verifier.VerifySignature(signature);
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "PackSignature.Verify 失败");
            return false;
        }
    }

    /// <summary>签名文件是纯 base64 文本（可带换行）。</summary>
    public static string ReadSignatureFile(string path)
        => File.ReadAllText(path, Encoding.ASCII).Trim();
}
