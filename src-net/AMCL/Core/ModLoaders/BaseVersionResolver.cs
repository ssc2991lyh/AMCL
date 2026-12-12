using System.Text.RegularExpressions;

namespace AMCL.Core.ModLoaders;

/// <summary>
/// 从实例的 VersionId 逆推它的 Minecraft 底座版本。
/// 实例只存最终版本目录 id（fabric-loader-0.16.10-1.20.1 / 1.20.1-forge-47.4.28 / neoforge-21.1.80），
/// 但装加载器时必须知道底座 MC 版本，所以这里做一次反解。
/// 优先级：版本 JSON 的 inheritsFrom &gt; 版本号自身形态 &gt; 各加载器命名约定。
/// </summary>
public static class BaseVersionResolver
{
    private static readonly Regex PlainVersion = new(@"^\d+\.\d+(\.\d+)?$", RegexOptions.Compiled);

    public static string? Resolve(string? versionId, string? inheritsFrom = null)
    {
        if (string.IsNullOrWhiteSpace(versionId)) return null;
        var id = versionId.Trim();

        // 1. 安装器写的 inheritsFrom 最可信
        if (!string.IsNullOrEmpty(inheritsFrom) && PlainVersion.IsMatch(inheritsFrom.Trim()))
            return inheritsFrom.Trim();

        // 2. 本身就是原版版本号
        if (PlainVersion.IsMatch(id)) return id;

        // 3. Forge：1.20.1-forge-47.4.28
        var forgeIdx = id.IndexOf("-forge-", StringComparison.OrdinalIgnoreCase);
        if (forgeIdx > 0) return id[..forgeIdx];

        // 4. Fabric / Quilt：fabric-loader-0.16.10-1.20.1（MC 版本永远在最后一段）
        foreach (var prefix in new[] { "fabric-loader-", "quilt-loader-" })
        {
            if (!id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var lastDash = id.LastIndexOf('-');
            if (lastDash > prefix.Length) return id[(lastDash + 1)..];
        }

        // 5. NeoForge：neoforge-21.1.80 → 1.21.1
        if (id.StartsWith("neoforge-", StringComparison.OrdinalIgnoreCase))
            return NeoForgeToMc(id["neoforge-".Length..]);

        // 6. 兜底：1.20.1-custom
        var dash = id.IndexOf('-');
        if (dash > 0 && PlainVersion.IsMatch(id[..dash])) return id[..dash];

        return null;
    }

    /// <summary>
    /// NeoForge 版本号 → MC 版本：21.1.80 → 1.21.1。
    /// ⚠️ 1.20.1 是历史特例：NeoForge 当年沿用 Forge 的 47.1.x 编号。
    /// </summary>
    internal static string? NeoForgeToMc(string nfVersion)
    {
        if (nfVersion.StartsWith("47.1.", StringComparison.Ordinal)) return "1.20.1";
        var parts = nfVersion.Split('.');
        return parts.Length >= 2 ? $"1.{parts[0]}.{parts[1]}" : null;
    }
}
