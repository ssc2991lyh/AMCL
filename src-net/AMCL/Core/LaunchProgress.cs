namespace AMCL.Core;

/// <summary>启动过程中的阶段（UI 按这个顺序画步骤条）。</summary>
public enum LaunchStage
{
    /// <summary>检查登录状态 / 当前账号。</summary>
    Account,

    /// <summary>获取正版令牌（只有微软正版账号才有这一步）。</summary>
    Token,

    /// <summary>补全文件（client.jar / libraries / assets 缺失的拉下来，已有的跳过）。</summary>
    Files,

    /// <summary>组装参数并拉起 java 进程。</summary>
    Spawn,

    /// <summary>进程已拉起，等待游戏窗口出现。</summary>
    Window,
}

/// <summary>
/// 启动进度上报。<paramref name="Percent"/> 为 null 表示该阶段没有细粒度进度（UI 画不确定态）。
/// <para>Core 层只管喊口令，怎么显示由 UI 决定——Core 不引 XAML。</para>
/// </summary>
public sealed record LaunchProgressInfo(LaunchStage Stage, string Detail = "", double? Percent = null);
