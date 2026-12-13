using System.IO.Compression;
using System.Text;

namespace AMCL.Core.ServerPack;

public sealed record BindResult(bool Ok, string Message, PackManifest? Manifest = null, PackBinding? Binding = null);

/// <summary>
/// 「接入梦鱼服务端」：读绑定（json 文件或部署包 zip）→ 拉最新清单 → 验签 → 落到实例里。
/// <para>哥哥 2026-12-14：玩家不该手抄那串 base64 公钥——所以入口是「选绑定文件」，
/// 公钥从文件里来，玩家只需要选一下。</para>
/// </summary>
public static class PackBindService
{
    /// <summary>从 json 或部署包 zip 里读出绑定。</summary>
    public static (PackBinding? Binding, string Message) ReadBinding(string path)
    {
        try
        {
            if (!File.Exists(path)) return (null, "文件不存在");

            var isZip = path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            string json;
            if (isZip)
            {
                var pack = DeploymentPackage.Inspect(path);
                if (pack == null) return (null, "这个 zip 里找不到 project-binding.json");
                return (pack.Binding, "OK");
            }

            json = File.ReadAllText(path, Encoding.UTF8);
            var binding = PackBinding.Parse(json);
            return binding == null
                ? (null, "不是有效的绑定文件（缺 projectId / baseUrl / publicKey / playerHome）")
                : (binding, "OK");
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "PackBindService.ReadBinding " + path);
            return (null, "读取绑定失败: " + ex.Message);
        }
    }

    /// <summary>实例里已存的绑定（没有返回 null）。</summary>
    public static PackBinding? LoadInstanceBinding(string instanceRoot)
    {
        var path = Path.Combine(instanceRoot, ".dreamingfish-bootstrap", "project-binding.json");
        if (!File.Exists(path)) return null;
        try
        {
            return PackBinding.Parse(File.ReadAllText(path, Encoding.UTF8));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>只测试连通性 + 验签，不写任何文件（界面上「检查」用）。</summary>
    public static async Task<BindResult> TestAsync(PackBinding binding, CancellationToken ct = default)
    {
        var latest = await PackManifestClient.FetchLatestAsync(binding, ct).ConfigureAwait(false);
        if (!latest.Ok || latest.Manifest == null)
            return new BindResult(false, latest.Message, null, binding);

        return new BindResult(true, Describe(latest.Manifest), latest.Manifest, binding);
    }

    /// <summary>接入：验签通过才把绑定写进实例的 .dreamingfish-bootstrap/（旧文件先备份）。</summary>
    public static async Task<BindResult> BindAsync(string instanceRoot, string bindingPath,
        CancellationToken ct = default)
    {
        var (binding, message) = ReadBinding(bindingPath);
        if (binding == null) return new BindResult(false, message);

        var test = await TestAsync(binding, ct).ConfigureAwait(false);
        if (!test.Ok) return test;

        try
        {
            var dir = Path.Combine(instanceRoot, ".dreamingfish-bootstrap");
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, "project-binding.json");
            if (File.Exists(target))
            {
                var backup = target + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                try { File.Copy(target, backup, overwrite: true); } catch { /* 备份失败不阻塞 */ }
            }

            // 原样保存（不重新序列化：保留玩家看的字段与顺序）
            var raw = bindingPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                ? ExtractBindingJson(bindingPath)
                : File.ReadAllText(bindingPath, Encoding.UTF8);
            if (raw != null) File.WriteAllText(target, raw, new UTF8Encoding(false));

            Helpers.DebugLog.Write(
                $"PackBind: 接入 {binding.ProjectId} @ {binding.BaseUrl} → {instanceRoot}");
            return test;
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "PackBindService.BindAsync");
            return new BindResult(false, "写入绑定失败: " + ex.Message);
        }
    }

    private static string? ExtractBindingJson(string zipPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var entry = zip.Entries.FirstOrDefault(e =>
                e.FullName.Replace('\\', '/')
                    .Equals(".dreamingfish-bootstrap/project-binding.json", StringComparison.OrdinalIgnoreCase));
            if (entry == null) return null;
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>给界面看的一句话摘要。</summary>
    public static string Describe(PackManifest manifest)
    {
        var files = manifest.Files.Count;
        var bytes = manifest.Files.Sum(f => f.Size);
        var groups = manifest.OptionalGroups.Count;
        return $"已连上「{manifest.ProductName ?? manifest.ProjectId}」\n"
               + $"版本：{manifest.DisplayVersion}（{manifest.ReleaseId}，序列 {manifest.Sequence}）\n"
               + $"托管文件：{files} 个 / {bytes / 1048576.0:F0} MB"
               + (groups > 0 ? $" · 可选组 {groups} 个" : "")
               + "\n签名：✅ 有效";
    }
}
