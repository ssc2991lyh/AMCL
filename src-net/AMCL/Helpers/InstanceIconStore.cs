namespace AMCL.Helpers;

/// <summary>
/// 实例自定义图标的存放与安装。
/// <para>固定放 <c>%APPDATA%\AMCL\icons\</c>——和账号一样不随游戏目录走，文件名用实例 Id，
/// 换图标直接覆盖。实例改名、切实例文件夹都不会把图弄丢。</para>
/// </summary>
public static class InstanceIconStore
{
    /// <summary>图标目录（固定根，不依赖游戏目录）。</summary>
    public static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AMCL", "icons");

    /// <summary>支持的后缀：WinUI BitmapImage 原生认得的这几种（webp 要另装解码器，不收）。</summary>
    public static readonly string[] Extensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif" };

    public static bool IsSupported(string path) =>
        Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>把用户选的图复制进图标目录，返回落盘路径；格式不支持或复制失败返回 null。</summary>
    public static string? Install(string instanceId, string sourcePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(instanceId) || !File.Exists(sourcePath)) return null;
            if (!IsSupported(sourcePath)) return null;
            Directory.CreateDirectory(Dir);
            Remove(instanceId); // 同一实例只留一份，换格式也不会留旧文件
            var dest = Path.Combine(Dir, instanceId + Path.GetExtension(sourcePath).ToLowerInvariant());
            File.Copy(sourcePath, dest, true);
            return dest;
        }
        catch (Exception ex)
        {
            DebugLog.Write(ex, "InstanceIconStore.Install");
            return null;
        }
    }

    /// <summary>删掉某个实例的图标文件（恢复默认时用）。</summary>
    public static void Remove(string instanceId)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(instanceId) || !Directory.Exists(Dir)) return;
            foreach (var f in Directory.EnumerateFiles(Dir, instanceId + ".*"))
                File.Delete(f);
        }
        catch (Exception ex)
        {
            DebugLog.Write(ex, "InstanceIconStore.Remove");
        }
    }
}
