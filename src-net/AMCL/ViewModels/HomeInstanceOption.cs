using System;
using System.IO;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AMCL.ViewModels;

/// <summary>主页启动栏右侧箭头菜单里的一个实例项（图标 + 名称，点了只切换不启动）。</summary>
public sealed partial class HomeInstanceOption
{
    private readonly Action _switchTo;

    public HomeInstanceOption(string name, string? iconPath, bool isCurrent, Action switchTo)
    {
        Name = name;
        IsCurrent = isCurrent;
        _switchTo = switchTo;
        Icon = LoadIcon(iconPath);
    }

    public string Name { get; }
    public bool IsCurrent { get; }
    public ImageSource? Icon { get; }
    public bool HasIcon => Icon != null;

    /// <summary>没有图标时显示占位字形。</summary>
    public bool ShowPlaceholder => Icon == null;

    [RelayCommand]
    private void Select() => _switchTo();

    private static ImageSource? LoadIcon(string? iconPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(iconPath) || !File.Exists(iconPath)) return null;
            return new BitmapImage(new Uri(iconPath));
        }
        catch
        {
            return null;
        }
    }
}
