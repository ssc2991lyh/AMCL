using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AMCL.Core.Auth;

/// <summary>Yggdrasil 认证服务器错误（消息已中文化）。</summary>
public sealed class YggdrasilException : Exception
{
    public YggdrasilException(string message) : base(message) { }
}

/// <summary>角色档案。</summary>
public sealed class YggdrasilProfile
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("properties")] public List<YggdrasilProperty>? Properties { get; set; }
}

/// <summary>角色档案属性（textures 皮肤贴图藏在这里）。</summary>
public sealed class YggdrasilProperty
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("value")] public string Value { get; set; } = "";
}

/// <summary>一次成功认证的会话。</summary>
public sealed class YggdrasilSession
{
    public string AccessToken { get; set; } = "";
    public string ClientToken { get; set; } = Guid.NewGuid().ToString("N");
    public List<YggdrasilProfile> AvailableProfiles { get; set; } = new();
    public YggdrasilProfile? SelectedProfile { get; set; }
}

// ---- 请求体（源生成序列化，AOT 兼容；响应走 JsonDocument 手工解析，容忍各服字段差异）----

public sealed record YggdrasilAuthRequest(
    [property: JsonPropertyName("agent")] YggdrasilAgent Agent,
    [property: JsonPropertyName("username")] string Username,
    [property: JsonPropertyName("password")] string Password,
    [property: JsonPropertyName("clientToken")] string ClientToken,
    [property: JsonPropertyName("requestUser")] bool RequestUser);

public sealed record YggdrasilAgent(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("version")] int Version);

public sealed record YggdrasilRefreshRequest(
    [property: JsonPropertyName("accessToken")] string AccessToken,
    [property: JsonPropertyName("clientToken")] string ClientToken,
    [property: JsonPropertyName("selectedProfile")] YggdrasilProfile? SelectedProfile);

public sealed record YggdrasilSignoutRequest(
    [property: JsonPropertyName("username")] string Username,
    [property: JsonPropertyName("password")] string Password);

/// <summary>
/// Yggdrasil 外置登录客户端（LittleSkin 等兼容服务器）。
/// API 规范：https://github.com/yushijinhun/authlib-injector/wiki/Yggdrasil-%E6%9C%8D%E5%8A%A1%E7%AB%AF%E6%8A%80%E6%9C%AF%E8%A7%84%E8%8C%83
/// </summary>
public static class YggdrasilClient
{
    /// <summary>LittleSkin 默认 API 根。</summary>
    public const string LittleSkinRoot = "https://littleskin.cn/api/yggdrasil";

    /// <summary>MSL Skin（MSL 皮肤站，基于 Blessing Skin）API 根。</summary>
    public const string MslSkinRoot = "https://skin.mslmc.net/api/yggdrasil";

    /// <summary>
    /// 规范化 API 根：补 scheme、ALI 风格域名自动补 /api/yggdrasil。
    /// 例："littleskin.cn" → https://littleskin.cn/api/yggdrasil；
    /// 完整地址（含路径）原样保留（兼容其他皮肤站）。
    /// </summary>
    public static string NormalizeRoot(string? input)
    {
        var s = (input ?? "").Trim().TrimEnd('/');
        if (s.Length == 0) return LittleSkinRoot;
        if (!s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            s = "https://" + s;
        }
        if (!s.Contains("/api/yggdrasil", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(s);
            // 纯域名（ALI 风格）→ 补标准路径；带自定义路径的原样保留
            if (uri.AbsolutePath is "" or "/")
                s = s.TrimEnd('/') + "/api/yggdrasil";
        }
        return s;
    }

    /// <summary>邮箱 + 密码认证，返回会话（含角色列表）。</summary>
    public static async Task<YggdrasilSession> AuthenticateAsync(
        string root, string username, string password, string? clientToken = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(username)) throw new YggdrasilException("请输入邮箱 / 账号");
        if (string.IsNullOrEmpty(password)) throw new YggdrasilException("请输入密码");
        var token = string.IsNullOrEmpty(clientToken) ? Guid.NewGuid().ToString("N") : clientToken;
        var req = new YggdrasilAuthRequest(new YggdrasilAgent("Minecraft", 1),
            username.Trim(), password, token, true);
        var json = JsonSerializer.Serialize(req, AppJsonContext.Default.YggdrasilAuthRequest);
        var el = await PostAsync(root, "/authserver/authenticate", json, ct);

        var session = new YggdrasilSession
        {
            AccessToken = el.GetProperty("accessToken").GetString() ?? "",
            ClientToken = el.TryGetProperty("clientToken", out var c) ? c.GetString() ?? token : token,
        };
        if (el.TryGetProperty("availableProfiles", out var avail) && avail.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in avail.EnumerateArray())
                if (TryReadProfile(p, out var prof)) session.AvailableProfiles.Add(prof);
        }
        if (el.TryGetProperty("selectedProfile", out var sel) && sel.ValueKind == JsonValueKind.Object
            && TryReadProfile(sel, out var sp))
        {
            session.SelectedProfile = sp;
        }
        if (session.AvailableProfiles.Count == 0)
            throw new YggdrasilException("登录成功但该账号没有角色，请先在皮肤站创建角色");
        session.SelectedProfile ??= session.AvailableProfiles[0];
        return session;
    }

    /// <summary>刷新 accessToken。⚠️ LittleSkin/Blessing Skin 新版要求必须带 selectedProfile，否则 400「令牌未绑定角色」。</summary>
    public static async Task<YggdrasilSession> RefreshAsync(
        string root, string accessToken, string clientToken,
        YggdrasilProfile? selected = null, CancellationToken ct = default)
    {
        // 只回传 id/name：availableProfiles 里的 profile 可能带 properties，
        // 序列化进去部分服务端会 400
        YggdrasilProfile? clean = null;
        if (selected != null)
            clean = new YggdrasilProfile { Id = selected.Id, Name = selected.Name };
        var req = new YggdrasilRefreshRequest(accessToken, clientToken, clean);
        var json = JsonSerializer.Serialize(req, AppJsonContext.Default.YggdrasilRefreshRequest);
        var el = await PostAsync(root, "/authserver/refresh", json, ct);
        var session = new YggdrasilSession
        {
            AccessToken = el.GetProperty("accessToken").GetString() ?? "",
            ClientToken = el.TryGetProperty("clientToken", out var c) ? c.GetString() ?? clientToken : clientToken,
        };
        if (el.TryGetProperty("selectedProfile", out var sel) && sel.ValueKind == JsonValueKind.Object
            && TryReadProfile(sel, out var sp))
        {
            session.SelectedProfile = sp;
        }
        return session;
    }

    /// <summary>校验令牌是否有效。</summary>
    public static async Task<bool> ValidateAsync(
        string root, string accessToken, string clientToken, CancellationToken ct = default)
    {
        var req = new YggdrasilRefreshRequest(accessToken, clientToken, null);
        var json = JsonSerializer.Serialize(req, AppJsonContext.Default.YggdrasilRefreshRequest);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var resp = await Net.Client
            .PostAsync(Join(root, "/authserver/validate"), content, ct).ConfigureAwait(false);
        return resp.StatusCode == HttpStatusCode.NoContent;
    }

    /// <summary>吊销该账号的全部令牌（服务器侧登出）。</summary>
    public static async Task SignoutAsync(
        string root, string username, string password, CancellationToken ct = default)
    {
        var req = new YggdrasilSignoutRequest(username, password);
        var json = JsonSerializer.Serialize(req, AppJsonContext.Default.YggdrasilSignoutRequest);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var resp = await Net.Client
            .PostAsync(Join(root, "/authserver/signout"), content, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode && resp.StatusCode != HttpStatusCode.NoContent)
            throw new YggdrasilException(MapError(resp.StatusCode,
                await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)));
    }

    /// <summary>
    /// 拉取公开角色档案（含 textures 皮肤地址）。
    /// LittleSkin / Blessing Skin 新版的 authenticate/refresh 响应都不带 profile.properties，
    /// 皮肤 URL 只能从这个标准端点拿；404（角色未公开）返回 null，调用方退首字母头像。
    /// </summary>
    public static async Task<YggdrasilProfile?> FetchProfileAsync(
        string root, string uuid, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(uuid)) return null;
        var id = uuid.Replace("-", "").Trim();
        if (id.Length == 0) return null;
        try
        {
            using var resp = await Net.Client
                .GetAsync(Join(root, "/sessionserver/session/minecraft/profile/" + id), ct)
                .ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.NotFound) return null;
            if (!resp.IsSuccessStatusCode)
                throw new YggdrasilException(MapError(resp.StatusCode,
                    await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)));
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            return TryReadProfile(doc.RootElement, out var p) ? p : null;
        }
        catch (YggdrasilException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new YggdrasilException("获取角色档案失败：" + ex.Message);
        }
    }

    /// <summary>从角色档案 properties 的 textures 字段解析皮肤 URL。</summary>
    public static string? ExtractSkinUrl(YggdrasilProfile? profile) => ExtractTextureUrl(profile, "SKIN");

    /// <summary>从角色档案解析披风 URL（同一份 textures Base64，不需要额外请求）。</summary>
    public static string? ExtractCapeUrl(YggdrasilProfile? profile) => ExtractTextureUrl(profile, "CAPE");

    /// <summary>
    /// 解析 textures Base64 里指定槽位的贴图地址。SKIN / CAPE 都是同一结构，
    /// 只是键名不同；没有该槽位（没设披风）返回 null。
    /// </summary>
    private static string? ExtractTextureUrl(YggdrasilProfile? profile, string slot)
    {
        var textures = profile?.Properties?.FirstOrDefault(p => p.Name == "textures");
        if (textures == null || string.IsNullOrEmpty(textures.Value)) return null;
        try
        {
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(textures.Value));
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("textures", out var tex)
                && tex.TryGetProperty(slot, out var entry)
                && entry.TryGetProperty("url", out var url)
                && url.GetString() is { } u)
            {
                // PCL 同款：textures.minecraft.net 的旧 http 链接强制 https（该域名早已不支持 http）
                if (u.Contains("minecraft.net/", StringComparison.OrdinalIgnoreCase))
                    return u.Replace("http://", "https://", StringComparison.OrdinalIgnoreCase);
                return u;
            }
        }
        catch
        {
            // 忽略损坏的 textures 字段
        }
        return null;
    }

    private static string Join(string root, string path) => root.TrimEnd('/') + path;

    private static async Task<JsonElement> PostAsync(string root, string path, string json,
        CancellationToken ct)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var resp = await Net.Client.PostAsync(Join(root, path), content, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new YggdrasilException(MapError(resp.StatusCode, text));
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static string MapError(HttpStatusCode code, string body)
    {
        string? err = null, msg = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var e)) err = e.GetString();
            if (root.TryGetProperty("errorMessage", out var m)) msg = m.GetString();
        }
        catch
        {
            // 非 JSON 响应
        }
        if (!string.IsNullOrEmpty(msg)) return msg!;
        return err switch
        {
            "ForbiddenOperationException" => "登录被拒绝：账号或密码错误（也可能被服务器限流）",
            "IllegalArgumentException" => "请求参数不合法，请检查账号格式",
            "UnauthorizedOperationException" => "令牌无效或已过期，请重新登录",
            _ => $"认证服务器返回 {(int)code}（{err ?? "未知错误"}）",
        };
    }

    private static bool TryReadProfile(JsonElement el, out YggdrasilProfile profile)
    {
        profile = new YggdrasilProfile();
        if (el.TryGetProperty("id", out var id)) profile.Id = id.GetString() ?? "";
        if (el.TryGetProperty("name", out var name)) profile.Name = name.GetString() ?? "";
        if (el.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Array)
        {
            profile.Properties = new List<YggdrasilProperty>();
            foreach (var p in props.EnumerateArray())
            {
                var prop = new YggdrasilProperty();
                if (p.TryGetProperty("name", out var pn)) prop.Name = pn.GetString() ?? "";
                if (p.TryGetProperty("value", out var pv)) prop.Value = pv.GetString() ?? "";
                profile.Properties.Add(prop);
            }
        }
        return !string.IsNullOrEmpty(profile.Id) && !string.IsNullOrEmpty(profile.Name);
    }
}
