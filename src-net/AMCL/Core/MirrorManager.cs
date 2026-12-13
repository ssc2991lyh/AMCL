using System.Diagnostics;

namespace AMCL.Core;

/// <summary>
/// 下载镜像管理：BMCLAPI 优先，带健康探测与自动回退官方源。
/// 移植自 Java 版 MirrorManager（2026-10-21 BMCLAPI 猝死事件根治方案）：
/// BMCLAPI 文件请求 302 跳 Sakura FRP 隧道，隧道不可达时表现为连接重置/超时，
/// 域名活着但取不到文件。旧实现盲目改写官方 URL，一旦镜像半死全部下载失败。
/// </summary>
public static class MirrorManager
{
    private const string MirrorRoot = "https://bmclapi2.bangbang93.com";

    /// <summary>探测目标：跟随重定向才能覆盖真实故障点（重定向目标 Sakura 隧道）。</summary>
    private const string ProbeUrl = MirrorRoot + "/mc/game/version_manifest.json";

    /// <summary>探测结果缓存时长，避免半死镜像被反复探测拖慢下载。</summary>
    private static readonly TimeSpan ProbeTtl = TimeSpan.FromMinutes(3);

    private static readonly object Gate = new();
    private static bool _alive;
    private static long _lastProbeAt;

    /// <summary>下载源模式：auto = 镜像健康走镜像失败回官方（默认）；mirror = 只走 BMCLAPI；
    /// official = 只走 Mojang 官方。设置页三选（2026-12-13 哥哥标注）。</summary>
    public static string Source { get; set; } = "auto";

    /// <summary>纯 URL 改写：官方地址 -&gt; BMCLAPI 镜像地址（非官方地址原样返回）。</summary>
    public static string? ToMirror(string? url)
    {
        if (string.IsNullOrEmpty(url)) return url;
        return url
            .Replace("https://launchermeta.mojang.com/", MirrorRoot + "/")
            .Replace("https://piston-meta.mojang.com/", MirrorRoot + "/")
            .Replace("https://piston-data.mojang.com/", MirrorRoot + "/")
            .Replace("https://launcher.mojang.com/", MirrorRoot + "/")
            .Replace("https://libraries.minecraft.net/", MirrorRoot + "/maven/")
            .Replace("https://resources.download.minecraft.net/", MirrorRoot + "/assets/")
            .Replace("https://s3.amazonaws.com/Minecraft.Download/", MirrorRoot + "/")
            // Forge 官方 maven（installer + 补丁客户端 jar）：BMCLAPI /maven/ 会 302 到 CERNET 镜像，国内更快
            .Replace("https://maven.minecraftforge.net/", MirrorRoot + "/maven/")
            // NeoForge 官方 maven：国内 DNS 被污染（解析到 31.13.x.x，连接直接超时）。
            // BMCLAPI 的 /maven/ 是通用 maven 反代，实测能下到 neoforge installer jar
            .Replace("https://maven.neoforged.net/releases/", MirrorRoot + "/maven/");
    }

    /// <summary>选择实际请求地址：镜像健康走镜像，否则直连官方；非官方地址原样返回。</summary>
    public static string Pick(string officialUrl)
    {
        var mirror = ToMirror(officialUrl);
        if (mirror == officialUrl) return officialUrl;
        return Source switch
        {
            "official" => officialUrl,
            "mirror" => mirror!,
            _ => IsAlive() ? mirror! : officialUrl,
        };
    }

    /// <summary>镜像当前是否可用（探测结果 TTL 缓存，首次调用触发探测，阻塞最长约 5 秒）。</summary>
    public static bool IsAlive()
    {
        long now = Environment.TickCount64;
        if (now - _lastProbeAt > ProbeTtl.TotalMilliseconds)
        {
            lock (Gate)
            {
                if (now - _lastProbeAt > ProbeTtl.TotalMilliseconds)
                {
                    _alive = Probe();
                    _lastProbeAt = Environment.TickCount64;
                }
            }
        }
        return _alive;
    }

    /// <summary>某个经镜像的请求失败时调用：立即熔断，后续请求全部直连官方。</summary>
    public static void MarkDead()
    {
        _alive = false;
        _lastProbeAt = Environment.TickCount64;
    }

    /// <summary>强制重新探测（供设置页手动重试镜像使用）。</summary>
    public static bool ReProbe()
    {
        lock (Gate)
        {
            _alive = Probe();
            _lastProbeAt = Environment.TickCount64;
            return _alive;
        }
    }

    /// <summary>健康探测：跟随重定向 GET 清单，只有 200 才算活；任何异常/非 200 视为死。</summary>
    private static bool Probe()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var resp = Net.Client
                .GetAsync(ProbeUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                .GetAwaiter().GetResult();
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }
}
