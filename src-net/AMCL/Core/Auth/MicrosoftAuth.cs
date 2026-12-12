using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace AMCL.Core.Auth;

/// <summary>设备码登录的第一步产物：让用户去浏览器输的那串码。</summary>
public sealed class MsDeviceCode
{
    public required string UserCode { get; init; }
    public required string DeviceCode { get; init; }
    public required string VerificationUri { get; init; }
    /// <summary>轮询间隔（秒），服务端给的值，别自己拍。</summary>
    public required int Interval { get; init; }
    public required int ExpiresIn { get; init; }
}

/// <summary>一次正版登录的完整结果（已能直接启动游戏）。</summary>
public sealed class MsSession
{
    /// <summary>Minecraft Services access token（启动时当 --accessToken 用的就是它）。</summary>
    public required string AccessToken { get; init; }

    /// <summary>微软 refresh token（续期用，丢了就得重新登录）。</summary>
    public required string RefreshToken { get; init; }

    /// <summary>Minecraft access token 过期时间（Unix 秒）。</summary>
    public required long ExpiresAt { get; init; }

    public required string Uuid { get; init; }
    public required string Name { get; init; }

    public string? SkinUrl { get; init; }
    public string? CapeUrl { get; init; }
}

/// <summary>
/// 微软正版登录（设备码流）。
/// <para>整条链路：设备码 → 轮询换 MSA token → XBL(user.auth) → XSTS → Minecraft Services
/// login_with_xbox → entitlements 校验 → profile 取 uuid / 名字 / 皮肤。</para>
/// <para>⚠️ 这里走的是 <b>login.live.com 的 legacy 端点</b>，不是 v2 的
/// <c>/consumers/oauth2/v2.0/devicecode</c>：后者要求 client id 是自己在 Azure 注册的，
/// 而我们用的是社区公共 id（<see cref="ClientId"/>，HMCL 等启动器长期使用）。
/// 2026-12-12 实测该 id 在 v2 端点直接返回 AADSTS700016，在 live.com 端点正常返回 user_code。</para>
/// <para>⚠️ RpsTicket 前缀：v2 流程是 <c>d=</c>，legacy MBI_SSL 流程历史上是 <c>t=</c>。
/// 两种服务端都可能遇到，所以先试 <c>d=</c>，被鉴权类错误拒掉再自动换 <c>t=</c> 重试一次
/// ——比赌一个前缀稳。</para>
/// </summary>
public static class MicrosoftAuth
{
    /// <summary>社区公共 client id（Xbox Live 老应用）。想换自己的 Azure 应用就改这里。</summary>
    public const string ClientId = "00000000402b5328";

    /// <summary>legacy 设备码流程的 scope（对应旧版 Xbox Live RPS 票）。</summary>
    public const string Scope = "service::user.auth.xboxlive.com::MBI_SSL";

    private const string DeviceCodeUrl = "https://login.live.com/oauth20_connect.srf";
    private const string TokenUrl = "https://login.live.com/oauth20_token.srf";
    private const string XblUrl = "https://user.auth.xboxlive.com/user/authenticate";
    private const string XstsUrl = "https://xsts.auth.xboxlive.com/xsts/authorize";
    private const string McLoginUrl = "https://api.minecraftservices.com/authentication/login_with_xbox";
    private const string EntitlementUrl = "https://api.minecraftservices.com/entitlements/mcstore";
    private const string ProfileUrl = "https://api.minecraftservices.com/minecraft/profile";

    /// <summary>是否可用（现在是真能用了，UI 据此点亮「微软正版」标签页）。</summary>
    public static bool IsAvailable => true;

    // ---------------------------------------------------------------- 设备码

    /// <summary>第一步：申请设备码，把 <see cref="MsDeviceCode.UserCode"/> 给用户去网页输。</summary>
    public static async Task<MsDeviceCode> RequestDeviceCodeAsync(CancellationToken ct = default)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = ClientId,
            ["scope"] = Scope,
            ["response_type"] = "device_code",
        });

        using var resp = await Net.Client.PostAsync(DeviceCodeUrl, content, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"申请设备码失败（{(int)resp.StatusCode}）：{Trim(body)}");

        var node = JsonNode.Parse(body);
        var userCode = node?["user_code"]?.ToString();
        var deviceCode = node?["device_code"]?.ToString();
        if (string.IsNullOrWhiteSpace(userCode) || string.IsNullOrWhiteSpace(deviceCode))
            throw new InvalidOperationException("设备码响应异常：" + Trim(body));

        return new MsDeviceCode
        {
            UserCode = userCode!,
            DeviceCode = deviceCode!,
            VerificationUri = node?["verification_uri"]?.ToString() ?? "https://www.microsoft.com/link",
            Interval = node?["interval"]?.GetValue<int>() ?? 5,
            ExpiresIn = node?["expires_in"]?.GetValue<int>() ?? 900,
        };
    }

    /// <summary>
    /// 第二步：等用户在网页上登好。按服务端给的 interval 轮询，一直到成功 / 超时 / 取消。
    /// <para>MSA 的「还没登完」是 HTTP 400 + <c>authorization_pending</c>，不是异常，必须当正常状态处理。</para>
    /// </summary>
    public static async Task<MsSession> WaitForLoginAsync(
        MsDeviceCode code, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var deadline = DateTime.UtcNow.AddSeconds(code.ExpiresIn);
        var interval = Math.Max(1, code.Interval);

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("设备码已过期，请重新开始登录。");

            await Task.Delay(TimeSpan.FromSeconds(interval), ct).ConfigureAwait(false);
            progress?.Report($"等待网页登录…（剩 {(int)Math.Max(0, (deadline - DateTime.UtcNow).TotalSeconds)} 秒）");

            string body;
            using (var content = new FormUrlEncodedContent(new Dictionary<string, string>
                   {
                       ["client_id"] = ClientId,
                       ["device_code"] = code.DeviceCode,
                       ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                       ["scope"] = Scope,
                   }))
            using (var resp = await Net.Client.PostAsync(TokenUrl, content, ct).ConfigureAwait(false))
            {
                body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                    return await CompleteLoginAsync(body, ct).ConfigureAwait(false);
            }

            var err = JsonNode.Parse(body)?["error"]?.ToString() ?? "";
            switch (err)
            {
                case "authorization_pending":
                    continue;                       // 用户还没输完，正常状态
                case "slow_down":
                    interval += 3;                  // 服务端要求退避
                    continue;
                case "expired_token":
                case "code_expired":
                    throw new TimeoutException("设备码已过期，请重新开始登录。");
                case "bad_verification_code":
                case "invalid_grant":
                    throw new InvalidOperationException("设备码无效，请重新开始登录。");
                default:
                    throw new InvalidOperationException($"登录被拒绝（{err}）：{Trim(body)}");
            }
        }
    }

    /// <summary>续期：拿 refresh_token 换新的 MSA token，再走一遍 Xbox → Minecraft。</summary>
    public static async Task<MsSession> RefreshAsync(string refreshToken, CancellationToken ct = default)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = ClientId,
            ["refresh_token"] = refreshToken,
            ["grant_type"] = "refresh_token",
            ["scope"] = Scope,
        });

        using var resp = await Net.Client.PostAsync(TokenUrl, content, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"令牌续期失败（{(int)resp.StatusCode}）：{Trim(body)}");

        return await CompleteLoginAsync(body, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- 内部链路

    /// <summary>MSA token 响应 → 一路换到 Minecraft 档案。</summary>
    private static async Task<MsSession> CompleteLoginAsync(string tokenJson, CancellationToken ct)
    {
        var node = JsonNode.Parse(tokenJson);
        var msaToken = node?["access_token"]?.ToString();
        if (string.IsNullOrWhiteSpace(msaToken))
            throw new InvalidOperationException("微软没有返回 access_token：" + Trim(tokenJson));

        var refresh = node?["refresh_token"]?.ToString() ?? "";
        var expiresIn = node?["expires_in"]?.GetValue<int>() ?? 3600;
        var expiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + expiresIn;

        var (xstsToken, uhs) = await XboxAuthenticateAsync(msaToken!, ct).ConfigureAwait(false);
        var mcToken = await MinecraftLoginAsync(xstsToken, uhs, ct).ConfigureAwait(false);
        await EnsureOwnsMinecraftAsync(mcToken, ct).ConfigureAwait(false);
        var (uuid, name, skin, cape) = await FetchProfileAsync(mcToken, ct).ConfigureAwait(false);

        return new MsSession
        {
            AccessToken = mcToken,
            RefreshToken = refresh,
            ExpiresAt = expiresAt,
            Uuid = uuid,
            Name = name,
            SkinUrl = skin,
            CapeUrl = cape,
        };
    }

    /// <summary>XBL → XSTS，返回 XSTS token 与 user hash。</summary>
    private static async Task<(string Token, string Uhs)> XboxAuthenticateAsync(
        string msaToken, CancellationToken ct)
    {
        // 先 d= 后 t=：两个前缀在不同代的 MSA 票上都出现过，失败就换
        var xbl = await TryXblAsync("d=" + msaToken, ct).ConfigureAwait(false)
                  ?? await TryXblAsync("t=" + msaToken, ct).ConfigureAwait(false)
                  ?? throw new InvalidOperationException("Xbox Live 认证失败：两种票面格式都被拒绝。");

        var payload = new JsonObject
        {
            ["Properties"] = new JsonObject
            {
                ["SandboxId"] = "RETAIL",
                ["UserTokens"] = new JsonArray { xbl },
            },
            ["RelyingParty"] = "rp://api.minecraftservices.com/",
            ["TokenType"] = "JWT",
        };

        using var content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        using var resp = await Net.Client.PostAsync(XstsUrl, content, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            // 这几个 XErr 是玩家最常踩的坑，直接给人话（编号含义见微软文档 / prismarine-auth）
            if (body.Contains("2148916227"))
                throw new InvalidOperationException("这个微软账号已被 Xbox Live 封禁，无法登录 Minecraft。");
            if (body.Contains("2148916233"))
                throw new InvalidOperationException(
                    "这个微软账号还没有 Xbox 档案。请先去 xbox.com 登录一次创建档案，再回来登录。");
            if (body.Contains("2148916235"))
                throw new InvalidOperationException("你所在地区不支持 Xbox Live，无法登录 Minecraft。");
            if (body.Contains("2148916238"))
                throw new InvalidOperationException(
                    "账号被判定为未成年人，需要家长在 account.live.com 同意后才可用。");
            throw new InvalidOperationException($"XSTS 认证失败（{(int)resp.StatusCode}）：{Trim(body)}");
        }

        var node = JsonNode.Parse(body);
        var token = node?["Token"]?.ToString();
        var uhs = node?["DisplayClaims"]?["xui"]?[0]?["uhs"]?.ToString();
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(uhs))
            throw new InvalidOperationException("XSTS 响应缺少 Token / uhs：" + Trim(body));
        return (token!, uhs!);
    }

    /// <summary>一次 XBL 认证；鉴权类失败返回 null（让调用方换前缀重试），其它错误直接抛。</summary>
    private static async Task<string?> TryXblAsync(string rpsTicket, CancellationToken ct)
    {
        var payload = new JsonObject
        {
            ["Properties"] = new JsonObject
            {
                ["AuthMethod"] = "RPS",
                ["SiteName"] = "user.auth.xboxlive.com",
                ["RpsTicket"] = rpsTicket,
            },
            ["RelyingParty"] = "http://auth.xboxlive.com",
            ["TokenType"] = "JWT",
        };

        using var content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        using var resp = await Net.Client.PostAsync(XblUrl, content, ct).ConfigureAwait(false);
        if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest)
            return null;

        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Xbox Live 认证失败（{(int)resp.StatusCode}）：{Trim(body)}");

        return JsonNode.Parse(body)?["Token"]?.ToString();
    }

    private static async Task<string> MinecraftLoginAsync(string xstsToken, string uhs, CancellationToken ct)
    {
        var payload = new JsonObject { ["identityToken"] = $"XBL3.0 x={uhs};{xstsToken}" };
        using var content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        using var resp = await Net.Client.PostAsync(McLoginUrl, content, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            throw (int)resp.StatusCode switch
            {
                429 => new InvalidOperationException("登录请求太频繁（429），等一两分钟再试。"),
                403 => new InvalidOperationException("这个 IP 被 Minecraft 服务拒绝（403），换个网络或稍后再试。"),
                503 => new InvalidOperationException("Minecraft 登录服务暂时不可用（503），稍后再试。"),
                _ => new InvalidOperationException($"Minecraft 登录失败（{(int)resp.StatusCode}）：{Trim(body)}"),
            };
        }

        var token = JsonNode.Parse(body)?["access_token"]?.ToString();
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("Minecraft 没有返回 access_token：" + Trim(body));
        return token!;
    }

    /// <summary>版权校验：没有 MC 的账号也能拿到 token，但启动必失败，早点拦住。</summary>
    private static async Task EnsureOwnsMinecraftAsync(string mcToken, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, EntitlementUrl);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", mcToken);
        using var resp = await Net.Client.SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return; // 校验失败不阻断（服务端抖动时别把人挡在门外）

        if (JsonNode.Parse(body)?["items"] is JsonArray { Count: > 0 }) return;

        throw new InvalidOperationException(
            "这个微软账号名下没有 Minecraft（Java 版）的授权。\n" +
            "要么还没买，要么买在了别的微软账号上；Game Pass 用户请先在官方启动器里登录一次激活。");
    }

    /// <summary>
    /// 拉 Minecraft 档案（UUID / 名字 / 皮肤 / 披风）。公开是为了「账户页 → 刷新」能复用，
    /// 不用为了拿一次贴图地址再走一遍完整登录。
    /// </summary>
    public static async Task<(string Uuid, string Name, string? Skin, string? Cape)> FetchProfileAsync(
        string mcToken, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, ProfileUrl);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", mcToken);
        using var resp = await Net.Client.SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"拿不到 Minecraft 档案（{(int)resp.StatusCode}）。这个账号可能还没有 Java 版角色名：" + Trim(body));

        var node = JsonNode.Parse(body);
        var id = node?["id"]?.ToString();
        var name = node?["name"]?.ToString();
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("Minecraft 档案缺少 id / name：" + Trim(body));

        // ⚠️ 关键：skins / capes 是**数组**，一个账号可能拥有多个（尤其披风），
        // 只有 state == "ACTIVE" 的那个才是玩家当前装备的。
        // 早先直接取 [0]，结果拿了个没启用的 Pan 披风（2026-12-12 哥哥：「我的不是 Pan」）。
        var skin = PickActive(node?["skins"]);
        var cape = PickActive(node?["capes"]);

        return (FormatUuid(id!), name!, skin, cape);
    }

    /// <summary>从 skins / capes 数组里挑 state=ACTIVE 的那条的 url；没有 ACTIVE 就退回第一条。</summary>
    private static string? PickActive(JsonNode? array)
    {
        if (array is not JsonArray { Count: > 0 } arr) return null;
        foreach (var item in arr)
        {
            if (string.Equals(item?["state"]?.ToString(), "ACTIVE", StringComparison.OrdinalIgnoreCase))
                return item?["url"]?.ToString();
        }
        return arr[0]?["url"]?.ToString();
    }

    /// <summary>Mojang 的 id 是无连字符的 32 位十六进制，换成标准 UUID 写法。</summary>
    private static string FormatUuid(string raw)
    {
        var hex = raw.Replace("-", "");
        if (hex.Length != 32) return raw;
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
    }

    private static string Trim(string body) => body.Length <= 300 ? body : body[..300] + "…";
}
