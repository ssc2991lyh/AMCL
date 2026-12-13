import io

p = 'ViewModels/InstanceDetailViewModel.cs'
s = io.open(p, encoding='utf-8').read()

# 先把误插的 ping 方法从 [RelayCommand] 与 RefreshContent 之间摘出来
bad = '''    /// <summary>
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
            _uiDispatcher?.TryEnqueue(() => target.Row.PingText = text);
        })).ConfigureAwait(false);
    }

'''
if bad in s:
    s = s.replace(bad, '', 1)
    print('removed misplaced method')

# 在 RefreshContent 的 [RelayCommand] 之前插入（保持属性贴着方法）
anchor = '''    /// <summary>按当前类型重扫目录。切类型、增删改之后都要调。</summary>
    [RelayCommand]
    public void RefreshContent()'''
ping = '''    /// <summary>
    /// 服务器页：后台逐个探测（PCL 同款 status 协议），把「在线人数 / 延迟」写到行上。
    /// 只是展示，失败就标离线，不打扰玩家。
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
            _uiDispatcher?.TryEnqueue(() => target.Row.PingText = text);
        })).ConfigureAwait(false);
    }

''' + anchor
assert anchor in s, 'anchor missing'
s = s.replace(anchor, ping, 1)

# _uiDispatcher 字段：挂在类字段区（_services 旁边）
field_anchor = '''    private readonly CoreServices _services;'''
if '_uiDispatcher' not in s:
    s = s.replace(field_anchor,
'''    private readonly CoreServices _services;

    /// <summary>构造线程的调度器：后台探测完成后用它回 UI 线程改行属性。</summary>
    private readonly Microsoft.UI.Dispatching.DispatcherQueue? _uiDispatcher;''', 1)

# 构造里赋值（用正确的构造签名 instanceName）
ctor_anchor = '''        _services = services;
        Instance = InstanceStore.Load(services.BaseDir).FirstOrDefault(i => i.Name == instanceName)'''
if 'GetForCurrentThread' not in s:
    s = s.replace(ctor_anchor,
'''        _services = services;
        _uiDispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        Instance = InstanceStore.Load(services.BaseDir).FirstOrDefault(i => i.Name == instanceName)''', 1)

io.open(p, 'w', encoding='utf-8').write(s)
print('ping method fixed')
