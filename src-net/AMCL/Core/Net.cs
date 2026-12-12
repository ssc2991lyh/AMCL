using System.Net;

namespace AMCL.Core;

/// <summary>
/// 共享 HttpClient：连接复用 + 统一 UA + gzip/br 解压。
/// 每个请求自行用 CancellationTokenSource 控制超时（此处不设总超时）。
/// </summary>
internal static class Net
{
    public const string UserAgent = "AMCL/0.2.0";

    public static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        AllowAutoRedirect = true,
        MaxConnectionsPerServer = 16,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(10),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    static Net() => Client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
}
