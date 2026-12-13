namespace AMCL.Core.ServerPack;

public enum PackOpKind
{
    /// <summary>下载并放到目标位置（本地若有旧版，先备份）。</summary>
    Install,

    /// <summary>移除本地副本（先备份到 archive）。</summary>
    Remove,

    /// <summary>本地改过但玩家自管 / 首次提供已交付 → 保持原样。</summary>
    Keep,
}

public sealed record PackOp(PackOpKind Kind, string Path, PackFile? File, string Reason);

public sealed record PackPlan(
    IReadOnlyList<PackOp> Operations,
    long DownloadBytes,
    string? Unsupported)
{
    public int InstallCount => Operations.Count(o => o.Kind == PackOpKind.Install);
    public int RemoveCount => Operations.Count(o => o.Kind == PackOpKind.Remove);
    public int KeepCount => Operations.Count(o => o.Kind == PackOpKind.Keep);
    public bool IsEmpty => InstallCount == 0 && RemoveCount == 0;
}

/// <summary>
/// 算「这次要动哪些文件」。规则照抄梦鱼 UpdatePlanner 的决策表
/// （见 DREAMINGFISH-CLIENT-SPEC.md 第 5 节），不自己发明：
/// <list type="bullet">
/// <item>REQUIRED：永远跟着发布（玩家自管也覆盖），清单移除了就删</item>
/// <item>SYNC：玩家自管/停用则保留；否则跟随发布，移除也删</item>
/// <item>INITIAL：只提供一次（记住 initializedPaths），之后归玩家，清单移除也不删</item>
/// <item>DEFAULT_CONFIG：只有当本地仍等于上次下发内容时才更新</item>
/// </list>
/// </summary>
public static class PackPlanner
{
    public static PackPlan Create(
        PackManifest manifest,
        PackLocalState local,
        PackInstallState? installed,
        PackMaintenanceState maintenance,
        PackPreferences preferences,
        PackOptionPreferences? optionPreferences = null)
    {
        // 我们还不支持 withdrawals / corrections / 配置合并 / 外层目录：清单里出现就必须拒绝，
        // 否则会按错语义处理玩家文件（诚实比"能跑"重要）。
        var unsupported = DescribeUnsupported(manifest);
        if (unsupported != null) return new PackPlan(Array.Empty<PackOp>(), 0, unsupported);

        var operations = new List<PackOp>();
        long downloadBytes = 0;
        var manifestPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 服主撤回的问题版本：本地命中的副本一律要动（替换成新版或直接移走）
        var withdrawn = PackWithdrawalMatcher
            .FindHits(local.InstanceRoot, manifest.WithdrawalList)
            .GroupBy(h => h.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var file in manifest.Files)
        {
            var path = PackMaintenanceState.Normalize(file.Path);
            manifestPaths.Add(path);

            var preset = file.Preset.ToPreset(null);
            var localFile = Path.Combine(local.InstanceRoot, path.Replace('/', Path.DirectorySeparatorChar));
            var exists = File.Exists(localFile);
            var sameAsPublished = exists && !withdrawn.ContainsKey(path)
                && PackObjectClient.Sha256Of(localFile)
                    .Equals(file.Sha256, StringComparison.OrdinalIgnoreCase);

            // 可选组关掉 → 这个文件不该存在；我们装过的（内容一致）就移走，玩家改过的留着
            var group = manifest.GroupOf(file.OptionalGroup);
            if (group != null && optionPreferences != null && !optionPreferences.IsEnabled(group))
            {
                if (exists && sameAsPublished)
                    operations.Add(new PackOp(PackOpKind.Remove, path, null, "可选内容已关闭"));
                else
                    operations.Add(new PackOp(PackOpKind.Keep, path, file, "可选内容已关闭"));
                continue;
            }

            if (sameAsPublished)
            {
                operations.Add(new PackOp(PackOpKind.Keep, path, file, "已是最新"));
                continue;
            }

            // 玩家自管：除强制同步外都尊重
            var selfManaged = preferences.IsSelfManaged(path, null);
            if (selfManaged && preset != PackPreset.Required)
            {
                operations.Add(new PackOp(PackOpKind.Keep, path, file, "玩家自管"));
                continue;
            }

            // 首次提供：交付过就不再补
            if (preset == PackPreset.Initial && maintenance.InitializedPaths.Contains(path))
            {
                operations.Add(new PackOp(PackOpKind.Keep, path, file, "首次提供已交付"));
                continue;
            }

            // 默认配置：本地改过就尊重玩家
            if (preset == PackPreset.DefaultConfig && exists
                && installed != null && installed.Files.TryGetValue(path, out var prev)
                && !string.Equals(prev.Sha256, file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                operations.Add(new PackOp(PackOpKind.Keep, path, file, "默认配置已被玩家改动"));
                continue;
            }

            operations.Add(new PackOp(PackOpKind.Install, path, file,
                exists ? "需要更新" : "需要安装"));
            downloadBytes += file.Size;
        }

        // 被撤回、但这一版清单里没有的副本 → 移入备份（服主已移除）
        foreach (var (path, hit) in withdrawn)
        {
            if (manifestPaths.Contains(path)) continue;   // 清单里还有 → 上面已替换
            if (operations.Any(o => string.Equals(o.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
            var localFile = Path.Combine(local.InstanceRoot, path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(localFile)) continue;
            operations.Add(new PackOp(PackOpKind.Remove, path, null,
                hit.Withdrawal.Removal ? "服主已移除" : "服主撤回了问题版本"));
        }

        // 上一版装过、这一版清单里没有了 → 按 preset 决定删不删
        if (installed != null)
        {
            foreach (var (path, old) in installed.Files)
            {
                if (manifestPaths.Contains(path)) continue;
                if (old.Preset is PackPreset.Initial) continue;          // 首次提供：归玩家
                if (preferences.IsSelfManaged(path, null)) continue;      // 玩家自管：不动
                var localFile = Path.Combine(local.InstanceRoot, path.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(localFile)) continue;
                operations.Add(new PackOp(PackOpKind.Remove, path, null, "发布里已移除"));
            }
        }

        return new PackPlan(operations, downloadBytes, null);
    }

    private static string? DescribeUnsupported(PackManifest manifest)
    {
        // 这几块我们还没实现：宁可明确拒绝，也不按错语义动玩家文件
        var missing = new List<string>();
        if (manifest.Corrections > 0) missing.Add($"纠正指令 {manifest.Corrections} 条");
        if (manifest.CleanupDirectories > 0) missing.Add($"清理目录 {manifest.CleanupDirectories} 个");
        if (manifest.HasConfigPatches) missing.Add("配置合并规则");
        if (manifest.HasPackRoot) missing.Add("外层目录（packRoot）");
        return missing.Count == 0 ? null : "这个发布用到还没实现的能力：" + string.Join("、", missing);
    }

    /// <summary>给界面看的一句话。</summary>
    public static string Describe(PackPlan plan)
    {
        if (plan.Unsupported != null) return "不支持：" + plan.Unsupported;
        if (plan.IsEmpty) return "本地已是最新，无需下载";
        var withdrawn = plan.Operations.Count(o => o.Reason.Contains("服主"));
        return $"需要下载 {plan.InstallCount} 个文件（{plan.DownloadBytes / 1048576.0:F1} MB）"
               + (plan.RemoveCount > 0 ? $"、移除 {plan.RemoveCount} 个" : "")
               + (withdrawn > 0 ? $"、处理服主撤回 {withdrawn} 个" : "")
               + (plan.KeepCount > 0 ? $"、保留 {plan.KeepCount} 个" : "");
    }
}
