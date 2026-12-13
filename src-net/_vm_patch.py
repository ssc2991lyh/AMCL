import io, sys

skip = sys.argv[1] if len(sys.argv) > 1 else ''

p = 'ViewModels/InstanceDetailViewModel.cs'
s = io.open(p, encoding='utf-8').read()
applied = []

def rep(old, new, tag):
    global s
    if old in s:
        s = s.replace(old, new, 1)
        applied.append(tag)

# 1) 全屏（skip=fullscreen 时跳过）
if skip != 'fullscreen':
    rep('''    /// <summary>内存跟随全局：每次启动按系统内存 + 当前空闲现算（哥哥 2026-12-13 要求）。</summary>''',
'''    /// <summary>全屏启动（默认不勾；勾了记住）。关掉才显示窗口大小。</summary>
    [ObservableProperty] private bool _fullscreen;

    /// <summary>窗口大小输入框是否可见（全屏时不显示）。</summary>
    public bool WindowSizeVisible => !Fullscreen;

    partial void OnFullscreenChanged(bool value)
    {
        Instance.Fullscreen = value;
        SaveToDisk();
        OnPropertyChanged(nameof(WindowSizeVisible));
    }

    /// <summary>内存跟随全局：每次启动按系统内存 + 当前空闲现算（哥哥 2026-12-13 要求）。</summary>''', 'fullscreen')

# 2) 图标文案（skip=icon 时跳过）
if skip != 'icon':
    rep('''    public bool HasIcon => IconSource != null;

    partial void OnIconSourceChanged(Microsoft.UI.Xaml.Media.ImageSource? value)
        => OnPropertyChanged(nameof(HasIcon));''',
'''    public bool HasIcon => IconSource != null;

    /// <summary>个性化卡里图标那行说明：没自定义图标时写「实例默认图标」，有自定义图标就空着。</summary>
    public string IconCaption => HasIcon ? "" : "实例默认图标";

    public bool HasIconCaption => !HasIcon;

    partial void OnIconSourceChanged(Microsoft.UI.Xaml.Media.ImageSource? value)
    {
        OnPropertyChanged(nameof(HasIcon));
        OnPropertyChanged(nameof(IconCaption));
        OnPropertyChanged(nameof(HasIconCaption));
    }''', 'icon')

# 3) 原版隐藏（skip=vanilla 时跳过）
if skip != 'vanilla':
    rep('''        ContentNav = new List<NavItem>
        {''',
'''        var isVanilla = string.IsNullOrWhiteSpace(Instance.Loader)
                        || string.Equals(Instance.Loader, "vanilla", StringComparison.OrdinalIgnoreCase);
        ContentNav = new List<NavItem>
        {''', 'vanilla-a')

    rep('''            new("服务器", "\\uE774", DetailSection.Content, ContentArea.Server),
        };''',
'''            new("服务器", "\\uE774", DetailSection.Content, ContentArea.Server),
        };
        if (isVanilla)
        {
            ContentNav.RemoveAll(n => n.Area is ContentArea.Mod or ContentArea.Schematic);
        }
        IsVanillaInstance = isVanilla;''', 'vanilla-b')

    rep('''    public List<NavItem> ContentNav { get; }''',
'''    public List<NavItem> ContentNav { get; }

    /// <summary>裸原版实例（没有加载器）。</summary>
    public bool IsVanillaInstance { get; private set; }

    /// <summary>概览快捷方式里「模组」按钮是否显示。</summary>
    public bool ShowModShortcut => !IsVanillaInstance;''', 'vanilla-c')

# 4) 截图双击（skip=image 时跳过）
if skip != 'image':
    rep('''    public void RevealItem(ContentRow? row)''',
'''    /// <summary>双击截图行：用系统默认看图程序打开这张图。</summary>
    public void OpenImage(ContentRow? row)
    {
        var path = row?.Item.Path;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "OpenImage " + path);
            ErrorRaised?.Invoke("打不开这张图: " + ex.Message);
        }
    }

    public void RevealItem(ContentRow? row)''', 'open-image')

# 5) 服务器探测（skip=ping 时跳过）
if skip != 'ping':
    rep('''    public void RefreshContent()''',
'''    /// <summary>
    /// 服务器页：后台逐个探测（PCL 同款 status 协议），把「在线人数 / 延迟」写到行上。
    /// </summary>
    private async Task PingServersAsync()
    {
        var targets = Items
            .Where(r => r.Item.Path.EndsWith("servers.dat", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(r.Subtitle))
            .Select(r => (Row: r, Address: r.Subtitle))
            .ToList();
        if (targets.Count == 0) return;

        foreach (var target in targets) target.Row.PingText = "探测中…";

        await Task.WhenAll(targets.Select(async target =>
        {
            var status = await Core.ServerPing.PingAsync(target.Address).ConfigureAwait(false);
            var text = status.Ok
                ? $"在线 {status.Online}/{status.Max} · {status.LatencyMs} ms"
                  + (string.IsNullOrEmpty(status.VersionName) ? "" : $" · {status.VersionName}")
                : $"离线（{status.Error}）";
            App.MainWindow?.DispatcherQueue.TryEnqueue(() => target.Row.PingText = text);
        })).ConfigureAwait(false);
    }

    public void RefreshContent()''', 'ping')

    rep('''        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(HasNoItems));''',
'''        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(HasNoItems));

        if (CurrentArea == ContentArea.Server) _ = PingServersAsync();''', 'ping-trigger')

io.open(p, 'w', encoding='utf-8').write(s)
print('applied:', ','.join(applied) if applied else '(none)')
