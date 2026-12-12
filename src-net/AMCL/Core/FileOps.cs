using System.Runtime.InteropServices;

namespace AMCL.Core;

/// <summary>
/// 文件操作小工具。目前只干一件事：把东西删到<b>回收站</b>而不是真删。
/// <para>存档 / 截图 / 投影原理图都是用户自己的劳动成果，删错了没法找回，
/// 所以这类删除一律走回收站（跟 PCL 一致）。模组/资源包这类可重新下载的才允许直删。</para>
/// </summary>
public static class FileOps
{
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

    /// <summary>
    /// 把文件或文件夹删到回收站。返回 false 表示失败（调用方负责提示，别偷偷改成永久删除）。
    /// </summary>
    public static bool DeleteToRecycleBin(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var full = Path.GetFullPath(path);
        if (!File.Exists(full) && !Directory.Exists(full)) return true; // 已经没了，当成功

        try
        {
            // pFrom 必须是「双 \0 结尾」的多字符串
            var op = new SHFILEOPSTRUCT
            {
                hwnd = IntPtr.Zero,
                wFunc = FO_DELETE,
                pFrom = full + "\0\0",
                pTo = null,
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
            };
            var code = SHFileOperation(ref op);
            if (code != 0 || op.fAnyOperationsAborted != 0) return false;
            return !File.Exists(full) && !Directory.Exists(full);
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Write(ex, "FileOps.DeleteToRecycleBin(" + full + ")");
            return false;
        }
    }
}
