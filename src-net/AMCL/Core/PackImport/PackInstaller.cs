using System.IO.Compression;
using System.Text.Json.Nodes;
using AMCL.Core.ModLoaders;

namespace AMCL.Core.PackImport;

public sealed record PackInstallResult(bool Ok, string Message, string? InstanceName = null);

/// <summary>
/// 真正落地：把探测到的包变成 AMCL 能启动的实例。
/// <para>PCL 的四种玩法一一对应（2026-12-13 哥哥：PCL 怎么玩就怎么玩）：</para>
/// <list type="bullet">
/// <item>梦鱼部署包 → 交给 <see cref="ServerPack.PackImporter"/></item>
/// <item>Modrinth / CurseForge → 装对应版本与加载器，再把模组与 overrides 下下来</item>
/// <item>普通实例包 → 直接解压成实例（含 versions 的会一并装进版本目录）</item>
/// </list>
/// </summary>
public static class PackInstaller
{
    public static async Task<PackInstallResult> ImportAsync(CoreServices services, string path,
        PackProbe probe, IProgress<string>? progress, CancellationToken ct)
    {
        try
        {
            return probe.Kind switch
            {
                PackKind.DfsDeployment => await ImportDfsAsync(services, path, progress, ct).ConfigureAwait(false),
                PackKind.Modrinth => await ImportModrinthAsync(services, path, probe, progress, ct).ConfigureAwait(false),
                PackKind.CurseForge => await ImportCurseForgeAsync(services, path, probe, progress, ct).ConfigureAwait(false),
                PackKind.PlainInstance => await ImportPlainAsync(services, path, probe, progress, ct).ConfigureAwait(false),
                _ => new PackInstallResult(false, "无法识别这个文件"),
            };
        }
        catch (OperationCanceledException)
        {
            return new PackInstallResult(false, "已取消");
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "PackInstaller.ImportAsync " + path);
            return new PackInstallResult(false, "导入失败: " + ex.Message);
        }
    }

    private static async Task<PackInstallResult> ImportDfsAsync(CoreServices services, string path,
        IProgress<string>? progress, CancellationToken ct)
    {
        var result = await ServerPack.PackImporter.ImportAsync(services, path, progress, ct).ConfigureAwait(false);
        return new PackInstallResult(result.Ok, result.Message, result.InstanceName);
    }

    // ---------------- 普通实例包（PCL 最常见） ----------------

    private static async Task<PackInstallResult> ImportPlainAsync(CoreServices services, string path,
        PackProbe probe, IProgress<string>? progress, CancellationToken ct)
    {
        var name = SanitizeName(probe.Title);
        var gameDir = UniqueDir(Path.Combine(services.BaseDir, "games"), name);

        progress?.Report("正在解压整合包…");
        if (Directory.Exists(path))
        {
            CopyDirectory(path, gameDir);
        }
        else
        {
            await Task.Run(() => ExtractZip(path, gameDir), ct).ConfigureAwait(false);
        }

        // 包里带版本目录（版本隔离布局）→ 把版本装进 BaseDir\versions
        string? versionId = null;
        var versionsDir = Path.Combine(gameDir, "versions");
        if (Directory.Exists(versionsDir))
        {
            foreach (var dir in Directory.EnumerateDirectories(versionsDir))
            {
                var id = Path.GetFileName(dir);
                var json = Path.Combine(dir, id + ".json");
                if (!File.Exists(json)) continue;
                versionId = id;
                var target = Path.Combine(services.BaseDir, "versions", id);
                if (!Directory.Exists(target))
                {
                    Directory.CreateDirectory(target);
                    CopyDirectory(dir, target);
                }
                break;
            }
        }

        var all = InstanceStore.Load(services.BaseDir);
        var instance = new GameInstance
        {
            Name = Path.GetFileName(gameDir),
            VersionId = versionId ?? "",
            Kind = InstanceKind.Java,
            GameDir = gameDir,
            MemoryAuto = true,
            MemoryMb = MemoryPlan.AutoMb(),
            Loader = probe.LoaderId,
            Description = "导入的整合包",
        };
        all.Add(instance);
        InstanceStore.Save(services.BaseDir, all);
        Helpers.DebugLog.Write($"PackImport(plain): {instance.Name} version={versionId ?? "(空)"} dir={gameDir}");

        return versionId == null
            ? new PackInstallResult(true,
                $"已导入为实例「{instance.Name}」，但这个包里没有版本信息。\n"
                + "请在实例详情页里安装或选择一个游戏版本后再启动。", instance.Name)
            : new PackInstallResult(true,
                $"已导入实例「{instance.Name}」（版本 {versionId}）。", instance.Name);
    }

    // ---------------- Modrinth ----------------

    private static async Task<PackInstallResult> ImportModrinthAsync(CoreServices services, string path,
        PackProbe probe, IProgress<string>? progress, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(probe.McVersion))
            return new PackInstallResult(false, "这个 Modrinth 包没有声明 MC 版本");

        using var zip = ZipFile.OpenRead(path);
        var indexEntry = zip.Entries.First(e => e.FullName.Replace('\\', '/')
            .EndsWith("modrinth.index.json", StringComparison.OrdinalIgnoreCase));
        JsonObject index;
        using (var reader = new StreamReader(indexEntry.Open()))
            index = JsonNode.Parse(reader.ReadToEnd()) as JsonObject ?? new JsonObject();

        var (versionId, installError) = await EnsureVersionAsync(
            services, probe.McVersion, probe.LoaderId, probe.LoaderVersion, progress, ct).ConfigureAwait(false);
        if (installError != null) return new PackInstallResult(false, installError);

        var gameDir = UniqueDir(Path.Combine(services.BaseDir, "games"), SanitizeName(probe.Title));
        Directory.CreateDirectory(gameDir);

        var files = index.Arr("files").ToList();
        for (var i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var file = files[i];
            var rel = file.Str("path");
            if (string.IsNullOrWhiteSpace(rel)) continue;
            // 只装客户端侧（env.client == "unsupported" 的跳过）
            var env = file.At("env");
            if (string.Equals(env?.Str("client"), "unsupported", StringComparison.OrdinalIgnoreCase)) continue;

            var url = file.Arr("downloads").FirstOrDefault()?.ToString();
            if (string.IsNullOrEmpty(url)) continue;

            progress?.Report($"下载模组 {i + 1}/{files.Count}：{Path.GetFileName(rel)}");
            var dest = Path.Combine(gameDir, rel.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(dest)) continue;
            await DownloadToFileAsync(url, dest, ct).ConfigureAwait(false);
        }

        progress?.Report("正在解压 overrides…");
        await Task.Run(() => ExtractOverrides(path, gameDir, "overrides", "client-overrides"), ct)
            .ConfigureAwait(false);

        CreateInstance(services, probe.Title, versionId, gameDir, probe.LoaderId, "Modrinth 整合包");
        return new PackInstallResult(true,
            $"已导入 Modrinth 整合包「{probe.Title}」（{files.Count} 个文件，版本 {versionId}）。", probe.Title);
    }

    // ---------------- CurseForge ----------------

    private static async Task<PackInstallResult> ImportCurseForgeAsync(CoreServices services, string path,
        PackProbe probe, IProgress<string>? progress, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(probe.McVersion))
            return new PackInstallResult(false, "这个 CurseForge 包没有声明 MC 版本");

        using var zip = ZipFile.OpenRead(path);
        var manifestEntry = zip.Entries.First(e =>
        {
            var n = e.FullName.Replace('\\', '/');
            return n.Equals("manifest.json", StringComparison.OrdinalIgnoreCase)
                   || n.EndsWith("/manifest.json", StringComparison.OrdinalIgnoreCase);
        });
        JsonObject manifest;
        using (var reader = new StreamReader(manifestEntry.Open()))
            manifest = JsonNode.Parse(reader.ReadToEnd()) as JsonObject ?? new JsonObject();

        var (versionId, installError) = await EnsureVersionAsync(
            services, probe.McVersion, probe.LoaderId, probe.LoaderVersion, progress, ct).ConfigureAwait(false);
        if (installError != null) return new PackInstallResult(false, installError);

        var gameDir = UniqueDir(Path.Combine(services.BaseDir, "games"), SanitizeName(probe.Title));
        var modsDir = Path.Combine(gameDir, "mods");
        Directory.CreateDirectory(modsDir);

        var files = manifest.Arr("files").ToList();
        var okCount = 0;
        for (var i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var f = files[i];
            var projectId = f.Long("projectID");
            var fileId = f.Long("fileID");
            if (projectId <= 0 || fileId <= 0) continue;

            progress?.Report($"下载模组 {i + 1}/{files.Count}（CurseForge #{projectId}）");
            string? url = null;
            try
            {
                url = await Mods.CurseForgeClient
                    .GetDownloadUrlAsync(services.Settings.CurseForgeApiKey, projectId, fileId, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Helpers.DebugLog.Write(ex, $"CurseForge 取直链失败 {projectId}/{fileId}");
            }
            if (string.IsNullOrEmpty(url)) continue;

            var fileName = Path.GetFileName(new Uri(url).AbsolutePath);
            if (string.IsNullOrEmpty(fileName)) fileName = $"{projectId}-{fileId}.jar";
            var dest = Path.Combine(modsDir, fileName);
            if (File.Exists(dest)) continue;
            try
            {
                await DownloadToFileAsync(url, dest, ct).ConfigureAwait(false);
                okCount++;
            }
            catch (Exception ex)
            {
                Helpers.DebugLog.Write(ex, "CurseForge 下载失败 " + fileName);
            }
        }

        progress?.Report("正在解压 overrides…");
        var overridesName = manifest.Str("overrides") ?? "overrides";
        await Task.Run(() => ExtractOverrides(path, gameDir, overridesName.TrimEnd('/'))
            , ct).ConfigureAwait(false);

        CreateInstance(services, probe.Title, versionId, gameDir, probe.LoaderId, "CurseForge 整合包");
        var missing = files.Count - okCount;
        return new PackInstallResult(true,
            $"已导入 CurseForge 整合包「{probe.Title}」（模组 {okCount}/{files.Count} 个"
            + (missing > 0 ? $"，{missing} 个没取到直链，可进游戏后按需手动补" : "")
            + $"，版本 {versionId}）。", probe.Title);
    }

    // ---------------- 公共步骤 ----------------

    /// <summary>确保「原版版本 + 加载器」装好，返回可启动的版本 id。</summary>
    private static async Task<(string VersionId, string? Error)> EnsureVersionAsync(CoreServices services,
        string mcVersion, string? loaderId, string? loaderVersion,
        IProgress<string>? progress, CancellationToken ct)
    {
        try
        {
            progress?.Report($"准备游戏版本 {mcVersion}…");
            var detail = await Task.Run(() => services.Versions.FetchVersionDetail(mcVersion), ct)
                .ConfigureAwait(false);
            await services.Downloads.DownloadVersionAsync(mcVersion, detail).ConfigureAwait(false);

            var kind = loaderId switch
            {
                "fabric" => ModLoaderKind.Fabric,
                "quilt" => ModLoaderKind.Quilt,
                "forge" => ModLoaderKind.Forge,
                "neoforge" => ModLoaderKind.NeoForge,
                _ => ModLoaderKind.Vanilla,
            };
            if (kind == ModLoaderKind.Vanilla) return (mcVersion, null);

            progress?.Report($"安装加载器 {loaderId} {loaderVersion}…");
            var result = await ModLoaderInstaller
                .InstallAsync(services, mcVersion, kind, loaderVersion, ct).ConfigureAwait(false);
            return (result.VersionId, null);
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "PackInstaller.EnsureVersion " + mcVersion);
            return ("", "准备版本失败: " + ex.Message);
        }
    }

    private static void CreateInstance(CoreServices services, string title, string versionId,
        string gameDir, string? loaderId, string description)
    {
        var all = InstanceStore.Load(services.BaseDir);
        all.Add(new GameInstance
        {
            Name = Path.GetFileName(gameDir),
            VersionId = versionId,
            Kind = InstanceKind.Java,
            GameDir = gameDir,
            MemoryAuto = true,
            MemoryMb = MemoryPlan.AutoMb(),
            Loader = loaderId,
            Description = description,
        });
        InstanceStore.Save(services.BaseDir, all);
    }

    private static async Task DownloadToFileAsync(string url, string dest, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        var part = dest + ".part";
        try
        {
            using var resp = await Net.Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var fs = File.Create(part))
                await src.CopyToAsync(fs, ct).ConfigureAwait(false);
            File.Move(part, dest, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { /* 忽略 */ }
            throw;
        }
    }

    private static void ExtractZip(string zipPath, string target)
    {
        var root = Path.GetFullPath(target);
        Directory.CreateDirectory(root);
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var dest = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!dest.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("压缩包里有非法路径: " + entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
        }
    }

    /// <summary>只解压指定前缀目录（overrides / client-overrides）到目标。</summary>
    private static void ExtractOverrides(string zipPath, string target, params string[] prefixes)
    {
        var root = Path.GetFullPath(target);
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var prefix in prefixes)
        {
            var head = prefix.TrimEnd('/') + "/";
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName.Replace('\\', '/');
                if (!name.StartsWith(head, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.IsNullOrEmpty(entry.Name)) continue;
                var rel = name[head.Length..];
                var dest = Path.GetFullPath(Path.Combine(root, rel));
                if (!dest.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("overrides 里有非法路径: " + entry.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, overwrite: true);
            }
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, dir)));
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
        }
    }

    private static string SanitizeName(string? raw)
    {
        var name = (raw ?? "整合包").Trim();
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name.Length == 0 ? "整合包" : name;
    }

    private static string UniqueDir(string parent, string name)
    {
        var dir = Path.Combine(parent, name);
        var i = 2;
        while (Directory.Exists(dir)) dir = Path.Combine(parent, $"{name} ({i++})");
        return dir;
    }
}
