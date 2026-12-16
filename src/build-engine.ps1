#Requires -Version 5.1
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'rust-env.ps1')
Push-Location $root
try {
    $messages = & cargo.exe build --release --locked --message-format=json-render-diagnostics
    if ($LASTEXITCODE -ne 0) {throw 'Rust build failed'}
    $artifact = $messages | ForEach-Object {ConvertFrom-Json $_} | Where-Object {$_.reason -eq 'compiler-artifact' -and $_.target.name -eq 'cleanc_engine'}
    $dll=$artifact.filenames | Where-Object {$_ -like '*.dll'} | Select-Object -First 1
    if (!$dll -or !(Test-Path -LiteralPath $dll)) {throw 'Missing engine DLL'}
    $dll
} finally { Pop-Location }
