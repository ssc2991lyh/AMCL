using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace AMCL.Core.ModLoaders;

/// <summary>
/// 模组加载器安装编排。
/// · Fabric / Quilt：meta API 拿 profile JSON，与 vanilla 合并成完整版本 JSON 后走既有下载链路（不需要 Java）。
/// · Forge / NeoForge：下载官方 installer jar，用本机 java.exe 跑 `--installClient`，
///   安装器自己产出版本 JSON + libraries + 补丁客户端，之后照样走 DownloadVersionAsync 查漏补缺。
/// <para>另一个职责是「只导出安装器 jar」——资源下载页用，见 <see cref="ExportInstallerAsync"/>。</para>
/// </summary>
public static class ModLoaderInstaller
{
    /// <summary>安装结果：版本目录 id（versions/&lt;id&gt;）+ 加载器版本号（展示用）。</summary>
    public sealed record Result(string VersionId, string LoaderVersion);

    private const string FabricMeta = "https://meta.fabricmc.net/v2/versions/loader/";
    private const string QuiltMeta = "https://meta.quiltmc.org/v3/versions/loader/";

    /// <summary>
    /// 装加载器。
    /// <paramref name="loaderVersion"/> 为空 → 取该 MC 版本下最新的（原行为）；
    /// 非空 → 精确装这一版（实例内「安装模组加载器」页选版本后走这条）。
    /// </summary>
    public static async Task<Result> InstallAsync(
        CoreServices services, string gameVersion, ModLoaderKind kind,
        string? loaderVersion = null, CancellationToken ct = default)
    {
        return kind switch
        {
            ModLoaderKind.Fabric => await InstallProfileAsync(services, gameVersion, kind,
                FabricMeta, useStableFlag: true, loaderVersion, ct).ConfigureAwait(false),
            ModLoaderKind.Quilt => await InstallProfileAsync(services, gameVersion, kind,
                QuiltMeta, useStableFlag: false, loaderVersion, ct).ConfigureAwait(false),
            ModLoaderKind.Forge => await InstallForgeAsync(services, gameVersion, loaderVersion, ct)
                .ConfigureAwait(false),
            ModLoaderKind.NeoForge => await InstallNeoForgeAsync(services, gameVersion, loaderVersion, ct)
                .ConfigureAwait(false),
            _ => throw new ArgumentException("原版无需安装加载器"),
        };
    }

    /// <summary>
    /// 只把安装器 jar 导出到用户指定位置（不安装、不动 versions 目录）。
    /// 先下到 temp 再复制：下载失败不会在用户选的位置留下半截文件。
    /// </summary>
    public static async Task<long> ExportInstallerAsync(
        CoreServices services, LoaderVersionInfo info, string savePath,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(info.DownloadUrl))
            throw new IOException($"{info.Version} 没有可导出的安装器 jar");

        var tmpDir = Path.Combine(services.BaseDir, "temp");
        Directory.CreateDirectory(tmpDir);
        var tmp = Path.Combine(tmpDir, info.FileName ?? "loader-installer.jar");

        await services.Downloads.DownloadFileAsync(info.DownloadUrl, tmp, 0).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        Directory.CreateDirectory(Path.GetDirectoryName(savePath)!);
        File.Copy(tmp, savePath, true);
        return new FileInfo(savePath).Length;
    }

    /// <summary>导出后给 Fabric / Quilt 这类通用安装器写的命令行提示（纯函数，方便冒烟测试）。</summary>
    internal static string BuildCommandHint(string loaderId, string fileName, string gameVersion, string loaderVersion)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{LoaderCatalog.Display(loaderId)} 安装器已导出：{fileName}");
        sb.AppendLine();
        sb.AppendLine("用法：");
        sb.AppendLine($"    java -jar \"{fileName}\"");
        sb.AppendLine();
        sb.AppendLine("在弹出的图形界面里：");
        sb.AppendLine($"    1. Minecraft 版本选 {gameVersion}");
        sb.AppendLine($"    2. 加载器版本选 {loaderVersion}");
        sb.AppendLine("    3. 安装位置填你自己的 .minecraft（或本启动器的数据目录）");
        sb.AppendLine();
        sb.AppendLine("提示：装了多个 Java 时，用 Java 8+ 的 java.exe 执行即可。");
        return sb.ToString();
    }

    // ---------- Fabric / Quilt：profile JSON 直装 ----------

    private static async Task<Result> InstallProfileAsync(
        CoreServices services, string gameVersion, ModLoaderKind kind,
        string metaBase, bool useStableFlag, string? wantedVersion, CancellationToken ct)
    {
        var listJson = await MetaHttp.GetStringAsync(metaBase + gameVersion, ct).ConfigureAwait(false);
        var list = JsonNode.Parse(listJson) as JsonArray
                   ?? throw new IOException("加载器版本列表解析失败（格式不符）");
        var loaderVersion = string.IsNullOrEmpty(wantedVersion)
            ? ModLoaderClient.PickLatest(list, useStableFlag)
            : wantedVersion!;
        var loaderId = $"{kind.Id()}-loader-{loaderVersion}-{gameVersion}";

        var profileJson = await MetaHttp.GetStringAsync(
            $"{metaBase}{gameVersion}/{loaderVersion}/profile/json", ct).ConfigureAwait(false);
        var profile = JsonNode.Parse(profileJson) as JsonObject
                      ?? throw new IOException("加载器版本 JSON 解析失败（格式不符）");

        var vanilla = services.Versions.FetchVersionDetail(gameVersion);
        var merged = ModLoaderClient.MergeProfile(vanilla, profile, loaderId);

        var dir = services.Versions.VersionDir(loaderId);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, loaderId + ".json"), merged.ToJsonString(), Encoding.UTF8);

        // 客户端 jar 与 vanilla 完全一致：已下过就直接复制，省一次 25MB 下载
        // （复制后 size 与 JSON 声明一致，DownloadManager 会自动跳过）
        var vanillaJar = services.Versions.ClientJar(gameVersion);
        var loaderJar = services.Versions.ClientJar(loaderId);
        if (File.Exists(vanillaJar) && !File.Exists(loaderJar))
        {
            try { File.Copy(vanillaJar, loaderJar); } catch { /* 占用中就让它重下 */ }
        }

        await services.Downloads.DownloadVersionAsync(loaderId, merged).ConfigureAwait(false);
        return new Result(loaderId, loaderVersion);
    }

    // ---------- Forge / NeoForge：官方 installer ----------

    private static async Task<Result> InstallForgeAsync(
        CoreServices services, string gameVersion, string? wantedVersion, CancellationToken ct)
    {
        string forgeVersion;
        if (!string.IsNullOrEmpty(wantedVersion))
        {
            // 页面上给的是完整串（1.20.1-47.4.28），旧版可能自带前缀，这里兜一层
            forgeVersion = wantedVersion!.Contains('-') ? wantedVersion! : $"{gameVersion}-{wantedVersion}";
        }
        else
        {
            var promosJson = await MetaHttp.GetStringAsync(ForgeClient.ForgePromosUrl, ct).ConfigureAwait(false);
            forgeVersion = ForgeClient.ResolveForgeVersion(promosJson, gameVersion);
        }

        return await RunInstallerAsync(services, ModLoaderKind.Forge, forgeVersion,
            ForgeClient.ForgeInstallerUrl(forgeVersion), $"forge-{forgeVersion}", ct)
            .ConfigureAwait(false);
    }

    private static async Task<Result> InstallNeoForgeAsync(
        CoreServices services, string gameVersion, string? wantedVersion, CancellationToken ct)
    {
        string version;
        if (!string.IsNullOrEmpty(wantedVersion))
        {
            version = wantedVersion!;
        }
        else
        {
            string metaJson;
            try
            {
                metaJson = await MetaHttp.GetStringAsync(ForgeClient.NeoForgeMetaUrl, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new IOException(
                    "NeoForge 版本源（maven.neoforged.net）连接失败——该域名在国内网络可能被 DNS 污染，" +
                    "如需安装请配置代理 / WARP 后重试，或改用 Fabric / Quilt。", ex);
            }
            version = ForgeClient.ResolveNeoForgeVersion(metaJson, gameVersion);
        }

        return await RunInstallerAsync(services, ModLoaderKind.NeoForge, version,
            ForgeClient.NeoForgeInstallerUrl(version), $"neoforge-{version}", ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 下载 installer jar → 本机 java 跑 --installClient → 快照 diff 找新版本目录 → 补齐下载。
    /// 安装器自己的网络下载走 Mojang / Forge 官方（国内基本可达）；
    /// 若安装器失败，把 stderr 尾部抛给调用方展示。
    /// </summary>
    private static async Task<Result> RunInstallerAsync(
        CoreServices services, ModLoaderKind kind, string loaderVersion,
        string installerUrl, string label, CancellationToken ct)
    {
        var java = JavaDetector.FindAll(services.Settings.ManualJavaPath)
            .OrderByDescending(c => c.MajorVersion)
            .FirstOrDefault()
            ?? throw new InvalidOperationException(
                "未检测到 Java，无法运行安装器。" + JavaDetector.InstallGuideText(17));

        var tmpDir = Path.Combine(services.BaseDir, "temp");
        Directory.CreateDirectory(tmpDir);
        var installerJar = Path.Combine(tmpDir, label + "-installer.jar");
        await services.Downloads.DownloadFileAsync(installerUrl, installerJar, 0).ConfigureAwait(false);

        var versionsRoot = Path.Combine(services.BaseDir, "versions");
        Directory.CreateDirectory(versionsRoot);
        var before = new HashSet<string>(
            Directory.GetDirectories(versionsRoot).Select(Path.GetFileName)!,
            StringComparer.OrdinalIgnoreCase);

        var psi = new ProcessStartInfo(java.JavaPath,
            $"-jar \"{installerJar}\" --installClient \"{services.BaseDir}\"")
        {
            WorkingDirectory = services.BaseDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        using var proc = Process.Start(psi)
                         ?? throw new IOException("安装器进程启动失败");
        var stdout = await proc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
        var stderr = await proc.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        if (proc.ExitCode != 0)
            throw new IOException($"安装器退出码 {proc.ExitCode}：{Tail(stderr) ?? Tail(stdout) ?? "（无输出）"}");

        // 安装器产出的版本目录名不确定（Forge=1.20.1-forge-47.4.28，NeoForge=neoforge-21.0.x），
        // 用前后快照 diff 找；优先挑已写出 JSON 的那个
        var fresh = Directory.GetDirectories(versionsRoot)
            .Select(Path.GetFileName)
            .Where(n => !before.Contains(n))
            .ToList();
        var newId = fresh.FirstOrDefault(n => File.Exists(Path.Combine(versionsRoot, n!, n + ".json")))
                    ?? fresh.FirstOrDefault()
                    ?? throw new IOException("安装器执行完毕但未找到新版本目录（可能被安全软件拦截）");

        var detail = services.Versions.LoadLocalVersionDetail(newId)
                     ?? throw new IOException($"安装器产出的版本 JSON 缺失: {newId}");
        await services.Downloads.DownloadVersionAsync(newId, detail).ConfigureAwait(false);
        return new Result(newId, loaderVersion);
    }

    private static string? Tail(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        return s.Length > 600 ? "..." + s[^600..] : s;
    }
}
