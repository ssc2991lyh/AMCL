using System.Text.Json.Serialization;

namespace AMCL.Core;

/// <summary>登录方式。</summary>
public enum LoginType
{
    /// <summary>离线登录（本地按昵称生成稳定 UUID）。</summary>
    Offline = 0,

    /// <summary>微软正版（设备码流，Azure 应用注册完成后接入）。</summary>
    Microsoft = 1,

    /// <summary>Yggdrasil 外置登录（LittleSkin 等皮肤站）。</summary>
    Yggdrasil = 2,
}

/// <summary>
/// 账号信息。JSON 键保持小写（与历史 auth.json / accounts.json 格式兼容）。
/// token 类字段仅 Microsoft / Yggdrasil 账号有值；离线账号全部为空。
/// </summary>
public sealed record Account(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("uuid")] string Uuid,
    [property: JsonPropertyName("offline")] bool Offline)
{
    /// <summary>账号唯一标识（accounts.json 内定位/切换用）。</summary>
    [JsonPropertyName("id")] public string Id { get; init; } = Guid.NewGuid().ToString("N");

    /// <summary>登录方式。</summary>
    [JsonPropertyName("loginType")] public LoginType LoginType { get; init; } = LoginType.Offline;

    /// <summary>账号展示用邮箱（Yggdrasil 登录填的邮箱；离线为空）。</summary>
    [JsonPropertyName("email")] public string? Email { get; init; }

    /// <summary>
    /// 离线账户自定义皮肤（png 全路径）。哥哥 2026-12-13：本地账户的皮肤要能自定义——
    /// 选预设或上传自己的。启动离线游戏时用本机 profile 服务 + authlib-injector 注入游戏。
    /// </summary>
    [JsonPropertyName("offlineSkinPath")] public string? OfflineSkinPath { get; init; }

    /// <summary>访问令牌（Yggdrasil accessToken / 微软 session token）。</summary>
    [JsonPropertyName("accessToken")] public string? AccessToken { get; init; }

    /// <summary>刷新令牌（微软 refresh token）。</summary>
    [JsonPropertyName("refreshToken")] public string? RefreshToken { get; init; }

    /// <summary>令牌过期时间（Unix 秒；0 = 不过期）。</summary>
    [JsonPropertyName("expiresAt")] public long ExpiresAt { get; init; }

    /// <summary>Yggdrasil clientToken（刷新令牌用）。</summary>
    [JsonPropertyName("clientToken")] public string? ClientToken { get; init; }

    /// <summary>Yggdrasil 服务器 API 根（该账号来自哪个皮肤站）。</summary>
    [JsonPropertyName("yggdrasilRoot")] public string? YggdrasilRoot { get; init; }

    /// <summary>皮肤贴图 URL（用于渲染头像；离线账号为空）。</summary>
    [JsonPropertyName("skinUrl")] public string? SkinUrl { get; init; }

    /// <summary>披风贴图 URL（角色档案 textures 的 CAPE；未设置披风为空）。</summary>
    [JsonPropertyName("capeUrl")] public string? CapeUrl { get; init; }

    /// <summary>UI 展示用登录方式文案。</summary>
    [JsonIgnore]
    public string LoginTypeText => LoginType switch
    {
        LoginType.Microsoft => "微软正版",
        LoginType.Yggdrasil => "外置登录",
        _ => "离线登录",
    };

    /// <summary>令牌是否即将过期（离线账号永不过期）。</summary>
    [JsonIgnore]
    public bool TokenExpired => LoginType != LoginType.Offline
        && ExpiresAt > 0
        && DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= ExpiresAt - 300;
}
