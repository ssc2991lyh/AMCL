import io

# ---------- 1) ContentRow：加 PingText ----------
p = 'ViewModels/ContentRow.cs'
s = io.open(p, encoding='utf-8').read()

anchor = '''    public bool IsDisabled => Item.IsDisabled;'''
new = '''    public bool IsDisabled => Item.IsDisabled;

    /// <summary>服务器探测结果（MOTD/在线/延迟），只有「服务器」页会填。</summary>
    [ObservableProperty] private string _pingText = "";

    public bool HasPingText => !string.IsNullOrEmpty(PingText);

    partial void OnPingTextChanged(string value) => OnPropertyChanged(nameof(HasPingText));'''
assert anchor in s
s = s.replace(anchor, new, 1)
io.open(p, 'w', encoding='utf-8').write(s)
print('contentrow ok')

# ---------- 2) VM：进服务器页就后台探测 ----------
p = 'ViewModels/InstanceDetailViewModel.cs'
s = io.open(p, encoding='utf-8').read()

# 在 RefreshContent 结尾触发（找 HasItems 等属性通知的收尾）
old_tail = '''        OnPropertyChanged(nameof(HasItems));'''
if old_tail in s:
    # 只替换第一次出现（RefreshContent 内）
    idx = s.find(old_tail)
    add = '''        OnPropertyChanged(nameof(HasItems));

        if (CurrentArea == ContentArea.Server) _ = PingServersAsync();'''
    s = s[:idx] + add + s[idx + len(old_tail):]

# 新增探测方法（放在 RefreshContent 之前）
anchor2 = '''    private void RefreshContent()'''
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

        foreach (var (row, address) in targets)
            row.PingText = "探测中…";

        await Task.WhenAll(targets.Select(async target =>
        {
            var status = await Core.ServerPing.PingAsync(target.Address).ConfigureAwait(false);
            var text = status.Ok
                ? $"在线 {status.Online}/{status.Max} · {status.LatencyMs} ms"
                  + (string.IsNullOrEmpty(status.VersionName) ? "" : $" · {status.VersionName}")
                : $"离线（{status.Error}）";
            // 回 UI 线程改属性
            _dispatcher?.TryEnqueue(() => target.Row.PingText = text);
        })).ConfigureAwait(false);
    }

''' + anchor2
assert anchor2 in s
s = s.replace(anchor2, ping, 1)
io.open(p, 'w', encoding='utf-8').write(s)
print('vm ping ok')
