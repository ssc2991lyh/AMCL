$ErrorActionPreference = "Stop"
$log = "D:\Users\Seve Epoch\Desktop\Agent_Desktop\AMCL\shot_err.txt"
try {
    Add-Type -AssemblyName System.Drawing

    $proc = Get-Process AMCL -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($proc -eq $null -or $proc.MainWindowHandle -eq 0) { throw "NO_WINDOW" }

    $code = @"
using System;
using System.Runtime.InteropServices;
public class Win32Api3 {
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
}
"@
    Add-Type -TypeDefinition $code

    $rect = New-Object 'Win32Api3+RECT'
    [void][Win32Api3]::GetWindowRect($proc.MainWindowHandle, [ref]$rect)
    $w = $rect.Right - $rect.Left
    $h = $rect.Bottom - $rect.Top
    if ($w -le 0 -or $h -le 0) { throw "BAD_RECT ${w}x${h}" }

    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    [void][Win32Api3]::PrintWindow($proc.MainWindowHandle, $hdc, 2)  # PW_RENDERFULLCONTENT
    $g.ReleaseHdc($hdc)

    $out = "D:\Users\Seve Epoch\Desktop\Agent_Desktop\AMCL\verify_home.png"
    $bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose()
    $bmp.Dispose()
    "SAVED ${w}x${h}" | Out-File $log -Encoding utf8
}
catch {
    "ERR: $($_.Exception.Message)" | Out-File $log -Encoding utf8
    exit 1
}
