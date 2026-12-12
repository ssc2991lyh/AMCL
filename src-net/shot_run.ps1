# 启动 AMCL 并截图（必须在同一次 PowerShell 调用内完成：
# 每次 PowerShell 工具调用是独立沙箱，跨调用看不到对方启动的进程）
$ErrorActionPreference = "Stop"
$root = "D:\Users\Seve Epoch\Desktop\Agent_Desktop\AMCL"
$log = Join-Path $root "shot_err.txt"

Add-Type -AssemblyName System.Drawing

$code = @"
using System;
using System.Runtime.InteropServices;
public class Win32Api9 {
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
}
"@
Add-Type -TypeDefinition $code

function Save-Window($hwnd, $name) {
    $rect = New-Object 'Win32Api9+RECT'
    [void][Win32Api9]::GetWindowRect($hwnd, [ref]$rect)
    $w = $rect.Right - $rect.Left
    $h = $rect.Bottom - $rect.Top
    if ($w -le 0 -or $h -le 0) { return "BAD_RECT $name ${w}x${h}" }
    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    [void][Win32Api9]::PrintWindow($hwnd, $hdc, 2)
    $g.ReleaseHdc($hdc)
    $out = Join-Path $root "verify_$name.png"
    $bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    return "SAVED $name ${w}x${h}"
}

try {
    $p = Start-Process "D:\Users\Seve Epoch\Desktop\AMCL.exe" -PassThru
    Start-Sleep -Seconds 14
    $p.Refresh()
    $lines = @("PID=$($p.Id) Exited=$($p.HasExited)")
    if (-not $p.HasExited) {
        $lines += "Handle=$($p.MainWindowHandle) Title='$($p.MainWindowTitle)'"
        if ($p.MainWindowHandle -ne 0) {
            [void][Win32Api9]::ShowWindow($p.MainWindowHandle, 9)   # SW_RESTORE
            [void][Win32Api9]::SetForegroundWindow($p.MainWindowHandle)
            Start-Sleep -Milliseconds 800
            $lines += (Save-Window $p.MainWindowHandle "home")
        }
    }
    $lines | Out-File $log -Encoding utf8
}
catch {
    "ERR: $($_.Exception.Message)" | Out-File $log -Encoding utf8
}
