# 启动 AMCL 到指定页面并截图。
#   .\shot_page.ps1 -Tag download
# 必须在同一次 PowerShell 调用内完成启动+等待+截图：
# 每次 PowerShell 工具调用是独立沙箱，跨调用看不到对方启动的进程。
param(
    [string]$Tag = "home",
    [int]$WaitSeconds = 14
)

$ErrorActionPreference = "Stop"
$root = "D:\Users\SeveEpoch\Desktop\Agent_Desktop\AMCL"
# 桌面上的绿色版 exe
$exe = "D:\Users\SeveEpoch\Desktop\AMCL.exe"
$outLog = Join-Path $root "shot_page_result.txt"

Add-Type -AssemblyName System.Drawing

$code = @"
using System;
using System.Runtime.InteropServices;
public class Win32Shot {
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
}
"@
if (-not ("Win32Shot" -as [type])) { Add-Type -TypeDefinition $code }

function Save-Window($hwnd, $name) {
    $rect = New-Object 'Win32Shot+RECT'
    [void][Win32Shot]::GetWindowRect($hwnd, [ref]$rect)
    $w = $rect.Right - $rect.Left
    $h = $rect.Bottom - $rect.Top
    if ($w -le 0 -or $h -le 0) { return "BAD_RECT $name ${w}x${h}" }
    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    [void][Win32Shot]::PrintWindow($hwnd, $hdc, 2)
    $g.ReleaseHdc($hdc)
    $out = Join-Path $root "verify_$name.png"
    $bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    return "SAVED $name ${w}x${h}"
}

$lines = @()
try {
    $p = Start-Process $exe -ArgumentList "--page=$Tag" -PassThru
    Start-Sleep -Seconds $WaitSeconds
    $p.Refresh()
    $lines += "TAG=$Tag PID=$($p.Id) Exited=$($p.HasExited)"
    if (-not $p.HasExited) {
        $lines += "Handle=$($p.MainWindowHandle) Title='$($p.MainWindowTitle)'"
        $lines += "WorkingSetMB=" + [math]::Round($p.WorkingSet64 / 1MB, 1)
        if ($p.MainWindowHandle -ne 0) {
            [void][Win32Shot]::ShowWindow($p.MainWindowHandle, 9)   # SW_RESTORE
            [void][Win32Shot]::SetForegroundWindow($p.MainWindowHandle)
            Start-Sleep -Milliseconds 1200
            $lines += (Save-Window $p.MainWindowHandle $Tag)
        }
        $p.Kill()
        $lines += "KILLED"
    }
}
catch {
    $lines += "ERR: $($_.Exception.Message)"
}

# 附上启动器日志尾部，确认页面真的加载了
$logFile = Join-Path $env:APPDATA "AMCL\logs\amcl.log"
if (Test-Path $logFile) {
    $lines += "--- amcl.log tail ---"
    $lines += (Get-Content $logFile -Tail 25 -Encoding utf8)
}

$lines | Out-File $outLog -Encoding utf8
