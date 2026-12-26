param([switch]$Package)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    $version = (Select-String -Path probe/Cargo.toml -Pattern '^version = "([0-9.]+)"').Matches.Groups[1].Value
    cargo build --locked --release --quiet --manifest-path probe/Cargo.toml --target-dir probe/target
    if ($LASTEXITCODE) { throw 'Rust build failed' }
    $exe='probe/target/release/probe.exe'
    if (!$Package) { "V$version OK ($((Get-Item $exe).Length) bytes)"; return }
    $out="probe/target/E-Tab-Rust-V$version-win-x64.zip"
    $stage="probe/target/stage-$([guid]::NewGuid())"
    $null=New-Item -ItemType Directory "$stage/probe/target/release"
    try {
        Copy-Item $exe "$stage/$exe"
        Copy-Item demo.ps1,MaskRecovery.cs,README.md,../LICENSE $stage
        Compress-Archive "$stage/*" $out -Force
        "$out SHA256 $((Get-FileHash $out).Hash)"
    } finally { Remove-Item -LiteralPath $stage -Recurse -Force }
} finally { Pop-Location }
