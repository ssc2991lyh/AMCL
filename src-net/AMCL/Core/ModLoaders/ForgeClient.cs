using System.Text.Json.Nodes;

namespace AMCL.Core.ModLoaders;

/// <summary>
/// Forge / NeoForge 版本解析（纯函数部分，供冒烟测试；网络拉取在 ModLoaderInstaller）。
/// Forge：promotions_slim.json 的 promos 表，取 {mc}-recommended（无则 {mc}-latest）；
/// 现代版本串是「MC版本-Build」（1.20.1-47.4.28），旧版串自带 MC 后缀（10.13.4.1614-1.7.10）直接用。
/// NeoForge：maven-metadata.json 全量版本，按「MC 次版本前缀」过滤（1.21.4 → 21.4.）。
/// ⚠️ maven.neoforged.net 在国内被 DNS 污染，NeoForge 安装依赖网络环境（代理/WARP），失败会给明确报错。
/// </summary>
public static class ForgeClient
{
    public const string ForgePromosUrl =
        "https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json";
    public const string NeoForgeMetaUrl =
        "https://maven.neoforged.net/releases/net/neoforged/neoforge/maven-metadata.json";
    private const string ForgeMaven = "https://maven.minecraftforge.net/net/minecraftforge/forge/";
    private const string NeoForgeMaven = "https://maven.neoforged.net/releases/net/neoforged/neoforge/";

    /// <summary>从 promos JSON 解析该 MC 版本的完整 Forge 版本串。</summary>
    internal static string ResolveForgeVersion(string promosJson, string gameVersion)
    {
        var root = JsonNode.Parse(promosJson) as JsonObject;
        var promos = root?["promos"] as JsonObject;
        var raw = promos?.Str($"{gameVersion}-recommended")
                  ?? promos?.Str($"{gameVersion}-latest");
        if (string.IsNullOrEmpty(raw))
            throw new IOException($"Forge 没有适配 Minecraft {gameVersion} 的版本（promotions 未收录）");
        // 旧版串自带 MC 后缀（含 '-'），现代版只有 Build 号，要拼上 MC 前缀
        return raw.Contains('-') ? raw : $"{gameVersion}-{raw}";
    }

    /// <summary>NeoForge 版本前缀：1.21.4 → "21.4."，1.21 → "21.0."。</summary>
    internal static string NeoForgePrefix(string gameVersion)
    {
        var seg = gameVersion.Trim().TrimStart('v', 'V').Split('.');
        if (seg.Length >= 3 && int.TryParse(seg[1], out _))
            return $"{seg[1]}.{seg[2]}.";
        if (seg.Length == 2) return $"{seg[1]}.0.";
        throw new ArgumentException($"无法从版本号 {gameVersion} 推导 NeoForge 前缀");
    }

    /// <summary>从 maven-metadata JSON 里挑该 MC 版本最新的 NeoForge 版本。</summary>
    internal static string ResolveNeoForgeVersion(string metaJson, string gameVersion)
    {
        var root = JsonNode.Parse(metaJson) as JsonObject;
        var versions = root?.At("versioning.versions") as JsonArray;
        var prefix = NeoForgePrefix(gameVersion);
        string? best = null;
        if (versions != null)
            foreach (var v in versions)
                if (v is JsonValue jv && jv.TryGetValue(out string? s)
                    && s.StartsWith(prefix, StringComparison.Ordinal)
                    && (best == null || VersionCompare.Compare(s, best) > 0))
                {
                    best = s;
                }
        return best ?? throw new IOException(
            $"NeoForge 没有适配 Minecraft {gameVersion} 的版本（前缀 {prefix} 无匹配，或 maven.neoforged.net 不可达）");
    }

    internal static string ForgeInstallerUrl(string forgeVersion)
        => $"{ForgeMaven}{forgeVersion}/forge-{forgeVersion}-installer.jar";

    internal static string NeoForgeInstallerUrl(string version)
        => $"{NeoForgeMaven}{version}/neoforge-{version}-installer.jar";
}
