using System.IO.Compression;
using System.Text.Json.Nodes;

namespace AMCL.Core.ServerPack;

public sealed record PackImportResult(
    bool Ok,
    string Message,
    string? InstanceName = null,
    string? VersionId = null,
    string? Directory = null);

/// <summary>
/// 把梦鱼首次部署包「展开成一个能启动的实例」。
/// <para>流程（2026-12-13 哥哥确认的路线）：</para>
/// <list type="number">
/// <item>识别 zip（.dreamingfish-bootstrap/project-binding.json + bundled-release/manifest.json）</item>
/// <item>用绑定公钥 Ed25519 验清单，验不过直接拒绝</item>
/// <item>整包解压到 <c>versions\&lt;版本id&gt;\</c>（bootstrap + 玩家端程序都留着，玩家端要负责还原）</item>
/// <item>只从对象服务器取回 **版本 JSON + 客户端 jar**——启动器算 libraries/assets 必须有它们；
/// 其余 mods/config 交给梦鱼玩家端在首次启动时自己还原</item>
/// <item>注册成 AMCL 实例，GameDir = 版本目录（版本隔离），JVM 参数塞 -javaagent</item>
/// </list>
/// </summary>
public static class PackImporter
{
    /// <summary>校验并预览，不落任何文件（UI 上「先看清楚再导入」用）。</summary>
    public static (DeploymentPackage? Pack, string Message) Preview(string zipPath)
    {
        if (!File.Exists(zipPath)) return (null, "文件不存在");
        var pack = DeploymentPackage.Inspect(zipPath);
        if (pack == null) return (null, "这不是梦鱼玩家端部署包（找不到 .dreamingfish-bootstrap 下的绑定与清单）");
        if (!pack.VerifySignature())
            return (null, "发布签名校验失败，拒绝导入（文件可能被改动过）");
        return (pack, "OK");
    }

    public static async Task<PackImportResult> ImportAsync(
        CoreServices services, string zipPath, IProgress<string>? progress, CancellationToken ct)
    {
        var (pack, message) = Preview(zipPath);
        if (pack == null) return new PackImportResult(false, message);

        var versionId = pack.VersionId;
        if (string.IsNullOrWhiteSpace(versionId))
            return new PackImportResult(false, "清单里找不到版本 JSON，无法确定版本 id");

        var target = Path.Combine(services.BaseDir, "versions", versionId);
        try
        {
            progress?.Report("正在解压部署包…");
            Directory.CreateDirectory(target);
            Extract(zipPath, target);

            // 版本 JSON 与客户端 jar：启动器必须自己拿到（算 libraries/assets、找主类）
            foreach (var (file, label) in new[]
                     {
                         (pack.VersionJsonFile, "版本 JSON"),
                         (pack.ClientJarFile, "客户端 jar"),
                     })
            {
                if (file == null)
                    return new PackImportResult(false, $"部署包清单里缺少{label}，无法自生成实例");

                var dest = Path.Combine(target, file.Path);
                if (File.Exists(dest) && PackObjectClient.Sha256Of(dest) == file.Sha256)
                {
                    progress?.Report($"{label} 已存在，跳过");
                    continue;
                }

                progress?.Report($"正在下载{label}（{file.Size / 1048576.0:F1} MB）…");
                await PackObjectClient.DownloadAsync(pack.Binding.BaseUrl, file, dest, null, ct)
                    .ConfigureAwait(false);
            }

            // 实例名：品牌名 + 版本号，退化用目录名
            var productName = pack.Manifest.ProductName ?? pack.Binding.ProductName;
            var name = string.IsNullOrWhiteSpace(productName)
                ? versionId
                : $"{productName} {pack.Manifest.DisplayVersion}".Trim();

            var agentJar = Path.Combine(target, ".dreamingfish-bootstrap", "bootstrap-agent.jar");
            var instance = new GameInstance
            {
                Name = name,
                VersionId = versionId,
                Kind = InstanceKind.Java,
                GameDir = target,
                MemoryAuto = true,
                MemoryMb = MemoryPlan.AutoMb(),
                Loader = GuessLoader(Path.Combine(target, versionId + ".json")),
                Description = $"梦鱼托管整合包 · {pack.Manifest.ReleaseId}",
                ExtraJvmArgs = File.Exists(agentJar)
                    ? $"-javaagent:\"{agentJar}\""
                    : null,
            };

            var all = InstanceStore.Load(services.BaseDir);
            var existing = all.FirstOrDefault(i =>
                string.Equals(i.VersionId, versionId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(i.GameDir, target, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                instance.Id = existing.Id;
                instance.CreatedAt = existing.CreatedAt;
                instance.LaunchCount = existing.LaunchCount;
                instance.LastPlayed = existing.LastPlayed;
                var idx = all.FindIndex(i => i.Id == existing.Id);
                all[idx] = instance;
            }
            else
            {
                all.Add(instance);
            }
            InstanceStore.Save(services.BaseDir, all);

            Helpers.DebugLog.Write(
                $"PackImport: {name} version={versionId} dir={target} agent={File.Exists(agentJar)}");
            progress?.Report("导入完成");
            return new PackImportResult(true,
                $"已生成实例「{name}」\n托管文件 {pack.ManagedFiles.Count} 个（约 {pack.ManagedBytes / 1048576.0:F0} MB）"
                + "会在首次启动时由玩家端校验并补齐。",
                name, versionId, target);
        }
        catch (OperationCanceledException)
        {
            return new PackImportResult(false, "已取消导入");
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "PackImport 失败 " + zipPath);
            return new PackImportResult(false, "导入失败: " + ex.Message);
        }
    }

    /// <summary>解压（带路径穿越防护）。</summary>
    private static void Extract(string zipPath, string target)
    {
        var root = Path.GetFullPath(target);
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue; // 目录项
            var dest = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!dest.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(dest, root, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("部署包含有非法路径: " + entry.FullName);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
        }
    }

    /// <summary>从版本 JSON 猜加载器（纯展示用）。</summary>
    private static string? GuessLoader(string versionJsonPath)
    {
        try
        {
            if (!File.Exists(versionJsonPath)) return null;
            var json = JsonNode.Parse(File.ReadAllText(versionJsonPath));
            var id = json?.Str("id")?.ToLowerInvariant() ?? "";
            var main = json?.Str("mainClass")?.ToLowerInvariant() ?? "";
            if (id.Contains("fabric") || main.Contains("fabric")) return "fabric";
            if (id.Contains("neoforge") || main.Contains("neoforge")) return "neoforge";
            if (id.Contains("forge") || main.Contains("forge")) return "forge";
            if (id.Contains("quilt") || main.Contains("quilt")) return "quilt";
            return null;
        }
        catch
        {
            return null;
        }
    }
}
