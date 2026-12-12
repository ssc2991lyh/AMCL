namespace AMCL.Helpers;

/// <summary>
/// 极简文件日志：%APPDATA%\AMCL\logs\amcl.log（按行追加，带毫秒时间戳）。
/// 存在的意义：头像/启动链路上的 catch 不能再静默吞异常——2026-10-24 两次
/// "下载成功但头像不显示"都是因为异常被吞、现场全丢，只能靠日志定位。
/// </summary>
public static class DebugLog
{
    private static readonly object Gate = new();
    private static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AMCL", "logs");
    private static readonly string FilePath = Path.Combine(Dir, "amcl.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Dir);
                File.AppendAllText(FilePath, $"[{DateTime.Now:HH:mm:ss.fff}] {message}\n");
            }
        }
        catch
        {
            // 日志写不出去不能影响主流程
        }
    }

    public static void Write(Exception ex, string context)
        => Write($"{context}: {ex.GetType().Name}: {ex.Message}");
}
