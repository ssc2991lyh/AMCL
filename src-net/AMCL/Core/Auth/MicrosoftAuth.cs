namespace AMCL.Core.Auth;

/// <summary>
/// 微软正版登录（设备码流）。
/// ⚠️ 当前为占位桩：Azure 应用注册尚未完成（按量付费订阅注册中）。
/// 接入步骤（client id 到手后）：
///   1. 填 ClientId（或用 PublicClientId 兜底）
///   2. 实现 DeviceCodeAsync：POST login.microsoftonline.com/consumers/oauth2/v2.0/devicecode
///      （scope = Scope）→ 拿 user_code / verification_uri / interval
///   3. 轮询 token 端点（authorization_pending 继续 / slow_down 退避）
///   4. 依次：XBL(user.auth.xboxlive.com) → XSTS(xsts.auth.xboxlive.com, rp://api.minecraftservices.com/)
///      → Minecraft Services(authentication/login 换 session) → entitlements 校验 → profile
///   5. IsAvailable 置 true，LoginDialog 的「微软正版」tab 自动激活
/// 社区公共 id 00000000402b5328（HMCL 等广泛使用）作兜底默认值。
/// </summary>
public static class MicrosoftAuth
{
    /// <summary>开源社区公共 client id（兜底用；建议换为自己 Azure 应用）。</summary>
    public const string PublicClientId = "00000000402b5328";

    /// <summary>设备码流 scope。</summary>
    public const string Scope = "XboxLive.signin offline_access";

    /// <summary>是否可用（ClientId 配置并就绪后置 true）。</summary>
    public static bool IsAvailable => false;

    public static Task<Account> LoginAsync(string clientId, CancellationToken ct = default)
        => throw new MicrosoftAuthNotReadyException();
}

/// <summary>正版登录尚未接入。</summary>
public sealed class MicrosoftAuthNotReadyException : Exception
{
    public MicrosoftAuthNotReadyException()
        : base("正版登录正在接入：Azure 应用注册完成后开放。可先用离线登录或 Littleskin 外置登录。") { }
}
