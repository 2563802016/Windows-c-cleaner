#Requires -Version 5.1
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
. (Join-Path $root 'src\rust-env.ps1')
Push-Location $root
try {
    & cargo.exe test --release --locked
    if($LASTEXITCODE -ne 0){throw 'Rust engine tests failed'}
} finally {Pop-Location}
