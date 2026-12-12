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
        IProgress<LaunchProgressInfo>? progress = null)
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

            // 4. 拉起进程
            progress?.Report(new(LaunchStage.Spawn, "组装启动参数", null));
            var result = await services.Launcher
                .LaunchAsync(instance.VersionId, detail, instance.Name, instance.MemoryMb,
                    instance.JavaPath, instance.ExtraJvmArgs,
                    instance.WindowWidth, instance.WindowHeight, instance.GameDir)
                .ConfigureAwait(false);
            Helpers.DebugLog.Write(
                $"Launch: 进程已拉起 pid={result.Process.Id} gameDir={result.GameDir} log={result.LogFile}");

            // 5. 等游戏窗口真出现（PCL 同款判定）：进程提前退出 → 抛 GameExitedException，
            //    由页面弹「游戏启动后退出」并把 run.log 末尾贴出来；这期间遮罩停在最后一步。
            progress?.Report(new(LaunchStage.Window, "等待游戏窗口出现…", null));
            await GameLauncher.WaitForWindowAsync(result.Process, result.LogFile, progress)
                .ConfigureAwait(false);
            progress?.Report(new(LaunchStage.Window, "游戏窗口已出现", 1));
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
}
