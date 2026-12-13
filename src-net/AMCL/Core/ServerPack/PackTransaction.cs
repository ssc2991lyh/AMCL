using System.Text;
using System.Text.Json.Nodes;

namespace AMCL.Core.ServerPack;

/// <summary>
/// 事务式替换（对着梦鱼 TransactionInstaller 的语义做的）。
/// <para>流程：<c>BACKED_UP</c>（备份要动的文件 + 写 journal）→ <c>COMMITTING</c>（真正改文件）
/// → <c>COMMITTED</c>（状态已落盘，删事务目录）。</para>
/// <para>任一阶段断电/被杀，下次启动 <see cref="Recover"/> 会按 journal 把文件还原成动手之前的样子。
/// 这是整套东西里唯一「写错就吃玩家文件」的地方，所以规则很简单：**先备份，后动手，最后才记账**。</para>
/// </summary>
public static class PackTransaction
{
    private const string JournalName = "journal.json";

    public static bool HasPending(PackLocalState local)
        => Directory.Exists(local.TransactionsDir)
           && Directory.EnumerateDirectories(local.TransactionsDir).Any();

    /// <summary>把上一次没做完的事务回滚掉（启动时先跑这个）。</summary>
    public static int Recover(PackLocalState local, Action<string>? log = null)
    {
        if (!Directory.Exists(local.TransactionsDir)) return 0;
        var recovered = 0;
        foreach (var dir in Directory.EnumerateDirectories(local.TransactionsDir).OrderBy(x => x))
        {
            try
            {
                var journalPath = Path.Combine(dir, JournalName);
                if (!File.Exists(journalPath))
                {
                    Directory.Delete(dir, recursive: true);
                    continue;
                }

                var journal = JsonNode.Parse(File.ReadAllText(journalPath, Encoding.UTF8)) as JsonObject;
                var phase = journal?.Str("phase") ?? "";
                if (phase == "COMMITTED")
                {
                    // 已经改完并记过账，只剩清场
                    Directory.Delete(dir, recursive: true);
                    continue;
                }

                // BACKED_UP / COMMITTING：把文件还原成动手前
                foreach (var entry in journal?.Arr("entries") ?? new JsonArray())
                {
                    var path = entry?.Str("path");
                    if (string.IsNullOrEmpty(path)) continue;
                    var target = Path.Combine(local.InstanceRoot, path.Replace('/', Path.DirectorySeparatorChar));
                    var backup = Path.Combine(dir, "backup", path.Replace('/', Path.DirectorySeparatorChar));
                    var existed = entry?.Bool("originalExisted") ?? false;

                    try
                    {
                        if (existed && File.Exists(backup))
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                            File.Copy(backup, target, overwrite: true);
                        }
                        else if (!existed && File.Exists(target))
                        {
                            File.Delete(target);
                        }
                    }
                    catch (Exception ex)
                    {
                        Helpers.DebugLog.Write(ex, "PackTransaction.Recover 单个文件失败 " + path);
                    }
                }

                Directory.Delete(dir, recursive: true);
                recovered++;
                log?.Invoke($"已回滚未完成的事务 {Path.GetFileName(dir)}（{phase}）");
            }
            catch (Exception ex)
            {
                Helpers.DebugLog.Write(ex, "PackTransaction.Recover " + dir);
                log?.Invoke("回滚失败（保留现场，未删除）: " + Path.GetFileName(dir));
            }
        }
        return recovered;
    }

    /// <summary>执行计划。返回时文件已改完，调用方紧接着要落状态、再调 <see cref="Finish"/>。</summary>
    public static string Apply(PackLocalState local, PackPlan plan,
        IProgress<PackProgress>? progress, CancellationToken ct)
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        var dir = Path.Combine(local.TransactionsDir, id);
        var backupRoot = Path.Combine(dir, "backup");
        Directory.CreateDirectory(backupRoot);

        // 归档目录：被移出/覆盖的玩家文件统一放这里，按时间戳分桶（对上玩家端的 backups/archive）
        var archiveRoot = Path.Combine(local.ArchiveDir, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));

        // ---- 1. 备份 + 写 journal（BACKED_UP） ----
        var entries = new JsonArray();
        foreach (var op in plan.Operations)
        {
            if (op.Kind == PackOpKind.Keep) continue;
            var target = Path.Combine(local.InstanceRoot, op.Path.Replace('/', Path.DirectorySeparatorChar));
            var existed = File.Exists(target);
            entries.Add(new JsonObject { ["path"] = op.Path, ["originalExisted"] = existed });
            if (!existed) continue;

            var backup = Path.Combine(backupRoot, op.Path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            File.Copy(target, backup, overwrite: true);

            // 同时留一份给玩家自己翻（archive），失败不阻塞主流程
            try
            {
                var archived = Path.Combine(archiveRoot, op.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(archived)!);
                File.Copy(target, archived, overwrite: true);
            }
            catch (Exception ex)
            {
                Helpers.DebugLog.Write(ex, "PackTransaction 归档失败 " + op.Path);
            }
        }

        var entriesJson = entries.ToJsonString();
        WriteJournal(dir, id, "BACKED_UP", entriesJson);

        // ---- 2. 动手（COMMITTING） ----
        WriteJournal(dir, id, "COMMITTING", entriesJson);

        var total = plan.InstallCount + plan.RemoveCount;
        var done = 0;
        foreach (var op in plan.Operations)
        {
            if (op.Kind == PackOpKind.Keep) continue;
            ct.ThrowIfCancellationRequested();
            var target = Path.Combine(local.InstanceRoot, op.Path.Replace('/', Path.DirectorySeparatorChar));

            if (op.Kind == PackOpKind.Remove)
            {
                if (File.Exists(target)) File.Delete(target);
            }
            else if (op.Kind == PackOpKind.Install && op.File != null)
            {
                var cached = local.CachePath(op.File.Sha256);
                if (!File.Exists(cached))
                    throw new IOException("对象缓存缺失（应先下载）: " + op.Path);

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                // 先写同目录临时文件再 rename：就算这一瞬间断电，目标位置也只会是旧文件或新文件
                var temp = target + ".amcl-new";
                File.Copy(cached, temp, overwrite: true);
                File.Move(temp, target, overwrite: true);
            }

            done++;
            progress?.Report(new PackProgress($"正在应用 {done}/{total}：{op.Path}", done, total));
        }

        // ---- 3. 记账（COMMITTED） ----
        WriteJournal(dir, id, "COMMITTED", entriesJson);

        return id;
    }

    /// <summary>状态落盘之后调用：清掉事务目录。</summary>
    public static void Finish(PackLocalState local, string id)
    {
        var dir = Path.Combine(local.TransactionsDir, id);
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex)
        {
            // 删不掉也无妨：下次 Recover 看到 COMMITTED 会自行清理
            Helpers.DebugLog.Write(ex, "PackTransaction.Finish " + id);
        }
    }

    /// <summary>每次写都把 entries 重新解析一份：JsonNode 不允许一个节点挂两个父亲。</summary>
    private static void WriteJournal(string dir, string id, string phase, string entriesJson)
    {
        var journal = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["id"] = id,
            ["phase"] = phase,
            ["createdAt"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
            ["entries"] = JsonNode.Parse(entriesJson),
        };
        PackLocalState.AtomicWrite(Path.Combine(dir, JournalName),
            journal.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>更新进度（界面用）。</summary>
public sealed record PackProgress(string Message, int Done = 0, int Total = 0);
