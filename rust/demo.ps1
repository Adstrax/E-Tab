#requires -Version 7
$ErrorActionPreference = 'Stop'
if (Get-Process -Name E-Tab,probe -ErrorAction SilentlyContinue) { throw '请先退出 E-Tab 和其他 probe 实例。' }
if ($PSScriptRoot -notmatch '^[A-Za-z]:[\\A-Za-z0-9_.-]+$') { throw '请使用简单的本地英文路径。' }
$binary = (Get-Item "$PSScriptRoot/probe/target/release/probe.exe").FullName
Add-Type -Path "$PSScriptRoot/MaskRecovery.cs"
$shell = New-Object -ComObject Shell.Application
$root = "$PSScriptRoot\fixtures\$([guid]::NewGuid().ToString('N'))"
$null = New-Item -ItemType Directory -Path "$root\anchor" -Force
$shell.Open("$root\anchor")
Start-Sleep -Milliseconds 1700
$proc = $null
try {
    $info = [Diagnostics.ProcessStartInfo]::new($binary)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.ArgumentList.Add($root)
    $info.Environment['PROBE_MODE'] = 'rust'
    $info.Environment['ETAB_RECOVERY'] = '1'
    $proc = [Diagnostics.Process]::Start($info)
    for ($i=0; $i -lt 80 -and !$proc.HasExited -and !(Test-Path "$root\ready"); $i++) { Start-Sleep -Milliseconds 100 }
    if ($proc.HasExited -or !(Test-Path "$root\ready")) { throw '未找到 anchor 窗口。' }
    $n = 0
    while ((Read-Host '回车打开测试目录，合并完成后再继续，q 退出') -ne 'q') {
        if ($proc.HasExited) { throw 'Rust 进程已退出。' }
        $n++
        $dir = New-Item -ItemType Directory -Path "$root\case-$n"
        $shell.Open($dir.FullName)
    }
} finally {
    if ($proc) {
        if (!$proc.WaitForExit(3200)) { $proc.Kill(); $proc.WaitForExit() }
        [void][MaskRecovery]::Release($proc.Id)
        $proc.Dispose()
    }
}
