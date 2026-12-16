#Requires -Version 5.1
$tools=Join-Path $env:LOCALAPPDATA 'CleanC-dev'
if (!(Get-Command cargo.exe -ErrorAction SilentlyContinue) -and (Test-Path "$tools\cargo\bin\cargo.exe")) {
    $env:CARGO_HOME=Join-Path $tools 'cargo'
    $env:RUSTUP_HOME=Join-Path $tools 'rustup'
    $env:CARGO_TARGET_DIR=Join-Path $tools 'target'
    $env:PATH="$tools\cargo\bin;$tools\mingw64\bin;$env:PATH"
    $env:PATH+=";$(rustc --print sysroot)\lib\rustlib\x86_64-pc-windows-gnu\bin\self-contained"
}
