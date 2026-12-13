namespace AMCL.Core.ServerPack;

public sealed record PackUpdateResult(
    bool Ok,
    string Message,
    PackPlan? Plan = null,
    PackManifest? Manifest = null,
    int Downloaded = 0);

/// <summary>
/// 梦鱼托管实例的「更新闸门」：拉起游戏之前先跑一遍。
/// <para>步骤：回滚未完成事务 → 拉最新清单并验签 → 防回退 → 算差异 → 下载缺的对象
/// → 事务替换 → 落状态（verified-installation / trust-state / release-manifest）。</para>
/// <para>玩家自管、首次提供、可选组这些语义在 <see cref="PackPlanner"/> 里，这里只做编排。</para>
/// </summary>
public static class PackUpdater
{
    public static async Task<PackUpdateResult> UpdateAsync(string instanceRoot,
        IProgress<PackProgress>? progress = null, CancellationToken ct = default,
        bool downloadOnly = false)
    {
        var binding = PackBindService.LoadInstanceBinding(instanceRoot);
        if (binding == null)
            return new PackUpdateResult(false, "这个实例还没接入服务器整合包");

        var local = PackLocalState.For(instanceRoot, binding.PlayerHome);
        try
        {
            local.EnsureDirectories();

            // 0. 上次没做完的事务先回滚，别在脏状态上继续
            var recovered = PackTransaction.Recover(local, m => progress?.Report(new PackProgress(m)));
            if (recovered > 0)
                progress?.Report(new PackProgress($"已回滚 {recovered} 个未完成事务"));

            // 1. 拉清单 + 验签（四关在 PackManifestClient 里）
            progress?.Report(new PackProgress("正在向服务器校验版本…"));
            var latest = await PackManifestClient.FetchLatestAsync(binding, ct).ConfigureAwait(false);
            if (!latest.Ok || latest.Manifest == null)
                return new PackUpdateResult(false, "检查失败：" + latest.Message);

            var manifest = latest.Manifest;

            // 2. 防回退：本次拿到的序列号不能比信任记录里的低
            var trust = local.LoadTrustState();
            if (trust != null && trust.HighestSequence > manifest.Sequence)
                return new PackUpdateResult(false,
                    $"服务器返回的版本比本地记录更旧（{manifest.Sequence} < {trust.HighestSequence}），已拒绝。",
                    null, manifest);

            // 3. 算差异
            var installed = local.LoadInstallState();
            var maintenance = local.LoadMaintenanceState();
            var preferences = local.LoadPreferences();
            var plan = PackPlanner.Create(manifest, local, installed, maintenance, preferences,
                local.LoadOptionPreferences());

            if (plan.Unsupported != null)
                return new PackUpdateResult(false, plan.Unsupported, plan, manifest);

            progress?.Report(new PackProgress(PackPlanner.Describe(plan)));

            if (plan.IsEmpty)
            {
                // 没东西要动：仍刷新信任记录 / 清单副本（版本可能一样但时间戳变了）
                SaveStates(local, manifest, latest, maintenance);
                progress?.Report(new PackProgress("本地已是最新版本", 1, 1));
                return new PackUpdateResult(true, "本地已是最新版本", plan, manifest, 0);
            }

            // 4. 下载缺的对象（缓存目录，内容寻址）
            var toDownload = plan.Operations
                .Where(o => o.Kind == PackOpKind.Install && o.File != null)
                .Select(o => o.File!)
                .Where(f => !File.Exists(local.CachePath(f.Sha256)))
                .ToList();

            var done = 0;
            foreach (var file in toDownload)
            {
                ct.ThrowIfCancellationRequested();
                done++;
                progress?.Report(new PackProgress(
                    $"正在下载 {done}/{toDownload.Count}：{Path.GetFileName(file.Path)}",
                    done, toDownload.Count));
                await PackObjectClient.DownloadAsync(binding.BaseUrl, file,
                    local.CachePath(file.Sha256), null, ct).ConfigureAwait(false);
            }

            if (downloadOnly)
                return new PackUpdateResult(true,
                    $"已下载 {toDownload.Count} 个文件（未应用）", plan, manifest, toDownload.Count);

            // 5. 事务替换
            progress?.Report(new PackProgress("正在应用更新…", 0, plan.InstallCount + plan.RemoveCount));
            var transactionId = PackTransaction.Apply(local, plan, progress, ct);

            // 6. 落状态（顺序很重要：文件已经改完，这里失败也只影响"记账"，不破坏内容）
            SaveStates(local, manifest, latest, maintenance);

            PackTransaction.Finish(local, transactionId);
            progress?.Report(new PackProgress("更新完成", 1, 1));

            return new PackUpdateResult(true,
                $"更新完成：安装 {plan.InstallCount} 个、移除 {plan.RemoveCount} 个、保留 {plan.KeepCount} 个",
                plan, manifest, toDownload.Count);
        }
        catch (OperationCanceledException)
        {
            return new PackUpdateResult(false, "已取消更新");
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "PackUpdater.UpdateAsync " + instanceRoot);
            return new PackUpdateResult(false, "更新失败：" + ex.Message);
        }
    }

    /// <summary>只算差异 + 拉清单，不动文件（界面「检查更新」用）。</summary>
    public static async Task<PackUpdateResult> CheckAsync(string instanceRoot, CancellationToken ct = default)
    {
        var binding = PackBindService.LoadInstanceBinding(instanceRoot);
        if (binding == null) return new PackUpdateResult(false, "这个实例还没接入服务器整合包");

        var local = PackLocalState.For(instanceRoot, binding.PlayerHome);
        var latest = await PackManifestClient.FetchLatestAsync(binding, ct).ConfigureAwait(false);
        if (!latest.Ok || latest.Manifest == null)
            return new PackUpdateResult(false, "检查失败：" + latest.Message);

        var plan = PackPlanner.Create(latest.Manifest, local, local.LoadInstallState(),
            local.LoadMaintenanceState(), local.LoadPreferences(), local.LoadOptionPreferences());
        if (plan.Unsupported != null) return new PackUpdateResult(false, plan.Unsupported, plan, latest.Manifest);

        return new PackUpdateResult(true, PackPlanner.Describe(plan), plan, latest.Manifest);
    }

    private static void SaveStates(PackLocalState local, PackManifest manifest,
        LatestManifestResult latest, PackMaintenanceState maintenance)
    {
        // 维护状态：本次装上的 INITIAL 文件记进 initializedPaths（之后就不再补回）
        foreach (var file in manifest.Files)
        {
            var preset = file.Preset.ToPreset(null);
            if (preset == PackPreset.Initial)
                maintenance.InitializedPaths.Add(PackMaintenanceState.Normalize(file.Path));
        }
        local.SaveMaintenanceState(maintenance);

        // 安装快照：这一版应当存在的全部文件
        var state = new PackInstallState
        {
            ProjectId = manifest.ProjectId,
            ReleaseId = manifest.ReleaseId,
            Sequence = manifest.Sequence,
            ManifestSha256 = latest.ManifestSha256 ?? "",
            VerifiedAt = DateTimeOffset.Now,
        };
        foreach (var file in manifest.Files)
            state.Files[PackMaintenanceState.Normalize(file.Path)] = new PackInstallState.PackFileState(
                file.Sha256, file.Size, file.Preset.ToPreset(null), file.OptionalGroup);
        local.SaveInstallState(state);

        // 信任状态：记住最高序列号，防止服务端把版本往回倒
        local.SaveTrustState(new PackTrustState
        {
            ProjectId = manifest.ProjectId,
            HighestSequence = Math.Max(manifest.Sequence, local.LoadTrustState()?.HighestSequence ?? 0),
            ReleaseId = manifest.ReleaseId,
            ManifestSha256 = latest.ManifestSha256 ?? "",
        });

        if (latest.RawJson != null && latest.SignatureBase64 != null)
            local.SaveReleaseManifest(latest.RawJson, latest.SignatureBase64);
    }
}
