param([Parameter(Mandatory)][ValidatePattern('^V\d+\.\d+\.\d+$')][string]$Version)
$ErrorActionPreference = 'Stop'
if ($Version -cnotmatch '^V[0-9]+\.[0-9]+\.[0-9]+$') { throw 'Expected Vx.y.z' }
$manifest = "$PSScriptRoot/probe/Cargo.toml"
$old = (Select-String -Path $manifest -Pattern '^version = "([0-9.]+)"').Matches.Groups[1].Value
$next = $Version.Substring(1)
if ([version]$next -le [version]$old) { throw "Version must exceed $old" }
foreach ($file in $manifest, "$PSScriptRoot/README.md", "$PSScriptRoot/../README.md") {
    $s = Get-Content $file -Raw
    if ($file -eq $manifest) { $s = $s.Replace($old,$next) }
    else { $s = $s.Replace("V$old","V$next") }
    $s | Set-Content $file -NoNewline -Encoding utf8NoBOM
}
$lock = "$PSScriptRoot/probe/Cargo.lock"
$s = Get-Content $lock -Raw
$s = $s -replace ('(name = "probe"\r?\nversion = ")'+[regex]::Escape($old)+'"'), ('${1}'+$next+'"')
$s | Set-Content $lock -NoNewline -Encoding utf8NoBOM
