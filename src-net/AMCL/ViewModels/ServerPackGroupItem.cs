using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using AMCL.Core.ServerPack;

namespace AMCL.ViewModels;

/// <summary>实例详情页「服务器整合包」卡里的一个可选内容开关（光影 / 材质包这类）。</summary>
public sealed partial class ServerPackGroupItem : ObservableObject
{
    private readonly Func<bool, Task> _onToggled;
    private bool _ready;

    public ServerPackGroupItem(PackOptionalGroup group, bool enabled, Func<bool, Task> onToggled)
    {
        Id = group.Id;
        Title = group.Title;
        Description = group.Description;
        DefaultInstall = group.DefaultInstall;
        _onToggled = onToggled;

        // 先写字段（不触发回调），再放开跟踪
        _isEnabled = enabled;
        _ready = true;
    }

    public string Id { get; }
    public string Title { get; }
    public string Description { get; }
    public bool DefaultInstall { get; }

    [ObservableProperty] private bool _isEnabled;

    public string Hint => DefaultInstall ? "服主默认开启" : "服主默认关闭";

    partial void OnIsEnabledChanged(bool value)
    {
        if (!_ready) return;
        _ = _onToggled(value);
    }
}
