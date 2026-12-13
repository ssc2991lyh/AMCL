using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace AMCL.Core;

/// <summary>
/// 多线程下载：client / libraries（含 natives）/ assets，带进度回调与文件级缓存校验。
/// 镜像选择与失败回退在 downloadFile 内部完成（详见 MirrorManager）。
/// </summary>
public class DownloadManager
{
    /// <summary>进度回调：done 已完成文件数，total 总文件数，current 当前文件名。</summary>
    public event Action<int, int, string>? Progress;

    /// <summary>错误回调（不终止下载，仅提示）。</summary>
    public event Action<string>? Error;

    private string _baseDir;
    private readonly int _threads;

    public DownloadManager(string baseDir, int threads = 8)
    {
        _baseDir = baseDir;
        _threads = Math.Max(1, threads);
    }


    /// <summary>运行期换根（实例文件夹热切换）。保持实例不变，Progress 事件订阅不丢。</summary>
    public void SetRoot(string baseDir) => _baseDir = baseDir;

    /// <summary>下载整个版本：client.jar + libraries（含 natives）+ assets 对象。</summary>
    public async Task DownloadVersionAsync(string id, JsonObject detail)
    {
        var vDir = Path.Combine(_baseDir, "versions", id);
        var libDir = Path.Combine(_baseDir, "libraries");
        var nativesDir = Path.Combine(vDir, "natives");
        Directory.CreateDirectory(vDir);
        Directory.CreateDirectory(libDir);

        var tasks = new List<Func<Task>>();
        var names = new List<string>();

        // 1. client.jar
        var client = detail.At("downloads.client");
        var clientUrl = client.Str("url");
        if (!string.IsNullOrWhiteSpace(clientUrl))
        {
            var dest = Path.Combine(vDir, id + ".jar");
            var size = client.Long("size");
            names.Add(id + ".jar (client)");
            tasks.Add(() => DownloadFileAsync(clientUrl, dest, size));
        }

        // 2. libraries（rules 过滤 + natives）
        foreach (var libNode in detail.Arr("libraries"))
        {
            if (libNode is not JsonObject lib) continue;
            if (!IsAllowed(lib)) continue;
            var artifact = lib.At("downloads.artifact");
            var libUrl = artifact.Str("url");
            var libPath = artifact.Str("path");
            if (!string.IsNullOrWhiteSpace(libUrl) && !string.IsNullOrWhiteSpace(libPath))
            {
                var dest = Path.Combine(libDir, libPath.Replace('/', Path.DirectorySeparatorChar));
                names.Add(libPath);
                tasks.Add(() => DownloadFileAsync(libUrl, dest, artifact.Long("size")));
            }
            var nativeKey = (lib["natives"] as JsonObject)?.Str("windows");
            if (!string.IsNullOrEmpty(nativeKey))
            {
                var nativeDownload = lib.At($"downloads.classifiers.{nativeKey}");
                var nUrl = nativeDownload.Str("url");
                var nPath = nativeDownload.Str("path");
                if (!string.IsNullOrWhiteSpace(nUrl) && !string.IsNullOrWhiteSpace(nPath))
                {
                    var jar = Path.Combine(libDir, nPath.Replace('/', Path.DirectorySeparatorChar));
                    names.Add(nPath + " (natives)");
                    tasks.Add(async () =>
                    {
                        await DownloadFileAsync(nUrl, jar, nativeDownload.Long("size"));
                        Unzip(jar, nativesDir);
                    });
                }
            }
        }

        // 3. asset index
        var assetIndex = detail.At("assetIndex");
        var aiUrl = assetIndex.Str("url");
        var aiId = assetIndex.Str("id") ?? "legacy";
        if (!string.IsNullOrWhiteSpace(aiUrl))
        {
            var aiFile = Path.Combine(_baseDir, "assets", "indexes", aiId + ".json");
            names.Add(aiId + ".json (asset index)");
            tasks.Add(() => DownloadFileAsync(aiUrl, aiFile, assetIndex.Long("size")));
        }

        var total = tasks.Count;
        if (total == 0)
        {
            Progress?.Invoke(0, 0, "无待下载文件");
            return;
        }

        await RunTasksAsync(tasks, names);

        // 4. assets objects（索引下载成功后按 hash 拉取对象文件）
        if (!string.IsNullOrWhiteSpace(aiUrl))
        {
            var aiFile = Path.Combine(_baseDir, "assets", "indexes", aiId + ".json");
            if (File.Exists(aiFile)) await DownloadAssetsAsync(aiFile);
        }
    }

    /// <summary>并行执行下载任务并统一回调进度。</summary>
    private async Task RunTasksAsync(List<Func<Task>> tasks, List<string> names)
    {
        var total = tasks.Count;
        var done = 0;
        var gate = new object();
        using var semaphore = new SemaphoreSlim(Math.Min(_threads, total));
        var running = tasks.Select(async (t, i) =>
        {
            await semaphore.WaitAsync();
            try
            {
                await t();
            }
            finally
            {
                semaphore.Release();
                int finished;
                lock (gate) finished = ++done;
                Progress?.Invoke(finished, total, names[i]);
            }
        }).ToArray();
        try
        {
            await Task.WhenAll(running);
        }
        catch (Exception e)
        {
            var inner = e is AggregateException ae && ae.InnerExceptions.Count > 0
                ? string.Join("; ", ae.InnerExceptions.Select(x => x.Message))
                : e.Message;
            Error?.Invoke("下载失败: " + inner);
            throw;
        }
    }

    /// <summary>根据 assets index 下载对象文件。</summary>
    private async Task DownloadAssetsAsync(string indexFile)
    {
        var root = JsonNode.Parse(File.ReadAllText(indexFile, Encoding.UTF8)) as JsonObject;
        var objects = root?["objects"] as JsonObject;
        if (objects == null || objects.Count == 0) return;

        var objectsDir = Path.Combine(_baseDir, "assets", "objects");
        Directory.CreateDirectory(objectsDir);

        var entries = new List<(string Hash, long Size)>();
        foreach (var (_, value) in objects)
        {
            if (value is not JsonObject meta) continue;
            var hash = meta.Str("hash");
            if (!string.IsNullOrEmpty(hash) && hash.Length == 40)
                entries.Add((hash, meta.Long("size")));
        }

        var total = entries.Count;
        if (total == 0) return;

        var done = 0;
        var gate = new object();
        using var semaphore = new SemaphoreSlim(Math.Min(_threads, total));
        var running = entries.Select(async e =>
        {
            await semaphore.WaitAsync();
            try
            {
                var dest = Path.Combine(objectsDir, e.Hash.Substring(0, 2), e.Hash);
                await DownloadFileAsync(
                    "https://resources.download.minecraft.net/" + e.Hash.Substring(0, 2) + "/" + e.Hash,
                    dest, e.Size);
            }
            finally
            {
                semaphore.Release();
                int finished;
                lock (gate) finished = ++done;
                Progress?.Invoke(finished, total, "assets/" + e.Hash.Substring(0, 8));
            }
        }).ToArray();
        try
        {
            await Task.WhenAll(running);
        }
        catch (Exception e)
        {
            var inner = e is AggregateException ae && ae.InnerExceptions.Count > 0
                ? string.Join("; ", ae.InnerExceptions.Select(x => x.Message))
                : e.Message;
            Error?.Invoke("资产下载失败: " + inner);
            throw;
        }
    }

    /// <summary>
    /// 下载单个文件：已存在且 size 匹配则跳过；先写 .part 再原子重命名。
    /// 传入官方原始地址即可：镜像健康走镜像；镜像失败立即熔断并回退官方原地址重试。
    /// </summary>
    public async Task<string> DownloadFileAsync(string url, string dest, long expectedSize)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        if (File.Exists(dest) && expectedSize > 0 && new FileInfo(dest).Length == expectedSize)
        {
            return dest; // 已缓存
        }
        var primary = MirrorManager.Pick(url);
        try
        {
            await DoDownloadAsync(primary, dest, expectedSize);
        }
        catch (IOException)
        {
            if (primary != url)
            {
                // 镜像这波挂了：熔断，后续文件直接走官方，不再逐个等镜像超时
                MirrorManager.MarkDead();
                await DoDownloadAsync(url, dest, expectedSize);
            }
            else
            {
                throw;
            }
        }
        return dest;
    }

    /// <summary>带重试的下载：应对瞬时网络故障，最多 3 次尝试，退避 300ms / 600ms。</summary>
    private static async Task DoDownloadAsync(string url, string dest, long expectedSize)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await DoDownloadOnceAsync(url, dest, expectedSize);
                return;
            }
            catch (Exception e)
            {
                last = e;
                if (attempt < 2) await Task.Delay(300 * (attempt + 1));
            }
        }
        throw new IOException("下载失败: " + url + " -> " + last?.Message, last);
    }

    private static async Task DoDownloadOnceAsync(string url, string dest, long expectedSize)
    {
        var tmp = dest + ".part";
        try
        {
            // 大文件下载不设总超时（靠进度事件表明存活）；连接阶段 15s
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            using var resp = await Net.Client
                .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            resp.EnsureSuccessStatusCode();
            await using (var fs = File.Create(tmp))
            {
                await resp.Content.CopyToAsync(fs);
            }
            File.Move(tmp, dest, true);
            if (expectedSize > 0 && new FileInfo(dest).Length != expectedSize)
            {
                throw new IOException($"大小校验失败: {Path.GetFileName(dest)} 期望 {expectedSize} 字节");
            }
        }
        finally
        {
            try { File.Delete(tmp); } catch { /* .part 残留无所谓 */ }
        }
    }

    /// <summary>解压 zip 到目标目录（用于 natives），防 zip slip。</summary>
    private static void Unzip(string zip, string destDir)
    {
        Directory.CreateDirectory(destDir);
        using var archive = ZipFile.OpenRead(zip);
        var destRoot = Path.GetFullPath(destDir);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.FullName)) continue;
            var outPath = Path.GetFullPath(Path.Combine(destDir, entry.FullName));
            if (!outPath.StartsWith(destRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && outPath != destRoot)
            {
                continue; // 防路径穿越
            }
            if (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\"))
            {
                Directory.CreateDirectory(outPath);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            entry.ExtractToFile(outPath, true);
        }
    }

    /// <summary>判断 library 在当前系统（Windows）下是否允许（rules 过滤）。</summary>
    private static bool IsAllowed(JsonObject lib)
    {
        var rules = lib["rules"] as JsonArray;
        if (rules == null || rules.Count == 0) return true;
        var allowed = false;
        foreach (var ruleNode in rules)
        {
            if (ruleNode is not JsonObject rule) continue;
            var action = rule.Str("action") ?? "allow";
            if (OsMatches(rule["os"] as JsonObject))
            {
                allowed = action == "allow";
            }
        }
        return allowed;
    }

    private static bool OsMatches(JsonObject? os)
    {
        if (os == null) return true;
        var name = os.Str("name");
        if (!string.IsNullOrEmpty(name) && name != "windows") return false;
        var arch = os.Str("arch");
        if (!string.IsNullOrEmpty(arch))
        {
            var is64 = Environment.Is64BitOperatingSystem;
            if (arch.Contains("64") && !is64) return false;
            if (arch.Contains("32") && is64) return false;
        }
        var version = os.Str("version");
        if (!string.IsNullOrEmpty(version)) return false; // 简化：不匹配特定 Windows 版本规则
        return true;
    }
}
