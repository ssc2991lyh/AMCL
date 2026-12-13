using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AMCL.Core.Auth;

namespace AMCL.Core;

/// <summary>accounts.json 结构：当前账号 Id + 账号列表。</summary>
public sealed class AccountsFile
{
    [JsonPropertyName("currentId")] public string? CurrentId { get; set; }
    [JsonPropertyName("accounts")] public List<Account> Accounts { get; set; } = new();
}

/// <summary>
/// 多账号管理（&lt;baseDir&gt;/accounts.json）。
/// 兼容旧版单账号 auth.json：首次加载发现 accounts.json 不存在时自动迁移后写回。
/// 离线 UUID 由昵称按 "OfflinePlayer:" 前缀做 MD5（UUID v3）生成，保证同一昵称 UUID 稳定。
/// </summary>
public class AuthManager
{
    private readonly string _authFile;    // accounts.json（新）
    private readonly string _legacyFile;  // auth.json（旧，仅迁移用）
    private List<Account> _accounts = new();
    private Account? _current;

    public AuthManager(string baseDir)
    {
        _authFile = Path.Combine(baseDir, "accounts.json");
        _legacyFile = Path.Combine(baseDir, "auth.json");
    }

    /// <summary>当前账号。</summary>
    public Account? Current => _current;

    /// <summary>全部账号（按加入顺序）。</summary>
    public IReadOnlyList<Account> Accounts => _accounts;

    /// <summary>启动时恢复上次登录账号（含旧格式迁移）。</summary>
    public void Load()
    {
        _accounts = new List<Account>();
        _current = null;

        AccountsFile? file = null;
        if (File.Exists(_authFile))
        {
            try
            {
                file = JsonSerializer.Deserialize(
                    File.ReadAllText(_authFile, Encoding.UTF8),
                    AppJsonContext.Default.AccountsFile);
            }
            catch
            {
                file = null; // 损坏的 accounts.json 当不存在处理
            }
        }
        file ??= MigrateLegacy() ?? new AccountsFile();

        _accounts = file.Accounts ?? new List<Account>();
        _current = _accounts.FirstOrDefault(a => a.Id == file.CurrentId)
                   ?? _accounts.FirstOrDefault();
        Save();
    }

    /// <summary>旧版 auth.json（单账号）迁移为 AccountsFile。</summary>
    private AccountsFile? MigrateLegacy()
    {
        try
        {
            if (!File.Exists(_legacyFile)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(_legacyFile, Encoding.UTF8));
            var root = doc.RootElement;
            var name = root.TryGetProperty("name", out var n) ? n.GetString() : null;
            var uuid = root.TryGetProperty("uuid", out var u) ? u.GetString() : null;
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(uuid)) return null;
            var offline = !root.TryGetProperty("offline", out var o) || o.GetBoolean();
            var acc = new Account(name, uuid, offline) { LoginType = LoginType.Offline };
            return new AccountsFile { CurrentId = acc.Id, Accounts = { acc } };
        }
        catch
        {
            return null;
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_authFile)!);
            var file = new AccountsFile { CurrentId = _current?.Id, Accounts = _accounts.ToList() };
            File.WriteAllText(_authFile,
                JsonSerializer.Serialize(file, AppJsonContext.Default.AccountsFile),
                Encoding.UTF8);
        }
        catch (Exception e)
        {
            throw new InvalidOperationException("保存账号信息失败: " + _authFile, e);
        }
    }

    private void Replace(Account updated)
    {
        for (var i = 0; i < _accounts.Count; i++)
        {
            if (_accounts[i].Id == updated.Id)
            {
                _accounts[i] = updated;
                return;
            }
        }
    }

    /// <summary>离线登录：同名账号直接切过去，否则新建。</summary>
    public Account LoginOffline(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("昵称不能为空");
        var trimmed = name.Trim();
        var existing = _accounts.FirstOrDefault(a => a.LoginType == LoginType.Offline
            && string.Equals(a.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            _current = existing;
            Save();
            return existing;
        }
        var acc = new Account(trimmed, OfflineUuid(trimmed), true) { LoginType = LoginType.Offline };
        _accounts.Add(acc);
        _current = acc;
        Save();
        return acc;
    }

    /// <summary>
    /// 设置/清除离线账户的自定义皮肤（哥哥 2026-12-13：本地账户的皮肤要能自定义）。
    /// path = png 全路径；null = 清除（回到默认 Steve/Alex）。
    /// </summary>
    public Account? SetOfflineSkin(string id, string? skinPath)
    {
        var existing = _accounts.FirstOrDefault(a => a.Id == id);
        if (existing == null) return null;
        var updated = existing with { OfflineSkinPath = skinPath };
        Replace(updated);
        if (_current?.Id == id) _current = updated;
        Save();
        return updated;
    }

    /// <summary>Yggdrasil 外置登录：同站同角色更新令牌，否则新建账号并置为当前。</summary>
    /// <param name="skinUrl">皮肤地址。authenticate 响应的角色档案不带 textures，需调用方从公开档案端点补。</param>
    /// <param name="capeUrl">披风地址，同上；不传则尝试从 profile 里解。</param>
    public Account LoginYggdrasil(YggdrasilSession session, YggdrasilProfile profile,
        string root, string? email, string? skinUrl = null, string? capeUrl = null)
    {
        if (string.IsNullOrEmpty(profile.Id) || string.IsNullOrEmpty(profile.Name))
            throw new ArgumentException("角色档案无效");
        skinUrl ??= YggdrasilClient.ExtractSkinUrl(profile);
        capeUrl ??= YggdrasilClient.ExtractCapeUrl(profile);
        var existing = _accounts.FirstOrDefault(a => a.LoginType == LoginType.Yggdrasil
            && string.Equals(a.Uuid, profile.Id, StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.YggdrasilRoot, root, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            var updated = existing with
            {
                Name = profile.Name,
                AccessToken = session.AccessToken,
                ClientToken = session.ClientToken,
                Email = email,
                SkinUrl = skinUrl ?? existing.SkinUrl,
                CapeUrl = capeUrl ?? existing.CapeUrl,
            };
            Replace(updated);
            _current = updated;
            Save();
            return updated;
        }
        var acc = new Account(profile.Name, profile.Id, false)
        {
            LoginType = LoginType.Yggdrasil,
            Email = email,
            AccessToken = session.AccessToken,
            ClientToken = session.ClientToken,
            YggdrasilRoot = root,
            SkinUrl = skinUrl,
            CapeUrl = capeUrl,
        };
        _accounts.Add(acc);
        _current = acc;
        Save();
        return acc;
    }

    /// <summary>
    /// 微软正版登录：同一 UUID 的账号更新令牌，否则新建并置为当前。
    /// <para>按 UUID 而不是邮箱匹配——一个微软账号可能改过邮箱，UUID 才是角色身份。</para>
    /// </summary>
    public Account LoginMicrosoft(MsSession session)
    {
        if (string.IsNullOrWhiteSpace(session.Uuid) || string.IsNullOrWhiteSpace(session.Name))
            throw new ArgumentException("Minecraft 档案无效");
        var existing = _accounts.FirstOrDefault(a => a.LoginType == LoginType.Microsoft
            && string.Equals(a.Uuid, session.Uuid, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            var updated = existing with
            {
                Name = session.Name,
                AccessToken = session.AccessToken,
                RefreshToken = string.IsNullOrWhiteSpace(session.RefreshToken)
                    ? existing.RefreshToken
                    : session.RefreshToken,
                ExpiresAt = session.ExpiresAt,
                SkinUrl = session.SkinUrl ?? existing.SkinUrl,
                CapeUrl = session.CapeUrl ?? existing.CapeUrl,
            };
            Replace(updated);
            _current = updated;
            Save();
            return updated;
        }
        var acc = new Account(session.Name, session.Uuid, false)
        {
            LoginType = LoginType.Microsoft,
            AccessToken = session.AccessToken,
            RefreshToken = session.RefreshToken,
            ExpiresAt = session.ExpiresAt,
            SkinUrl = session.SkinUrl,
            CapeUrl = session.CapeUrl,
        };
        _accounts.Add(acc);
        _current = acc;
        Save();
        return acc;
    }

    /// <summary>
    /// 重拉某个微软账号的档案（皮肤 / 披风地址），走 refresh_token 换新 MC 令牌再查 profile。
    /// <para>为什么不直接用旧令牌查：令牌可能已过期；而且 refresh 顺手把 ACTIVE 披风这类
    /// 会变的东西刷新一遍，比只查一次档案更稳。</para>
    /// 失败返回 null（没刷新令牌 / 网络问题），调用方提示重新登录。
    /// </summary>
    public async Task<Account?> RefreshMicrosoftAsync(string id, CancellationToken ct = default)
    {
        var acc = _accounts.FirstOrDefault(a => a.Id == id);
        if (acc?.LoginType != LoginType.Microsoft || string.IsNullOrWhiteSpace(acc.RefreshToken)) return null;
        try
        {
            var s = await MicrosoftAuth.RefreshAsync(acc.RefreshToken!, ct);
            var updated = acc with
            {
                Name = s.Name,
                AccessToken = s.AccessToken,
                RefreshToken = string.IsNullOrWhiteSpace(s.RefreshToken) ? acc.RefreshToken : s.RefreshToken,
                ExpiresAt = s.ExpiresAt,
                SkinUrl = s.SkinUrl,
                CapeUrl = s.CapeUrl,
            };
            Replace(updated);
            if (_current?.Id == updated.Id) _current = updated;
            Save();
            return updated;
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "RefreshMicrosoftAsync 失败");
            return null;
        }
    }

    /// <summary>
    /// 刷新档案后写回皮肤 / 披风地址（null = 该槽位确实为空，会把旧值清掉）。
    /// 与 LoginYggdrasil 的 "?? existing" 语义不同：这里是用户主动点刷新，要如实反映服务端现状。
    /// </summary>
    public Account? UpdateSkinInfo(string id, string? skinUrl, string? capeUrl)
    {
        var acc = _accounts.FirstOrDefault(a => a.Id == id);
        if (acc == null) return null;
        var updated = acc with { SkinUrl = skinUrl, CapeUrl = capeUrl };
        Replace(updated);
        if (_current?.Id == updated.Id) _current = updated;
        Save();
        return updated;
    }

    /// <summary>切换当前账号。返回 false 表示 Id 不存在。</summary>
    public bool Switch(string id)
    {
        var acc = _accounts.FirstOrDefault(a => a.Id == id);
        if (acc == null) return false;
        _current = acc;
        Save();
        return true;
    }

    /// <summary>移除账号；移除的是当前账号时自动回退到列表第一个。</summary>
    public bool Remove(string id)
    {
        var acc = _accounts.FirstOrDefault(a => a.Id == id);
        if (acc == null) return false;
        _accounts.Remove(acc);
        if (ReferenceEquals(_current, acc)) _current = _accounts.FirstOrDefault();
        Save();
        return true;
    }

    public Account? Find(string id) => _accounts.FirstOrDefault(a => a.Id == id);

    /// <summary>令牌临期则尝试刷新（Yggdrasil / 微软）。失败返回 false，调用方应提示重新登录。</summary>
    public async Task<bool> RefreshTokenIfNeededAsync(CancellationToken ct = default)
    {
        var acc = _current;
        if (acc == null) return true;

        if (acc.LoginType == LoginType.Microsoft)
        {
            if (string.IsNullOrWhiteSpace(acc.RefreshToken)) return false;
            if (!acc.TokenExpired) return true;
            try
            {
                var s = await MicrosoftAuth.RefreshAsync(acc.RefreshToken!, ct);
                var updated = acc with
                {
                    AccessToken = s.AccessToken,
                    // 微软每次续期都可能换发新的 refresh token，拿到就换、拿不到留旧的
                    RefreshToken = string.IsNullOrWhiteSpace(s.RefreshToken) ? acc.RefreshToken : s.RefreshToken,
                    ExpiresAt = s.ExpiresAt,
                    SkinUrl = s.SkinUrl ?? acc.SkinUrl,
                    CapeUrl = s.CapeUrl ?? acc.CapeUrl,
                };
                Replace(updated);
                _current = updated;
                Save();
                return true;
            }
            catch (Exception ex)
            {
                Helpers.DebugLog.Write(ex, "微软令牌续期失败");
                return false;
            }
        }

        if (acc.LoginType != LoginType.Yggdrasil) return true;
        if (!acc.TokenExpired) return true;
        try
        {
            // LittleSkin 等新版要求 refresh 必须带 selectedProfile（不带 400「令牌未绑定角色」）
            var profile = new YggdrasilProfile { Id = acc.Uuid, Name = acc.Name };
            var session = await YggdrasilClient.RefreshAsync(
                acc.YggdrasilRoot!, acc.AccessToken!, acc.ClientToken!, profile, ct);
            // 换肤后重启：续期成功时顺手拉一次公开档案更新皮肤/披风地址（失败不影响续期结果）
            string? skinUrl = acc.SkinUrl, capeUrl = acc.CapeUrl;
            try
            {
                var full = await YggdrasilClient.FetchProfileAsync(acc.YggdrasilRoot!, acc.Uuid, ct);
                skinUrl = YggdrasilClient.ExtractSkinUrl(full) ?? acc.SkinUrl;
                capeUrl = YggdrasilClient.ExtractCapeUrl(full) ?? acc.CapeUrl;
            }
            catch
            {
                // 忽略贴图刷新失败
            }
            var refreshed = acc with
            {
                AccessToken = session.AccessToken,
                ClientToken = session.ClientToken,
                SkinUrl = skinUrl,
                CapeUrl = capeUrl,
            };
            Replace(refreshed);
            _current = refreshed;
            Save();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Java UUID.nameUUIDFromBytes 等价实现：MD5 后打 version=3 / variant=IETF 补丁，
    /// 再按「内存字节序」直接格式化 8-4-4-4-12。
    /// 注意：不能用 new Guid(md5).ToString()——Guid(byte[]) 对前三组用混合端序，
    /// 与 UUID v3 显示约定不一致（字节相同但显示错位）。已对照服务端日志 UUID 验证。
    /// </summary>
    public static string OfflineUuid(string name)
    {
        var md5 = MD5.HashData(Encoding.UTF8.GetBytes("OfflinePlayer:" + name));
        md5[6] = (byte)((md5[6] & 0x0f) | 0x30); // version 3
        md5[8] = (byte)((md5[8] & 0x3f) | 0x80); // variant IETF
        // 按内存字节序直接格式化 8-4-4-4-12，等价 Java UUID.toString
        var sb = new StringBuilder(36);
        for (var i = 0; i < 16; i++)
        {
            if (i is 4 or 6 or 8 or 10) sb.Append('-');
            sb.Append(md5[i].ToString("x2"));
        }
        return sb.ToString();
    }
}
