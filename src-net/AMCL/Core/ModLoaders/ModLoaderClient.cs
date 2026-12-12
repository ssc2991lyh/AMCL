using System.Text.Json.Nodes;

namespace AMCL.Core.ModLoaders;

/// <summary>
/// Fabric / Quilt 元数据处理 + 版本 JSON 合并（两者 profile JSON 同构，直装不需要跑安装器）。
/// 合并产物是一个完整 vanilla 风格版本 JSON（inheritsFrom 已消解），
/// 之后走既有 DownloadVersionAsync / GameLauncher 链路，零侵入。
/// </summary>
public static class ModLoaderClient
{
    /// <summary>
    /// 从 meta 列表挑最新稳定版。Fabric 列表带 loader.stable 标记直接信；
    /// Quilt 列表没有该标记，退而过滤 -beta/-alpha/-rc/-pre 预览后缀取最高版本；
    /// 全是预览版时返回最高版本（总比装不上强）。
    /// </summary>
    internal static string PickLatest(JsonArray list, bool useStableFlag)
    {
        string? bestFlagged = null;
        string? bestAny = null;
        foreach (var item in list)
        {
            var v = item.StrAt("loader.version");
            if (string.IsNullOrEmpty(v)) continue;
            if (bestAny == null || VersionCompare.Compare(v, bestAny) > 0) bestAny = v;
            var ok = useStableFlag
                ? item.At("loader")?.Bool("stable") ?? false
                : !IsPrerelease(v);
            if (ok && (bestFlagged == null || VersionCompare.Compare(v, bestFlagged) > 0))
                bestFlagged = v;
        }
        return bestFlagged ?? bestAny
            ?? throw new IOException("加载器版本列表为空或格式无法识别");
    }

    internal static bool IsPrerelease(string v) =>
        v.Contains("-beta", StringComparison.OrdinalIgnoreCase)
        || v.Contains("-alpha", StringComparison.OrdinalIgnoreCase)
        || v.Contains("-rc", StringComparison.OrdinalIgnoreCase)
        || v.Contains("-pre", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 合并 vanilla 版本 JSON 与加载器 profile JSON：
    /// · id/mainClass 用加载器的；libraries 追加（先规范化旧式 maven 描述）；
    /// · arguments.game 追加（加载器的 jvm 参数 MC 不需要，丢弃）；
    /// · inheritsFrom 消解掉（vanilla 的 downloads/assetIndex/assets/javaVersion 全保留）。
    /// </summary>
    internal static JsonObject MergeProfile(JsonObject vanilla, JsonObject profile, string newId)
    {
        var merged = vanilla.DeepClone() as JsonObject ?? new JsonObject();
        merged["id"] = newId;
        if (profile["mainClass"] is JsonValue mc
            && mc.TryGetValue(out string? mainClass) && !string.IsNullOrEmpty(mainClass))
        {
            merged["mainClass"] = mainClass;
        }

        var libs = new JsonArray();
        if (merged["libraries"] is JsonArray vanillaLibs)
        {
            foreach (var l in vanillaLibs)
            {
                if (l is JsonObject lo) NormalizeLibrary(lo);
                libs.Add(l?.DeepClone());
            }
        }
        foreach (var l in profile.Arr("libraries"))
        {
            if (l is not JsonObject lo2) continue;
            NormalizeLibrary(lo2);
            libs.Add(lo2.DeepClone());
        }
        merged["libraries"] = libs;

        if (profile["arguments"] is JsonObject pa && pa["game"] is JsonArray gameArgs && gameArgs.Count > 0
            && merged["arguments"] is JsonObject va && va["game"] is JsonArray vanillaGame)
        {
            foreach (var a in gameArgs) vanillaGame.Add(a?.DeepClone());
        }

        merged.Remove("inheritsFrom");
        return merged;
    }

    /// <summary>
    /// 旧式 maven 库描述（name + url）→ 新版 downloads.artifact。
    /// Fabric/Quilt 的 profile libraries 全是这种格式，DownloadManager 只认 downloads.artifact；
    /// 路径按 maven 规范由 name 推导：group:artifact:version[:classifier]。
    /// </summary>
    internal static void NormalizeLibrary(JsonObject lib)
    {
        if (lib["downloads"] is JsonObject) return; // 已是新式
        var name = lib.Str("name");
        if (string.IsNullOrEmpty(name)) return;
        var parts = name.Split(':');
        if (parts.Length < 3) return;
        var group = parts[0].Replace('.', '/');
        var artifact = parts[1];
        var version = parts[2];
        var classifier = parts.Length >= 4 ? parts[3] : null;
        var file = classifier == null
            ? $"{artifact}-{version}.jar"
            : $"{artifact}-{version}-{classifier}.jar";
        var path = $"{group}/{artifact}/{version}/{file}";
        var baseUrl = (lib.Str("url") ?? "https://libraries.minecraft.net/").TrimEnd('/') + "/";
        lib["downloads"] = new JsonObject
        {
            ["artifact"] = new JsonObject
            {
                ["path"] = path,
                ["url"] = baseUrl + path,
                ["size"] = 0,
            },
        };
    }
}
