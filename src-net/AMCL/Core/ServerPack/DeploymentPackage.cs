using System.IO.Compression;
using System.Text;

namespace AMCL.Core.ServerPack;

/// <summary>
/// 识别并解析「梦鱼玩家端首次部署包」（例如 purpur-player-deployment-*.zip）。
/// <para>包里其实**不含**托管文件（mods/config 等），只有：</para>
/// <list type="bullet">
/// <item><c>.dreamingfish-bootstrap/</c>：bootstrap-agent.jar、project-binding.json、bundled-release/manifest.json + .sig</item>
/// <item><c>DreamingFishUpdater/</c>：玩家端程序与 state</item>
/// </list>
/// <para>所以「自生成实例」= 解包 + 按清单从对象服务器取回版本 JSON 与客户端 jar + 让玩家端去还原其余文件。</para>
/// </summary>
public sealed class DeploymentPackage
{
    private const string BindingPath = ".dreamingfish-bootstrap/project-binding.json";
    private const string ManifestPath = ".dreamingfish-bootstrap/bundled-release/manifest.json";
    private const string SignaturePath = ".dreamingfish-bootstrap/bundled-release/manifest.sig";

    private DeploymentPackage(string zipPath, PackBinding binding, string manifestJson,
        byte[] manifestBytes, string signatureBase64, PackManifest manifest)
    {
        ZipPath = zipPath;
        Binding = binding;
        ManifestJson = manifestJson;
        ManifestBytes = manifestBytes;
        SignatureBase64 = signatureBase64;
        Manifest = manifest;
    }

    public string ZipPath { get; }
    public PackBinding Binding { get; }
    public string ManifestJson { get; }
    public byte[] ManifestBytes { get; }
    public string SignatureBase64 { get; }
    public PackManifest Manifest { get; }

    /// <summary>版本 id：清单里根目录那个 &lt;id&gt;.json 的文件名（版本隔离目录名）。</summary>
    public string VersionId
    {
        get
        {
            var json = Manifest.Files.FirstOrDefault(f =>
                !f.Path.Contains('/') && f.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
            if (json != null) return Path.GetFileNameWithoutExtension(json.Path);
            return Path.GetFileNameWithoutExtension(ZipPath);
        }
    }

    /// <summary>版本 JSON（启动必需，必须由启动器先取回来算 libraries/assets）。</summary>
    public PackFile? VersionJsonFile => Manifest.Files.FirstOrDefault(f =>
        !f.Path.Contains('/') && f.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase));

    /// <summary>客户端 jar（同样必需）。</summary>
    public PackFile? ClientJarFile => Manifest.Files.FirstOrDefault(f =>
        !f.Path.Contains('/') && f.Path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));

    /// <summary>本次导入将要下载的文件（跳过非默认可选组）。</summary>
    public IReadOnlyList<PackFile> ManagedFiles =>
        Manifest.Files.Where(Manifest.ShouldInstall).ToList();

    public int DefaultOptionalSkipped =>
        Manifest.Files.Count - ManagedFiles.Count;

    public long ManagedBytes => ManagedFiles.Sum(f => f.Size);

    /// <summary>识别是不是梦鱼部署包；不是返回 null（不抛异常）。</summary>
    public static DeploymentPackage? Inspect(string zipPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            string? Read(string name)
            {
                var entry = zip.Entries.FirstOrDefault(e =>
                    string.Equals(e.FullName.Replace('\\', '/'), name, StringComparison.OrdinalIgnoreCase));
                if (entry == null) return null;
                using var stream = entry.Open();
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return reader.ReadToEnd();
            }

            var bindingJson = Read(BindingPath);
            var manifestJson = Read(ManifestPath);
            var signature = Read(SignaturePath);
            if (bindingJson == null || manifestJson == null || signature == null) return null;

            var binding = PackBinding.Parse(bindingJson);
            var manifest = PackManifest.Parse(manifestJson);
            if (binding == null || manifest == null) return null;

            return new DeploymentPackage(zipPath, binding, manifestJson,
                Encoding.UTF8.GetBytes(manifestJson), signature.Trim(), manifest);
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "DeploymentPackage.Inspect 失败 " + zipPath);
            return null;
        }
    }

    /// <summary>用绑定里的公钥验清单签名。</summary>
    public bool VerifySignature() => PackSignature.Verify(Binding.PublicKey, ManifestBytes, SignatureBase64);

    /// <summary>给用户看的一句话摘要。</summary>
    public string Describe()
    {
        var optional = Manifest.OptionalGroups.Count == 0
            ? ""
            : $" · 可选组 {Manifest.OptionalGroups.Count} 个";
        return $"{Binding.ProjectId} / {Manifest.DisplayVersion}（{Manifest.ReleaseId}，序列 {Manifest.Sequence}）"
               + $" · 托管文件 {ManagedFiles.Count} 个 / {ManagedBytes / 1048576.0:F0} MB{optional}";
    }
}
