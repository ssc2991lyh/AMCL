using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AMCL.Core.ModLoaders;

/// <summary>一次加载器探测结果（<see cref="Version"/> 可能为空 = 认得加载器但认不出版本号）。</summary>
public sealed record DetectedLoader(ModLoaderKind Kind, string? Version)
{
    public bool IsModded => Kind != ModLoaderKind.Vanilla;

    public static readonly DetectedLoader Vanilla = new(ModLoaderKind.Vanilla, null);
}

/// <summary>
/// 从版本 JSON 里认模组加载器。
/// <para>为什么不能只按目录名猜：整合包的版本目录经常被改名成
/// <c>BattleArmory TACZ</c> / <c>EaseCation</c> / <c>零柒茶馆-07Tea</c> 这种，
/// 名字里根本没有 forge/fabric 字样，以前一律判成原版 → 列表上看不到加载器徽标、
/// 「模组目录」按钮也不出现（2026-12-12 哥哥指出「这几个为什么模组加载器检测不出来」）。</para>
/// <para>版本 JSON 自己是自描述的，两种线索足够可靠：</para>
/// <list type="bullet">
/// <item><c>libraries</c> 里的 maven 坐标：<c>net.fabricmc:fabric-loader:0.19.2</c>、
/// <c>org.quiltmc:quilt-loader:0.27.1</c>、<c>net.minecraftforge:fmlloader:1.20.1-47.4.22</c>、
/// <c>net.neoforged:neoforge:21.1.243</c>（1.20.1 那一代是 <c>net.neoforged:forge:</c>）</item>
/// <item><c>mainClass</c>：KnotClient / quilt 的 loader / cpw.mods.bootstraplauncher</item>
/// </list>
/// <para>⚠️ NeoForge 必须排在 Forge 前面判：两者都用 cpw.mods 的 BootstrapLauncher，
/// 只能靠 libraries 里的 group 区分。</para>
/// </summary>
public static class LoaderDetector
{
    /// <summary>优先用版本 JSON；读不到（缺文件/半成品目录）才退回按目录名猜。</summary>
    public static DetectedLoader Detect(JsonObject? versionJson, string versionId)
    {
        var fromJson = FromJson(versionJson);
        var kind = fromJson.IsModded ? fromJson : GuessFromName(versionId);
        if (!kind.IsModded) return DetectedLoader.Vanilla;

        // 版本号优先用 JSON 里的（最准）；NeoForge 的合并版 JSON 常常没有
        // net.neoforged:neoforge 这条坐标，这时才从目录名尾巴上抠（xxx-NeoForge_21.1.243）
        var version = fromJson.Version ?? VersionFromName(versionId);
        return kind with { Version = version };
    }

    /// <summary>从目录名尾部的 <c>Forge_47.4.16</c> / <c>Fabric_0.19.2</c> 抠版本号。</summary>
    private static readonly Regex NameVersion = new(
        @"(?:neoforge|forge|fabric|quilt)[-_ ]*(?:loader)?[-_ ]*([0-9][0-9A-Za-z.+_\-]*)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static string? VersionFromName(string? versionId)
    {
        if (string.IsNullOrEmpty(versionId)) return null;
        var m = NameVersion.Match(versionId);
        return m.Success ? m.Groups[1].Value.TrimEnd('.', '_', '-', ' ') : null;
    }

    /// <summary>只看版本 JSON。判不出来返回 <see cref="DetectedLoader.Vanilla"/>。</summary>
    public static DetectedLoader FromJson(JsonObject? json)
    {
        if (json == null) return DetectedLoader.Vanilla;

        var libs = json.Arr("libraries");
        var main = json.Str("mainClass") ?? "";

        // libraries 里某个 group:artifact 前缀对应的版本号（坐标形如 group:artifact:version[:classifier]）
        string? LibVersion(string prefix)
        {
            foreach (var lib in libs)
            {
                var name = lib.Str("name");
                if (string.IsNullOrEmpty(name)) continue;
                if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                var rest = name[prefix.Length..];
                var colon = rest.IndexOf(':');
                return colon > 0 ? rest[..colon] : rest;
            }
            return null;
        }

        bool HasLib(string prefix) => LibVersion(prefix) != null;

        // 1. NeoForge（含 1.20.1 的旧坐标 net.neoforged:forge）
        if (HasLib("net.neoforged:neoforge:")
            || HasLib("net.neoforged:forge:")
            || HasLib("net.neoforged.fancymodloader:")
            || main.Contains("neoforged", StringComparison.OrdinalIgnoreCase))
        {
            var version = LibVersion("net.neoforged:neoforge:") ?? LibVersion("net.neoforged:forge:");
            return new DetectedLoader(ModLoaderKind.NeoForge, version);
        }

        // 2. Fabric
        if (HasLib("net.fabricmc:fabric-loader:")
            || main.Contains("fabricmc", StringComparison.OrdinalIgnoreCase))
        {
            return new DetectedLoader(ModLoaderKind.Fabric, LibVersion("net.fabricmc:fabric-loader:"));
        }

        // 3. Quilt
        if (HasLib("org.quiltmc:quilt-loader:")
            || main.Contains("quiltmc", StringComparison.OrdinalIgnoreCase))
        {
            return new DetectedLoader(ModLoaderKind.Quilt, LibVersion("org.quiltmc:quilt-loader:"));
        }

        // 4. Forge（fmlloader 的版本号就是 1.20.1-47.4.22 这种完整串）
        if (HasLib("net.minecraftforge:fmlloader:")
            || HasLib("net.minecraftforge:forge:")
            || main.Contains("minecraftforge", StringComparison.OrdinalIgnoreCase))
        {
            var version = LibVersion("net.minecraftforge:fmlloader:") ?? LibVersion("net.minecraftforge:forge:");
            return new DetectedLoader(ModLoaderKind.Forge, version);
        }

        return DetectedLoader.Vanilla;
    }

    /// <summary>按版本目录名猜（NeoForge 必须先于 Forge 判断，否则 "neoforge" 会被 forge 吃掉）。</summary>
    public static DetectedLoader GuessFromName(string versionId)
    {
        var n = (versionId ?? "").ToLowerInvariant();
        if (n.Contains("neoforge")) return new DetectedLoader(ModLoaderKind.NeoForge, null);
        if (n.Contains("fabric")) return new DetectedLoader(ModLoaderKind.Fabric, null);
        if (n.Contains("quilt")) return new DetectedLoader(ModLoaderKind.Quilt, null);
        if (n.Contains("forge")) return new DetectedLoader(ModLoaderKind.Forge, null);
        return DetectedLoader.Vanilla;
    }
}
