using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using AMCL.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml.Media;

namespace AMCL.ViewModels;

/// <summary>一个进度步骤的状态。</summary>
public enum StageState
{
    Pending,
    Active,
    Done,
    Failed,
}

/// <summary>启动进度条上的一个步骤。</summary>
public partial class LaunchStageItem : ObservableObject
{
    public string Label { get; }

    public LaunchStage Stage { get; }

    private StageState _state;

    public LaunchStageItem(LaunchStage stage, string label)
    {
        Stage = stage;
        Label = label;
    }

    public StageState State
    {
        get => _state;
        set
        {
            if (!SetProperty(ref _state, value)) return;
            OnPropertyChanged(nameof(Marker));
            OnPropertyChanged(nameof(MarkerBrush));
            OnPropertyChanged(nameof(TextOpacity));
        }
    }

    /// <summary>状态记号：○ 待开始 / ● 进行中 / ✓ 完成 / ✕ 失败（用文本不用字体图标，省得缺字形）。</summary>
    public string Marker => _state switch
    {
        StageState.Done => "✓",
        StageState.Active => "●",
        StageState.Failed => "✕",
        _ => "○",
    };

    public Brush MarkerBrush => new SolidColorBrush(_state switch
    {
        StageState.Done => ColorHelper.FromArgb(255, 90, 190, 110),
        StageState.Active => ColorHelper.FromArgb(255, 90, 150, 240),
        StageState.Failed => ColorHelper.FromArgb(255, 220, 90, 90),
        _ => ColorHelper.FromArgb(255, 140, 140, 140),
    });

    public double TextOpacity => _state == StageState.Pending ? 0.5 : 1;
}

/// <summary>
/// 启动进度遮罩的状态（主窗口级别，主页 / 实例页 / 详情页三处启动共用一套）。
/// <para>Core 的 <see cref="LaunchHelper"/> 只往 <see cref="IProgress{T}"/> 里丢口令，
/// 这里负责把它翻译成步骤条 + 进度条。</para>
/// </summary>
public partial class LaunchProgressViewModel : ObservableObject
{
    public ObservableCollection<LaunchStageItem> Stages { get; } = new();

    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _detail = "";
    [ObservableProperty] private double _percent;
    [ObservableProperty] private bool _isIndeterminate = true;

    private LaunchStageItem? _current;

    /// <summary>正在进行的这次启动的取消源（哥哥 2026-12-14：遮罩上要能点取消）。</summary>
    private CancellationTokenSource? _cts;

    /// <summary>还能不能取消（启动完成后按钮禁用）。</summary>
    [ObservableProperty] private bool _canCancel;

    /// <summary>带进度遮罩的启动入口。异常照常抛给调用方，由页面弹错误提示。</summary>
    public async Task<LaunchResult> RunAsync(CoreServices services, GameInstance instance)
    {
        Begin(instance);
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        CanCancel = true;
        try
        {
            var result = await LaunchHelper.LaunchAsync(
                services, instance, new Progress<LaunchProgressInfo>(Apply), _cts.Token);

            foreach (var item in Stages) item.State = StageState.Done;
            // 能走到这儿说明「窗口已经出现了」（Core 那边等到窗口才返回），不是「进程起来了」
            Detail = "游戏窗口已出现";
            Percent = 1;
            IsIndeterminate = false;
            CanCancel = false;
            _ = HideAfterAsync(900);
            return result;
        }
        catch (OperationCanceledException)
        {
            // 玩家点了取消：不当错误弹窗，只提示一下
            if (_current != null) _current.State = StageState.Failed;
            Detail = "已取消启动";
            IsIndeterminate = false;
            CanCancel = false;
            _ = HideAfterAsync(1200);
            throw;
        }
        catch
        {
            if (_current != null) _current.State = StageState.Failed;
            IsIndeterminate = false;
            CanCancel = false;
            _ = HideAfterAsync(1500);
            throw;
        }
    }

    /// <summary>遮罩上的「取消」：中断正在进行的启动（更新中会停在安全点，游戏已起则结束进程）。</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void CancelLaunch()
    {
        Detail = "正在取消…";
        CanCancel = false;
        try
        {
            _cts?.Cancel();
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "LaunchProgress.CancelLaunch");
        }
    }

    private void Begin(GameInstance instance)
    {
        Stages.Clear();
        _current = null;

        Stages.Add(new LaunchStageItem(LaunchStage.Account, "检查账号"));
        // 正版令牌只对微软账号显示；外置登录的令牌在登录时就换好了，离线根本没有
        if (App.Services.Auth.Current?.LoginType == LoginType.Microsoft)
            Stages.Add(new LaunchStageItem(LaunchStage.Token, "获取正版令牌"));
        Stages.Add(new LaunchStageItem(LaunchStage.Files, "补全文件"));
        Stages.Add(new LaunchStageItem(LaunchStage.Spawn, "启动游戏"));
        Stages.Add(new LaunchStageItem(LaunchStage.Window, "等待 Minecraft 启动"));

        Title = $"正在启动「{instance.Name}」";
        Detail = "准备中…";
        Percent = 0;
        IsIndeterminate = true;
        IsActive = true;
    }

    private void Apply(LaunchProgressInfo info)
    {
        var index = -1;
        for (var i = 0; i < Stages.Count; i++)
        {
            if (Stages[i].Stage != info.Stage) continue;
            index = i;
            break;
        }
        if (index < 0) return; // 该步骤没显示（比如非正版账号的令牌）

        // 走到哪一步：前面的全打勾
        for (var i = 0; i < index; i++)
            if (Stages[i].State != StageState.Done) Stages[i].State = StageState.Done;

        _current = Stages[index];
        if (_current.State != StageState.Done) _current.State = StageState.Active;

        if (info.Detail.Length > 0) Detail = info.Detail;

        if (info.Percent is { } p)
        {
            IsIndeterminate = false;
            Percent = p;
        }
        else
        {
            IsIndeterminate = true;
        }
    }

    /// <summary>留一点时间让用户看到"完成"，别一闪而过。</summary>
    private async Task HideAfterAsync(int ms)
    {
        await Task.Delay(ms);
        IsActive = false;
    }
}
