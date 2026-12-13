using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using AMCL.Core.ServerPack;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;

namespace AMCL.Core.Smoke;

/// <summary>
/// 梦鱼更新引擎的自检：决策表、事务回滚、端到端（本机假服务端 + 真 Ed25519 签名）。
/// 被测代码是 Core/ServerPack/PackPlanner + PackTransaction + PackUpdater。
/// </summary>
public static class PackEngineTests
{
    private static Action<string, bool, string?> _check = (_, _, _) => { };

    /// <summary>断言（detail 可选）。</summary>
    private static void C(string name, bool ok, string? detail = null) => _check(name, ok, detail);

    public static async Task RunAsync(Action<string, bool, string?> check)
    {
        _check = check;
        TestPlanner(check);
        TestWithdrawal(check);
        TestOptionalGroups(check);
        TestRecovery(check);
        await TestEndToEndAsync(check);
    }

    // ---------------- 1. 决策表 ----------------

    private static void TestPlanner(Action<string, bool, string?> check)
    {
        Console.WriteLine("== 31. 更新决策表（7 种本地状态 × 4 种维护方式） ==");
        var root = TempDir("planner");
        try
        {
            var local = PackLocalState.For(root, "DreamingFishUpdater");
            local.EnsureDirectories();

            // 造 7 个本地文件：
            // same  = 与清单一致
            // changed = 玩家改过
            // self  = 玩家自管（偏好里排除）
            // required-changed = 玩家改过但清单是 REQUIRED
            // initial-done = INITIAL 且已交付过
            // removed = 上一版有、本版没有
            Write(root, "same.jar", "SAME");
            Write(root, "changed.jar", "OLD");
            Write(root, "self.jar", "MYVERSION");
            Write(root, "required-changed.jar", "OLD");
            Write(root, "initial-done.jar", "DONE");
            Write(root, "removed.jar", "REMOVED");
            Write(root, "defaultconfig-changed.jar", "MYCFG");

            var sameSha = Sha(file(root, "same.jar"));

            var manifest = new PackManifest(1, "test", "r2", 2, "1.0", "0.2.0", "", "测试包",
                new[] { "maintenance-policy-v2" },
                new List<PackFile>
                {
                    new("same.jar", sameSha, 4, "SYNC", null),
                    new("changed.jar", ShaOf("NEW"), 3, "SYNC", null),
                    new("self.jar", ShaOf("NEW"), 3, "SYNC", null),
                    new("required-changed.jar", ShaOf("NEW"), 3, "REQUIRED", null),
                    new("initial-done.jar", ShaOf("NEW"), 3, "INITIAL", null),
                    new("defaultconfig-changed.jar", ShaOf("NEW"), 3, "DEFAULT_CONFIG", null),
                },
                new List<PackOptionalGroup>(), 0, new List<PackWithdrawal>(), 0, 0, false, false);

            var installed = new PackInstallState { ProjectId = "test", ReleaseId = "r1", Sequence = 1 };
            installed.Files["removed.jar"] = new PackInstallState.PackFileState(
                ShaOf("REMOVED"), 7, PackPreset.Sync, null);
            installed.Files["defaultconfig-changed.jar"] = new PackInstallState.PackFileState(
                ShaOf("OLDDEFAULT"), 9, PackPreset.DefaultConfig, null);

            var maintenance = new PackMaintenanceState();
            maintenance.InitializedPaths.Add("initial-done.jar");

            var prefs = PackPreferences.Parse("""{ "excludedFiles": ["self.jar"] }""");

            var plan = PackPlanner.Create(manifest, local, installed, maintenance, prefs);
            PackOp Op(string path) => plan.Operations.First(o => o.Path == path);

            C("已一致 → 保留", Op("same.jar").Kind == PackOpKind.Keep, null);
            C("玩家改过 + SYNC → 覆盖安装", Op("changed.jar").Kind == PackOpKind.Install, null);
            C("玩家自管 + SYNC → 保留玩家版本", Op("self.jar").Kind == PackOpKind.Keep, "玩家自管");
            C("玩家自管 + REQUIRED → 仍强制覆盖",
                Op("required-changed.jar").Kind == PackOpKind.Install, null);
            C("INITIAL 已交付 → 不再补回",
                Op("initial-done.jar").Kind == PackOpKind.Keep, "首次提供已交付");
            C("本版已移除 + SYNC → 移除", Op("removed.jar").Kind == PackOpKind.Remove, null);
            C("DEFAULT_CONFIG 被玩家改过 → 保留",
                Op("defaultconfig-changed.jar").Kind == PackOpKind.Keep, "默认配置已被玩家改动");
            C("下载体积只统计要装的", plan.DownloadBytes > 0 && plan.InstallCount == 2,
                $"install={plan.InstallCount} bytes={plan.DownloadBytes}");

            // 还不支持的能力要明确拒绝（撤回已实现，所以拿纠正指令来测）
            var bad = manifest with { Corrections = 2 };
            var badPlan = PackPlanner.Create(bad, local, installed, maintenance, prefs);
            C("清单带纠正指令 → 明确拒绝", badPlan.Unsupported != null, badPlan.Unsupported);
        }
        finally
        {
            TryDelete(root);
        }
    }

    // ---------------- 1.5 撤回问题版本 ----------------

    private static void TestWithdrawal(Action<string, bool, string?> check)
    {
        Console.WriteLine("== 31b. 撤回问题版本（服主已移除的模组） ==");
        var root = TempDir("withdraw");
        try
        {
            var local = PackLocalState.For(root, "DreamingFishUpdater");
            local.EnsureDirectories();

            // 本地有三个副本：
            //  Bad.jar      内容 = 被撤回的哈希（正常命中）
            //  Renamed.jar  内容相同但改了名（模组按 componentId+version 认）
            //  Fine.jar     正常模组，不该被动
            Write(root, "mods/Bad.jar", "BAD-MOD");
            Write(root, "mods/Renamed.jar", "BAD-MOD");
            Write(root, "mods/Fine.jar", "FINE-MOD");

            var manifest = new PackManifest(1, "test", "r3", 3, "1.0", "0.2.0", "", "测试包",
                new[] { "maintenance-policy-v2" },
                new List<PackFile>
                {
                    new("mods/Fine.jar", ShaOf("FINE-MOD"), 8, "SYNC", null),
                    // 清单里还有 Bad.jar，但内容是新版 → 应当替换
                    new("mods/Bad.jar", ShaOf("BAD-MOD-V2"), 10, "SYNC", null),
                },
                new List<PackOptionalGroup>(),
                2,
                new List<PackWithdrawal>
                {
                    new("w1", "服主已移除 Bad", true, new List<PackWithdrawalItem>
                    {
                        new(ShaOf("BAD-MOD"), 7, "mods/Bad.jar", null, null),
                        new(ShaOf("BAD-MOD"), 7, "mods/Whatever.jar", "badmod", "1.0"),
                    }),
                },
                0, 0, false, false);

            var plan = PackPlanner.Create(manifest, local, null,
                new PackMaintenanceState(), PackPreferences.Parse(null));
            PackOp Op(string path) => plan.Operations.First(o => o.Path == path);

            C("被撤回的文件即使内容相同也强制替换（清单里还有）",
                Op("mods/Bad.jar").Kind == PackOpKind.Install);
            C("正常模组不受影响", Op("mods/Fine.jar").Kind == PackOpKind.Keep);
            C("改名副本按哈希也能命中，但清单没它就移走",
                plan.Operations.Any(o => o.Path == "mods/Renamed.jar"
                    && o.Kind == PackOpKind.Remove), null);
            C("撤回不再被当成不支持能力", plan.Unsupported == null, plan.Unsupported);
        }
        finally
        {
            TryDelete(root);
        }
    }

    // ---------------- 1.6 可选组开关 ----------------

    private static void TestOptionalGroups(Action<string, bool, string?> check)
    {
        Console.WriteLine("== 31c. 可选内容开关 ==");
        var root = TempDir("groups");
        try
        {
            var local = PackLocalState.For(root, "DreamingFishUpdater");
            local.EnsureDirectories();
            Write(root, "shaderpacks/high.zip", "HIGH-SHADER");
            Write(root, "shaderpacks/low.zip", "LOW-SHADER");

            var groups = new List<PackOptionalGroup>
            {
                new("high", "高阶光影", "", false),
                new("low", "基础光影", "", true),
            };
            var manifest = new PackManifest(1, "t", "r1", 1, "1.0", "0.2.0", "", "包",
                Array.Empty<string>(),
                new List<PackFile>
                {
                    new("shaderpacks/high.zip", ShaOf("HIGH-SHADER"), 10, "SYNC", "high"),
                    new("shaderpacks/low.zip", ShaOf("LOW-SHADER"), 9, "SYNC", "low"),
                },
                groups, 0, new List<PackWithdrawal>(), 0, 0, false, false);

            var plan = PackPlanner.Create(manifest, local, null, new PackMaintenanceState(),
                PackPreferences.Parse(null), local.LoadOptionPreferences());
            PackOp Op(string path) => plan.Operations.First(o => o.Path == path);
            C("默认关闭的组：本地已有副本 → 移走", Op("shaderpacks/high.zip").Kind == PackOpKind.Remove);
            C("默认开启的组：内容一致 → 保留", Op("shaderpacks/low.zip").Kind == PackOpKind.Keep);

            local.SaveOptionChoice("high", true);
            var plan2 = PackPlanner.Create(manifest, local, null, new PackMaintenanceState(),
                PackPreferences.Parse(null), local.LoadOptionPreferences());
            C("玩家打开后：不再被移除",
                plan2.Operations.First(o => o.Path == "shaderpacks/high.zip").Kind != PackOpKind.Remove);

            local.SaveOptionChoice("low", false);
            var plan3 = PackPlanner.Create(manifest, local, null, new PackMaintenanceState(),
                PackPreferences.Parse(null), local.LoadOptionPreferences());
            C("玩家关闭后：我们装的副本 → 移走",
                plan3.Operations.First(o => o.Path == "shaderpacks/low.zip").Kind == PackOpKind.Remove);

            var raw = File.ReadAllText(local.OptionPreferencesFile);
            C("偏好文件是 {schemaVersion, revision, choices}",
                raw.Contains("schemaVersion") && raw.Contains("revision") && raw.Contains("choices"));
        }
        finally
        {
            TryDelete(root);
        }
    }

    // ---------------- 2. 事务回滚 ----------------

    private static void TestRecovery(Action<string, bool, string?> check)
    {
        Console.WriteLine("== 32. 事务中断 → 回滚 ==");
        var root = TempDir("recover");
        try
        {
            var local = PackLocalState.For(root, "DreamingFishUpdater");
            local.EnsureDirectories();

            var target = file(root, Path.Combine("mods", "a.jar"));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, "OLD");

            // 模拟：备份做完、文件已改、还没 COMMITTED 就断电
            var tx = Path.Combine(local.TransactionsDir, "deadbeef");
            Directory.CreateDirectory(Path.Combine(tx, "backup", "mods"));
            File.WriteAllText(Path.Combine(tx, "backup", "mods", "a.jar"), "OLD");
            File.WriteAllText(Path.Combine(tx, "journal.json"), new JsonObject
            {
                ["schemaVersion"] = 1,
                ["id"] = "deadbeef",
                ["phase"] = "COMMITTING",
                ["entries"] = new JsonArray(new JsonObject
                {
                    ["path"] = "mods/a.jar",
                    ["originalExisted"] = true,
                }),
            }.ToJsonString());
            File.WriteAllText(target, "HALF-BROKEN");

            var recovered = PackTransaction.Recover(local);
            C("检测到并回滚了未完成事务", recovered == 1, $"recovered={recovered}");
            C("文件回到动手前的内容", File.ReadAllText(target) == "OLD", File.ReadAllText(target));
            C("事务目录已清掉", !Directory.Exists(tx), null);

            // 新增文件的中断：原不存在 → 回滚应删掉它
            var fresh = file(root, Path.Combine("mods", "new.jar"));
            File.WriteAllText(fresh, "NEWBYTES");
            var tx2 = Path.Combine(local.TransactionsDir, "cafebabe");
            Directory.CreateDirectory(tx2);
            File.WriteAllText(Path.Combine(tx2, "journal.json"), new JsonObject
            {
                ["schemaVersion"] = 1,
                ["id"] = "cafebabe",
                ["phase"] = "BACKED_UP",
                ["entries"] = new JsonArray(new JsonObject
                {
                    ["path"] = "mods/new.jar",
                    ["originalExisted"] = false,
                }),
            }.ToJsonString());
            PackTransaction.Recover(local);
            C("中断产生的新文件被删掉", !File.Exists(fresh), null);
        }
        finally
        {
            TryDelete(root);
        }
    }

    // ---------------- 3. 端到端（本机假服务端 + 真签名） ----------------

    private static async Task TestEndToEndAsync(Action<string, bool, string?> check)
    {
        Console.WriteLine("== 33. 端到端：假服务端 → 下载 → 事务替换 → 状态落盘 ==");
        var root = TempDir("e2e");
        var server = new FakeServer();
        try
        {
            // ---- 造一对真 Ed25519 密钥 ----
            var gen = new Ed25519KeyPairGenerator();
            gen.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
            var pair = gen.GenerateKeyPair();
            var privateKey = (Ed25519PrivateKeyParameters)pair.Private;
            var publicKey = (Ed25519PublicKeyParameters)pair.Public;
            var spki = SubjectPublicKeyInfoFactory.CreateSubjectPublicKeyInfo(publicKey).GetDerEncoded();
            var publicKeyB64 = Convert.ToBase64String(spki);

            // ---- 造清单 + 两个文件对象 ----
            var modA = Encoding.UTF8.GetBytes("MOD-A-CONTENT");
            var modB = Encoding.UTF8.GetBytes("MOD-B-CONTENT");
            var cfg = Encoding.UTF8.GetBytes("{\"setting\":1}");
            var shaA = Hex(SHA256.HashData(modA));
            var shaB = Hex(SHA256.HashData(modB));
            var shaCfg = Hex(SHA256.HashData(cfg));

            var manifestJson = new JsonObject
            {
                ["schemaVersion"] = 1,
                ["projectId"] = "test",
                ["releaseId"] = "r000001",
                ["sequence"] = 1,
                ["displayVersion"] = "1.0",
                ["minimumPlayerVersion"] = "0.2.0",
                ["changelog"] = "首个版本",
                ["requiredCapabilities"] = new JsonArray("maintenance-policy-v2"),
                ["branding"] = new JsonObject { ["productName"] = "测试包" },
                ["files"] = new JsonArray(
                    new JsonObject { ["path"] = "mods/a.jar", ["sha256"] = shaA, ["size"] = modA.Length, ["preset"] = "SYNC", ["policy"] = "ENFORCED" },
                    new JsonObject { ["path"] = "mods/b.jar", ["sha256"] = shaB, ["size"] = modB.Length, ["preset"] = "SYNC", ["policy"] = "ENFORCED" },
                    new JsonObject { ["path"] = "config/c.json", ["sha256"] = shaCfg, ["size"] = cfg.Length, ["preset"] = "INITIAL", ["policy"] = "ENFORCED" }),
            }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = false });

            var payload = Encoding.UTF8.GetBytes(manifestJson);
            var signer = new Ed25519Signer();
            signer.Init(true, privateKey);
            signer.BlockUpdate(payload, 0, payload.Length);
            var signatureB64 = Convert.ToBase64String(signer.GenerateSignature());

            server.AddObject(shaA, modA);
            server.AddObject(shaB, modB);
            server.AddObject(shaCfg, cfg);
            server.SetLatest("test", payload, signatureB64);
            server.Start();

            // ---- 实例目录 + 绑定 ----
            var bootstrap = Path.Combine(root, ".dreamingfish-bootstrap");
            Directory.CreateDirectory(bootstrap);
            File.WriteAllText(Path.Combine(bootstrap, "project-binding.json"), new JsonObject
            {
                ["schemaVersion"] = 1,
                ["projectId"] = "test",
                ["baseUrl"] = server.BaseUrl,
                ["publicKey"] = publicKeyB64,
                ["playerHome"] = "DreamingFishUpdater",
            }.ToJsonString());

            // ---- 第一次更新 ----
            var first = await PackUpdater.UpdateAsync(root, null);
            C("首次更新成功: " + first.Message, first.Ok);
            C("mods/a.jar 落地且内容正确",
                File.Exists(file(root, "mods/a.jar"))
                && File.ReadAllText(file(root, "mods/a.jar")) == "MOD-A-CONTENT");
            C("config/c.json 也落地", File.Exists(file(root, "config/c.json")));

            var install = PackLocalState.For(root, "DreamingFishUpdater").LoadInstallState();
            C("verified-installation.json 写好了（3 个文件、序列 1）",
                install != null && install.Files.Count == 3 && install.Sequence == 1);
            var trust = PackLocalState.For(root, "DreamingFishUpdater").LoadTrustState();
            C("trust-state.json 记了最高序列号", trust != null && trust.HighestSequence == 1);
            var maint = PackLocalState.For(root, "DreamingFishUpdater").LoadMaintenanceState();
            C("INITIAL 文件记进 initializedPaths", maint.InitializedPaths.Contains("config/c.json"));

            // ---- 第二次：应当「已是最新」 ----
            var second = await PackUpdater.UpdateAsync(root, null);
            C("重复检查 → 本地已是最新", second.Ok && second.Message.Contains("最新"), second.Message);

            // ---- 玩家改 smth → 服务器发新版（b 变了）→ 只下变化的那个 ----
            File.WriteAllText(file(root, "mods/a.jar"), "PLAYER-EDITED");
            var modB2 = Encoding.UTF8.GetBytes("MOD-B-V2");
            var shaB2 = Hex(SHA256.HashData(modB2));
            server.AddObject(shaB2, modB2);
            var manifest2 = JsonNode.Parse(manifestJson)!.AsObject();
            manifest2["releaseId"] = "r000002";
            manifest2["sequence"] = 2;
            manifest2["displayVersion"] = "1.1";
            manifest2["files"]![1]!["sha256"] = shaB2;
            manifest2["files"]![1]!["size"] = modB2.Length;
            var payload2 = Encoding.UTF8.GetBytes(manifest2.ToJsonString());
            var signer2 = new Ed25519Signer();
            signer2.Init(true, privateKey);
            signer2.BlockUpdate(payload2, 0, payload2.Length);
            server.SetLatest("test", payload2, Convert.ToBase64String(signer2.GenerateSignature()));

            var third = await PackUpdater.UpdateAsync(root, null);
            C("新版本更新成功: " + third.Message, third.Ok);
            C("b.jar 更新到 v2",
                File.ReadAllText(file(root, "mods/b.jar")) == "MOD-B-V2");
            C("玩家改过的 a.jar 被覆盖（SYNC 未自管，符合梦鱼语义）",
                File.ReadAllText(file(root, "mods/a.jar")) == "MOD-A-CONTENT");
            C("被覆盖的原文件进了 backups/archive",
                Directory.Exists(PackLocalState.For(root, "DreamingFishUpdater").ArchiveDir)
                && Directory.EnumerateFiles(PackLocalState.For(root, "DreamingFishUpdater").ArchiveDir,
                    "a.jar", SearchOption.AllDirectories).Any());

            // ---- 序列号回退必须拒绝 ----
            server.SetLatest("test", payload, signatureB64); // 退回 r000001 / sequence 1
            var rollback = await PackUpdater.UpdateAsync(root, null);
            C("服务端序列号回退 → 拒绝", !rollback.Ok && rollback.Message.Contains("更旧"),
                rollback.Message);

            // ---- 签名被篡改必须拒绝（改一个字节，签名就对不上了） ----
            var tampered = (byte[])payload.Clone();
            tampered[20] = (byte)(tampered[20] == (byte)'a' ? (byte)'b' : (byte)'a');
            server.SetLatest("test", tampered, signatureB64);
            var bad = await PackUpdater.CheckAsync(root);
            C("内容被篡改 → 验签失败", !bad.Ok, bad.Message);
        }
        finally
        {
            server.Stop();
            TryDelete(root);
        }
    }

    // ---------------- 工具 ----------------

    private static string TempDir(string tag)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"amcl-engine-{tag}-{Guid.NewGuid():N}"[..40]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string file(string root, string rel)
        => Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));

    private static void Write(string root, string rel, string content)
    {
        var path = file(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string Sha(string path) => Hex(SHA256.HashData(File.ReadAllBytes(path)));
    private static string ShaOf(string text) => Hex(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* 忽略 */ }
    }

    /// <summary>极简 HTTP 服务端：只回 <c>latest</c> 和 <c>objects</c>，够验端到端。</summary>
    private sealed class FakeServer
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Dictionary<string, byte[]> _objects = new();
        private readonly Dictionary<string, (byte[] Payload, string Signature)> _latest = new();
        private CancellationTokenSource? _cts;
        private Task? _loop;

        public string BaseUrl { get; private set; } = "";

        public void AddObject(string sha, byte[] bytes) => _objects[sha] = bytes;

        public void SetLatest(string projectId, byte[] payload, string signature)
            => _latest[projectId] = (payload, signature);

        public void Start()
        {
            _listener.Start();
            BaseUrl = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
            _cts = new CancellationTokenSource();
            _loop = Task.Run(() => LoopAsync(_cts.Token));
        }

        public void Stop()
        {
            try
            {
                _cts?.Cancel();
                _listener.Stop();
            }
            catch
            {
                // 忽略
            }
        }

        private async Task LoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(ct); }
                catch { return; }

                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        var stream = client.GetStream();
                        var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                        var requestLine = await reader.ReadLineAsync();
                        string? header;
                        while (!string.IsNullOrEmpty(header = await reader.ReadLineAsync())) { }
                        if (requestLine == null) return;

                        var parts = requestLine.Split(' ');
                        var path = parts.Length > 1 ? parts[1] : "/";

                        if (path.StartsWith("/v1/projects/") && path.EndsWith("/latest"))
                        {
                            var id = path.Split('/')[3];
                            if (_latest.TryGetValue(id, out var doc))
                            {
                                await WriteResponseAsync(stream, 200, "application/json", doc.Payload,
                                    extraHeader: ("X-dfs-signature", doc.Signature));
                                return;
                            }
                            await WriteResponseAsync(stream, 404, "text/plain",
                                Encoding.ASCII.GetBytes("not found"));
                            return;
                        }

                        if (path.StartsWith("/v1/objects/sha256/"))
                        {
                            var sha = path["/v1/objects/sha256/".Length..];
                            if (_objects.TryGetValue(sha, out var bytes))
                            {
                                await WriteResponseAsync(stream, 200, "application/octet-stream", bytes);
                                return;
                            }
                            await WriteResponseAsync(stream, 404, "text/plain",
                                Encoding.ASCII.GetBytes("not found"));
                            return;
                        }

                        await WriteResponseAsync(stream, 404, "text/plain",
                            Encoding.ASCII.GetBytes("not found"));
                    }
                }, ct);
            }
        }

        private static async Task WriteResponseAsync(Stream stream, int status, string contentType,
            byte[] body, (string Name, string Value)? extraHeader = null)
        {
            var head = new StringBuilder();
            head.Append($"HTTP/1.1 {status} {(status == 200 ? "OK" : "Not Found")}\r\n");
            head.Append($"Content-Type: {contentType}\r\n");
            head.Append($"Content-Length: {body.Length}\r\n");
            if (extraHeader is { } h) head.Append($"{h.Name}: {h.Value}\r\n");
            head.Append("Connection: close\r\n\r\n");
            var headBytes = Encoding.ASCII.GetBytes(head.ToString());
            await stream.WriteAsync(headBytes);
            await stream.WriteAsync(body);
            await stream.FlushAsync();
        }
    }
}
