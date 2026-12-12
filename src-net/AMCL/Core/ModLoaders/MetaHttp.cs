namespace AMCL.Core.ModLoaders;

/// <summary>
/// 元数据 GET（默认 3 次重试）。
/// 这些地址都是各加载器自己的 API / 镜像，不走 MirrorManager 的 Mojang 地址改写，
/// 只有 maven 类地址才会被 ToMirror 改写——而改写发生在 DownloadManager 里，不在这一层。
/// </summary>
internal static class MetaHttp
{
    /// <summary>拉文本；失败抛 IOException 并带上最后一次错误原因（UI 直接展示）。</summary>
    public static async Task<string> GetStringAsync(string url, CancellationToken ct = default, int attempts = 3)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < Math.Max(1, attempts); attempt++)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(20));
                using var resp = await Net.Client.GetAsync(url, cts.Token).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                return await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                last = e;
                if (attempt < attempts - 1)
                    await Task.Delay(400 * (attempt + 1), ct).ConfigureAwait(false);
            }
        }
        throw new IOException($"拉取失败: {url} -> {last?.Message}", last);
    }
}
