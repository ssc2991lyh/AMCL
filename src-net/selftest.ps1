# 自检：用 --page= 参数逐个落地新页面，验证 XAML 能真实装配（GUI 无法在沙箱里点）
$root = "D:\Users\Seve Epoch\Desktop\Agent_Desktop\AMCL"
$out  = Join-Path $root "selftest.txt"
$logdir = Join-Path $env:APPDATA "AMCL\logs"
$log = Join-Path $logdir "amcl.log"
$lines = @()

Remove-Item $log -Force -ErrorAction SilentlyContinue

foreach ($tag in @("instances", "accounts", "java", "settings")) {
    $p = Start-Process "D:\Users\Seve Epoch\Desktop\AMCL.exe" -ArgumentList "--page=$tag" -PassThru
    Start-Sleep -Seconds 13
    $p.Refresh()
    if ($p.HasExited) {
        $lines += "[$tag] CRASH exit=$($p.ExitCode)"
    } else {
        $lines += "[$tag] RUNNING pid=$($p.Id) handle=$($p.MainWindowHandle)"
        Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    }
    Start-Sleep -Seconds 2
}

$lines += "----- amcl.log -----"
if (Test-Path $log) { $lines += (Get-Content $log) } else { $lines += "(no log)" }
$lines | Out-File $out -Encoding utf8
