#Requires -Version 5.1
param([ValidateRange(1,100)][int]$Rounds=5)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
. (Join-Path $root 'src\rust-env.ps1')
$previous=$env:CLEANC_TEST_ROUNDS
Push-Location $root
try {
    $env:CLEANC_TEST_ROUNDS=$Rounds
    & cargo.exe test --release --locked clean::tests::repeat_cleanup -- --exact --nocapture
    if($LASTEXITCODE -ne 0){throw 'Rust repeated cleanup tests failed'}
} finally {
    $env:CLEANC_TEST_ROUNDS=$previous
    Pop-Location
}
