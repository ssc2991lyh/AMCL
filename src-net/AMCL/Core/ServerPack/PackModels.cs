using System.Text.Json.Nodes;

namespace AMCL.Core.ServerPack;

/// <summary>
/// 梦鱼（DreamingFish）部署包的最小模型集。只放「客户端要用的字段」，
/// 服务端那套发布/扫描逻辑一律不碰（哥哥 2026-12-13：只做客户端）。
/// <para>JSON 取值统一用 <see cref="JsonExtensions"/>（AMCL.Core 里已有的容错扩展）。</para>
/// </summary>
public sealed record PackBinding(
    int SchemaVersion,
    string ProjectId,
    string BaseUrl,
    string PublicKey,
    string PlayerHome,
    string? ProductName)
{
    public static PackBinding? Parse(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o) return null;
            var projectId = o.Str("projectId");
            var baseUrl = o.Str("baseUrl");
            var publicKey = o.Str("publicKey");
            var playerHome = o.Str("playerHome");
            if (string.IsNullOrWhiteSpace(projectId) || string.IsNullOrWhiteSpace(baseUrl)
                || string.IsNullOrWhiteSpace(publicKey) || string.IsNullOrWhiteSpace(playerHome))
                return null;
            return new PackBinding(
                (int)o.Long("schemaVersion", 1), projectId!, baseUrl!, publicKey!,
                playerHome!, o.At("fallbackBranding")?.Str("productName"));
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>清单里的一个文件（path 相对实例根）。</summary>
public sealed record PackFile(
    string Path, string Sha256, long Size, string? Preset, string? OptionalGroup);

/// <summary>
/// 「撤回问题版本」指令（梦鱼 withdrawals）。**每一版都会重复携带，直到服主明确结束**。
/// <para>命中玩家本地副本时：版本类（VERSION）移入备份；移除类（REMOVAL）也移入备份，
/// 且该路径在发布清单里还有内容时用新内容替换。</para>
/// </summary>
public sealed record PackWithdrawalItem(
    string Sha256, long Size, string Path, string? ComponentId, string? Version)
{
    /// <summary>模组按整个 <c>mods/</c> 目录搜（改了名/重下过的同一版本也能认出来）。</summary>
    public bool ModScoped => ComponentId != null
        || (Path.StartsWith("mods/", StringComparison.OrdinalIgnoreCase)
            && Path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));
}

public sealed record PackWithdrawal(
    string Id, string Reason, bool Removal, IReadOnlyList<PackWithdrawalItem> Items);

/// <summary>发布清单（ReleaseManifest）里客户端真正要用的字段。</summary>
public sealed record PackManifest(
    int SchemaVersion,
    string ProjectId,
    string ReleaseId,
    long Sequence,
    string DisplayVersion,
    string MinimumPlayerVersion,
    string Changelog,
    string? ProductName,
    IReadOnlyList<string> RequiredCapabilities,
    IReadOnlyList<PackFile> Files,
    IReadOnlyDictionary<string, bool> OptionalGroups,
    int Withdrawals,
    IReadOnlyList<PackWithdrawal> WithdrawalList,
    int Corrections,
    int CleanupDirectories,
    bool HasPackRoot,
    bool HasConfigPatches)
{
    public static PackManifest? Parse(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o) return null;

            var files = new List<PackFile>();
            foreach (var n in o.Arr("files"))
            {
                var path = n.Str("path");
                var sha = n.Str("sha256");
                if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(sha)) continue;
                files.Add(new PackFile(path, sha, n.Long("size"),
                    n.Str("preset"), n.Str("optionalGroup")));
            }

            var groups = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in o.Arr("optionalGroups"))
            {
                var id = g.Str("id");
                if (!string.IsNullOrEmpty(id)) groups[id] = g.Bool("defaultInstall");
            }

            var capabilities = o.Arr("requiredCapabilities")
                .Select(n => n?.ToString())
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v!)
                .ToList();

            var withdrawalList = new List<PackWithdrawal>();
            foreach (var w in o.Arr("withdrawals"))
            {
                var items = new List<PackWithdrawalItem>();
                foreach (var it in w.Arr("items"))
                {
                    var itemPath = it.Str("path");
                    if (string.IsNullOrEmpty(itemPath)) continue;
                    items.Add(new PackWithdrawalItem(
                        it.Str("sha256") ?? "", it.Long("size"), itemPath,
                        it.Str("componentId"), it.Str("version")));
                }
                withdrawalList.Add(new PackWithdrawal(
                    w.Str("id") ?? "",
                    w.Str("reason") ?? "",
                    string.Equals(w.Str("kind"), "REMOVAL", StringComparison.OrdinalIgnoreCase),
                    items));
            }

            return new PackManifest(
                (int)o.Long("schemaVersion", 1),
                o.Str("projectId") ?? "",
                o.Str("releaseId") ?? "",
                o.Long("sequence"),
                o.Str("displayVersion") ?? "",
                o.Str("minimumPlayerVersion") ?? "",
                o.Str("changelog") ?? "",
                o.At("branding")?.Str("productName"),
                capabilities, files, groups,
                withdrawalList.Sum(w => w.Items.Count),
                withdrawalList,
                o.Arr("corrections").Count,
                o.Arr("cleanupDirectories").Count,
                o.At("packRoot") is JsonObject,
                (o.Arr("configPatches").Count > 0) || (o.At("configPatches") is JsonObject));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>本次导入要不要下这个文件：非默认可选组的先跳过（之后玩家端按需拉）。</summary>
    public bool ShouldInstall(PackFile file)
        => file.OptionalGroup is null
           || (OptionalGroups.TryGetValue(file.OptionalGroup, out var byDefault) && byDefault);
}
