using System.Net;
using System.Text;
using System.Text.Json;

namespace AMCL.Core;

/// <summary>
/// 本机皮肤 profile 服务（PCL「离线皮肤」同款思路）：
/// 离线账户装了自定义皮肤时，启动前起一个只听 127.0.0.1 的 HTTP 服务，
/// 用 authlib-injector 把游戏指向它，游戏就会从这查角色档案并下载皮肤贴图。
/// <para>响应两样东西：</para>
/// <list type="bullet">
/// <item><c>GET /sessionserver/session/minecraft/{uuid}</c> → 档案 JSON（textures 属性内嵌 Base64）</item>
/// <item><c>GET /skin/{uuid}</c> → 皮肤 png 字节</item>
/// </list>
/// </summary>
public static class OfflineSkinServer
{
    private static HttpListener? _listener;
    private static string _prefix = "";
    private static readonly object Gate = new();
    private static readonly Dictionary<string, (string Name, string SkinPath)> Profiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>注册一个离线账户的自定义皮肤；服务未起则起一个。返回 API 根（给 authlib-injector）。</summary>
    public static string? Register(string uuid, string name, string skinPath)
    {
        if (string.IsNullOrWhiteSpace(skinPath) || !File.Exists(skinPath)) return null;
        lock (Gate)
        {
            Profiles[uuid] = (name, skinPath);
            if (_listener == null)
            {
                try
                {
                    _listener = new HttpListener();
                    _prefix = $"http://127.0.0.1:{FreePort()}/";
                    _listener.Prefixes.Add(_prefix);
                    _listener.Start();
                    _ = Task.Run(ListenLoop);
                    Helpers.DebugLog.Write($"离线皮肤服务: 已启动 {_prefix}");
                }
                catch (Exception ex)
                {
                    Helpers.DebugLog.Write(ex, "离线皮肤服务启动失败");
                    _listener = null;
                    return null;
                }
            }
            return _prefix;
        }
    }

    /// <summary>挑个空闲端口（绑不上就换下一个）。</summary>
    private static int FreePort()
    {
        for (var port = 38912; port < 38932; port++)
        {
            var probe = new HttpListener();
            try
            {
                probe.Prefixes.Add($"http://127.0.0.1:{port}/");
                probe.Start();
                probe.Stop();
                return port;
            }
            catch
            {
                try { probe.Close(); } catch { }
            }
        }
        return 38912;
    }

    private static async Task ListenLoop()
    {
        var listener = _listener!;
        while (true)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync();
            }
            catch (Exception)
            {
                return; // listener 被关了
            }
            try
            {
                Handle(ctx);
            }
            catch (Exception ex)
            {
                Helpers.DebugLog.Write(ex, "离线皮肤服务处理请求失败");
                try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { }
            }
        }
    }

    private static void Handle(HttpListenerContext ctx)
    {
        var path = ctx.Request.Url?.AbsolutePath ?? "";
        if (path.StartsWith("/sessionserver/session/minecraft/", StringComparison.OrdinalIgnoreCase))
        {
            var uuid = path.Substring("/sessionserver/session/minecraft/".Length).Trim('/');
            if (!Profiles.TryGetValue(uuid, out var profile))
            {
                ctx.Response.StatusCode = 204;
                ctx.Response.Close();
                return;
            }
            var id = uuid.Replace("-", "").ToLowerInvariant();
            var skinUrl = $"{_prefix.TrimEnd('/')}/skin/{uuid}";
            var textures = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ["profileId"] = id,
                ["profileName"] = profile.Name,
                ["textures"] = new Dictionary<string, object>
                {
                    ["SKIN"] = new Dictionary<string, string> { ["url"] = skinUrl },
                },
            });
            var texturesB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(textures));
            var body = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["id"] = id,
                ["name"] = profile.Name,
                ["properties"] = new[]
                {
                    new Dictionary<string, string> { ["name"] = "textures", ["value"] = texturesB64 },
                },
            });
            var bytes = Encoding.UTF8.GetBytes(body);
            ctx.Response.ContentType = "application/json";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes);
            ctx.Response.Close();
            return;
        }

        if (path.StartsWith("/skin/", StringComparison.OrdinalIgnoreCase))
        {
            var uuid = path.Substring("/skin/".Length).Trim('/');
            if (Profiles.TryGetValue(uuid, out var profile) && File.Exists(profile.SkinPath))
            {
                var bytes = File.ReadAllBytes(profile.SkinPath);
                ctx.Response.ContentType = "image/png";
                ctx.Response.ContentLength64 = bytes.Length;
                ctx.Response.OutputStream.Write(bytes);
                ctx.Response.Close();
                return;
            }
            ctx.Response.StatusCode = 404;
            ctx.Response.Close();
            return;
        }

        ctx.Response.StatusCode = 404;
        ctx.Response.Close();
    }
}
