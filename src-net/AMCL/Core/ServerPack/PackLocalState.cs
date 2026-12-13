using System.Text;
using System.Text.Json.Nodes;

namespace AMCL.Core.ServerPack;

/// <summary>清单里一个文件的维护方式（对应梦鱼 <c>preset</c>）。</summary>
public enum PackPreset
{
    /// <summary>强制同步：必须与发布一致，玩家不能停用/自管。</summary>
    Required,
    /// <summary>普通同步：跟随发布，但玩家可以停用或自管。</summary>
    Sync,
    /// <summary>首次提供：只提供一次，之后归玩家。</summary>
    Initial,
    /// <summary>默认配置：只在本地仍是上次下发内容时才更新。</summary>
    DefaultConfig,
}

public static class PackPresetExtensions
{
    /// <summary>字符串 → 枚举；旧清单没有 preset 的按 policy 兜底（ENFORCED → Required）。</summary>
    public static PackPreset ToPreset(this string? preset, string? policy)
        => preset?.Trim().ToUpperInvariant() switch
        {
            "REQUIRED" => PackPreset.Required,
            "SYNC" => PackPreset.Sync,
            "INITIAL" => PackPreset.Initial,
            "DEFAULT_CONFIG" => PackPreset.DefaultConfig,
            _ => string.Equals(policy, "ENFORCED", StringComparison.OrdinalIgnoreCase)
                ? PackPreset.Required
                : PackPreset.Sync,
        };
}

/// <summary>上次校验通过的安装快照（verified-installation.json）。</summary>
public sealed class PackInstallState
{
    public int SchemaVersion { get; set; } = 1;
    public string ProjectId { get; set; } = "";
    public string ReleaseId { get; set; } = "";
    public long Sequence { get; set; }
    public string ManifestSha256 { get; set; } = "";
    public DateTimeOffset VerifiedAt { get; set; } = DateTimeOffset.Now;
    public Dictionary<string, PackFileState> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

    public sealed record PackFileState(string Sha256, long Size, PackPreset Preset, string? OptionalGroup);

    public static PackInstallState Parse(string json)
    {
        var state = new PackInstallState();
        if (JsonNode.Parse(json) is not JsonObject o) return state;
        state.SchemaVersion = (int)o.Long("schemaVersion", 1);
        state.ProjectId = o.Str("projectId") ?? "";
        state.ReleaseId = o.Str("releaseId") ?? "";
        state.Sequence = o.Long("sequence");
        state.ManifestSha256 = o.Str("manifestSha256") ?? "";
        if (DateTimeOffset.TryParse(o.Str("verifiedAt"), out var at)) state.VerifiedAt = at;
        foreach (var f in o.Arr("files"))
        {
            var path = f.Str("path");
            if (string.IsNullOrEmpty(path)) continue;
            state.Files[path] = new PackFileState(
                f.Str("sha256") ?? "",
                f.Long("size"),
                (f.Str("preset")).ToPreset(f.Str("policy")),
                f.Str("optionalGroup"));
        }
        return state;
    }

    public string ToJson()
    {
        var files = new JsonArray();
        foreach (var (path, f) in Files.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            files.Add(new JsonObject
            {
                ["path"] = path,
                ["sha256"] = f.Sha256,
                ["size"] = f.Size,
                ["preset"] = f.Preset.ToString().ToUpperInvariant(),
            });
        }
        return new JsonObject
        {
            ["schemaVersion"] = SchemaVersion,
            ["projectId"] = ProjectId,
            ["releaseId"] = ReleaseId,
            ["sequence"] = Sequence,
            ["manifestSha256"] = ManifestSha256,
            ["verifiedAt"] = VerifiedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
            ["files"] = files,
        }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }
}

/// <summary>信任状态（trust-state.json）：用来防止服务端把序列号往回倒。</summary>
public sealed class PackTrustState
{
    public string ProjectId { get; set; } = "";
    public long HighestSequence { get; set; }
    public string ReleaseId { get; set; } = "";
    public string ManifestSha256 { get; set; } = "";

    public static PackTrustState Parse(string json)
    {
        var state = new PackTrustState();
        if (JsonNode.Parse(json) is not JsonObject o) return state;
        state.ProjectId = o.Str("projectId") ?? "";
        state.HighestSequence = o.Long("highestSequence");
        state.ReleaseId = o.Str("releaseId") ?? "";
        state.ManifestSha256 = o.Str("manifestSha256") ?? "";
        return state;
    }

    public string ToJson() => new JsonObject
    {
        ["schemaVersion"] = 1,
        ["projectId"] = ProjectId,
        ["highestSequence"] = HighestSequence,
        ["releaseId"] = ReleaseId,
        ["manifestSha256"] = ManifestSha256,
        ["updatedAt"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
    }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
}

/// <summary>维护状态（maintenance-state.json）：首次提供过哪些路径、已应用哪些纠错。</summary>
public sealed class PackMaintenanceState
{
    public HashSet<string> InitializedPaths { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> AppliedCorrections { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static PackMaintenanceState Parse(string json)
    {
        var state = new PackMaintenanceState();
        if (JsonNode.Parse(json) is not JsonObject o) return state;
        foreach (var n in o.Arr("initializedPaths"))
        {
            var v = n?.ToString();
            if (!string.IsNullOrEmpty(v)) state.InitializedPaths.Add(Normalize(v));
        }
        foreach (var n in o.Arr("appliedCorrections"))
        {
            var v = n?.ToString();
            if (!string.IsNullOrEmpty(v)) state.AppliedCorrections.Add(v);
        }
        return state;
    }

    public static string Normalize(string path)
        => path.Replace('\\', '/').TrimStart('/').TrimEnd('/');

    public string ToJson()
    {
        var paths = new JsonArray();
        foreach (var p in InitializedPaths.OrderBy(x => x, StringComparer.Ordinal)) paths.Add(p);
        var corrections = new JsonArray();
        foreach (var c in AppliedCorrections.OrderBy(x => x, StringComparer.Ordinal)) corrections.Add(c);
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["initializedPaths"] = paths,
            ["appliedCorrections"] = corrections,
        }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }
}

/// <summary>玩家的本机选择（local-file-preferences.json 的可读部分）。</summary>
public sealed class PackPreferences
{
    public HashSet<string> ExcludedFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ExcludedDirectories { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ExcludedComponents { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, bool> GroupChoices { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static PackPreferences Parse(string? json)
    {
        var prefs = new PackPreferences();
        if (string.IsNullOrWhiteSpace(json) || JsonNode.Parse(json) is not JsonObject o) return prefs;
        foreach (var n in o.Arr("excludedFiles"))
        {
            var v = n?.ToString();
            if (!string.IsNullOrEmpty(v)) prefs.ExcludedFiles.Add(PackMaintenanceState.Normalize(v));
        }
        foreach (var n in o.Arr("excludedDirectories"))
        {
            var v = n?.ToString();
            if (!string.IsNullOrEmpty(v)) prefs.ExcludedDirectories.Add(PackMaintenanceState.Normalize(v));
        }
        foreach (var n in o.Arr("excludedComponents"))
        {
            var v = n?.ToString();
            if (!string.IsNullOrEmpty(v)) prefs.ExcludedComponents.Add(v);
        }
        return prefs;
    }

    /// <summary>这个路径是不是被玩家收归自管（含所在目录）。</summary>
    public bool IsSelfManaged(string path, string? componentId)
    {
        var normalized = PackMaintenanceState.Normalize(path);
        if (ExcludedFiles.Contains(normalized)) return true;
        if (!string.IsNullOrEmpty(componentId) && ExcludedComponents.Contains(componentId)) return true;
        foreach (var dir in ExcludedDirectories)
        {
            if (normalized.Equals(dir, StringComparison.OrdinalIgnoreCase)
                || normalized.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}

/// <summary>玩家的可选组开关（local-option-preferences.json）。没点过的组跟随服主默认。</summary>
public sealed class PackOptionPreferences
{
    public long Revision { get; private set; }
    public Dictionary<string, bool> Choices { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static PackOptionPreferences Parse(string? json)
    {
        var prefs = new PackOptionPreferences();
        if (string.IsNullOrWhiteSpace(json) || JsonNode.Parse(json) is not JsonObject o) return prefs;
        prefs.Revision = o.Long("revision");
        if (o.At("choices") is JsonObject choices)
        {
            foreach (var (key, value) in choices)
            {
                if (value is JsonValue v && v.TryGetValue(out bool b)) prefs.Choices[key] = b;
            }
        }
        return prefs;
    }

    public string ToJson()
    {
        var choices = new JsonObject();
        foreach (var (key, value) in Choices.OrderBy(x => x.Key, StringComparer.Ordinal))
            choices[key] = value;
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["revision"] = Revision,
            ["choices"] = choices,
        }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>写回时 revision +1（以后要判「更新途中别改」用得上）。</summary>
    public string NextRevisionJson()
    {
        var choices = new JsonObject();
        foreach (var (key, value) in Choices.OrderBy(x => x.Key, StringComparer.Ordinal))
            choices[key] = value;
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["revision"] = Revision + 1,
            ["choices"] = choices,
        }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>某个组现在算开还是关：玩家点过以玩家为准，否则服主默认。</summary>
    public bool IsEnabled(PackOptionalGroup group)
        => Choices.TryGetValue(group.Id, out var choice) ? choice : group.DefaultInstall;
}

/// <summary>实例里梦鱼相关的本地状态：路径约定 + 读写。</summary>
public sealed class PackLocalState
{
    private PackLocalState(string instanceRoot, string playerHome)
    {
        InstanceRoot = instanceRoot;
        PlayerHome = playerHome;
        StateDir = Path.Combine(playerHome, "state");
    }

    public string InstanceRoot { get; }
    public string PlayerHome { get; }
    public string StateDir { get; }

    public string TransactionsDir => Path.Combine(StateDir, "transactions");
    public string CacheDir => Path.Combine(PlayerHome, "cache", "objects", "sha256");
    public string ArchiveDir => Path.Combine(PlayerHome, "backups", "archive");
    public string VerifiedInstallationFile => Path.Combine(StateDir, "verified-installation.json");
    public string TrustStateFile => Path.Combine(StateDir, "trust-state.json");
    public string MaintenanceStateFile => Path.Combine(StateDir, "maintenance-state.json");
    public string ReleaseManifestFile => Path.Combine(StateDir, "release-manifest.json");
    public string ReleaseSignatureFile => Path.Combine(StateDir, "release-manifest.sig");
    public string FilePreferencesFile => Path.Combine(StateDir, "local-file-preferences.json");
    public string OptionPreferencesFile => Path.Combine(StateDir, "local-option-preferences.json");
    public string GameLockFile => Path.Combine(InstanceRoot, ".dreamingfish-bootstrap", "game.lock");

    public static PackLocalState For(string instanceRoot, string playerHomeName = "DreamingFishUpdater")
        => new(instanceRoot, Path.Combine(instanceRoot, playerHomeName));

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(StateDir);
        Directory.CreateDirectory(TransactionsDir);
        Directory.CreateDirectory(CacheDir);
        Directory.CreateDirectory(ArchiveDir);
    }

    public PackInstallState? LoadInstallState()
        => File.Exists(VerifiedInstallationFile)
            ? PackInstallState.Parse(File.ReadAllText(VerifiedInstallationFile, Encoding.UTF8))
            : null;

    public PackTrustState? LoadTrustState()
        => File.Exists(TrustStateFile)
            ? PackTrustState.Parse(File.ReadAllText(TrustStateFile, Encoding.UTF8))
            : null;

    public PackMaintenanceState LoadMaintenanceState()
        => File.Exists(MaintenanceStateFile)
            ? PackMaintenanceState.Parse(File.ReadAllText(MaintenanceStateFile, Encoding.UTF8))
            : new PackMaintenanceState();

    public PackOptionPreferences LoadOptionPreferences()
        => PackOptionPreferences.Parse(File.Exists(OptionPreferencesFile)
            ? File.ReadAllText(OptionPreferencesFile, Encoding.UTF8)
            : null);

    /// <summary>记下某个组的开关（enabled=null 表示恢复跟随服主默认）。</summary>
    public void SaveOptionChoice(string groupId, bool? enabled)
    {
        var prefs = LoadOptionPreferences();
        if (enabled is { } value) prefs.Choices[groupId] = value;
        else prefs.Choices.Remove(groupId);
        AtomicWrite(OptionPreferencesFile, prefs.NextRevisionJson());
    }

    public PackPreferences LoadPreferences()
        => PackPreferences.Parse(File.Exists(FilePreferencesFile)
            ? File.ReadAllText(FilePreferencesFile, Encoding.UTF8)
            : null);

    /// <summary>对象缓存路径：<c>cache/objects/sha256/&lt;前两位&gt;/&lt;hash&gt;</c>（与玩家端一致）。</summary>
    public string CachePath(string sha256)
        => Path.Combine(CacheDir, sha256[..2], sha256);

    public void SaveInstallState(PackInstallState state)
        => AtomicWrite(VerifiedInstallationFile, state.ToJson());

    public void SaveTrustState(PackTrustState state)
        => AtomicWrite(TrustStateFile, state.ToJson());

    public void SaveMaintenanceState(PackMaintenanceState state)
        => AtomicWrite(MaintenanceStateFile, state.ToJson());

    public void SaveReleaseManifest(string json, string signatureBase64)
    {
        AtomicWrite(ReleaseManifestFile, json);
        AtomicWrite(ReleaseSignatureFile, signatureBase64);
    }

    /// <summary>写状态一律「先临时文件再 rename」，断电不会留下半截 json。</summary>
    public static void AtomicWrite(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, content, new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }
}
