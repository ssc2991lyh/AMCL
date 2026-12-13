using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AMCL.Core;

/// <summary>启动结果。</summary>
public sealed class LaunchResult
{
    /// <summary>
    /// 游戏进程。<b>只有「导出启动脚本」和「测试游戏」这两条 dry-run 路径会返回 null</b>
    /// ——它们只组装参数、不起进程，调用方拿到 null 时别去碰它。
    /// </summary>
    public Process? Process { get; init; }

    public required string LogFile { get; init; }
    public required List<string> Command { get; init; }
    public required string GameDir { get; init; }

    /// <summary>这次用的是哪个 java.exe（测试游戏 / 导出脚本要显示出来）。</summary>
    public string JavaPath { get; init; } = "";

    /// <summary>dry-run：只组装了命令行，没有真的启动。</summary>
    public bool IsDryRun => Process == null;
}

/// <summary>
/// 游戏进程已退出（还没等到窗口就没了）。
/// <para>⚠️ 这个异常存在的理由：以前只要 <see cref="Process.Start"/> 成功就当启动成功，
/// 而 java 因为 classpath 重复库 / Mod 冲突 / Java 版本不对秒退时，用户看到的是
/// 「游戏进程已启动」——完全被误导（2026-11-16 的 ASM 重复事故就是这么骗过去的）。
/// PCL 的做法也是不认「进程起来了」，只认「窗口出现了」。</para>
/// </summary>
public sealed class GameExitedException : Exception
{
    public int ExitCode { get; }

    public string LogFile { get; }

    /// <summary>日志末尾若干行（已去掉空行），直接给用户看。</summary>
    public string LogTail { get; }

    public GameExitedException(int exitCode, string logFile, string logTail)
        : base($"游戏进程已退出（退出码 {exitCode}）")
    {
        ExitCode = exitCode;
        LogFile = logFile;
        LogTail = logTail;
    }

    /// <summary>给用户看的一段话（三个启动入口共用，免得文案三处漂移）。</summary>
    public string ToUserMessage() =>
        $"游戏启动后自己退出了（退出码 {ExitCode}），没等到游戏窗口。\n" +
        "最常见的原因：Mod 冲突、Java 版本不匹配、classpath 里有重复库。\n\n" +
        $"日志文件：{LogFile}\n\n—— 日志末尾 ——\n{LogTail}";
}

/// <summary>等窗口等到超时（进程还活着，但一直没出窗口）。</summary>
public sealed class GameWindowTimeoutException : Exception
{
    public string LogFile { get; }

    public string LogTail { get; }

    public GameWindowTimeoutException(TimeSpan waited, string logFile, string logTail)
        : base($"等了 {waited.TotalSeconds:0} 秒还没出现游戏窗口")
    {
        LogFile = logFile;
        LogTail = logTail;
    }

    /// <summary>给用户看的一段话（三个启动入口共用）。</summary>
    public string ToUserMessage() =>
        $"游戏进程还活着，但{Message}，可能卡在 Mod 加载或显卡初始化。\n" +
        "如果机器慢，可以关掉别的程序再试一次。\n\n" +
        $"日志文件：{LogFile}\n\n—— 日志末尾 ——\n{LogTail}";
}

/// <summary>
/// 组装 JVM 参数并用 Process 启动 Minecraft。
/// 与 Java 版 GameLauncher 对应，新增：
///  · 启动前按版本 JSON 的 javaVersion.majorVersion 选择合适 Java（玩家自装，见 JavaDetector）
///  · 新版 arguments 里的 {rules, value} 条件参数完整支持（Java 版 v0.1 未处理）
///  · 内存上限由实例配置传入
///  · GC / 编码 / Log4j 防御 / authlib-injector / 自动进服 / 自定义 JVM 参数
///    全部照搬 PCL2（Meloong-Git/PCL ModLaunch.vb）默认策略，2026-10-24 逐行核对移植：
///      - GC：Java 15+ 用 ZGC（21/22 显式分代，23+ 默认分代），14- 用 G1GC 调优组；
///            Win10 1809 以下不支持 ZGC 自动退 G1GC；Java 24+ 加 CompactObjectHeaders
///      - 编码：Java 18+ 加 -Dfile.encoding=COMPAT；stdout/stderr 编码按 Java 19 分界
///            （19 前 sun.stdout.encoding，19 起 stdout.encoding），值取系统 ANSI 编码
///      - 外置登录：-javaagent:authlib-injector.jar=API根 + side=client + prefetched
///      - 自动进服：发布时间晚于 2023-04-04（1.19.4+）走 --quickPlayMultiplayer，老的走 --server/--port
/// </summary>
public class GameLauncher
{
    /// <summary>QuickPlay 参数分界：发布时间晚于该日期的版本才认 --quickPlayMultiplayer（PCL 同款）。</summary>
    private static readonly DateTime QuickPlayCutoff = new(2023, 4, 4, 0, 0, 0, DateTimeKind.Utc);

    private string _baseDir;
    private readonly AuthManager _auth;

    /// <summary>设置页手动指定的 java.exe（空 = 自动检测），支持热更新。</summary>
    public string ManualJavaPath { get; set; }

    /// <summary>Java 管理页设的默认 java.exe（多份满足时优先；空 = 纯自动），支持热更新。</summary>
    public string PreferredJavaPath { get; set; } = "";

    /// <summary>Java 管理页手工添加的 java.exe（可能装在自动扫描覆盖不到的目录），支持热更新。</summary>
    public IReadOnlyList<string> ExtraJavaPaths { get; set; } = Array.Empty<string>();

    /// <summary>设置引用（服务器地址 / 自定义 JVM 参数；由 CoreServices 挂接，热更新生效）。</summary>
    public AppSettings? Settings { get; set; }

    public GameLauncher(string baseDir, AuthManager auth, string? manualJavaPath = null)
    {
        _baseDir = baseDir;
        _auth = auth;
        ManualJavaPath = manualJavaPath ?? "";
    }


    /// <summary>运行期换根（实例文件夹热切换）。</summary>
    public void SetRoot(string baseDir) => _baseDir = baseDir;

    /// <summary>启动游戏。要求版本已下载（client.jar 与 libraries 存在）。</summary>
    /// <param name="javaPathOverride">实例级指定的 java.exe（覆盖设置页的手动路径）。</param>
    /// <param name="extraJvmArgs">实例级额外 JVM 参数，追加在全局自定义参数之后。</param>
    /// <param name="windowWidth">游戏窗口宽（0 = 版本默认 854）。</param>
    /// <param name="windowHeight">游戏窗口高（0 = 版本默认 480）。</param>
    public async Task<LaunchResult> LaunchAsync(string versionId, JsonObject detail, string gameName,
        int memoryMb = 2048, string? javaPathOverride = null, string? extraJvmArgs = null,
        int windowWidth = 0, int windowHeight = 0, string? gameDirOverride = null,
        string? exportScriptPath = null, bool dryRun = false, string? serverAddressOverride = null)
    {
        var account = _auth.Current ?? throw new IOException("请先登录（输入离线昵称）");

        var vDir = Path.Combine(_baseDir, "versions", versionId);
        var clientJar = Path.Combine(vDir, versionId + ".jar");
        if (!File.Exists(clientJar)) throw new IOException("版本尚未下载: " + versionId);

        // 0. 按版本需求选择 Java（实例指定 > 设置页手动 > 自动检测；找不到直接抛，UI 弹引导）
        var manual = string.IsNullOrWhiteSpace(javaPathOverride) ? ManualJavaPath : javaPathOverride;
        var java = JavaDetector.Resolve(detail, manual, PreferredJavaPath, ExtraJavaPaths)
                   ?? throw new JavaNotInstalledException(JavaDetector.RequiredMajor(detail));

        // 1. classpath：client.jar + 版本 JSON 里声明的库
        // ⚠️ 以前是「libraries 下全部 *.jar 递归」：一个装了很多版本的 .minecraft 有 500+ 个 jar，
        //    classpath 拼出来 4.9 万字符，CreateProcess 直接失败——「文件名或扩展名太长」
        //    （ERROR_FILENAME_EXCEDRANGE；Windows 命令行上限 32767）。2026-11-16 启动
        //    1.21.10-Fabric 时撞上。现在只取本版本声明、且规则允许的 artifact：
        //    既短，也不会把别的版本的同名库混进来。
        var classpath = new List<string> { clientJar };
        var libDir = Path.Combine(_baseDir, "libraries");
        var declared = 0;

        // ⚠️ 同 group:artifact 的多版本必须去重，否则 Fabric 直接拒绝启动。
        //    2026-11-16 实测：1.21.10-Fabric_0.18.4 的版本 JSON（PCL 生成的扁平清单）里
        //    同时列了 org.ow2.asm:asm:9.6（MC 自带）和 9.9（Fabric Loader 要的），两个 jar
        //    都在 classpath 上 → Fabric 的 LoaderUtil.verifyClasspath 抛
        //    "duplicate ASM classes found on classpath" → ExceptionInInitializerError，
        //    进程秒退、启动器却以为启动成功（日志里连报错都没有）。
        //    规则：同键留**版本更高**的那个，位置沿用第一次出现的位置（classpath 顺序有意义）。
        var cpKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // key -> classpath 下标
        var cpVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var libNode in detail.Arr("libraries"))
        {
            if (libNode is not JsonObject lib || !RuleGroupAllows(lib)) continue;
            var artifactPath = lib.StrAt("downloads.artifact.path") ?? LibPathFromName(lib.Str("name"));
            if (string.IsNullOrEmpty(artifactPath)) continue;
            var full = Path.Combine(libDir, artifactPath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full)) continue;

            var name = lib.Str("name");
            var key = LibKey(name);
            if (key != null && cpKeys.TryGetValue(key, out var at))
            {
                var old = cpVersions[key];
                var now = LibVersion(name);
                if (CompareLibVersion(now, old) > 0)
                {
                    classpath[at] = full;      // 高版本顶替，位置不变
                    cpVersions[key] = now;
                    Helpers.DebugLog.Write($"classpath: {key} {old} → {now}（同键去重，保留高版本）");
                }
                else
                {
                    Helpers.DebugLog.Write($"classpath: 丢弃重复的 {key} {now}（已有 {old}）");
                }
                continue;
            }

            classpath.Add(full);
            if (key != null)
            {
                cpKeys[key] = classpath.Count - 1;
                cpVersions[key] = LibVersion(name);
            }
            declared++;
        }
        if (declared == 0 && Directory.Exists(libDir))
        {
            // 兜底：极老的版本 JSON 没有 downloads.artifact，退回全量扫描（命令行长度交给 @argfile）
            classpath.AddRange(Directory.EnumerateFiles(libDir, "*.jar", SearchOption.AllDirectories));
        }
        var cp = string.Join(Path.PathSeparator, classpath.Select(Path.GetFullPath));

        // 2. natives 目录：lwjgl 的 dll 必须落地到目录里，光在 classpath 上找不到
        var nativesDir = Path.Combine(vDir, "natives");
        Directory.CreateDirectory(nativesDir);
        ExtractNatives(detail, libDir, nativesDir);

        // 3. 游戏与资源目录
        var instanceDirName = string.IsNullOrWhiteSpace(gameName) ? versionId : gameName;
        // 实例写死了游戏目录就用它（从现成 .minecraft 导入的版本：开了版本隔离就是
        // versions\<id>，否则是 .minecraft 根）；没写死才用本启动器自己的 games\<实例名>。
        var gameDir = !string.IsNullOrWhiteSpace(gameDirOverride) && Directory.Exists(gameDirOverride)
            ? gameDirOverride!
            : Path.Combine(_baseDir, "games", instanceDirName);
        Directory.CreateDirectory(gameDir);
        var assetsRoot = Path.Combine(_baseDir, "assets");
        Directory.CreateDirectory(assetsRoot);

        // 4. 参数组装
        var legacy = detail["arguments"] == null; // 旧版 minecraftArguments（无 arguments 节点）
        var gameArgs = BuildGameArgs(detail, versionId, account, gameDir, assetsRoot, nativesDir, cp,
            windowWidth > 0 ? windowWidth : 854,
            windowHeight > 0 ? windowHeight : 480);
        var mainClass = detail.StrAt("mainClass") ?? "net.minecraft.client.main.Main";

        var command = new List<string> { java.JavaPath };
        // 4a. JVM 段：-cp / 内存 / Log4j 防御 / GC / 编码（PCL 默认策略）
        command.AddRange(BuildJvmArgs(java.MajorVersion, memoryMb, legacy, cp, Path.GetFullPath(nativesDir)));
        // 4b. 外置登录（Yggdrasil）：authlib-injector javaagent，游戏内皮肤/完整会话靠它
        if (account.LoginType == LoginType.Yggdrasil
            && !string.IsNullOrWhiteSpace(account.YggdrasilRoot))
        {
            await AddAuthlibInjectorAsync(command, account.YggdrasilRoot!, java.MajorVersion)
                .ConfigureAwait(false);
        }
        // 4b'. 离线账户装了自定义皮肤（哥哥 2026-12-13 要求支持）：本机 profile 服务 + authlib-injector，
        //      游戏从 localhost 查档案拿皮肤（PCL「离线皮肤」同款思路）
        else if (account.LoginType == LoginType.Offline
                 && !string.IsNullOrWhiteSpace(account.OfflineSkinPath))
        {
            var root = OfflineSkinServer.Register(account.Uuid, account.Name, account.OfflineSkinPath!);
            if (root != null)
                await AddAuthlibInjectorAsync(command, root, java.MajorVersion).ConfigureAwait(false);
        }
        // 4c. 自定义 JVM 参数（先全局，再实例级；追加在内置调优之后）
        command.AddRange(SplitArgs(Settings?.CustomJvmArgs));
        command.AddRange(SplitArgs(extraJvmArgs));
        // 4d. 去重：同名参数保留最后一次出现（玩家自定义覆盖内置，PCL 同款思路）
        DeduplicateFlags(command);

        // 4e. 主类 + 游戏参数 + 自动进服
        command.Add(mainClass);
        command.AddRange(gameArgs);
        // 实例级服务器地址优先（每实例设置，2026-12-13），没填才回退全局存量配置
        AddAutoJoinServer(command, detail,
            string.IsNullOrWhiteSpace(serverAddressOverride) ? Settings?.ServerAddress : serverAddressOverride);

        var logFile = Path.Combine(_baseDir, "run.log");

        // 4f. 只组装、不起进程：导出启动脚本 / 测试游戏都走这条（PCL 的 SaveBatch 同款思路）。
        //     好处是脚本/测试用的参数和真启动**完全同一条代码路径**，不会出现
        //     「导出的 bat 跟自己启动的行为不一样」这种鬼问题。
        if (!string.IsNullOrWhiteSpace(exportScriptPath) || dryRun)
        {
            if (!string.IsNullOrWhiteSpace(exportScriptPath))
                WriteLaunchScript(exportScriptPath!, java.JavaPath, gameDir, command);
            Helpers.DebugLog.Write(
                $"启动: dry-run 组装完成 java={java.JavaPath} args={command.Count - 1} " +
                $"script={exportScriptPath ?? "(无)"}");
            return new LaunchResult
            {
                Process = null,
                LogFile = logFile,
                Command = command,
                GameDir = gameDir,
                JavaPath = java.JavaPath,
            };
        }

        var psi = new ProcessStartInfo
        {
            FileName = java.JavaPath,
            WorkingDirectory = gameDir,
            UseShellExecute = false,
            // ⚠️ 必须 true：java.exe 是控制台程序，给了窗口就会先冒一个黑框，而且会污染
            //    MainWindowHandle（等窗口时会把控制台当游戏窗口，等于没等）。输出本来就走重定向。
            CreateNoWindow = true,
        };
        // 参数逐个 Add 防空格路径问题。
        // 但整体仍受 Windows 32767 字符命令行上限约束（整合包 -cp 轻松破万），
        // 超了就改走 Java 9+ 的 @argfile：把参数写进文件，命令行只剩一个 @路径。
        var argsLen = command.Skip(1).Sum(a => a.Length + 3);
        if (argsLen > 30000 && java.MajorVersion >= 9)
        {
            var argFile = Path.Combine(_baseDir, "run.args");
            File.WriteAllText(argFile,
                string.Join("\n", command.Skip(1).Select(QuoteArgFile)), new UTF8Encoding(false));
            psi.ArgumentList.Add("@" + argFile);
            Helpers.DebugLog.Write($"启动: 命令行 {argsLen} 字符超限，改用 @{Path.GetFileName(argFile)}");
        }
        else
        {
            foreach (var arg in command.Skip(1)) psi.ArgumentList.Add(arg);
        }
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;

        var process = Process.Start(psi) ?? throw new IOException("进程启动失败");
        _ = PumpOutputAsync(process, logFile);
        return new LaunchResult
        {
            Process = process,
            LogFile = logFile,
            Command = command,
            GameDir = gameDir,
        };
    }

    /// <summary>
    /// 等「游戏窗口真的出现」——PCL 的判定标准，不是「进程起来了」。
    /// <para>逻辑：每 200ms 看一次进程。已退出 → <see cref="GameExitedException"/>（附日志末尾）；
    /// 主窗口句柄非 0 → 成功返回；超过超时（默认 5 分钟）→ <see cref="GameWindowTimeoutException"/>。</para>
    /// <para>⚠️ <see cref="Process.MainWindowHandle"/> 必须靠 <see cref="Process.Refresh"/> 才会刷新，
    /// 而且启动时带了 <c>CreateNoWindow</c>，否则控制台窗口会被当成游戏窗口。</para>
    /// </summary>
    /// <param name="progress">可选：等的时候把「已等 N 秒」报给进度遮罩。</param>
    public static async Task WaitForWindowAsync(Process process, string logFile,
        IProgress<LaunchProgressInfo>? progress = null, TimeSpan? timeout = null)
    {
        var limit = timeout ?? TimeSpan.FromMinutes(5);
        var sw = Stopwatch.StartNew();
        var nextReport = TimeSpan.Zero;

        while (true)
        {
            if (process.HasExited)
            {
                var tail = ReadLogTail(logFile);
                Helpers.DebugLog.Write($"启动: 进程在窗口出现前退出 code={process.ExitCode}");
                throw new GameExitedException(process.ExitCode, logFile, tail);
            }

            process.Refresh();
            if (process.MainWindowHandle != IntPtr.Zero)
            {
                Helpers.DebugLog.Write($"启动: 窗口已出现 {sw.Elapsed.TotalSeconds:0.0} 秒");
                return;
            }

            if (sw.Elapsed > limit)
            {
                Helpers.DebugLog.Write($"启动: 等窗口超时 {limit.TotalSeconds:0} 秒");
                throw new GameWindowTimeoutException(limit, logFile, ReadLogTail(logFile));
            }

            if (sw.Elapsed >= nextReport)
            {
                nextReport = sw.Elapsed + TimeSpan.FromSeconds(2);
                progress?.Report(new(LaunchStage.Window,
                    $"等待游戏窗口出现…（{sw.Elapsed.TotalSeconds:0} 秒）", null));
            }

            try
            {
                await Task.Delay(200).ConfigureAwait(false);
            }
            catch (TaskCanceledException)
            {
                return; // 没人取消，兜底别让循环炸掉
            }
        }
    }

    /// <summary>读日志末尾几行（日志正被泵写入，必须带 FileShare.ReadWrite 打开）。</summary>
    public static string ReadLogTail(string logFile, int lines = 12)
    {
        try
        {
            if (!File.Exists(logFile)) return "(日志还没写出来)";
            using var fs = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            var all = reader.ReadToEnd()
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return all.Length == 0 ? "(日志为空)" : string.Join('\n', all.TakeLast(lines));
        }
        catch (Exception ex)
        {
            return "(读日志失败: " + ex.Message + ")";
        }
    }

    /// <summary>把游戏 stdout/stderr 异步泵到日志文件（append）。</summary>
    private static async Task PumpOutputAsync(Process process, string logFile)
    {
        try
        {
            await using var fs = new FileStream(logFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            await using var writer = new StreamWriter(fs, Encoding.UTF8) { AutoFlush = true };
            var outTask = Task.Run(async () =>
            {
                string? line;
                while ((line = await process.StandardOutput.ReadLineAsync()) != null)
                {
                    await writer.WriteLineAsync(line);
                }
            });
            var errTask = Task.Run(async () =>
            {
                string? line;
                while ((line = await process.StandardError.ReadLineAsync()) != null)
                {
                    await writer.WriteLineAsync("[STDERR] " + line);
                }
            });
            await Task.WhenAll(outTask, errTask);
        }
        catch
        {
            // 日志泵挂掉不影响游戏本身
        }
    }

    // ==================== JVM 参数装配（PCL ModLaunch 同款） ====================

    /// <summary>
    /// 组装 JVM 参数：-cp / -Djava.library.path / -Xmx / Log4j 防御 / GC 调优 / 编码。
    /// GC 与编码的选择只看 Java 主版本（不看内存大小），与 PCL 默认策略一致。
    /// </summary>
    internal static List<string> BuildJvmArgs(int javaMajor, int memoryMb, bool legacy, string cp, string nativesDir)
    {
        var jvm = new List<string>
        {
            "-cp", cp,
            "-Djava.library.path=" + nativesDir,
            $"-Xmx{memoryMb}M",
        };

        if (legacy)
        {
            // 老版本 MC 的 Intel 显卡崩溃规避（堆转储文件名触发的 MojangTricks，PCL 同款）
            jvm.Add("-XX:HeapDumpPath=MojangTricksIntelDriversForPerformance_javaw.exe_minecraft.exe.heapdump");
        }

        // Log4j 漏洞防御（CVE-2021-44228；PCL 同款无条件加）
        jvm.Add("-Dlog4j2.formatMsgNoLookups=true");

        // GC（PCL：Java 15+ ZGC，14- G1GC 调优组；ZGC 需要 Win10 1809+）
        jvm.Add("-XX:+UnlockExperimentalVMOptions");
        if (javaMajor >= 24) jvm.Add("-XX:+UseCompactObjectHeaders"); // JEP 450，24+ 实验特性
        if (javaMajor >= 15 && OsSupportsZgc())
        {
            jvm.Add("-XX:+UseZGC");
            // Java 21/22 需显式开分代 ZGC；23+ 默认分代
            if (javaMajor is 21 or 22) jvm.Add("-XX:+ZGenerational");
        }
        else
        {
            jvm.Add("-XX:+UseG1GC");
            jvm.Add("-XX:G1NewSizePercent=20");
            jvm.Add("-XX:G1ReservePercent=20");
            jvm.Add("-XX:G1HeapRegionSize=32M");
            jvm.Add("-XX:MaxGCPauseMillis=50");
            if (javaMajor <= 7) jvm.Add("-XX:MaxPermSize=512m");
        }

        // 编码（PCL #4700/#5892/#8950/#9241：Java 18+ 默认 UTF-8 会让老 MC / 部分 Mod 中文乱码）
        if (javaMajor >= 18) jvm.Add("-Dfile.encoding=COMPAT");
        var outArg = javaMajor < 19 ? "sun.stdout.encoding" : "stdout.encoding";
        var errArg = javaMajor < 19 ? "sun.stderr.encoding" : "stderr.encoding";
        var encName = ConsoleEncodingName();
        jvm.Add($"-D{outArg}={encName}");
        jvm.Add($"-D{errArg}={encName}");
        return jvm;
    }

    /// <summary>ZGC 需要 Windows 10 1809（build 17763）及以上（PCL 同款检查）。</summary>
    private static bool OsSupportsZgc()
    {
        try
        {
            var v = Environment.OSVersion.Version;
            return v.Major > 10 || (v.Major == 10 && v.Build >= 17763);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>系统 ANSI 编码名（PCL 同款：GB18030 码页对 Java 报 GBK——Java 只认这个别名）。</summary>
    internal static string ConsoleEncodingName()
    {
        try
        {
            var ansi = CultureInfo.CurrentCulture.TextInfo.ANSICodePage;
            var enc = ansi == 936 ? Encoding.GetEncoding(54936) : Encoding.GetEncoding(ansi);
            return enc.CodePage == 54936 ? "GBK" : enc.WebName;
        }
        catch
        {
            return "UTF-8";
        }
    }

    /// <summary>
    /// 外置登录（Yggdrasil）注入 authlib-injector（PCL ModLaunch 同款）：
    ///  -javaagent:&lt;jar&gt;=API根 + -Dauthlibinjector.side=client + prefetched=Base64(API根响应)
    /// 没有它：令牌已传真所以能进 online-mode 服，但游戏内自己/别人全是默认皮肤。
    /// </summary>
    internal async Task AddAuthlibInjectorAsync(List<string> jvm, string root, int javaMajor)
    {
        var jar = AuthlibInjector.Ensure(_baseDir);
        if (jar == null) return; // 释放失败就跳过（不影响启动，只丢游戏内皮肤）
        // 信任 Windows 根证书（部分皮肤站证书链在 Java 默认 cacerts 里不全）
        if (javaMajor >= 6) jvm.Add("-Djavax.net.ssl.trustStoreType=WINDOWS-ROOT");
        jvm.Add($"-javaagent:{jar}={root}");
        jvm.Add("-Dauthlibinjector.side=client");
        // prefetched：agent 启动时不再自己请求 API 根（起服更快、弱网也能起）。
        // PCL 在这里失败直接抛异常拒绝启动；我们选择宽容——拿不到就跳过该属性，agent 自己会拉。
        var prefetched = await PrefetchRootAsync(root).ConfigureAwait(false);
        if (prefetched != null)
            jvm.Add($"-Dauthlibinjector.yggdrasil.prefetched={prefetched}");
    }

    /// <summary>GET 外置登录 API 根并 Base64 化（只收 JSON 元数据；错误页/HTML 宁缺毋滥）。</summary>
    private static async Task<string?> PrefetchRootAsync(string root)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var resp = await Net.Client.GetAsync(root, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
            if (bytes.Length == 0 || bytes[0] != (byte)'{') return null;
            return Convert.ToBase64String(bytes);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>启动后自动进入服务器（PCL 同款）：地址为空不加；1.19.4+ 走 QuickPlay，旧版走 --server/--port。</summary>
    internal static void AddAutoJoinServer(List<string> args, JsonObject detail, string? serverAddress)
    {
        var server = (serverAddress ?? "").Trim();
        if (server.Length == 0) return;
        // 容错：有人会连 http:// 和结尾斜杠一起粘
        if (server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) server = server[8..];
        else if (server.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) server = server[7..];
        server = server.TrimEnd('/');
        if (server.Length == 0) return;

        if (SupportsQuickPlay(detail))
        {
            args.Add("--quickPlayMultiplayer");
            args.Add(server);
        }
        else
        {
            // 老版本：拆主机/端口，默认 25565
            var host = server;
            var port = "25565";
            var colon = server.LastIndexOf(':');
            if (colon > 0)
            {
                host = server[..colon];
                port = server[(colon + 1)..];
            }
            args.Add("--server");
            args.Add(host);
            args.Add("--port");
            args.Add(port);
        }
    }

    /// <summary>版本是否支持 QuickPlay：发布时间晚于 2023-04-04（1.19.4 起）。releaseTime 缺失时按版本号兜底。</summary>
    internal static bool SupportsQuickPlay(JsonObject detail)
    {
        var raw = detail.StrAt("releaseTime");
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt))
            return dt > QuickPlayCutoff;
        // 兜底：部分整合包 JSON 会删 releaseTime，按 1.X.Y 版本号判断
        var id = detail.Str("id") ?? "";
        var m = Regex.Match(id, @"^1\.(\d+)(?:\.(\d+))?");
        if (m.Success
            && int.TryParse(m.Groups[1].Value, out var minor)
            && int.TryParse(m.Groups[2].Success ? m.Groups[2].Value : "0", out var patch))
            return minor > 19 || (minor == 19 && patch >= 4);
        return true; // 认不出就按新版本处理
    }

    /// <summary>按空白切分自定义参数（支持双引号包裹的整体参数）。</summary>
    internal static List<string> SplitArgs(string? raw)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(raw)) return result;
        var i = 0;
        while (i < raw.Length)
        {
            while (i < raw.Length && char.IsWhiteSpace(raw[i])) i++;
            if (i >= raw.Length) break;
            if (raw[i] == '"')
            {
                var end = raw.IndexOf('"', i + 1);
                if (end < 0)
                {
                    result.Add(raw[(i + 1)..]);
                    break;
                }
                result.Add(raw[(i + 1)..end]);
                i = end + 1;
            }
            else
            {
                var start = i;
                while (i < raw.Length && !char.IsWhiteSpace(raw[i])) i++;
                result.Add(raw[start..i]);
            }
        }
        return result;
    }

    /// <summary>
    /// JVM 参数去重：同名参数保留最后一次出现（玩家自定义覆盖内置；PCL 同款思路——
    /// PCL 只去完全相同的 token、其余靠 JVM 后者覆盖，这里按名字归并得更干净）。
    /// 键的取法：= 号前；-X 族连写flag（-Xmx4G 无等号）按 flag 名；值参数（不以 - 开头）不参与。
    /// </summary>
    internal static void DeduplicateFlags(List<string> args)
    {
        var lastIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (a.Length == 0 || a[0] != '-') continue;
            lastIndex[FlagKey(a)] = i;
        }
        if (lastIndex.Count == 0) return;
        var keep = new HashSet<int>(lastIndex.Values);
        // 从后往前删，保序
        for (var i = args.Count - 1; i >= 0; i--)
        {
            var a = args[i];
            if (a.Length == 0 || a[0] != '-') continue;
            if (!keep.Contains(i)) args.RemoveAt(i);
        }
    }

    /// <summary>取 JVM 参数的去重键：= 号前；-X 族连写（-Xmx4G → -Xmx）按 flag 名；其余整个 token。</summary>
    private static string FlagKey(string arg)
    {
        var eq = arg.IndexOf('=');
        if (eq > 0) return arg[..eq];
        // -Xmx2048M / -Xss1M：flag 与值连写无等号，按 -X 后的字母段归键
        if (arg.Length > 2 && arg[1] == 'X')
        {
            var j = 2;
            while (j < arg.Length && char.IsLetter(arg[j])) j++;
            if (j > 2 && j < arg.Length && char.IsDigit(arg[j])) return arg[..j];
        }
        return arg;
    }

    // ==================== 游戏参数组装 ====================

    /// <summary>组装游戏参数：新版 arguments（含 rules 条件参数）/ 旧版 minecraftArguments。</summary>
    internal static List<string> BuildGameArgs(JsonObject detail, string versionId,
        Account account, string gameDir, string assetsRoot, string nativesDir, string classpath,
        int windowWidth = 854, int windowHeight = 480)
    {
        var assetsIndex = detail.StrAt("assetIndex.id") ?? "legacy";
        var versionType = detail.Str("type") ?? "release";

        var tokens = new Dictionary<string, string>
        {
            ["auth_player_name"] = account.Name,
            ["auth_uuid"] = account.Uuid.Replace("-", ""),
            // 外置登录（Yggdrasil）必须传真 accessToken：authlib-injector 服务端靠它校验会话，
            // 硬编码 "0" 会进不了开 online-mode 的服务器。离线账号没有令牌，保持 "0"。
            ["auth_access_token"] = account.AccessToken ?? "0",
            ["auth_session"] = "token:" + (account.AccessToken ?? "0") + ":" + account.Uuid.Replace("-", ""),
            // 离线 legacy / 微软正版 msa / 其余外置登录 mojang（PCL 同款分类）
            ["user_type"] = account.LoginType switch
            {
                LoginType.Offline => "legacy",
                LoginType.Microsoft => "msa",
                _ => "mojang",
            },
            ["version_name"] = versionId,
            ["version_type"] = versionType,
            ["game_directory"] = Path.GetFullPath(gameDir),
            ["assets_root"] = Path.GetFullPath(assetsRoot),
            ["assets_index_name"] = assetsIndex,
            ["resolution_width"] = windowWidth.ToString(),
            ["resolution_height"] = windowHeight.ToString(),
            ["natives_directory"] = Path.GetFullPath(nativesDir),
            ["launcher_name"] = "AMCL",
            ["launcher_version"] = "0.2.0",
            ["classpath"] = classpath,
            ["user_properties"] = "{}",
        };

        var args = new List<string>();
        var arguments = detail["arguments"] as JsonObject;
        if (arguments != null)
        {
            foreach (var argNode in arguments.Arr("game"))
            {
                switch (argNode)
                {
                    case JsonValue v when v.TryGetValue(out string? s):
                        args.Add(ReplaceTokens(s!, tokens));
                        break;
                    case JsonObject ruleObj:
                        // {rules: [{action, os, features}, ...], value: string|string[]}
                        // ⚠️ 传进来的是外层对象，必须逐条验 rules 数组；直接拿外层当单条 rule 会把
                        // features 规则（--demo / --quickPlayPath 等）错误放行（2026-10-24 冒烟抓到的）
                        if (RuleGroupAllows(ruleObj))
                        {
                            if (ruleObj["value"] is JsonValue vv && vv.TryGetValue(out string? vs))
                                args.Add(ReplaceTokens(vs!, tokens));
                            else if (ruleObj["value"] is JsonArray va)
                                foreach (var item in va)
                                    if (item is JsonValue iv && iv.TryGetValue(out string? istr))
                                        args.Add(ReplaceTokens(istr!, tokens));
                        }
                        break;
                }
            }
        }
        else
        {
            var mcArgs = detail.Str("minecraftArguments") ?? "";
            foreach (var token in mcArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                args.Add(ReplaceTokens(token, tokens));
            }
        }
        return args;
    }

    /// <summary>
    /// 把 Windows 分类器的 natives 库（lwjgl 的 dll 等）解压到 <c>versions/&lt;id&gt;/natives</c>。
    /// <para>新版版本 JSON：<c>libraries[].downloads.classifiers["natives-windows(-arch)"]</c>；
    /// 旧版：<c>libraries[].natives.windows</c> 给分类器名，再去 classifiers 里取。</para>
    /// <para>目录里已经有文件就跳过——每次启动重解几 MB 太亏。</para>
    /// </summary>
    private static void ExtractNatives(JsonObject detail, string libDir, string nativesDir)
    {
        try
        {
            if (Directory.EnumerateFiles(nativesDir).Any()) return;

            foreach (var libNode in detail.Arr("libraries"))
            {
                if (libNode is not JsonObject lib || !RuleGroupAllows(lib)) continue;

                var wanted = new List<string>();
                // 旧版：{ "natives": { "windows": "natives-windows-${arch}" } }
                if (lib["natives"] is JsonObject nativesMap)
                {
                    var suffix = nativesMap.Str("windows");
                    if (!string.IsNullOrEmpty(suffix))
                        wanted.Add(suffix!.Replace("${arch}",
                            Environment.Is64BitOperatingSystem ? "64" : "32"));
                }
                // 新版：classifiers 里直接带 windows 的项
                if (lib["downloads"]?["classifiers"] is JsonObject cls)
                    foreach (var kv in cls)
                        if (kv.Key.Contains("windows", StringComparison.OrdinalIgnoreCase))
                            wanted.Add(kv.Key);

                foreach (var key in wanted.Distinct())
                {
                    var rel = lib["downloads"]?["classifiers"]?[key]?.Str("path");
                    if (string.IsNullOrEmpty(rel)) continue;
                    var jar = Path.Combine(libDir, rel!.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(jar)) continue;
                    try
                    {
                        System.IO.Compression.ZipFile.ExtractToDirectory(jar, nativesDir, true);
                    }
                    catch (Exception ex)
                    {
                        Helpers.DebugLog.Write(ex, "解压 natives " + Path.GetFileName(jar));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "ExtractNatives");
        }
    }

    /// <summary>
    /// Maven 坐标 → libraries 内的相对路径。
    /// <c>group:artifact:version[:classifier]</c> →
    /// <c>group/artifact/version/artifact-version[-classifier].jar</c>
    /// </summary>
    private static string? LibPathFromName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var parts = name!.Split(':');
        if (parts.Length < 3) return null;
        var group = parts[0].Replace('.', '/');
        var artifact = parts[1];
        var version = parts[2];
        var classifier = parts.Length > 3 ? "-" + parts[3] : "";
        return $"{group}/{artifact}/{version}/{artifact}-{version}{classifier}.jar";
    }

    /// <summary>
    /// Java @argfile 里的一条参数。反斜杠统一转正斜杠（Java 在 Windows 上认正斜杠路径），
    /// 顺便绕开 argfile 的转义规则；换行会截断参数，一并压成空格。
    /// </summary>
    private static string QuoteArgFile(string a)
    {
        var s = a.Replace('\\', '/').Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        return "\"" + s.Replace("\"", "\\\"") + "\"";
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern int GetACP();

    /// <summary>
    /// .bat 必须用<b>系统 ANSI 代码页</b>写：cmd.exe 按当前代码页逐行解析脚本，
    /// UTF-8 的中文路径会变成乱码（而 chcp 65001 是执行时才生效，救不了同一批行）。
    /// </summary>
    private static Encoding ScriptEncoding()
    {
        try
        {
            Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(GetACP());
        }
        catch
        {
            return new UTF8Encoding(false);
        }
    }

    /// <summary>cmd 参数加引号：cmd 没有可靠的 <c>\"</c> 转义，内部引号用 <c>""</c> 兜。</summary>
    private static string CmdQuote(string arg)
    {
        if (arg.Length == 0) return "\"\"";
        if (arg.IndexOfAny(new[] { ' ', '\t', '&', '|', '<', '>', '^', '%', '"', '(', ')' }) < 0) return arg;
        return "\"" + arg.Replace("%", "%%").Replace("\"", "\"\"") + "\"";
    }

    /// <summary>
    /// 把组装好的命令行写成一个双击就能跑的 .bat（PCL「导出启动脚本」同款）。
    /// <para>⚠️ 不能无脑塞一行：cmd 单行上限 8191 字符，整合包的 -cp 轻松破万。
    /// 超长就改走 Java 9+ 的 <c>@argfile</c>——脚本里只剩 <c>java @"xxx.args"</c> 一句。</para>
    /// </summary>
    private static void WriteLaunchScript(string scriptPath, string javaPath, string workDir,
        List<string> command)
    {
        var full = Path.GetFullPath(scriptPath);
        var parent = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

        var args = command.Skip(1).ToList();
        var oneLineLength = args.Sum(a => a.Length + 3);

        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine($"title Minecraft - {Path.GetFileNameWithoutExtension(full)}");
        sb.AppendLine($"cd /d \"{workDir}\"");
        if (oneLineLength > 4000)
        {
            var argsFile = Path.ChangeExtension(full, ".args");
            File.WriteAllText(argsFile,
                string.Join("\r\n", args.Select(QuoteArgFile)), new UTF8Encoding(false));
            sb.AppendLine($"\"{javaPath}\" @\"{argsFile}\"");
        }
        else
        {
            sb.Append('"').Append(javaPath).Append('"');
            foreach (var a in args) sb.Append(' ').Append(CmdQuote(a));
            sb.AppendLine();
        }
        sb.AppendLine("echo.");
        sb.AppendLine("echo 游戏已退出，按任意键关闭窗口。");
        sb.AppendLine("pause >nul");
        File.WriteAllText(full, sb.ToString(), ScriptEncoding());
        Helpers.DebugLog.Write($"启动: 已导出启动脚本 {full}（{(oneLineLength > 4000 ? "argfile" : "单行")}）");
    }

    /// <summary>
    /// 库的去重键：<c>group:artifact</c>，带 classifier 的（natives 等）再加 <c>:classifier</c>。
    /// 只比 group:artifact 会把 natives 包和主包当成重复，所以 classifier 必须进键。
    /// </summary>
    private static string? LibKey(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var p = name!.Split(':');
        if (p.Length < 2) return null;
        return p.Length > 3 ? $"{p[0]}:{p[1]}:{p[3]}" : $"{p[0]}:{p[1]}";
    }

    /// <summary>Maven 坐标里的版本段（取不到就给空串）。</summary>
    private static string LibVersion(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var p = name!.Split(':');
        return p.Length >= 3 ? p[2] : "";
    }

    /// <summary>
    /// 比 Maven 版本串，返回 &gt;0 表示 a 更新。按 <c>. - +</c> 切段逐段比：
    /// 两边都是数字就比数值，否则比字符串。够用就行——只为了在重复库里挑新的
    /// （9.6 vs 9.9、3.3.3 vs 3.3.2 这类），不追求完整 Maven Version 语义。
    /// </summary>
    private static int CompareLibVersion(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return 0;
        var sa = a.Split('.', '-', '+');
        var sb = b.Split('.', '-', '+');
        for (var i = 0; i < Math.Max(sa.Length, sb.Length); i++)
        {
            var x = i < sa.Length ? sa[i] : "0";
            var y = i < sb.Length ? sb[i] : "0";
            int cmp;
            if (int.TryParse(x, out var xi) && int.TryParse(y, out var yi)) cmp = xi.CompareTo(yi);
            else cmp = string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
            if (cmp != 0) return cmp;
        }
        return 0;
    }

    /// <summary>判断 {rules, value} 结构是否生效：rules 数组全部允许才生效（空数组恒允许）。</summary>
    private static bool RuleGroupAllows(JsonObject group)
    {
        var rules = group.Arr("rules");
        foreach (var r in rules)
            if (r is JsonObject rule && !RuleMatches(rule)) return false;
        return true;
    }

    /// <summary>判断单条 rule 是否生效（action / os / features；features 一律按未启用处理）。</summary>
    private static bool RuleMatches(JsonObject rule)
    {
        var action = rule.Str("action") ?? "allow";

        // os 检查
        if (rule["os"] is JsonObject os)
        {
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
            if (!string.IsNullOrEmpty(version)) return false;
        }

        // features 检查：离线启动只用默认特性，任何 features 要求都视为不满足
        if (rule["features"] is JsonObject features && features.Count > 0) return false;

        return action == "allow";
    }

    private static string ReplaceTokens(string s, Dictionary<string, string> tokens)
    {
        var sb = new StringBuilder(s);
        foreach (var (key, value) in tokens)
        {
            sb.Replace("${" + key + "}", value);
        }
        return sb.ToString();
    }
}

/// <summary>没找到合适 Java 时抛出，UI 捕获后弹安装引导。</summary>
public sealed class JavaNotInstalledException : IOException
{
    public int RequiredMajor { get; }

    public JavaNotInstalledException(int requiredMajor)
        : base($"未检测到 Java {requiredMajor} 或更高版本")
    {
        RequiredMajor = requiredMajor;
    }
}
