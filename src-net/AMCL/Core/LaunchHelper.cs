namespace AMCL.Core;

/// <summary>实例启动公共流程（主页启动栏 / 实例管理页 / 实例详情页共用，避免三处逻辑漂移）。</summary>
public static class LaunchHelper
{
    /// <summary>
    /// 检查账号 → 补全文件 → 拉起进程，全程通过 <paramref name="progress"/> 上报阶段进度。
    /// <para>补全文件用的是 <see cref="DownloadManager.DownloadVersionAsync"/>：它对已存在且
    /// 大小匹配的文件直接跳过，所以正常启动只是一次本地体检，缺什么补什么。</para>
    /// <para>⚠️ 这条链路以前**没有任何日志**，启动失败时用户只看到一句弹窗、现场全丢
    /// （2026-11-16 排查「启动失败」就被卡住）。现在进出、每阶段、异常全部落盘。</para>
    /// </summary>
    public static async Task<LaunchResult> LaunchAsync(CoreServices services, GameInstance instance,
        IProgress<LaunchProgressInfo>? progress = null, CancellationToken ct = default)
    {
        Helpers.DebugLog.Write(
            $"Launch: 开始 name={instance.Name} version={instance.VersionId} " +
            $"gameDir={instance.GameDir ?? "(默认)"} java={instance.JavaPath ?? "(自动)"} " +
            $"mem={instance.MemoryMb} root={services.BaseDir}");

        try
        {
            // 1. 账号
            var account = services.Auth.Current;
            Helpers.DebugLog.Write(account == null
                ? "Launch: 账号 未登录"
                : $"Launch: 账号 {account.Name} type={account.LoginType}");
            progress?.Report(new(LaunchStage.Account,
                account == null ? "未登录" : $"{account.Name}（{account.LoginTypeText}）", 1));

            // 2. 正版令牌：只有微软账号走这条；外置登录的令牌在登录时已经换好，离线不需要
            if (account?.LoginType == LoginType.Microsoft)
                progress?.Report(new(LaunchStage.Token, "获取正版令牌", null));

            ct.ThrowIfCancellationRequested();

            // 3. 补全文件（本地优先，缺失才联网）
            progress?.Report(new(LaunchStage.Files, "检查版本文件", null));
            var detail = await Task.Run(() =>
                services.Versions.LoadLocalVersionDetail(instance.VersionId)
                ?? services.Versions.FetchVersionDetail(instance.VersionId)).ConfigureAwait(false);
            Helpers.DebugLog.Write(
                $"Launch: 版本 JSON ok id={detail.Str("id")} mainClass={detail.Str("mainClass")} " +
                $"libs={detail.Arr("libraries").Count} assets={detail.Str("assets")}");

            void OnFile(int done, int total, string current)
                => progress?.Report(new(LaunchStage.Files, current,
                    total <= 0 ? 1 : (double)done / total));

            services.Downloads.Progress += OnFile;
            try
            {
                await services.Downloads.DownloadVersionAsync(instance.VersionId, detail)
                    .ConfigureAwait(false);
            }
            finally
            {
                services.Downloads.Progress -= OnFile;
            }
            progress?.Report(new(LaunchStage.Files, "文件齐了", 1));
            Helpers.DebugLog.Write("Launch: 文件补全完成");

            // 3.5 梦鱼托管整合包：启动前先跑更新闸门。
            //     ⚠️ 只有「没有 javaagent」的实例才归我们管——加了 agent 的是阶段一的包，
            //     还原由玩家端程序负责，两边同时动会抢同一批文件。
            if (ServerPack.ServerPackLauncher.IsManagedByAmcl(instance))
            {
                var packProgress = new Progress<ServerPack.PackProgress>(p2 =>
                    progress?.Report(new(LaunchStage.Files, p2.Message,
                        p2.Total > 0 ? (double)p2.Done / p2.Total : 0)));
                progress?.Report(new(LaunchStage.Files, "正在校验服务器整合包…", 0));
                var update = await ServerPack.PackUpdater
                    .UpdateAsync(instance.GameDir ?? services.BaseDir, packProgress, ct)
                    .ConfigureAwait(false);
                Helpers.DebugLog.Write($"Launch: 整合包更新 → {update.Ok} {update.Message}");
                if (!update.Ok)
                {
                    // 更新失败就别硬启动：半新半旧进去只会更难查
                    Helpers.DebugLog.Write("Launch: 整合包更新失败，中止启动: " + update.Message);
                    throw new InvalidOperationException("服务器整合包更新失败：" + update.Message);
                }
            }

            ct.ThrowIfCancellationRequested();

            // 4. 拉起进程
            progress?.Report(new(LaunchStage.Spawn, "组装启动参数", null));
            // 自动内存：启动时现算（哥哥 2026-12-13），没有实例级强制就不会再是写死的 2048
            var effectiveMemory = instance.MemoryAuto ? MemoryPlan.AutoMb() : instance.MemoryMb;
            Helpers.DebugLog.Write(
                $"Launch: 内存 auto={instance.MemoryAuto} 实例值={instance.MemoryMb} 实际={effectiveMemory}");
            var result = await services.Launcher
                .LaunchAsync(instance.VersionId, detail, instance.Name, effectiveMemory,
                    instance.JavaPath, instance.ExtraJvmArgs,
                    instance.WindowWidth, instance.WindowHeight, instance.GameDir,
                    serverAddressOverride: instance.ServerAddress)
                .ConfigureAwait(false);
            Helpers.DebugLog.Write(
                $"Launch: 进程已拉起 pid={result.Process!.Id} gameDir={result.GameDir} log={result.LogFile}");

            // 4.5 已经拉起进程但玩家点了取消 → 把这次启动的游戏进程结束掉
            if (ct.IsCancellationRequested)
            {
                try
                {
                    if (!result.Process!.HasExited) result.Process.Kill(entireProcessTree: true);
                }
                catch (Exception ex)
                {
                    Helpers.DebugLog.Write(ex, "Launch: 取消时结束进程失败");
                }
                ct.ThrowIfCancellationRequested();
            }

            // 5. 等游戏窗口真出现（PCL 同款判定）：进程提前退出 → 抛 GameExitedException，
            //    由页面弹「游戏启动后退出」并把 run.log 末尾贴出来；这期间遮罩停在最后一步。
            //    梦鱼托管包的首启由 javaagent 拦在 premain：玩家端要先校验/补齐几百 MB 才放行，
            //    5 分钟不够（2026-12-13）。所以命中托管包时把等待上限放到 30 分钟。
            var packHosted = (instance.ExtraJvmArgs ?? "").Contains("dreamingfish-bootstrap",
                StringComparison.OrdinalIgnoreCase);
            progress?.Report(new(LaunchStage.Window,
                packHosted ? "等待整合包校验与游戏窗口…" : "等待游戏窗口出现…", null));
            await GameLauncher.WaitForWindowAsync(result.Process!, result.LogFile, progress,
                    packHosted ? TimeSpan.FromMinutes(30) : null)
                .ConfigureAwait(false);
            progress?.Report(new(LaunchStage.Window, "游戏窗口已出现", 1));

            // 6. 记账：最后游玩时间 + 启动次数（概览页「启动次数」用的就是它）。
            //    放在这里而不是各个页面，是为了让主页 / 实例列表 / 详情页三条启动入口
            //    都走同一处，不会有的算有的不算。
            InstanceStore.TouchLaunch(services.BaseDir, instance.Id, instance.Name, DateTime.Now);
            return result;
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write($"Launch: 失败 {ex.GetType().Name}: {ex.Message}");
            Helpers.DebugLog.Write($"Launch: 堆栈 {ex.StackTrace}");
            if (ex.InnerException != null)
                Helpers.DebugLog.Write(
                    $"Launch: 内层 {ex.InnerException.GetType().Name}: {ex.InnerException.Message}");
            throw;
        }
    }

    /// <summary>
    /// 补全文件（详情页「高级管理 → 补全文件」）：把版本 JSON 声明的东西全过一遍，
    /// 已存在且大小对的直接跳过，缺啥下啥。返回 (已完成, 总数)。
    /// </summary>
    public static async Task<(int Done, int Total)> RepairFilesAsync(CoreServices services,
        GameInstance instance, IProgress<LaunchProgressInfo>? progress = null)
    {
        var detail = await Task.Run(() =>
            services.Versions.LoadLocalVersionDetail(instance.VersionId)
            ?? services.Versions.FetchVersionDetail(instance.VersionId)).ConfigureAwait(false);

        var done = 0;
        var total = 0;
        void OnFile(int d, int t, string current)
        {
            done = d;
            total = t;
            progress?.Report(new(LaunchStage.Files, current, t <= 0 ? 1 : (double)d / t));
        }

        services.Downloads.Progress += OnFile;
        try
        {
            await services.Downloads.DownloadVersionAsync(instance.VersionId, detail)
                .ConfigureAwait(false);
        }
        finally
        {
            services.Downloads.Progress -= OnFile;
        }
        Helpers.DebugLog.Write($"Repair: 补全文件完成 name={instance.Name} {done}/{total}");
        return (done, total);
    }

    /// <summary>
    /// 只组装启动参数、**不起进程**（「测试游戏」和「导出启动脚本」共用）。
    /// <para>导出的 .bat 和真启动走的是同一条组装代码，所以脚本行为不会和启动器不一致。</para>
    /// </summary>
    public static async Task<LaunchResult> PlanAsync(CoreServices services, GameInstance instance,
        string? exportScriptPath = null, IProgress<LaunchProgressInfo>? progress = null)
    {
        var account = services.Auth.Current
                      ?? throw new IOException("请先登录（离线账号也行）再导出启动脚本。");

        progress?.Report(new(LaunchStage.Files, "检查版本文件", null));
        var detail = await Task.Run(() =>
            services.Versions.LoadLocalVersionDetail(instance.VersionId)
            ?? services.Versions.FetchVersionDetail(instance.VersionId)).ConfigureAwait(false);

        progress?.Report(new(LaunchStage.Spawn, "组装启动参数", null));
        var result = await services.Launcher.LaunchAsync(
            instance.VersionId, detail, instance.Name, instance.MemoryMb,
            instance.JavaPath, instance.ExtraJvmArgs,
            instance.WindowWidth, instance.WindowHeight, instance.GameDir,
            exportScriptPath, dryRun: true).ConfigureAwait(false);
        progress?.Report(new(LaunchStage.Spawn, "参数组装完成", 1));
        Helpers.DebugLog.Write(
            $"Plan: 组装完成 name={instance.Name} user={account.Name} args={result.Command.Count - 1}");
        return result;
    }
}
