# 用 --page= 启动参数抓各页面真实截图（GUI 无法点击，只能让程序自己落地目标页再截）
$root = "D:\Users\Seve Epoch\Desktop\Agent_Desktop\AMCL"
$out  = Join-Path $root "captures.txt"
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class W32c {
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
}
"@
$lines = @()

foreach ($tag in @("instances", "accounts", "java")) {
    $p = Start-Process "D:\Users\Seve Epoch\Desktop\AMCL.exe" -ArgumentList "--page=$tag" -PassThru
    Start-Sleep -Seconds 11
    $p.Refresh()
    if ($p.HasExited) { $lines += "$tag EXITED"; continue }
    $h = $p.MainWindowHandle
    if ($h -eq 0) { $lines += "$tag NO_WINDOW"; Stop-Process -Id $p.Id -Force; continue }
    Start-Sleep -Milliseconds 900

    $rect = New-Object 'W32c+RECT'
    [void][W32c]::GetWindowRect($h, [ref]$rect)
    $w = $rect.Right - $rect.Left; $ht = $rect.Bottom - $rect.Top
    $bmp = New-Object System.Drawing.Bitmap $w, $ht
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    [void][W32c]::PrintWindow($h, $hdc, 2)
    $g.ReleaseHdc($hdc)
    $bmp.Save((Join-Path $root "page_$tag.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    $lines += "$tag SAVED ${w}x${ht}"

    Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
}
$lines | Out-File $out -Encoding utf8
