using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using AMCL.Core;
using AMCL.Core.Auth;
using AMCL.Core.ModLoaders;
using AMCL.Core.Mods;
using AMCL.Helpers;

// AMCL Core 冒烟测试：不依赖 UI 与网络（网络项失败记 SKIP 不算 FAIL）。
// 运行：dotnet run --project tests/AMCL.Core.Smoke

var failed = 0;
var skipped = 0;

void Check(string name, bool ok, string? detail = null)
{
    if (ok)
    {
        Console.WriteLine($"[PASS] {name}{(detail != null ? $"  ({detail})" : "")}");
    }
    else
    {
        failed++;
        Console.WriteLine($"[FAIL] {name}{(detail != null ? $"  ({detail})" : "")}");
    }
}

void Skip(string name, string reason)
{
    skipped++;
    Console.WriteLine($"[SKIP] {name}  ({reason})");
}

// ---------- 0b. 调试入口：dotnet run --project tests/AMCL.Core.Smoke -- msdevicecode ----------
// 正版登录没法在无人值守下走完（要真人去网页输码），但「设备码申请 + 解析」这一段是纯网络，
// 能验：client id 是否被 service 接受、字段是否按预期返回。拿不到 user_code 就说明整条流程起点就废了。
if (args.Length >= 1 && args[0].Equals("msdevicecode", StringComparison.OrdinalIgnoreCase))
{
    try
    {
        var code = await MicrosoftAuth.RequestDeviceCodeAsync();
        Console.WriteLine($"[OK] user_code={code.UserCode}");
        Console.WriteLine($"     verification_uri={code.VerificationUri}");
        Console.WriteLine($"     interval={code.Interval}s expires_in={code.ExpiresIn}s");
        Console.WriteLine("     下一步：浏览器打开上面的地址、输入 user_code 登录，即可走完 XBL → MC 档案。");
    }
    catch (Exception ex)
    {
        Console.WriteLine("[FAIL] 设备码申请失败：" + ex.Message);
        Environment.ExitCode = 1;
    }
    return 0;
}

// ---------- 0c. 调试入口：dotnet run --project tests/AMCL.Core.Smoke -- loaders <加载器id> [mc版本] ----------
// UI 里「无法连接」只有一句弹窗，分不清是 DNS、TLS 还是解析问题。
// 这条走的是和 UI 完全相同的 LoaderCatalog 链路，异常和耗时原样打出来。
if (args.Length >= 2 && args[0].Equals("loaders", StringComparison.OrdinalIgnoreCase))
{
    var id = args[1];
    var mc = args.Length >= 3 ? args[2] : "1.20.1";
    var sw = System.Diagnostics.Stopwatch.StartNew();
    try
    {
        var list = await LoaderCatalog.ListAsync(id, mc, default);
        Console.WriteLine($"[OK] {id} {mc} -> {list.Count} 个版本  ({sw.ElapsedMilliseconds} ms)");
        foreach (var v in list.Take(10))
            Console.WriteLine($"     {v.Version,-16} {v.McRangeText,-20} {v.Note}  {v.DownloadUrl}");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[FAIL] {id} {mc}  ({sw.ElapsedMilliseconds} ms)  {ex.GetType().Name}: {ex.Message}");
        for (var inner = ex.InnerException; inner != null; inner = inner.InnerException)
            Console.WriteLine($"   INNER {inner.GetType().Name}: {inner.Message}");
        Environment.ExitCode = 1;
    }
    return 0;
}

// ---------- 0. 调试入口：dotnet run --project tests/AMCL.Core.Smoke -- modupdate <mods目录> [loader] [key] ----------
// 「联网查图标 / 查更新」在 UI 里只有一行状态，出问题看不出是哪一步。
// 这条走和实例详情页完全相同的 ModUpdateService 链路，逐条打印匹配结果。
if (args.Length >= 2 && args[0].Equals("modupdate", StringComparison.OrdinalIgnoreCase))
{
    var dir = args[1];
    var loader = args.Length >= 3 ? args[2] : "neoforge";
    // 第 4 个参数：auto（默认，Modrinth 优先+CF 补）/ modrinth / cf；
    // 第 5 个才是可选 API Key（根本不填也能跑，CF 走公开镜像）
    var station = args.Length >= 4 ? args[3].ToLowerInvariant() : "auto";
    var key = args.Length >= 5 ? args[4] : "";
    var jars = Directory.Exists(dir)
        ? Directory.EnumerateFiles(dir)
            .Where(p => p.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
                        || p.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
            .Select(p => (p, Path.GetFileNameWithoutExtension(p).Replace(".disabled", "")))
            .ToList()
        : new List<(string, string)>();
    Console.WriteLine($"[dir] {dir} -> {jars.Count} 个 jar  loader={loader}");
    var sw = System.Diagnostics.Stopwatch.StartNew();
    try
    {
        var progress = new Progress<string>(s => Console.WriteLine("  .. " + s));
        var list = station switch
        {
            "cf" or "curseforge" => await ModUpdateService.CheckCurseForgeAsync(key, jars, loader, null, progress),
            "modrinth" or "mr" => await ModUpdateService.CheckModrinthAsync(jars, loader, progress),
            _ => await ModUpdateService.CheckAutoAsync(key, jars, loader, null, progress),
        };
        Console.WriteLine($"[OK] {list.Count} 条结果 ({sw.ElapsedMilliseconds} ms)");
        foreach (var i in list)
            Console.WriteLine($"     {(i.Matched ? "MATCH" : "  -  ")} {i.LocalFileName,-46} " +
                              $"{i.StateText,-40} icon={(i.IconUrl == null ? "无" : "有")} " +
                              $"{(i.CanUpdate ? "UP→" + i.LatestFileName : "")}");
        Console.WriteLine($"[stat] 匹配 {list.Count(i => i.Matched)} / 有图标 {list.Count(i => i.IconUrl != null)} / 可升级 {list.Count(i => i.CanUpdate)}");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[FAIL] {ex.GetType().Name}: {ex.Message}");
        for (var inner = ex.InnerException; inner != null; inner = inner.InnerException)
            Console.WriteLine($"   INNER {inner.GetType().Name}: {inner.Message}");
        Environment.ExitCode = 1;
    }
    return 0;
}

// ---------- 0. 调试入口：dotnet run --project tests/AMCL.Core.Smoke -- msearch <关键词> ----------
// 名字兜底搜索单独探一次（管道里失败会被 try/catch 吞掉，只剩一句「没找到」）。
if (args.Length >= 2 && args[0].Equals("msearch", StringComparison.OrdinalIgnoreCase))
{
    var q = args[1];
    Console.WriteLine($"[guess] {ModUpdateService.GuessQueryName(q + ".jar")}");
    var url = "https://api.modrinth.com/v2/search?query=" + Uri.EscapeDataString(q)
              + "&facets=" + Uri.EscapeDataString("[[\"project_type:mod\"]]") + "&limit=5";
    Console.WriteLine($"[url] {url}");
    try
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var resp = await Net.Client.GetAsync(url, cts.Token);
        var text = await resp.Content.ReadAsStringAsync(cts.Token);
        Console.WriteLine($"[http] {(int)resp.StatusCode}");
        if (JsonNode.Parse(text) is JsonObject root)
        {
            Console.WriteLine($"[total] {root.Long("total_hits")}");
            foreach (var h in root.Arr("hits"))
            {
                var title = h.Str("title") ?? "";
                Console.WriteLine($"   {title,-40} match={ModUpdateService.NameMatches(q, title)} " +
                                  $"icon={(h.Str("icon_url") == null ? "无" : "有")}");
            }
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[FAIL] {ex.GetType().Name}: {ex.Message}");
    }
    return 0;
}

// ---------- 0. 调试入口：dotnet run --project tests/AMCL.Core.Smoke -- nbt <文件路径> ----------
// 直接喂一个 .dat 给 Nbt 读取器，看根里有哪些键、servers 列表有几条——
// 「服务器列表空空」这类问题用它当场定位（文件在、解析挂、还是键名不对）。
if (args.Length >= 2 && args[0].Equals("nbt", StringComparison.OrdinalIgnoreCase))
{
    var path = args[1];
    Console.WriteLine($"[file] {path} exists={File.Exists(path)} size={(File.Exists(path) ? new FileInfo(path).Length : 0)}");
    var root = Nbt.TryReadFile(path);
    if (root == null)
    {
        Console.WriteLine("[FAIL] Nbt.TryReadFile 返回 null（解析失败）");
        return 0;
    }
    Console.WriteLine($"[ok] 根键：{string.Join(", ", root.Keys)}");
    // 顺手验证 level.dat 的 Data.LevelName（存档列表的标题来源）
    if (root.TryGetValue("Data", out var dataObj) && dataObj is Dictionary<string, object?> dataMap
        && dataMap.TryGetValue("LevelName", out var levelNameObj))
        Console.WriteLine($"[LevelName] {levelNameObj}");
    if (root.TryGetValue("servers", out var sv) && sv is List<object> list)
    {
        Console.WriteLine($"[servers] {list.Count} 条");
        foreach (var item in list)
        {
            if (item is Dictionary<string, object?> d)
                Console.WriteLine($"   name={d.GetValueOrDefault("name")} ip={d.GetValueOrDefault("ip")} " +
                                  $"keys={string.Join(",", d.Keys.Take(8))}");
        }
    }
    else
    {
        Console.WriteLine($"[warn] 没有 servers 列表（实际类型：{root.GetValueOrDefault("servers")?.GetType().Name ?? "null"}）");
    }
    return 0;
}

// ---------- 0. 调试入口：dotnet run --project tests/AMCL.Core.Smoke -- modmeta <mods目录> ----------
// 看「jar 自带的元数据能读到什么」：modId / logoFile / 图标条目是否存在。
// 这条直接决定模组列表能不能离线出图标、联网能不能搜准。
if (args.Length >= 2 && args[0].Equals("modmeta", StringComparison.OrdinalIgnoreCase))
{
    var dir = args[1];
    // 第 3 个参数：可以显式指定类型（mod / rp / shader），不写就按目录名猜
    var kindText = args.Length >= 3 ? args[2].ToLowerInvariant()
        : dir.Replace('\\', '/').Contains("resourcepacks", StringComparison.OrdinalIgnoreCase) ? "rp"
        : dir.Replace('\\', '/').Contains("shaderpacks", StringComparison.OrdinalIgnoreCase) ? "shader"
        : "mod";
    var kind = kindText switch
    {
        "rp" or "resourcepack" => ContentKind.ResourcePack,
        "shader" or "shaderpack" => ContentKind.ShaderPack,
        _ => ContentKind.Mod,
    };
    var entries = Directory.Exists(dir)
        ? ModScanner.Scan(dir, kind)
        : new List<ModEntry>();
    Console.WriteLine($"[dir] {dir} -> {entries.Count} 个 {kind}");
    var withId = 0;
    var withLogo = 0;
    var logoMissing = 0;
    foreach (var e in entries)
    {
        var ok = e.LogoEntry == null ? "  -  " : "LOGO ";
        if (e.ModId != null) withId++;
        if (e.LogoEntry != null) withLogo++;
        // 条目名写对了但 jar 里没有这张图，也算白搭
        var exists = true;
        if (e.LogoEntry != null)
        {
            try
            {
                using var zip = System.IO.Compression.ZipFile.OpenRead(e.FilePath);
                exists = zip.GetEntry(e.LogoEntry) != null;
            }
            catch { exists = false; }
            if (!exists) logoMissing++;
        }
        Console.WriteLine($"  {ok}{(exists ? "y" : "n")} id={e.ModId ?? "(无)",-28} " +
                          $"logo={e.LogoEntry ?? "(无)",-34} {Path.GetFileName(e.FilePath)}");
    }
    Console.WriteLine($"[stat] {entries.Count} 个：有 modId {withId}，有 logoFile {withLogo}，logoFile 指向不存在的图 {logoMissing}");
    return 0;
}

// ---------- 0. 调试入口：dotnet run --project tests/AMCL.Core.Smoke -- launch <实例名> ----------
// 存在的意义：启动失败的现场只有 UI 里一句弹窗，GUI 又没法在沙箱里点。
// 这条路径走的是和 UI 完全相同的 Core 链路（LaunchHelper），异常原样打出来。
if (args.Length >= 2 && args[0].Equals("launch", StringComparison.OrdinalIgnoreCase))
{
    var services = new CoreServices(GameRoot.Resolve());
    Console.WriteLine($"游戏根: {services.BaseDir}");
    Console.WriteLine($"账号: {services.Auth.Current?.Name ?? "(未登录)"} " +
                      $"type={services.Auth.Current?.LoginType.ToString() ?? "-"}");
    var want = args[1];
    var allInst = InstanceStore.Load(services.BaseDir).Where(i => i.Kind == InstanceKind.Java).ToList();
    var target = allInst.FirstOrDefault(i => string.Equals(i.Name, want, StringComparison.OrdinalIgnoreCase));
    if (target == null)
    {
        Console.WriteLine($"找不到实例「{want}」，可选：");
        foreach (var i in allInst) Console.WriteLine("  " + i.Name);
        return 2;
    }
    Console.WriteLine($"实例: {target.Name} version={target.VersionId} " +
                      $"gameDir={target.GameDir ?? "(默认)"} java={target.JavaPath ?? "(自动)"}");
    try
    {
        var r = await LaunchHelper.LaunchAsync(services, target,
            new Progress<LaunchProgressInfo>(p =>
                Console.WriteLine($"  [{p.Stage}] {p.Detail} {(p.Percent is { } pc ? pc.ToString("0%") : "")}")));
        Console.WriteLine($"OK pid={r.Process.Id} gameDir={r.GameDir}");
        Console.WriteLine("命令行: " + string.Join(" ", r.Command.Take(3)) + " …");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"FAIL {ex.GetType().Name}: {ex.Message}");
        Console.WriteLine(ex.StackTrace);
        for (var inner = ex.InnerException; inner != null; inner = inner.InnerException)
            Console.WriteLine($"INNER {inner.GetType().Name}: {inner.Message}");
    }
    return 0;
}

// ---------- 1. 离线 UUID：对照 MC 服务端日志中 Mulq_ESt 的真实 UUID ----------
var uuid = AuthManager.OfflineUuid("Mulq_ESt");
Check("离线UUID v3 字节级对照",
    uuid == "3db39c8f-db5b-3008-b332-24b840090091",
    $"Mulq_ESt -> {uuid}");

// ---------- 2. MirrorManager.toMirror 纯改写 ----------
Check("toMirror launchermeta",
    MirrorManager.ToMirror("https://launchermeta.mojang.com/mc/game/version_manifest.json")
    == "https://bmclapi2.bangbang93.com/mc/game/version_manifest.json");
Check("toMirror piston-meta",
    MirrorManager.ToMirror("https://piston-meta.mojang.com/mc/game/version_manifest.json")
    == "https://bmclapi2.bangbang93.com/mc/game/version_manifest.json");
Check("toMirror libraries maven",
    MirrorManager.ToMirror("https://libraries.minecraft.net/com/mojang/x.jar")
    == "https://bmclapi2.bangbang93.com/maven/com/mojang/x.jar");
Check("toMirror assets",
    MirrorManager.ToMirror("https://resources.download.minecraft.net/ab/cdef")
    == "https://bmclapi2.bangbang93.com/assets/ab/cdef");
Check("toMirror 非官方原样返回",
    MirrorManager.ToMirror("https://example.com/x") == "https://example.com/x");
Check("toMirror null 安全",
    MirrorManager.ToMirror(null) == null);

// ---------- 3. MirrorManager.pick 分支 ----------
Check("pick 非官方地址透传",
    MirrorManager.Pick("https://example.com/x") == "https://example.com/x");

// ---------- 4. JavaDetector.ParseMajor ----------
Check("ParseMajor 1.8.0_301 -> 8",
    JavaDetector.ParseMajor("java version \"1.8.0_301\"\nJava(TM) SE Runtime") == 8);
Check("ParseMajor 17.0.2 -> 17",
    JavaDetector.ParseMajor("openjdk version \"17.0.2\" 2022-01-18") == 17);
Check("ParseMajor 21 -> 21",
    JavaDetector.ParseMajor("openjdk version \"21\" 2023-09-19") == 21);
Check("ParseMajor 无引号 -> 0",
    JavaDetector.ParseMajor("garbage") == 0);
Check("RequiredMajor 缺省按 8",
    JavaDetector.RequiredMajor(null) == 8);
Check("RequiredMajor 读 JSON",
    JavaDetector.RequiredMajor(JsonNode.Parse("{\"javaVersion\":{\"majorVersion\":21}}") as JsonObject) == 21);

// ---------- 5. InstanceStore / SettingsStore roundtrip ----------
var tmp = Path.Combine(Path.GetTempPath(), "amcl-smoke-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tmp);
var instances = new List<GameInstance> { new() { Name = "测试实例", VersionId = "1.21.1", MemoryMb = 2048 } };
InstanceStore.Save(tmp, instances);
var loaded = InstanceStore.Load(tmp);
Check("InstanceStore roundtrip",
    loaded.Count == 1 && loaded[0].VersionId == "1.21.1" && loaded[0].Name == "测试实例");

var settings = SettingsStore.Load(tmp);
settings.DefaultMemoryMb = 4096;
SettingsStore.Save(tmp, settings);
Check("SettingsStore roundtrip", SettingsStore.Load(tmp).DefaultMemoryMb == 4096);

// ---------- 6. JsonExtensions 容错 ----------
var jo = JsonNode.Parse("{\"a\":{\"b\":\"c\"},\"n\":123,\"x\":\"y\"}") as JsonObject;
Check("StrAt 点分路径", jo!.StrAt("a.b") == "c");
Check("Long 数字", jo!.Long("n") == 123);
Check("Long 缺失给默认", jo!.Long("missing", -1) == -1);
Check("Str 缺失返回 null", jo!.Str("missing") == null);
Check("At 深层缺失 null", jo!.At("no.such.path") == null);
Check("Arr 缺失空数组", jo!.Arr("nope").Count == 0);

// ---------- 7. AuthManager 持久化 roundtrip ----------
var auth = new AuthManager(tmp);
var acc = auth.LoginOffline("测试玩家");
Check("LoginOffline 生成 UUID", acc.Uuid.Length == 36 && acc.Offline);
var auth2 = new AuthManager(tmp);
auth2.Load();
Check("AuthManager roundtrip",
    auth2.Current?.Name == "测试玩家" && auth2.Current?.Uuid == acc.Uuid);

// ---------- 7.5 多账号 / 迁移 / Yggdrasil 账号建档 / 皮肤 URL ----------

// NormalizeRoot：ALI 域名补全 + 完整地址原样 + 空值兜底
Check("NormalizeRoot 域名补全",
    YggdrasilClient.NormalizeRoot("littleskin.cn") == YggdrasilClient.LittleSkinRoot);
Check("NormalizeRoot 完整地址原样",
    YggdrasilClient.NormalizeRoot("https://littleskin.cn/api/yggdrasil") == YggdrasilClient.LittleSkinRoot);
Check("NormalizeRoot 自定义路径保留",
    YggdrasilClient.NormalizeRoot("https://myskin.example.com/yggdrasil")
    == "https://myskin.example.com/yggdrasil");
Check("NormalizeRoot 空值兜底",
    YggdrasilClient.NormalizeRoot("") == YggdrasilClient.LittleSkinRoot);
Check("NormalizeRoot 尾斜杠",
    YggdrasilClient.NormalizeRoot("littleskin.cn/") == YggdrasilClient.LittleSkinRoot);

// 多账号：登录两个 → 切换 → 持久化 → 移除回退
var tmp3 = Path.Combine(Path.GetTempPath(), "amcl-smoke-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tmp3);
var auth3 = new AuthManager(tmp3);
var a1 = auth3.LoginOffline("玩家甲");
var a2 = auth3.LoginOffline("玩家乙");
Check("多账号列表", auth3.Accounts.Count == 2);
Check("当前=最后登录", auth3.Current?.Id == a2.Id);
auth3.Switch(a1.Id);
Check("Switch 生效", auth3.Current?.Id == a1.Id);
var auth4 = new AuthManager(tmp3);
auth4.Load();
Check("多账号持久化",
    auth4.Accounts.Count == 2 && auth4.Current?.Name == "玩家甲");
auth4.Remove(a1.Id);
Check("Remove 后回退首个",
    auth4.Current?.Name == "玩家乙" && auth4.Accounts.Count == 1);

// 旧版 auth.json 迁移
var tmpLegacy = Path.Combine(Path.GetTempPath(), "amcl-smoke-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tmpLegacy);
File.WriteAllText(Path.Combine(tmpLegacy, "auth.json"),
    """{"name":"老账号","uuid":"3db39c8f-db5b-3008-b332-24b840090091","offline":true}""");
var authLegacy = new AuthManager(tmpLegacy);
authLegacy.Load();
Check("旧 auth.json 迁移",
    authLegacy.Current?.Name == "老账号" && authLegacy.Accounts.Count == 1
    && authLegacy.Current?.LoginType == LoginType.Offline
    && File.Exists(Path.Combine(tmpLegacy, "accounts.json")));

// Yggdrasil 账号建档（无网络，直接喂会话）+ 同角色刷新不重复建档
var session = new YggdrasilSession { AccessToken = "tok-1", ClientToken = "ct-1" };
var profile = new YggdrasilProfile
{
    Id = "069a79f4-44e9-4726-a5be-fca90e38aaf5",
    Name = "皮肤角色",
};
var accYg = auth4.LoginYggdrasil(session, profile, YggdrasilClient.LittleSkinRoot, "a@b.c");
Check("Yggdrasil 账号建档",
    accYg.LoginType == LoginType.Yggdrasil && accYg.AccessToken == "tok-1" && !accYg.Offline);
var accYg2 = auth4.LoginYggdrasil(
    new YggdrasilSession { AccessToken = "tok-2", ClientToken = "ct-1" },
    profile, YggdrasilClient.LittleSkinRoot, "a@b.c");
Check("Yggdrasil 同角色更新令牌不重复建档",
    auth4.Accounts.Count == 2 && auth4.Current?.AccessToken == "tok-2");

// 皮肤 URL 解析（textures 属性 base64 JSON）
var texturesJson = """{"textures":{"SKIN":{"url":"https://littleskin.cn/textures/abc123"}}}""";
profile.Properties = new List<YggdrasilProperty>
{
    new() { Name = "textures", Value = Convert.ToBase64String(Encoding.UTF8.GetBytes(texturesJson)) },
};
Check("ExtractSkinUrl 解析",
    YggdrasilClient.ExtractSkinUrl(profile) == "https://littleskin.cn/textures/abc123");
profile.Properties = new List<YggdrasilProperty> { new() { Name = "textures", Value = "!!not-base64!!" } };
Check("ExtractSkinUrl 损坏容错", YggdrasilClient.ExtractSkinUrl(profile) == null);

// 令牌临期判定
Check("TokenExpired 临期判定",
    (accYg2 with { ExpiresAt = 1 }).TokenExpired
    && !(accYg2 with { ExpiresAt = 0 }).TokenExpired
    && !(acc with { ExpiresAt = 1, LoginType = LoginType.Offline }).TokenExpired);

Directory.Delete(tmp3, true);
Directory.Delete(tmpLegacy, true);

Directory.Delete(tmp, true);

// ---------- 8. 网络相关（失败记 SKIP：沙箱代理不稳定，不算代码问题） ----------
try
{
    var mirrorAlive = MirrorManager.IsAlive();
    var picked = MirrorManager.Pick("https://launchermeta.mojang.com/mc/game/version_manifest.json");
    var expect = mirrorAlive
        ? "https://bmclapi2.bangbang93.com/mc/game/version_manifest.json"
        : "https://launchermeta.mojang.com/mc/game/version_manifest.json";
    Check("pick 与探测状态一致", picked == expect, $"mirrorAlive={mirrorAlive}");

    var versions = new VersionManager(tmp).FetchVersionManifest();
    Check("版本清单实拉", versions.Count > 100, $"{versions.Count} 个版本");
}
catch (Exception ex)
{
    Skip("网络项", ex.Message);
}

// ---------- 9. PCL2 ModLaunch 移植：Java 启动参数装配（2026-10-24） ----------
var tmpPcl = Path.Combine(Path.GetTempPath(), "amcl-smoke-pcl-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tmpPcl);
static JsonObject? Jp(string json) => JsonNode.Parse(json) as JsonObject;

var yggAcc = new Account("TestYgg", "069a79f444e94726a5befca90e38aaf5", false)
{
    LoginType = LoginType.Yggdrasil,
    AccessToken = "fake-token",
    YggdrasilRoot = "https://littleskin.cn/api/yggdrasil",
    SkinUrl = "https://littleskin.cn/textures/fake",
};
var detail201 = Jp("""
{"id":"1.20.1","mainClass":"net.minecraft.client.main.Main","releaseTime":"2023-06-12T12:34:36+00:00",
 "arguments":{"game":[
   {"rules":[{"action":"allow","features":{"is_demo_user":true}}],"value":"--demo"},
   {"rules":[{"action":"allow","features":{"has_quick_plays_support":true}}],"value":["--quickPlayPath","${quickPlayPath}"]},
   "--username","${auth_player_name}","--uuid","${auth_uuid}",
   "--accessToken","${auth_access_token}","--userType","${user_type}" ]}}
""")!;
var detail112 = Jp("""
{"id":"1.12.2","minecraftArguments":"--username ${auth_player_name} --uuid ${auth_uuid} --userProperties ${user_properties}","releaseTime":"2017-09-18T00:00:00+00:00"}
""")!;
var offlineAcc = new Account("Steve", "069a79f444e94726a5befca90e38aaf5", true);

// 游戏参数：rules 结构 + token 替换
var gArgs = GameLauncher.BuildGameArgs(detail201, "1.20.1", yggAcc, tmpPcl, tmpPcl, tmpPcl, "CP_TOKEN");
Check("rules: features 参数被排除（--demo）", !gArgs.Contains("--demo"));
Check("rules: features 参数被排除（--quickPlayPath，防字面量泄进游戏参数）",
    !gArgs.Any(a => a.Contains("quickPlay", StringComparison.OrdinalIgnoreCase)));
Check("token: auth_player_name/uuid/accessToken/user_type",
    gArgs.Contains("TestYgg") && gArgs.Contains("069a79f444e94726a5befca90e38aaf5")
    && gArgs.Contains("fake-token") && gArgs.Contains("mojang"));
var legacyArgs = GameLauncher.BuildGameArgs(detail112, "1.12.2", offlineAcc, tmpPcl, tmpPcl, tmpPcl, "CP_TOKEN");
Check("旧版 minecraftArguments token 替换（离线 userProperties={}）",
    legacyArgs.Contains("Steve") && legacyArgs.Contains("{}"));

// JVM 参数：Java 25 / 21 / 17 / 8 / 7 五档
var encName = GameLauncher.ConsoleEncodingName();
var j25 = GameLauncher.BuildJvmArgs(25, 2048, false, "CP", "NATIVES");
Check("JVM25: ZGC + 无 ZGenerational（23+ 默认分代）",
    j25.Contains("-XX:+UseZGC") && !j25.Contains("-XX:+ZGenerational"));
Check("JVM25: CompactObjectHeaders（24+）+ COMPAT（18+）+ stdout.encoding（19+）",
    j25.Contains("-XX:+UseCompactObjectHeaders") && j25.Contains("-Dfile.encoding=COMPAT")
    && j25.Contains("-Dstdout.encoding=" + encName) && !j25.Any(a => a.StartsWith("-Dsun.stdout.encoding")));
var j21 = GameLauncher.BuildJvmArgs(21, 4096, false, "CP", "NATIVES");
Check("JVM21: ZGC + 显式 ZGenerational（21/22 需要）",
    j21.Contains("-XX:+UseZGC") && j21.Contains("-XX:+ZGenerational"));
var j17 = GameLauncher.BuildJvmArgs(17, 4096, false, "CP", "NATIVES");
Check("JVM17: 非分代 ZGC + sun.stdout.encoding + 无 COMPAT",
    j17.Contains("-XX:+UseZGC") && !j17.Contains("-XX:+ZGenerational")
    && j17.Contains("-Dsun.stdout.encoding=" + encName) && !j17.Any(a => a.StartsWith("-Dfile.encoding")));
var j8 = GameLauncher.BuildJvmArgs(8, 1024, false, "CP", "NATIVES");
Check("JVM8: G1GC + 无 MaxPermSize（PermGen 已移除）",
    j8.Contains("-XX:+UseG1GC") && !j8.Contains("-XX:MaxPermSize=512m"));
var j7 = GameLauncher.BuildJvmArgs(7, 1024, false, "CP", "NATIVES");
Check("JVM7: G1GC + MaxPermSize=512m（PCL 同款，仅 ≤7）",
    j7.Contains("-XX:+UseG1GC") && j7.Contains("-XX:MaxPermSize=512m")
    && j7.Contains("-XX:G1NewSizePercent=20") && j7.Contains("-XX:G1HeapRegionSize=32M"));
Check("JVM 通用: Log4j 防御 + -Xmx + 新版无 HeapDumpPath",
    j25.Contains("-Dlog4j2.formatMsgNoLookups=true") && j25.Contains("-Xmx2048M")
    && !j25.Any(a => a.Contains("HeapDumpPath")));
Check("JVM 旧版 MC: MojangTricks HeapDumpPath",
    GameLauncher.BuildJvmArgs(17, 2048, true, "CP", "NATIVES").Any(a => a.Contains("HeapDumpPath")));

// 自动进服（QuickPlay 分界）
Check("QuickPlay: 1.20.1 → 是；1.12.2 → 否",
    GameLauncher.SupportsQuickPlay(detail201) && !GameLauncher.SupportsQuickPlay(detail112));
Check("QuickPlay: 无 releaseTime 按版本号兜底（1.19.3 否 / 1.19.4 / 1.20 是）",
    !GameLauncher.SupportsQuickPlay(Jp("""{"id":"1.19.3"}""")!)
    && GameLauncher.SupportsQuickPlay(Jp("""{"id":"1.19.4"}""")!)
    && GameLauncher.SupportsQuickPlay(Jp("""{"id":"1.20"}""")!));
var jn = new List<string>();
GameLauncher.AddAutoJoinServer(jn, detail201, "mc.example.com:25555");
Check("自动进服: 新版 → --quickPlayMultiplayer 带端口",
    jn is ["--quickPlayMultiplayer", "mc.example.com:25555"]);
var jo2 = new List<string>();
GameLauncher.AddAutoJoinServer(jo2, detail112, "1.2.3.4");
Check("自动进服: 旧版无端口 → 默认 25565", jo2 is ["--server", "1.2.3.4", "--port", "25565"]);
var jo3 = new List<string>();
GameLauncher.AddAutoJoinServer(jo3, detail112, "http://mc.example.com:1234/");
Check("自动进服: 剥离 http:// 与结尾斜杠", jo3 is ["--server", "mc.example.com", "--port", "1234"]);
var je = new List<string>();
GameLauncher.AddAutoJoinServer(je, detail201, "  ");
Check("自动进服: 空地址不加参数", je.Count == 0);

// 自定义参数切分 + 去重
Check("SplitArgs 切分去空 + 引号整体",
    GameLauncher.SplitArgs(" -Xmx4G  -Dfoo=bar ") is ["-Xmx4G", "-Dfoo=bar"]
    && GameLauncher.SplitArgs("\"-Da=b c\" -Xmx2G") is ["-Da=b c", "-Xmx2G"]);
var dd = new List<string>
{
    "-Xmx2048M", "-Dlog4j2.formatMsgNoLookups=true", "-Xmx4096M", "-cp", "CP_PATH",
    "-Dlog4j2.formatMsgNoLookups=true",
};
GameLauncher.DeduplicateFlags(dd);
Check("DeduplicateFlags: 同名保留最后一次（自定义 -Xmx 覆盖内置，-X 族按 flag 名归键）",
    dd is ["-Xmx4096M", "-cp", "CP_PATH", "-Dlog4j2.formatMsgNoLookups=true"]);

// 离线默认皮肤选择（PCL McSkinSex XOR）+ 内嵌资源
Check("McSkinSex: 全 1 → Steve；末位 2 → Alex；末位 b → Alex；非法 UUID 兜底 Steve",
    DefaultSkins.ModelFor("11111111-1111-1111-1111-111111111111") == "Steve"
    && DefaultSkins.ModelFor("11111111-1111-1111-1111-111111111112") == "Alex"
    && DefaultSkins.ModelFor("00000000-0000-0000-0000-00000000000b") == "Alex"
    && DefaultSkins.ModelFor("bad-uuid") == "Steve");
Check("Steve/Alex PNG 内嵌资源可读",
    DefaultSkins.SkinBytes("11111111-1111-1111-1111-111111111111") is { Length: > 1000 }
    && DefaultSkins.SkinBytes("11111111-1111-1111-1111-111111111112") is { Length: > 1000 });

// authlib-injector 释放（释放 + 复用不覆盖）
var jar1 = AuthlibInjector.Ensure(tmpPcl);
Check("authlib-injector.jar 释放 + 复用",
    jar1 != null && new FileInfo(jar1).Length > 100000 && AuthlibInjector.Ensure(tmpPcl) == jar1);

// Settings 新字段往返
var pclSettings = new AppSettings { ServerAddress = " mc.test:25565 ", CustomJvmArgs = "-Xmx4G" };
SettingsStore.Save(tmpPcl, pclSettings);
var pclLoaded = SettingsStore.Load(tmpPcl);
Check("settings.json 往返（ServerAddress/CustomJvmArgs）",
    pclLoaded.ServerAddress == " mc.test:25565 " && pclLoaded.CustomJvmArgs == "-Xmx4G");

Directory.Delete(tmpPcl, true);

// ========== 模组加载器（Core/ModLoaders，纯逻辑部分） ==========
Console.WriteLine();
Console.WriteLine("== 10. 版本语义化排序 ==");
Check("1.20.1 > 1.9.4（修字符串序 bug）", VersionCompare.Compare("1.20.1", "1.9.4") > 0);
Check("1.20 < 1.20.1", VersionCompare.Compare("1.20", "1.20.1") < 0);
Check("1.20.1 == 1.20.1", VersionCompare.Compare("1.20.1", "1.20.1") == 0);
Check("1.21.4 > 1.21.1 > 1.21", VersionCompare.Compare("1.21.4", "1.21.1") > 0 && VersionCompare.Compare("1.21.1", "1.21") > 0);
Check("1.20.1-rc1 < 1.20.1（预发布更低）", VersionCompare.Compare("1.20.1-rc1", "1.20.1") < 0);
Check("0.24.0 > 0.20.0-beta.9", VersionCompare.Compare("0.24.0", "0.20.0-beta.9") > 0);

Console.WriteLine();
Console.WriteLine("== 11. 加载器枚举与版本解析 ==");
Check("ModLoaderKinds 往返",
    ModLoaderKinds.Parse("fabric") == ModLoaderKind.Fabric
    && ModLoaderKinds.Parse("quilt") == ModLoaderKind.Quilt
    && ModLoaderKinds.Parse("neoforge") == ModLoaderKind.NeoForge
    && ModLoaderKinds.Parse("forge") == ModLoaderKind.Forge
    && ModLoaderKinds.Parse(null) == ModLoaderKind.Vanilla
    && ModLoaderKinds.Parse("garbage") == ModLoaderKind.Vanilla
    && ModLoaderKind.Fabric.Id() == "fabric"
    && ModLoaderKind.NeoForge.Display() == "NeoForge");

var promosJson = """{"promos":{"1.20.1-recommended":"47.4.28","1.20.1-latest":"47.4.28","1.7.10-latest":"10.13.4.1614-1.7.10"}}""";
Check("Forge 版本解析：recommended 优先 + MC 前缀拼接",
    ForgeClient.ResolveForgeVersion(promosJson, "1.20.1") == "1.20.1-47.4.28");
Check("Forge 旧版串自带 MC 后缀时原样用",
    ForgeClient.ResolveForgeVersion(promosJson, "1.7.10") == "10.13.4.1614-1.7.10");
try
{
    ForgeClient.ResolveForgeVersion(promosJson, "1.19.9");
    Check("Forge 未收录版本抛错", false);
}
catch (IOException) { Check("Forge 未收录版本抛错", true); }

Check("NeoForge 前缀推导（1.21.4→21.4. / 1.21→21.0.）",
    ForgeClient.NeoForgePrefix("1.21.4") == "21.4." && ForgeClient.NeoForgePrefix("1.21") == "21.0.");
var nfMeta = """{"versioning":{"latest":"21.4.10","versions":["20.2.30","21.0.5","21.4.10","21.4.9","21.3.5"]}}""";
Check("NeoForge 取该 MC 版本最高版",
    ForgeClient.ResolveNeoForgeVersion(nfMeta, "1.21.4") == "21.4.10"
    && ForgeClient.ResolveNeoForgeVersion(nfMeta, "1.20.2") == "20.2.30");
Check("Forge/NeoForge installer URL 拼接",
    ForgeClient.ForgeInstallerUrl("1.20.1-47.4.28")
        == "https://maven.minecraftforge.net/net/minecraftforge/forge/1.20.1-47.4.28/forge-1.20.1-47.4.28-installer.jar"
    && ForgeClient.NeoForgeInstallerUrl("21.4.10")
        == "https://maven.neoforged.net/releases/net/neoforged/neoforge/21.4.10/neoforge-21.4.10-installer.jar");

Console.WriteLine();
Console.WriteLine("== 12. Fabric/Quilt profile 合并 + maven 规范化 ==");
// Fabric 风格列表：带 loader.stable；预览版不参与
var fabricList = JsonNode.Parse("""
[
  {"loader":{"version":"0.15.7","stable":true}},
  {"loader":{"version":"0.15.8","stable":false}},
  {"loader":{"version":"0.14.9","stable":true}}
]
""") as JsonArray;
Check("Fabric 取最新 stable（跳过 0.15.8 预览）",
    ModLoaderClient.PickLatest(fabricList!, useStableFlag: true) == "0.15.7");

// Quilt 风格列表：无 stable 标记，靠后缀过滤预览版
var quiltList = JsonNode.Parse("""
[
  {"loader":{"version":"0.20.0-beta.9"}},
  {"loader":{"version":"0.24.0"}},
  {"loader":{"version":"0.23.1"}},
  {"loader":{"version":"0.23.0-rc.1"}}
]
""") as JsonArray;
Check("Quilt 无 stable 标记：过滤 beta/rc 取最高",
    ModLoaderClient.PickLatest(quiltList!, useStableFlag: false) == "0.24.0");

var vanilla = JsonNode.Parse("""
{"id":"1.20.1","mainClass":"net.minecraft.client.main.Main",
 "arguments":{"game":["--username","${auth_player_name}"],"jvm":[]},
 "libraries":[{"name":"com.mojang:brigadier:1.1.8","downloads":{"artifact":{"path":"com/mojang/brigadier/1.1.8/brigadier-1.1.8.jar","url":"https://libraries.minecraft.net/com/mojang/brigadier/1.1.8/brigadier-1.1.8.jar"}}}],
 "assetIndex":{"id":"1.20.1"},"inheritsFrom":"ignored-if-any"}
""") as JsonObject;
var fabricProfile = JsonNode.Parse("""
{"id":"fabric-loader-0.15.7-1.20.1","inheritsFrom":"1.20.1",
 "mainClass":"net.fabricmc.loader.impl.launch.knot.KnotClient",
 "arguments":{"game":[],"jvm":["-DFabricMcEmu= net.minecraft.client.main.Main "]},
 "libraries":[{"name":"org.ow2.asm:asm:9.6","url":"https://maven.fabricmc.net/"}]}
""") as JsonObject;
var merged = ModLoaderClient.MergeProfile(vanilla!, fabricProfile!, "fabric-loader-0.15.7-1.20.1");
Check("合并：id/mainClass 换成 loader 的",
    merged.Str("id") == "fabric-loader-0.15.7-1.20.1"
    && merged.Str("mainClass") == "net.fabricmc.loader.impl.launch.knot.KnotClient");
Check("合并：inheritsFrom 已消解", merged["inheritsFrom"] == null);
Check("合并：libraries 追加且不丢 vanilla 的", merged.Arr("libraries").Count == 2);
var asm = merged.Arr("libraries")[1] as JsonObject;
Check("maven name 风格规范化：path/url 推导正确",
    asm!.StrAt("downloads.artifact.path") == "org/ow2/asm/asm/9.6/asm-9.6.jar"
    && asm.StrAt("downloads.artifact.url") == "https://maven.fabricmc.net/org/ow2/asm/asm/9.6/asm-9.6.jar");
Check("合并：vanilla 游戏参数保留（fabric 的 game 为空不重复加）",
    (merged["arguments"] as JsonObject)!.Arr("game").Count == 2);
var vanillaAlreadyNormalized = merged.Arr("libraries")[0] as JsonObject;
Check("新式 downloads.artifact 库不被重复规范化",
    vanillaAlreadyNormalized!.StrAt("downloads.artifact.path") == "com/mojang/brigadier/1.1.8/brigadier-1.1.8.jar");

// ========== 皮肤 / 披风像素拼装（Helpers/SkinRenderer 纯函数，不碰 WinRT 实例） ==========
Console.WriteLine();
Console.WriteLine("== 皮肤渲染：16×32 格全身拼装 ==");

SkinPixels NewSkin(int w, int h) => new(new byte[w * h * 4], w, h);

void Paint(SkinPixels s, int x0, int y0, int bw, int bh, byte b, byte g, byte r)
{
    for (var y = y0; y < y0 + bh; y++)
    for (var x = x0; x < x0 + bw; x++)
    {
        var i = (y * s.Width + x) * 4;
        s.Data[i] = b;
        s.Data[i + 1] = g;
        s.Data[i + 2] = r;
        s.Data[i + 3] = 255;
    }
}

bool PixelIs(byte[] px, int w, int x, int y, byte b, byte g, byte r)
{
    var i = (y * w + x) * 4;
    return px[i] == b && px[i + 1] == g && px[i + 2] == r && px[i + 3] == 255;
}

// 现代 64×64：六个部位各给一个独有颜色，验证落到 16×32 网格的正确格子
// ⚠️ 坐标必须是各肢块的「正面」：右臂(44,20) 左臂(36,52) 右腿(4,20) 左腿(20,52)。
//    旧实现写成 (40,16)/(32,48)/(0,16)/(16,48)，取到顶面与侧面交界 → 立绘错位（2026-11-13 修）。
var modern = NewSkin(64, 64);
Paint(modern, 8, 8, 8, 8, 10, 20, 30);       // 头
Paint(modern, 20, 20, 8, 12, 40, 50, 60);    // 身体
Paint(modern, 44, 20, 4, 12, 70, 80, 90);    // 右臂正面
Paint(modern, 36, 52, 4, 12, 100, 110, 120); // 左臂正面
Paint(modern, 4, 20, 4, 12, 130, 140, 150);  // 右腿正面
Paint(modern, 20, 52, 4, 12, 160, 170, 180); // 左腿正面

// 反例：把旧实现误用的坐标涂成杂色。若有人把 UV 改回去，下面的断言必然失败。
Paint(modern, 40, 16, 4, 12, 1, 1, 1);    // 右臂顶面/侧面
Paint(modern, 32, 48, 4, 12, 2, 2, 2);    // 左臂顶面/侧面
Paint(modern, 0, 16, 4, 12, 3, 3, 3);     // 右腿顶面/侧面
Paint(modern, 16, 48, 4, 12, 4, 4, 4);    // 左腿顶面/侧面

var body = SkinRenderer.TryCompositeBody(modern, 1);
Check("全身输出 16×32 格", body != null && body!.Length == 16 * 32 * 4);
Check("头落在格 (4,0)", PixelIs(body!, 16, 4, 0, 10, 20, 30));
Check("身体落在格 (4,8)", PixelIs(body!, 16, 4, 8, 40, 50, 60));
Check("右臂落在格 (0,8)", PixelIs(body!, 16, 0, 8, 70, 80, 90));
Check("左臂落在格 (12,8)", PixelIs(body!, 16, 12, 8, 100, 110, 120));
Check("右腿落在格 (4,20)", PixelIs(body!, 16, 4, 20, 130, 140, 150));
Check("左腿落在格 (8,20)", PixelIs(body!, 16, 8, 20, 160, 170, 180));
Check("腿外侧留空（格 (0,20) 透明）", body![(20 * 16 + 0) * 4 + 3] == 0);
Check("右臂没吃到顶面杂色", !PixelIs(body!, 16, 0, 8, 1, 1, 1));
Check("左腿没吃到侧面杂色", !PixelIs(body!, 16, 8, 20, 4, 4, 4));

var headPx = SkinRenderer.TryCompositeHead(modern, 8);
Check("头像 8×8 且取头区颜色", headPx != null && headPx!.Length == 8 * 8 * 4
    && PixelIs(headPx, 8, 0, 0, 10, 20, 30));

Paint(modern, 40, 8, 8, 8, 200, 210, 220); // 帽子层盖满
var headHat = SkinRenderer.TryCompositeHead(modern, 8);
Check("帽子层不透明时覆盖脸部", PixelIs(headHat!, 8, 0, 0, 200, 210, 220));

// HD 皮肤：128×128 → g=2，坐标与输出同步翻倍
var hd = NewSkin(128, 128);
Paint(hd, 16, 16, 16, 16, 11, 22, 33);   // 头 ×2
Paint(hd, 40, 40, 16, 24, 44, 55, 66);   // 身体 ×2
var hdBody = SkinRenderer.TryCompositeBody(hd, 2);
Check("HD 输出 32×64", hdBody != null && hdBody!.Length == 32 * 64 * 4);
Check("HD 头在像素 (8,0)", PixelIs(hdBody!, 32, 8, 0, 11, 22, 33));
Check("HD 身体在像素 (8,16)", PixelIs(hdBody!, 32, 8, 16, 44, 55, 66));

// 64×32 旧格式：没有左肢贴图，左臂/左腿按右肢水平镜像
var legacy = NewSkin(64, 32);
Paint(legacy, 44, 20, 2, 12, 255, 0, 0); // 右臂左半：蓝
Paint(legacy, 46, 20, 2, 12, 0, 0, 255); // 右臂右半：红
var legacyBody = SkinRenderer.TryCompositeBody(legacy, 1);
Check("64×32：右臂原样（左半蓝）", PixelIs(legacyBody!, 16, 0, 8, 255, 0, 0));
Check("64×32：左臂镜像右臂（左半红）", PixelIs(legacyBody!, 16, 12, 8, 0, 0, 255));

// 披风：裁 (1,1) 起 10×16 的正面区域
var cape = NewSkin(64, 32);
Paint(cape, 0, 0, 64, 32, 9, 9, 9);
Paint(cape, 1, 1, 10, 16, 1, 2, 3);
var capePx = SkinRenderer.TryCompositeCape(cape, 2, out var capeW, out var capeH);
Check("披风裁正面并放大（20×32）", capePx != null && capeW == 20 && capeH == 32);
Check("披风取 (1,1) 起的内容", PixelIs(capePx!, capeW, 0, 0, 1, 2, 3));

// textures Base64 解析：SKIN / CAPE 同一份数据
var texJson = """{"textures":{"SKIN":{"url":"http://textures.minecraft.net/texture/abc"},"CAPE":{"url":"http://textures.minecraft.net/texture/cape1"}}}""";
var texB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(texJson));
var texProfile = new YggdrasilProfile
{
    Id = "x", Name = "y",
    Properties = new List<YggdrasilProperty> { new() { Name = "textures", Value = texB64 } },
};
Check("ExtractSkinUrl 强转 https", YggdrasilClient.ExtractSkinUrl(texProfile) == "https://textures.minecraft.net/texture/abc");
Check("ExtractCapeUrl 解析 CAPE", YggdrasilClient.ExtractCapeUrl(texProfile) == "https://textures.minecraft.net/texture/cape1");
var skinOnly = new YggdrasilProfile
{
    Id = "x", Name = "y",
    Properties = new List<YggdrasilProperty>
    {
        new() { Name = "textures", Value = Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"textures":{"SKIN":{"url":"https://a/b"}}}""")) },
    },
};
Check("没披风时 ExtractCapeUrl 返回 null", YggdrasilClient.ExtractCapeUrl(skinOnly) == null);
Check("没披风时皮肤照常解析", YggdrasilClient.ExtractSkinUrl(skinOnly) == "https://a/b");

// ---------- ModScanner：读 fabric.mod.json / 启停靠改扩展名 ----------
var modRoot = Path.Combine(Path.GetTempPath(), "amcl-smoke-" + Guid.NewGuid().ToString("N"));
var modsDir = Path.Combine(modRoot, "mods");
Directory.CreateDirectory(modsDir);
try
{
    // 造一个最小 Fabric 模组 jar（只有元数据，不需要真能跑）
    var jarPath = Path.Combine(modsDir, "example-mod-1.2.3.jar");
    using (var zip = ZipFile.Open(jarPath, ZipArchiveMode.Create))
    {
        var entry = zip.CreateEntry("fabric.mod.json");
        using var writer = new StreamWriter(entry.Open());
        writer.Write("""{"schemaVersion":1,"id":"examplemod","name":"Example Mod","version":"1.2.3"}""");
    }

    // 坏 jar + 非 jar 文件：必须被静默跳过，不能抛
    File.WriteAllText(Path.Combine(modsDir, "broken.jar"), "not a zip");
    File.WriteAllText(Path.Combine(modsDir, "readme.txt"), "ignore me");

    var mods = ModScanner.Scan(modsDir, ContentKind.Mod);
    // .txt 不进列表；坏 jar 仍作为一条列出（读不到元数据就用文件名），关键是不崩
    Check("ModScanner 列出 2 个 jar、跳过 .txt", mods.Count == 2, $"count={mods.Count}");
    Check("坏 jar 用文件名兜底",
        mods.Any(m => m.FileName == "broken.jar" && m.DisplayName == "broken.jar"));
    var mod = mods.FirstOrDefault(m => m.FileName == "example-mod-1.2.3.jar");
    Check("读 fabric.mod.json 的显示名", mod?.DisplayName == "Example Mod", mod?.DisplayName);
    Check("读 fabric.mod.json 的版本", mod?.Version == "1.2.3", mod?.Version);
    Check("读 fabric.mod.json 的 mod id", mod?.ModId == "examplemod", mod?.ModId);
    Check("默认启用", mod?.Enabled == true && mod.IsDisabled == false);

    var disabledPath = ModScanner.SetEnabled(mod!, false);
    Check("禁用后文件名带 .disabled", disabledPath.EndsWith(".jar.disabled"),
        Path.GetFileName(disabledPath));
    Check("禁用后原 .jar 不存在", !File.Exists(jarPath));
    var afterDisable = ModScanner.Scan(modsDir, ContentKind.Mod)
        .FirstOrDefault(m => m.FileName == "example-mod-1.2.3.jar.disabled");
    Check("重扫后状态是禁用", afterDisable?.Enabled == false && afterDisable.IsDisabled);

    var enabledPath = ModScanner.SetEnabled(afterDisable!, true);
    Check("重新启用后恢复 .jar", enabledPath.EndsWith(".jar") && !enabledPath.Contains("disabled"),
        Path.GetFileName(enabledPath));
    Check("重新启用后状态是启用", ModScanner.Scan(modsDir, ContentKind.Mod)
        .FirstOrDefault(m => m.FileName == "example-mod-1.2.3.jar")?.Enabled == true);

    Check("不存在的 mods 目录返回空列表",
        ModScanner.Scan(Path.Combine(modRoot, "nope"), ContentKind.Mod).Count == 0);
}
finally
{
    try { Directory.Delete(modRoot, true); } catch { /* 清理失败不影响结论 */ }
}

// ---------- JavaStore：默认项持久化 / 非法路径拒绝 ----------
var javaRoot = Path.Combine(Path.GetTempPath(), "amcl-smoke-java-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(javaRoot);
try
{
    Check("新目录读出空配置", JavaStore.Load(javaRoot).DefaultPath == null
        && JavaStore.Load(javaRoot).Entries.Count == 0);

    // 注意：文件名要挑一个真的不以 java.exe 结尾的——"fake-java.exe" 也满足 EndsWith("java.exe")
    var fakeJava = Path.Combine(javaRoot, "fake.exe");
    File.WriteAllText(fakeJava, "not really java");
    Check("加不起来的 exe 被拒", JavaStore.Add(javaRoot, fakeJava) != null);
    Check("随便一个路径被拒", JavaStore.Add(javaRoot, Path.Combine(javaRoot, "nothing")) != null);

    JavaStore.SetDefault(javaRoot, fakeJava);
    Check("默认项落盘并转全路径",
        JavaStore.Load(javaRoot).DefaultPath == Path.GetFullPath(fakeJava),
        JavaStore.Load(javaRoot).DefaultPath);
    JavaStore.SetDefault(javaRoot, null);
    Check("取消默认后为空", JavaStore.Load(javaRoot).DefaultPath == null);

    Check("NormalizeExe 拒绝非 java.exe", JavaStore.NormalizeExe(fakeJava) == null);
    var fakeBin = Path.Combine(javaRoot, "bin");
    Directory.CreateDirectory(fakeBin);
    var fakeBinJava = Path.Combine(fakeBin, "java.exe");
    File.WriteAllText(fakeBinJava, "stub");
    Check("NormalizeExe 接受 java.exe 路径",
        JavaStore.NormalizeExe(fakeBinJava) == fakeBinJava, JavaStore.NormalizeExe(fakeBinJava));
    Check("NormalizeExe 接受 JDK 目录（自动补 bin\\java.exe）",
        JavaStore.NormalizeExe(javaRoot) == fakeBinJava, JavaStore.NormalizeExe(javaRoot));
}
finally
{
    try { Directory.Delete(javaRoot, true); } catch { }
}

Console.WriteLine("== 16. 底座版本反解（资源下载 / 实例装加载器依赖它） ==");
Check("原版版本号直接返回", BaseVersionResolver.Resolve("1.20.1") == "1.20.1",
    BaseVersionResolver.Resolve("1.20.1"));
Check("Fabric 版本目录名反解", BaseVersionResolver.Resolve("fabric-loader-0.16.10-1.21.1") == "1.21.1",
    BaseVersionResolver.Resolve("fabric-loader-0.16.10-1.21.1"));
Check("Quilt 版本目录名反解", BaseVersionResolver.Resolve("quilt-loader-0.27.1-1.20.4") == "1.20.4",
    BaseVersionResolver.Resolve("quilt-loader-0.27.1-1.20.4"));
Check("Forge 版本目录名反解", BaseVersionResolver.Resolve("1.20.1-forge-47.4.28") == "1.20.1",
    BaseVersionResolver.Resolve("1.20.1-forge-47.4.28"));
Check("NeoForge 版本号反解", BaseVersionResolver.Resolve("neoforge-21.1.80") == "1.21.1",
    BaseVersionResolver.Resolve("neoforge-21.1.80"));
Check("NeoForge 1.20.1 历史特例（47.1.x）",
    BaseVersionResolver.Resolve("neoforge-47.1.106") == "1.20.1",
    BaseVersionResolver.Resolve("neoforge-47.1.106"));
Check("inheritsFrom 优先级最高",
    BaseVersionResolver.Resolve("1.20.1-forge-47.4.28", "1.21.1") == "1.21.1");
Check("识别不了的返回 null", BaseVersionResolver.Resolve("my-custom-pack") == null,
    BaseVersionResolver.Resolve("my-custom-pack"));
Check("空串安全", BaseVersionResolver.Resolve("") == null);

Console.WriteLine("== 17. 加载器目录（资源下载页的分类元数据） ==");
Check("toMirror neoforge maven（DNS 被污染 → 走 BMCLAPI 通用 maven 反代）",
    MirrorManager.ToMirror(
        "https://maven.neoforged.net/releases/net/neoforged/neoforge/21.1.80/neoforge-21.1.80-installer.jar")
    == "https://bmclapi2.bangbang93.com/maven/net/neoforged/neoforge/21.1.80/neoforge-21.1.80-installer.jar");
Check("NeoForge 版本号 → MC：1.x 时代（21.4.10/21.0.5/20.2.30）",
    LoaderCatalog.McOfNeoForgeVersion("21.4.10") == "1.21.4"
    && LoaderCatalog.McOfNeoForgeVersion("21.0.5") == "1.21"
    && LoaderCatalog.McOfNeoForgeVersion("20.2.30") == "1.20.2");
Check("NeoForge 版本号 → MC：26.x 年.月 版本号（四段，补丁 0 省略）",
    LoaderCatalog.McOfNeoForgeVersion("26.4.0.19-beta") == "26.4"
    && LoaderCatalog.McOfNeoForgeVersion("26.1.2.5") == "26.1.2"
    && LoaderCatalog.McOfNeoForgeVersion("26.1.0.0-alpha.1+snapshot-1") == "26.1");
Check("NeoForge 47.1.x 仍归 1.20.1", LoaderCatalog.McOfNeoForgeVersion("47.1.106") == "1.20.1");
Check("NeoForge 底座反解同步（neoforge-26.4.0.19 → 26.4）",
    BaseVersionResolver.Resolve("neoforge-26.4.0.19") == "26.4");
Check("Fabric 底座反解适应新版本号（fabric-loader-0.20.1-26.4 → 26.4）",
    BaseVersionResolver.Resolve("fabric-loader-0.20.1-26.4") == "26.4");
Check("列表主标题 = 版本 (适配MC)",
    new LoaderVersionInfo("0.20.1", null, null, false, "u", "f", "全版本").VersionText == "0.20.1 (全版本)"
    && new LoaderVersionInfo("1.20.1-47.4.28", null, null, false, "u", "f", "1.20.1").VersionText == "1.20.1-47.4.28 (1.20.1)"
    && new LoaderVersionInfo("x", null, null, false, "u", "f").VersionText == "x");
Check("Forge 需要选 MC 版本", LoaderCatalog.NeedsGameVersion(LoaderCatalog.Forge));
Check("Cleanroom 不需要选 MC 版本（只有 1.12.2 一条线）",
    !LoaderCatalog.NeedsGameVersion(LoaderCatalog.Cleanroom));
Check("LiteLoader 走 BMCLAPI 镜像后也有 jar 了；只有 LabyMod 没有",
    LoaderCatalog.HasInstallerJar(LoaderCatalog.LiteLoader)
    && !LoaderCatalog.HasInstallerJar(LoaderCatalog.LabyMod));
Check("Forge / Fabric 有安装器 jar",
    LoaderCatalog.HasInstallerJar(LoaderCatalog.Forge)
    && LoaderCatalog.HasInstallerJar(LoaderCatalog.Fabric));
Check("官网地址非空（LiteLoader / LabyMod 的唯一动作）",
    !string.IsNullOrEmpty(LoaderCatalog.Website(LoaderCatalog.LiteLoader))
    && !string.IsNullOrEmpty(LoaderCatalog.Website(LoaderCatalog.LabyMod)));
Check("展示名", LoaderCatalog.Display(LoaderCatalog.NeoForge) == "NeoForge");
Check("NeoForge 前缀 1.21.4 -> 21.4.", LoaderCatalog.NeoForgePrefix("1.21.4") == "21.4.");
Check("NeoForge 前缀 1.20.1 -> 47.1.（历史编号）",
    LoaderCatalog.NeoForgePrefix("1.20.1") == "47.1.");
Check("maven-metadata.xml 版本解析",
    string.Join(",", LoaderCatalog.ParseMavenVersions(
        "<metadata><versioning><versions><version>1.0</version><version>1.1</version></versions></versioning></metadata>"))
    == "1.0,1.1");

Console.WriteLine("== 17b. 加载器探测（读版本 JSON，不再只看目录名） ==");
static JsonObject? VJ(string json) => JsonNode.Parse(json) as JsonObject;

Check("Fabric：fabric-loader 坐标 → 版本",
    LoaderDetector.FromJson(VJ("""
{"mainClass":"net.fabricmc.loader.impl.launch.knot.KnotClient",
 "libraries":[{"name":"net.fabricmc:sponge-mixin:0.17.4+mixin.0.8.7"},{"name":"net.fabricmc:fabric-loader:0.19.5"}]}
""")) is { Kind: ModLoaderKind.Fabric, Version: "0.19.5" });
Check("Quilt：quilt-loader 坐标 → 版本",
    LoaderDetector.FromJson(VJ("""
{"libraries":[{"name":"org.quiltmc:quilt-loader:0.27.1"}]}
""")) is { Kind: ModLoaderKind.Quilt, Version: "0.27.1" });
Check("Forge：fmlloader 给完整版本串（1.20.1-47.4.22）",
    LoaderDetector.FromJson(VJ("""
{"mainClass":"cpw.mods.bootstraplauncher.BootstrapLauncher",
 "libraries":[{"name":"net.minecraftforge:fmlloader:1.20.1-47.4.22"},{"name":"net.minecraftforge:eventbus:6.2.33"}]}
""")) is { Kind: ModLoaderKind.Forge, Version: "1.20.1-47.4.22" });
Check("NeoForge：fancymodloader 坐标（同一 mainClass）不能判成 Forge",
    LoaderDetector.FromJson(VJ("""
{"mainClass":"cpw.mods.bootstraplauncher.BootstrapLauncher",
 "libraries":[{"name":"net.neoforged.fancymodloader:loader:9.0.18"},{"name":"net.neoforged:accesstransformers:11.0.2"}]}
""")) is { Kind: ModLoaderKind.NeoForge, Version: null });
Check("NeoForge：新版坐标能读到版本号",
    LoaderDetector.FromJson(VJ("""
{"libraries":[{"name":"net.neoforged:neoforge:21.1.243:universal"}]}
""")) is { Kind: ModLoaderKind.NeoForge, Version: "21.1.243" });
Check("NeoForge 1.20.1 旧坐标 net.neoforged:forge",
    LoaderDetector.FromJson(VJ("""
{"libraries":[{"name":"net.neoforged:forge:1.20.1-47.1.106"}]}
""")) is { Kind: ModLoaderKind.NeoForge, Version: "1.20.1-47.1.106" });
Check("原版：只有 Mojang 库 → Vanilla",
    !LoaderDetector.FromJson(VJ("""
{"mainClass":"net.minecraft.client.main.Main","libraries":[{"name":"com.mojang:brigadier:1.1.8"}]}
""")).IsModded);
Check("整合包改名后也能认（目录名毫无线索）",
    LoaderDetector.Detect(VJ("""
{"libraries":[{"name":"net.neoforged.fancymodloader:loader:4.0.42"}]}
"""), "零柒茶馆-07Tea") is { Kind: ModLoaderKind.NeoForge });
Check("读不到 JSON 时退回按目录名猜（NeoForge 先于 Forge）",
    LoaderDetector.Detect(null, "1.21.1-NeoForge_21.1.243") is { Kind: ModLoaderKind.NeoForge }
    && LoaderDetector.Detect(null, "零柒茶馆-07Tea") is { Kind: ModLoaderKind.Vanilla });
Check("合并版 JSON 缺 neoforge 坐标时，从目录名抠版本号",
    LoaderDetector.Detect(VJ("""{"libraries":[{"name":"net.neoforged.fancymodloader:loader:9.0.18"}]}"""),
        "1.21.1-NeoForge_21.1.243") is { Kind: ModLoaderKind.NeoForge, Version: "21.1.243" });
Check("VersionFromName 各种命名",
    LoaderDetector.VersionFromName("1.20.1-Forge_47.4.16") == "47.4.16"
    && LoaderDetector.VersionFromName("1.20-Fabric_0.19.2") == "0.19.2"
    && LoaderDetector.VersionFromName("26.3-NeoForge_26.3.0.118") == "26.3.0.118"
    && LoaderDetector.VersionFromName("EaseCation") == null
    && LoaderDetector.VersionFromName("BattleArmory TACZ") == null);

Console.WriteLine("== 18. 安装器导出说明（Fabric / Quilt 附带用法） ==");
var hint = ModLoaderInstaller.BuildCommandHint("fabric", "fabric-installer-1.1.2.jar", "1.20.1", "0.16.10");
Check("说明里带 jar 名", hint.Contains("fabric-installer-1.1.2.jar"));
Check("说明里带 MC 版本", hint.Contains("1.20.1"));
Check("说明里带加载器版本", hint.Contains("0.16.10"));
Check("说明里给 java -jar 命令", hint.Contains("java -jar"));

Console.WriteLine("== 19. Modrinth 下载落点 ==");
Check("模组进 mods", ModrinthClient.TargetSubDir("mod") == "mods");
Check("资源包进 resourcepacks", ModrinthClient.TargetSubDir("resourcepack") == "resourcepacks");
Check("光影进 shaderpacks", ModrinthClient.TargetSubDir("shader") == "shaderpacks");
Check("整合包不自动装", ModrinthClient.TargetSubDir("modpack") == null);
Check("数据包不自动装（要选世界目录）", ModrinthClient.TargetSubDir("datapack") == null);
Check("排序项含默认 relevance",
    ModrinthClient.SortOrders.Any(s => s.Id == "relevance" && s.Label == "相关度"));
Check("加载器首项是「不限」", ModrinthClient.Loaders[0].Id == "");

Console.WriteLine("== 20. 内容管理（七类共用一套扫描） ==");
Check("七类都有元信息",
    ContentAreas.All.Length == 7
    && ContentAreas.All.All(a => !string.IsNullOrEmpty(ContentAreas.Get(a).Title)));
Check("目录映射：模组/资源包/光影/存档/截图/投影",
    ContentAreas.Get(ContentArea.Mod).SubDir == "mods"
    && ContentAreas.Get(ContentArea.ResourcePack).SubDir == "resourcepacks"
    && ContentAreas.Get(ContentArea.ShaderPack).SubDir == "shaderpacks"
    && ContentAreas.Get(ContentArea.Save).SubDir == "saves"
    && ContentAreas.Get(ContentArea.Screenshot).SubDir == "screenshots"
    && ContentAreas.Get(ContentArea.Schematic).SubDir == "schematics");
Check("服务器没有独立目录（就是游戏根）", ContentAreas.Get(ContentArea.Server).SubDir == "");
Check("只有模组/资源包/光影能启用禁用",
    ContentAreas.All.Count(a => ContentAreas.Get(a).CanToggle) == 3
    && ContentAreas.Get(ContentArea.Mod).CanToggle
    && !ContentAreas.Get(ContentArea.Save).CanToggle);
Check("slug 往返一致",
    ContentAreas.All.All(a => ContentAreas.Parse(ContentAreas.Slug(a)) == a)
    && ContentAreas.Parse("shaders") == ContentArea.ShaderPack
    && ContentAreas.Parse(null) == ContentArea.Mod);

var smokeRoot = Path.Combine(Path.GetTempPath(), "amcl-smoke-" + Guid.NewGuid().ToString("N")[..8]);
try
{
    Directory.CreateDirectory(Path.Combine(smokeRoot, "mods"));
    Directory.CreateDirectory(Path.Combine(smokeRoot, "screenshots"));
    Directory.CreateDirectory(Path.Combine(smokeRoot, "saves", "world-1"));

    // 模组：不是合法 zip → 名字退回文件名，仍然要列出来（玩家丢个坏包也得看得见）
    File.WriteAllText(Path.Combine(smokeRoot, "mods", "broken.jar"), "not a zip");
    File.WriteAllText(Path.Combine(smokeRoot, "mods", "off.jar.disabled"), "disabled");
    File.WriteAllText(Path.Combine(smokeRoot, "mods", "readme.txt"), "杂物不该进列表");

    var mods = ContentScanner.Scan(smokeRoot, ContentArea.Mod);
    Check("模组：只认 .jar（.txt 杂物被过滤）", mods.Count == 2, "count=" + mods.Count);
    Check("模组：.disabled 认成已禁用",
        mods.FirstOrDefault(m => m.Name == "off.jar.disabled") is { Enabled: false, IsDisabled: true });
    Check("模组：坏包用文件名当标题",
        mods.FirstOrDefault(m => m.Name == "broken.jar")?.DisplayTitle == "broken.jar");

    // 截图：一个 png，缩略图路径就是它自己
    File.WriteAllBytes(Path.Combine(smokeRoot, "screenshots", "2026-12-12_20.13.44.png"), new byte[] { 1, 2, 3 });
    var shots = ContentScanner.Scan(smokeRoot, ContentArea.Screenshot);
    Check("截图：能列出且带缩略图",
        shots.Count == 1 && shots[0].HasIcon && shots[0].IconFile!.EndsWith(".png"));
    Check("截图：扩展名过滤掉别的",
        ContentScanner.Scan(smokeRoot, ContentArea.Schematic).Count == 0);

    // 存档：没有 level.dat 就退回文件夹名
    var saves = ContentScanner.Scan(smokeRoot, ContentArea.Save);
    Check("存档：没有 level.dat 时用文件夹名", saves.Count == 1 && saves[0].Title == "world-1");
    Check("存档：标记成文件夹条目", saves.Count == 1 && saves[0].IsFolder);

    // servers.dat：手工拼一份最小 NBT（根 Compound → servers 列表 → 一个服务器）
    // ⚠️ 手写 NBT 必须是**大端**（BinaryWriter 默认小端，之前夹具写的小端 + 读取器也读小端，
    // 两个错抵消了测试照样绿，真实文件一来就露馅）。gzip / 裸 NBT 两种都要覆盖。
    static byte[] NbtServersDat(bool gzip)
    {
        static void Str(MemoryStream ms, string s)
        {
            var b = Encoding.UTF8.GetBytes(s);
            ms.WriteByte((byte)(b.Length >> 8));
            ms.WriteByte((byte)(b.Length & 0xFF));
            ms.Write(b);
        }
        static void Key(MemoryStream ms, byte type, string name)
        {
            ms.WriteByte(type);
            Str(ms, name);
        }

        var ms = new MemoryStream();
        ms.WriteByte(10); Str(ms, "");                // 根 Compound
        Key(ms, 9, "servers");                        // List<Compound>
        ms.WriteByte(10);                             // 元素类型
        ms.Write([(byte)0, (byte)0, (byte)0, (byte)1]);// 元素个数 = 1（大端）
        Key(ms, 8, "name"); Str(ms, "零柒之界");
        Key(ms, 8, "ip"); Str(ms, "frp-ten.com:55849");
        // 服务器图标：servers.dat 里存的是 base64（PNG 字节）
        Key(ms, 8, "icon"); Str(ms, Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47]));
        ms.WriteByte(0);                              // 元素 Compound 结束
        ms.WriteByte(0);                              // 根 Compound 结束

        var raw = ms.ToArray();
        if (!gzip) return raw;
        using var gz = new MemoryStream();
        using (var gzs = new GZipStream(gz, CompressionLevel.Optimal, leaveOpen: true)) gzs.Write(raw);
        return gz.ToArray();
    }

    File.WriteAllBytes(Path.Combine(smokeRoot, "servers.dat"), NbtServersDat(gzip: true));
    // MC 26.x 写的是未压缩的裸 NBT（头两个字节就是 0x0A 0x00），单独盖一份验证
    var rawServersPath = Path.Combine(smokeRoot, "servers_raw.dat");
    File.WriteAllBytes(rawServersPath, NbtServersDat(gzip: false));
    Check("Nbt：裸（未压缩）NBT 也能读（MC 26.x 的 servers.dat 就是这样）",
        Nbt.TryReadFile(rawServersPath)?["servers"] is List<object> rawList && rawList.Count == 1);
    var servers = ContentScanner.Scan(smokeRoot, ContentArea.Server);
    Check("服务器：从 servers.dat 读出一条", servers.Count == 1, "count=" + servers.Count);
    Check("服务器：名字和地址都对",
        servers.Count == 1 && servers[0].Title == "零柒之界"
        && servers[0].Subtitle == "frp-ten.com:55849");
    Check("服务器：servers.dat 里的 base64 图标被解码成文件",
        servers.Count == 1 && servers[0].IconFile != null
        && File.Exists(servers[0].IconFile) && new FileInfo(servers[0].IconFile!).Length == 4);

    var defaultIcon = ModIconCache.DefaultServerIcon;
    Check("内置默认服务器图标能抽出来（没图标的服务器兜底用）",
        defaultIcon.Length > 0 && File.Exists(defaultIcon) && new FileInfo(defaultIcon).Length > 1000);
    Check("base64 带数据前缀也能解（data:image/png;base64,...）",
        ModIconCache.EnsureFromBase64("smoke|b64prefix", "data:image/png;base64,"
            + Convert.ToBase64String([1, 2, 3])) != null);
    Check("base64 坏数据返回 null（回落默认图标）",
        ModIconCache.EnsureFromBase64("smoke|b64bad", "这不是base64!!") == null);
    Check("空图标返回 null",
        ModIconCache.EnsureFromBase64("smoke|b64empty", "") == null);

    Check("Nbt：不是 NBT 的文件返回 null",
        Nbt.TryReadFile(Path.Combine(smokeRoot, "mods", "broken.jar")) == null);
    Check("Nbt：level.dat 不存在也是 null",
        Nbt.ReadLevelName(Path.Combine(smokeRoot, "saves", "world-1", "level.dat")) == null);

    // 启用/禁用：改的是文件名
    var offItem = ContentScanner.Scan(smokeRoot, ContentArea.Mod).First(m => !m.Enabled);
    var newPath = ContentScanner.SetEnabled(offItem, true);
    Check("启用：去掉 .disabled 后缀",
        newPath.EndsWith("off.jar", StringComparison.Ordinal) && File.Exists(newPath));
}
finally
{
    try { Directory.Delete(smokeRoot, true); } catch { /* 临时目录删不掉不影响结论 */ }
}

Console.WriteLine("== 21. 模组联网（名字匹配 / 指纹 / 替换规则） ==");
Check("名字归一化只留字母数字",
    ModUpdateService.Normalize("CorgiLib-NeoForge-1.21.1") == "corgilibneoforge1211");
Check("同名算匹配", ModUpdateService.NameMatches("CorgiLib", "CorgiLib"));
Check("词级别匹配：JEI vs Just Enough Items (JEI)",
    ModUpdateService.NameMatches("jei", "Just Enough Items (JEI)"));
Check("词级别不误伤：a 不能匹配任何带 a 的词",
    !ModUpdateService.NameMatches("a", "Create"));
Check("子串算匹配（模组文件名 vs 项目名）",
    ModUpdateService.NameMatches("GlitchCore", "GlitchCore NeoForge"));
Check("完全不相干的不算匹配", !ModUpdateService.NameMatches("Sodium", "Create"));
Check("太短的名字不做子串匹配（避免误配）",
    !ModUpdateService.NameMatches("abc", "abcdefg"));
Check("空名字永远不匹配", !ModUpdateService.NameMatches(null, "Create"));
Check(".disabled 去掉后再比",
    ModUpdateService.StripDisabled("create-1.2.jar.disabled") == "create-1.2.jar"
    && ModUpdateService.StripDisabled("create-1.2.jar") == "create-1.2.jar");

var tmpJar = Path.Combine(Path.GetTempPath(), "amcl-sha1-" + Guid.NewGuid().ToString("N")[..8] + ".jar");
try
{
    File.WriteAllText(tmpJar, "hello mod");
    // sha1("hello mod") = 需要现算，这里只校验长度/格式 + 同内容稳定
    var a = ModUpdateService.Sha1Of(tmpJar);
    var b = ModUpdateService.Sha1Of(tmpJar);
    Check("SHA-1 是 40 位小写十六进制且稳定",
        a.Length == 40 && a == b && a.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')));
    // 空文件的 SHA-1 是固定值，用它校验收到的确实是真的 SHA-1 而不是别的摘要
    var emptyJar = Path.Combine(Path.GetTempPath(), "amcl-sha1-empty-" + Guid.NewGuid().ToString("N")[..8] + ".jar");
    File.WriteAllBytes(emptyJar, Array.Empty<byte>());
    Check("空文件 SHA-1 = da39a3ee5e6b4b0d3255bfef95601890afd80709",
        ModUpdateService.Sha1Of(emptyJar) == "da39a3ee5e6b4b0d3255bfef95601890afd80709");
    try { File.Delete(emptyJar); } catch { }
}
finally
{
    try { File.Delete(tmpJar); } catch { }
}

Check("从 jar 文件名猜搜索词（砍版本号与加载器）",
    ModUpdateService.GuessQueryName("betterlockon-2.0.8-neoforge.jar") == "betterlockon"
    && ModUpdateService.GuessQueryName("1.21-damage_number-2.0.3.jar") == "damage_number"
    && ModUpdateService.GuessQueryName("Re-Avaritia-neoforge-1.21.1-1.3.9.9-release.jar") == "Re-Avaritia"
    && ModUpdateService.GuessQueryName("create-1.21.1-6.0.10.jar") == "create"
    && ModUpdateService.GuessQueryName("trashslot-neoforge-1.21.1-21.1.11.jar") == "trashslot",
    ModUpdateService.GuessQueryName("Re-Avaritia-neoforge-1.21.1-1.3.9.9-release.jar"));
Check("带 .disabled 也能猜",
    ModUpdateService.GuessQueryName("epic-fight-21.17.3.1-mc1.21.1-neoforge.jar.disabled") == "epic-fight",
    ModUpdateService.GuessQueryName("epic-fight-21.17.3.1-mc1.21.1-neoforge.jar.disabled"));
Check("剥掉整合包加的 [中文名] 前缀",
    ModUpdateService.GuessQueryName("[垃圾槽] trashslot-neoforge-1.21.1-21.1.11.jar") == "trashslot"
    && ModUpdateService.GuessQueryName("【手柄】controllable-neoforge-1.21.1-0.25.4.jar") == "controllable"
    && ModUpdateService.GuessQueryName("(无尽贪婪) Re-Avaritia-neoforge-1.21.1-1.3.9.9-release.jar") == "Re-Avaritia",
    ModUpdateService.GuessQueryName("[垃圾槽] trashslot-neoforge-1.21.1-21.1.11.jar"));
Check("纯中文名剥完是空的（交给显示名兜底）",
    ModUpdateService.GuessQueryName("[垃圾槽].jar").Length == 0);
Check("HasKey：空白算没有 Key（CurseForge 现在不填也能用，走镜像）",
    !CurseForgeClient.HasKey("") && !CurseForgeClient.HasKey("   ") && !CurseForgeClient.HasKey(null)
    && CurseForgeClient.HasKey("abc123"));
Check("比文件名前要剥掉 .disabled 和整合包的 [中文名] 前缀",
    ModUpdateService.LocalCoreName("[机械动力] create-1.21.1-6.0.10.jar") == "create-1.21.1-6.0.10.jar"
    && ModUpdateService.LocalCoreName("[垃圾槽] trashslot-2.1.jar.disabled") == "trashslot-2.1.jar"
    && ModUpdateService.LocalCoreName("plain-1.0.jar") == "plain-1.0.jar",
    ModUpdateService.LocalCoreName("[机械动力] create-1.21.1-6.0.10.jar"));
Check("前缀不同的同一个文件不算升级",
    string.Equals(
        ModUpdateService.LocalCoreName("[机械动力] create-1.21.1-6.0.10.jar"),
        "create-1.21.1-6.0.10.jar", StringComparison.OrdinalIgnoreCase));
Check("从文件名抠 MC 版本（别把 NeoForge 版本号当成 MC 版本）",
    ModUpdateService.ExtractMcVersion("trashslot-neoforge-1.21.1-21.1.11.jar") == "1.21.1"
    && ModUpdateService.ExtractMcVersion("[机械动力] create-1.20.1-6.0.10.jar") == "1.20.1"
    && ModUpdateService.ExtractMcVersion("Iceberg-1.21.1-neoforge-1.3.2.jar") == "1.21.1"
    && ModUpdateService.ExtractMcVersion("invincible-21.15.8.1-mc1.21.1-neoforge.jar") == "1.21.1"
    && ModUpdateService.ExtractMcVersion("kaleidoscopedoll-1.4.1-neoforge+mc1.21.1.jar") == "1.21.1",
    ModUpdateService.ExtractMcVersion("invincible-21.15.8.1-mc1.21.1-neoforge.jar"));
Check("判不出 MC 版本时返回 null（不许瞎猜）",
    ModUpdateService.ExtractMcVersion("ponderforkc-1.0.0.jar") == null);
Check("下载直链可回落公开镜像（forgecdn / modrinth CDN）",
    ModUpdateService.MirrorizeDownload("https://edge.forgecdn.net/files/9113/641/a.jar")
        == "https://mod.mcimirror.top/files/9113/641/a.jar"
    && ModUpdateService.MirrorizeDownload("https://cdn.modrinth.com/data/x/y/a.jar")
        == "https://mod.mcimirror.top/data/x/y/a.jar"
    && ModUpdateService.MirrorizeDownload("https://example.com/a.jar") == "https://example.com/a.jar");
Check("ModUpdateInfo：没匹配上时 StateText 用 Note",
    new ModUpdateInfo
    {
        LocalPath = "x.jar", LocalFileName = "x.jar",
        Station = ModStation.Modrinth, Note = "Modrinth 上没有这个文件",
    }.StateText == "Modrinth 上没有这个文件");
Check("ModUpdateInfo：能升级时显示 旧 → 新",
    new ModUpdateInfo
    {
        LocalPath = "x.jar", LocalFileName = "x.jar", Station = ModStation.Modrinth,
        ProjectId = "p", CurrentVersion = "1.2.0", LatestVersion = "1.3.0",
        DownloadUrl = "https://example.com/x.jar", LatestFileName = "x-1.3.0.jar",
        HasUpdate = true,
    }.StateText == "1.2.0 → 1.3.0");
Check("ModUpdateInfo：有新版但没直链不能说能升级",
    new ModUpdateInfo
    {
        LocalPath = "x.jar", LocalFileName = "x.jar", Station = ModStation.Modrinth,
        ProjectId = "p", CurrentVersion = "1.2.0", LatestVersion = "1.3.0",
        DownloadUrl = null, LatestFileName = "x-1.3.0.jar", HasUpdate = true,
    } is { CanUpdate: false });

Console.WriteLine("== 22. 从 jar 元数据取 modId / logo（不联网） ==");
var jarRoot = Path.Combine(Path.GetTempPath(), "amcl-meta-" + Guid.NewGuid().ToString("N")[..8]);
try
{
    Directory.CreateDirectory(jarRoot);

    static void MakeJar(string path, params (string Name, string Content)[] entries)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var e = zip.CreateEntry(name);
            using var w = new StreamWriter(e.Open());
            w.Write(content);
        }
    }

    // NeoForge：logoFile 在 [[mods]] 里（PCL 压根没读这个键，我们读了）
    MakeJar(Path.Combine(jarRoot, "neoforge.jar"),
        ("META-INF/neoforge.mods.toml",
            "modLoader=\"javafml\"\n[[mods]]\nmodId=\"demo\"\ndisplayName=\"演示模组\"\nversion=\"1.2.3\"\nlogoFile=\"logo.png\"   # 行尾注释\n"),
        ("logo.png", "PNG"));

    // Fabric：icon 是普通字符串
    MakeJar(Path.Combine(jarRoot, "fabric.jar"),
        ("fabric.mod.json",
            """{"id":"demo_fabric","name":"Fabric 演示","version":"2.0.0","icon":"assets/demo/icon.png"}"""),
        ("assets/demo/icon.png", "PNG"));

    // Fabric：icon 写成 {1x,2x} 对象（少数模组这么干）
    MakeJar(Path.Combine(jarRoot, "fabric_obj.jar"),
        ("fabric.mod.json",
            """{"id":"demo_obj","name":"对象图标","version":"3.0.0","icon":{"2x":"assets/x/icon_2x.png"}}"""),
        ("assets/x/icon_2x.png", "PNG"));

    // 1.12 老 Forge：mcmod.info
    MakeJar(Path.Combine(jarRoot, "legacy.jar"),
        ("mcmod.info",
            """[{"modid":"demo_legacy","name":"老版演示","version":"0.1","logoFile":"legacy.png"}]"""),
        ("legacy.png", "PNG"));

    // 元数据都没有：不该崩，名字退文件名
    MakeJar(Path.Combine(jarRoot, "bare.jar"), ("readme.txt", "nothing here"));

    var metas = ModScanner.Scan(jarRoot, ContentKind.Mod).ToDictionary(m => m.FileName);
    Check("NeoForge mods.toml：modId / 显示名 / 版本",
        metas["neoforge.jar"] is { ModId: "demo", Name: "演示模组", Version: "1.2.3" });
    Check("NeoForge mods.toml：读到 logoFile（含行尾注释也认）",
        metas["neoforge.jar"].LogoEntry == "logo.png",
        metas["neoforge.jar"].LogoEntry);
    Check("Fabric：icon 字符串",
        metas["fabric.jar"] is { ModId: "demo_fabric", LogoEntry: "assets/demo/icon.png" },
        metas["fabric.jar"].LogoEntry);
    Check("Fabric：icon 对象取第一个值",
        metas["fabric_obj.jar"].LogoEntry == "assets/x/icon_2x.png",
        metas["fabric_obj.jar"].LogoEntry);
    Check("老版 mcmod.info：modid / logoFile",
        metas["legacy.jar"] is { ModId: "demo_legacy", LogoEntry: "legacy.png" },
        metas["legacy.jar"].LogoEntry);
    Check("没有元数据的 jar：不崩，显示名退文件名",
        metas["bare.jar"] is { ModId: null, LogoEntry: null }
        && metas["bare.jar"].DisplayName == "bare.jar");

    // 从 jar 里抽图标（PCL 同款做法：抽出来缓存成本地文件）
    var key = "smoke|" + Guid.NewGuid().ToString("N")[..8];
    var iconFile = ModIconCache.EnsureFromJar(Path.Combine(jarRoot, "neoforge.jar"), "logo.png", key);
    Check("能从 jar 抽出图标并落本地缓存",
        iconFile != null && File.Exists(iconFile) && new FileInfo(iconFile).Length == 3);
    Check("同一个 key 第二次直接命中缓存（不重复抽）",
        ModIconCache.EnsureFromJar(Path.Combine(jarRoot, "neoforge.jar"), "logo.png", key) == iconFile);
    Check("jar 里没这条目就返回 null",
        ModIconCache.EnsureFromJar(Path.Combine(jarRoot, "neoforge.jar"), "不存在.png", "smoke|miss") == null);
}
finally
{
    try { Directory.Delete(jarRoot, true); } catch { }
}

Console.WriteLine("== 23. 资源包 / 光影的显示名与图标 ==");
Check("组件：纯字符串",
    ModScanner.ComponentText(JsonValue.Create("你好")!) == "你好");
Check("组件：{text, color, bold} 只取 text",
    ModScanner.ComponentText(JsonNode.Parse("""{"text":"By 零雾","color":"#ffffff","bold":true}"""))
        == "By 零雾");
Check("组件：数组逐项拼接（这就是之前标题变 JSON 的那种包）",
    ModScanner.ComponentText(JsonNode.Parse(
        """[{"text":"By Fogg05 ","color":"#fff"},{"text":"优先级：1","color":"#54fcfc"}]"""))
        == "By Fogg05 优先级：1",
    ModScanner.ComponentText(JsonNode.Parse(
        """[{"text":"By Fogg05 ","color":"#fff"},{"text":"优先级：1","color":"#54fcfc"}]""")));
Check("组件：{text, extra[]} 递归拼",
    ModScanner.ComponentText(JsonNode.Parse("""{"text":"A","extra":[{"text":"B"},{"text":"C"}]}"""))
        == "ABC");
Check("组件：只有 translate 的不把键名怼给用户",
    ModScanner.ComponentText(JsonNode.Parse("""{"translate":"pack.description"}""")) == null);
Check("组件：数字/布尔当字符串用",
    ModScanner.ComponentText(JsonValue.Create(42)!) == "42");
Check("剥掉颜色码",
    ModScanner.StripFormatCodes("!!\u00A7r\u00A7f\u00A7l 〇五红显 05RD \u00A77- 2025-10-02 \u00A70").Trim()
        == "!! 〇五红显 05RD - 2025-10-02",
    ModScanner.StripFormatCodes("!!\u00A7r\u00A7f\u00A7l 〇五红显 05RD \u00A77- 2025-10-02 \u00A70"));

var packRoot = Path.Combine(Path.GetTempPath(), "amcl-pack-" + Guid.NewGuid().ToString("N")[..8]);
try
{
    // 按真实的实例目录结构摆：<game>/resourcepacks/*.zip、<game>/shaderpacks/*.zip
    // 走的就是实例详情页用的那条 ContentScanner 链路
    Directory.CreateDirectory(Path.Combine(packRoot, "resourcepacks"));
    Directory.CreateDirectory(Path.Combine(packRoot, "shaderpacks"));

    // 资源包：description 是组件数组 + 根目录有 pack.png
    using (var zip = ZipFile.Open(Path.Combine(packRoot, "resourcepacks", "pack.zip"), ZipArchiveMode.Create))
    {
        var meta = zip.CreateEntry("pack.mcmeta");
        using (var w = new StreamWriter(meta.Open()))
            w.Write("""
            {"pack":{"pack_format":15,"description":[
              {"text":"By Fogg05 ","color":"#ffffff","bold":true},
              {"text":"优先级：1","color":"#54fcfc"}]}}
            """);
        var png = zip.CreateEntry("pack.png");
        using var p = png.Open();
        p.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, 0, 4);
    }

    // 光影包：没有 pack.mcmeta 也没有 pack.png（真实情况就是这样）
    using (var zip = ZipFile.Open(Path.Combine(packRoot, "shaderpacks", "shader.zip"), ZipArchiveMode.Create))
    {
        var e = zip.CreateEntry("shaders/tex/dirt.png");
        using var s = e.Open();
        s.Write(new byte[] { 1, 2, 3 }, 0, 3);
    }

    const string PackDesc = "By Fogg05 优先级：1";
    Check("组件拍平：数组描述不会变成 JSON（这就是之前标题里那坨东西）",
        ModScanner.ComponentText(JsonNode.Parse(
            """{"pack":{"description":[{"text":"By Fogg05 ","color":"#fff"},{"text":"优先级：1"}]}}""")
            ?.At("pack.description")) == PackDesc,
        ModScanner.ComponentText(JsonNode.Parse(
            """{"pack":{"description":[{"text":"By Fogg05 ","color":"#fff"},{"text":"优先级：1"}]}}""")
            ?.At("pack.description")));

    var packs = ContentScanner.Scan(packRoot, ContentArea.ResourcePack);
    Check("资源包：标题用文件名（描述是作者署名，35 个包会撞车）",
        packs.Count == 1 && packs[0].DisplayTitle == "pack.zip", "count=" + packs.Count);
    Check("资源包：副标题带描述 + 格式 + 体积",
        packs.Count == 1 && packs[0].Subtitle.Contains(PackDesc)
        && packs[0].Subtitle.Contains("格式 15") && packs[0].Subtitle.Contains("B"),
        packs.Count == 1 ? packs[0].Subtitle : "(空)");
    Check("资源包：认出 pack.png 当图标", packs.Count == 1 && packs[0].LogoEntry == "pack.png");

    var shaders = ContentScanner.Scan(packRoot, ContentArea.ShaderPack);
    Check("光影包：没有图标元数据时 LogoEntry 为空（UI 会显示占位字形）",
        shaders.Count == 1 && shaders[0].LogoEntry == null && shaders[0].DisplayTitle == "shader.zip",
        shaders.Count == 1 ? shaders[0].DisplayTitle : "(空)");

    // 真包里抽一次图标
    var packIcon = ModIconCache.EnsureFromJar(
        Path.Combine(packRoot, "resourcepacks", "pack.zip"), "pack.png", "smoke|pack");
    Check("资源包 pack.png 能抽出来", packIcon != null && File.Exists(packIcon));
}
finally
{
    try { Directory.Delete(packRoot, true); } catch { }
}

Console.WriteLine("== 24. § 格式码按 MC 规则解析 ==");
Check("颜色码：§a 生效",
    McFormat.Parse("\u00A7a绿色") is [{ Color: "a", Text: "绿色" }]);
Check("粗体后接颜色：颜色会清掉粗体（原版规则）",
    McFormat.Parse("\u00A7l粗\u00A7a细") is [_, { Bold: false, Color: "a" }]);
var resetSegs = McFormat.Parse("\u00A7l\u00A7f粗白\u00A7r普通");
Check("§r 重置全部（且颜色码本身会清掉粗体——原版规则）",
    resetSegs.Count == 2
    && resetSegs[0].Color == "f" && !resetSegs[0].Bold
    && !resetSegs[1].Bold && resetSegs[1].Color == null,
    string.Join(" | ", resetSegs.Select(x => $"{x.Text}({x.Color},{(x.Bold ? "B" : "-")})")));
Check("非法代码：§ 原样保留（原版行为）",
    McFormat.Strip("\u00A7x不是码") == "\u00A7x不是码",
    McFormat.Strip("\u00A7x不是码"));
Check("结尾孤零零一个 §：当普通字符",
    McFormat.Strip("结尾\u00A7") == "结尾\u00A7");
Check("基岩版 RGB：§x§R§R§G§G§B§B",
    McFormat.Parse("\u00A7x\u00A7F\u00A7F\u00A7A\u00A7A\u00A70\u00A70橙色")
        is [{ ColorHex: "#FFAA00" }]);
Check("Java 插件 RGB：§#FFAA00",
    McFormat.Parse("\u00A7#FFAA00橙色") is [{ ColorHex: "#FFAA00" }]);
var packNameSegs = McFormat.Parse("!!\u00A7r\u00A7f\u00A7l 〇五红显 05RD \u00A77- 2025-10-02 \u00A70");
Check("真实资源包名：!! 后面是白色粗体，日期段是灰色",
    packNameSegs.Count >= 3
    && packNameSegs[1] is { Bold: true, Color: "f" }
    && packNameSegs.Any(s => s.Color == "7"),
    string.Join(" | ", packNameSegs.Select(s => $"{s.Text}({s.Color},{(s.Bold ? "B" : "-")})")));
Check("无格式码就是一段普通文本",
    McFormat.Parse("普通名字") is [{ Color: null, Bold: false, Text: "普通名字" }]);

Console.WriteLine("== 25. 下载依赖链 ==");
var versionsJson = JsonNode.Parse("""
[
  {
    "files": [{"url":"https://cdn.modrinth.com/a.jar","filename":"bigmod-1.0.jar","size":10,"primary":true}],
    "dependencies": [
      {"project_id":"AABBCCDD","dependency_type":"required"},
      {"project_id":"EEEEFFFF","dependency_type":"embedded"},
      {"project_id":"","dependency_type":"required"}
    ]
  },
  {
    "files": [{"url":"https://cdn.modrinth.com/b.jar","filename":"plainmod-2.0.jar","size":5,"primary":true}],
    "dependencies": []
  }
]
""")!.AsArray();
var parsed = ModrinthClient.ParseVersions(versionsJson);
Check("版本 JSON 解析：文件与依赖都拿到",
    parsed.Count == 2 && parsed[0].FileName == "bigmod-1.0.jar");
Check("必需依赖：只要 required 且带 project_id 的（embedded/空 id 不算）",
    parsed[0].RequiredDependencyIds.SequenceEqual(["AABBCCDD"]),
    string.Join(",", parsed[0].RequiredDependencyIds));
Check("没有依赖声明的版本：RequiredDependencyIds 为空不炸",
    parsed[1].RequiredDependencyIds.Any() == false);

// ---------- 梦鱼部署包识别 / 验签（真实样本） ----------
var dfsZip = @"D:\Users\SeveEpoch\Desktop\purpur-player-deployment-26.2_0.19.4_6-0.3.5-windows-x64.zip";
if (File.Exists(dfsZip))
{
    Console.WriteLine("== 26. 梦鱼部署包 ==");
    var pack = AMCL.Core.ServerPack.DeploymentPackage.Inspect(dfsZip);
    Check("部署包能被识别（绑定 + 清单 + 签名齐备）", pack != null);
    if (pack != null)
    {
        Check("项目绑定解析正确",
            pack.Binding.ProjectId == "purpur"
            && pack.Binding.BaseUrl.StartsWith("http")
            && pack.Binding.PublicKey.Length > 40);
        Check("清单 Ed25519 签名校验通过", pack.VerifySignature());
        Check("版本 id 由清单推出（非空、去扩展名）",
            !string.IsNullOrEmpty(pack.VersionId) && !pack.VersionId.EndsWith(".json"));
        Check("版本 JSON 与客户端 jar 都在清单里",
            pack.VersionJsonFile != null && pack.ClientJarFile != null);
        Check("托管文件数量与体积合理（>500 个、>300MB）",
            pack.ManagedFiles.Count > 500 && pack.ManagedBytes > 300L * 1048576);
        Check("非默认可选组会被跳过", pack.DefaultOptionalSkipped > 0);
        Console.WriteLine("      样本: " + pack.Describe());
        Console.WriteLine("      版本 id: " + pack.VersionId
            + " | 版本JSON " + (pack.VersionJsonFile?.Size ?? 0) + "B"
            + " | jar " + ((pack.ClientJarFile?.Size ?? 0) / 1048576.0).ToString("F1") + "MB");
    }
}

// ---------- 27. 梦鱼部署包 → 真正生成一个实例（端到端，含下载） ----------
if (File.Exists(dfsZip))
{
    Console.WriteLine("== 27. 部署包 → 生成实例 ==");
    var tempRoot = Path.Combine(Path.GetTempPath(), "amcl-pack-e2e-" + Guid.NewGuid().ToString("N")[..8]);
    try
    {
        var services = new AMCL.Core.CoreServices(tempRoot);
        var importResult = await AMCL.Core.ServerPack.PackImporter.ImportAsync(
            services, dfsZip, null, CancellationToken.None);
        Check("导入成功", importResult.Ok);
        if (importResult.Ok)
        {
            var pack = AMCL.Core.ServerPack.DeploymentPackage.Inspect(dfsZip)!;
            var versionDir = Path.Combine(tempRoot, "versions", pack.VersionId);
            Check("版本目录已生成", Directory.Exists(versionDir));

            var jsonPath = Path.Combine(versionDir, pack.VersionJsonFile!.Path);
            Check("版本 JSON 已下载且哈希正确",
                File.Exists(jsonPath)
                && AMCL.Core.ServerPack.PackObjectClient.Sha256Of(jsonPath) == pack.VersionJsonFile.Sha256);

            var jarPath = Path.Combine(versionDir, pack.ClientJarFile!.Path);
            Check("客户端 jar 已下载且哈希正确",
                File.Exists(jarPath)
                && AMCL.Core.ServerPack.PackObjectClient.Sha256Of(jarPath) == pack.ClientJarFile.Sha256);

            Check("bootstrap 与玩家端程序都解压到位",
                File.Exists(Path.Combine(versionDir, ".dreamingfish-bootstrap", "bootstrap-agent.jar"))
                && Directory.Exists(Path.Combine(versionDir, pack.Binding.PlayerHome, "app")));

            var saved = AMCL.Core.InstanceStore.Load(tempRoot)
                .FirstOrDefault(i => string.Equals(i.VersionId, pack.VersionId, StringComparison.OrdinalIgnoreCase));
            Check("实例已注册到 instances.json", saved != null);
            if (saved != null)
            {
                Check("GameDir 指向版本目录（版本隔离）",
                    string.Equals(saved.GameDir, versionDir, StringComparison.OrdinalIgnoreCase));
                Check("JVM 参数带 -javaagent（指向 bootstrap-agent.jar）",
                    saved.ExtraJvmArgs != null
                    && saved.ExtraJvmArgs.Contains("-javaagent")
                    && saved.ExtraJvmArgs.Contains("bootstrap-agent.jar"));
                Check("内存默认跟随全局", saved.MemoryAuto);
                Console.WriteLine($"      实例: {saved.Name} | GameDir={saved.GameDir}");
                Console.WriteLine($"      JVM: {saved.ExtraJvmArgs}");
            }
        }
        else
        {
            Console.WriteLine("      导入失败原因: " + importResult.Message);
        }
    }
    finally
    {
        try { Directory.Delete(tempRoot, recursive: true); } catch { /* 清理失败无所谓 */ }
    }
}

// ---------- 28. 整合包识别：Modrinth / CurseForge / 普通包 ----------
{
    Console.WriteLine("== 28. 整合包识别（四种） ==");
    var packTmp = Path.Combine(Path.GetTempPath(), "amcl-pack-probe-" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(packTmp);
    try
    {
        // Modrinth
        var mr = Path.Combine(packTmp, "test.mrpack");
        using (var zip = System.IO.Compression.ZipFile.Open(mr, System.IO.Compression.ZipArchiveMode.Create))
        {
            var e = zip.CreateEntry("modrinth.index.json");
            using var w = new StreamWriter(e.Open());
            w.Write("""
            {
              "name": "Test MR Pack",
              "dependencies": { "minecraft": "1.20.1", "fabric-loader": "0.15.11" },
              "files": [
                { "path": "mods/a.jar", "fileSize": 100, "downloads": ["https://example.com/a.jar"], "env": { "client": "required" } }
              ]
            }
            """);
        }
        var p1 = AMCL.Core.PackImport.PackImportService.Probe(mr);
        Check("识别 Modrinth 包（版本 + 加载器 + 文件数）",
            p1.Kind == AMCL.Core.PackImport.PackKind.Modrinth && p1.McVersion == "1.20.1"
            && p1.LoaderId == "fabric" && p1.FileCount == 1);

        // CurseForge
        var cf = Path.Combine(packTmp, "test-cf.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(cf, System.IO.Compression.ZipArchiveMode.Create))
        {
            var e = zip.CreateEntry("manifest.json");
            using var w = new StreamWriter(e.Open());
            w.Write("""
            {
              "manifestType": "minecraftModpack", "name": "Test CF Pack",
              "minecraft": { "version": "1.21.1", "modLoaders": [{ "id": "neoforge-21.1.80", "primary": true }] },
              "files": [ { "projectID": 111, "fileID": 222, "required": true } ]
            }
            """);
        }
        var p2 = AMCL.Core.PackImport.PackImportService.Probe(cf);
        Check("识别 CurseForge 包（primary 加载器解析）",
            p2.Kind == AMCL.Core.PackImport.PackKind.CurseForge && p2.McVersion == "1.21.1"
            && p2.LoaderId == "neoforge" && p2.LoaderVersion == "21.1.80" && p2.FileCount == 1);

        // 普通实例包
        var plain = Path.Combine(packTmp, "plain.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(plain, System.IO.Compression.ZipArchiveMode.Create))
        {
            void Put(string name, string content)
            {
                var e = zip.CreateEntry(name);
                using var w = new StreamWriter(e.Open());
                w.Write(content);
            }
            Put("mods/example.jar", "jar-bytes");
            Put("config/test.txt", "cfg");
            Put("options.txt", "lang:zh_CN");
        }
        var p3 = AMCL.Core.PackImport.PackImportService.Probe(plain);
        Check("识别普通整合包（无版本信息但含 mods）",
            p3.Kind == AMCL.Core.PackImport.PackKind.PlainInstance && p3.McVersion == null);

        // 含版本目录的普通包
        var withVer = Path.Combine(packTmp, "withver.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(withVer, System.IO.Compression.ZipArchiveMode.Create))
        {
            var e = zip.CreateEntry("versions/1.20.1-Fabric_0.15.11/1.20.1-Fabric_0.15.11.json");
            using var w = new StreamWriter(e.Open());
            w.Write("""{ "id": "1.20.1-Fabric_0.15.11", "mainClass": "net.fabricmc.loader.impl.launch.knot.KnotClient" }""");
        }
        var p4 = AMCL.Core.PackImport.PackImportService.Probe(withVer);
        Check("识别含版本目录的普通包（版本 id + 加载器）",
            p4.Kind == AMCL.Core.PackImport.PackKind.PlainInstance
            && p4.McVersion == "1.20.1-Fabric_0.15.11" && p4.LoaderId == "fabric");

        // ---------- 29. 普通包真正导入 ----------
        Console.WriteLine("== 29. 普通整合包 → 生成实例 ==");
        var baseDir = Path.Combine(packTmp, "game");
        var services = new AMCL.Core.CoreServices(baseDir);
        var importResult = await AMCL.Core.PackImport.PackInstaller.ImportAsync(
            services, plain, p3, null, CancellationToken.None);
        Check("导入成功", importResult.Ok);
        var saved = AMCL.Core.InstanceStore.Load(baseDir).FirstOrDefault();
        Check("实例已注册（GameDir 在 games 下）",
            saved != null && saved.GameDir != null && saved.GameDir.Contains("games"
                + Path.DirectorySeparatorChar));
        Check("mods / config / options.txt 都解压到位",
            saved != null && File.Exists(Path.Combine(saved.GameDir!, "mods", "example.jar"))
            && File.Exists(Path.Combine(saved.GameDir!, "options.txt")));
        Check("没有版本信息时提示用户后续选择版本",
            importResult.Message.Contains("没有版本信息"));
        if (saved != null) Console.WriteLine("      实例: " + saved.Name + " | GameDir=" + saved.GameDir);
    }
    finally
    {
        try { Directory.Delete(packTmp, recursive: true); } catch { /* 忽略 */ }
    }
}

// ---------- 30. 线上取清单 + 验签（真实服务器，网络不通则跳过） ----------
{
    Console.WriteLine("== 30. 线上清单与验签 ==");
    var zip = @"D:\Users\SeveEpoch\Desktop\purpur-player-deployment-26.2_0.19.4_6-0.3.5-windows-x64.zip";
    if (!File.Exists(zip))
    {
        Console.WriteLine("      (样本 zip 不在了，跳过)");
    }
    else
    {
        var (binding, msg) = AMCL.Core.ServerPack.PackBindService.ReadBinding(zip);
        Check("从部署包里读出绑定", binding != null);
        if (binding != null)
        {
            var latest = await AMCL.Core.ServerPack.PackManifestClient
                .FetchLatestAsync(binding, CancellationToken.None);
            if (!latest.Ok && (latest.Message.Contains("连不上") || latest.Message.Contains("HTTP")))
            {
                Console.WriteLine("      (服务器不可达，跳过线上断言): " + latest.Message);
            }
            else
            {
                Check("线上清单验签通过: " + latest.Message, latest.Ok);
                if (latest.Manifest is { } m)
                {
                    Check("项目 id 一致", m.ProjectId == binding.ProjectId);
                    Check("能力集合都在我们声明范围内",
                        m.RequiredCapabilities.All(c => AMCL.Core.ServerPack.PackManifestClient
                            .SupportedCapabilities.Contains(c)));
                    Check("清单里有文件（>500）", m.Files.Count > 500);
                    Check("序列号有效（>=13）", m.Sequence >= 13);
                    Console.WriteLine("      " + AMCL.Core.ServerPack.PackBindService
                        .Describe(m).Replace("\n", " | "));
                    Console.WriteLine("      能力: " + string.Join(",", m.RequiredCapabilities)
                        + " | manifestSha256=" + latest.ManifestSha256?[..12] + "…");
                }
            }
        }
    }
}

await AMCL.Core.Smoke.PackEngineTests.RunAsync((name, ok, detail) => Check(name, ok, detail));

Console.WriteLine();
Console.WriteLine(failed == 0 && skipped == 0
    ? "ALL SMOKE OK"
    : failed == 0
        ? $"SMOKE OK（{skipped} 项网络跳过）"
        : $"{failed} FAILURES / {skipped} SKIPPED");
return failed == 0 ? 0 : 1;
