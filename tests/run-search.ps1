#Requires -Version 5.1
param([switch]$IncludeSystem,[switch]$Delta)
$ErrorActionPreference='Stop'
$fx=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$src=Join-Path (Split-Path -Parent $PSScriptRoot) 'src'
$exe=Join-Path $PSScriptRoot ("SearchTests-{0}.exe" -f [Guid]::NewGuid().ToString('N'))
$refs='WindowsBase','PresentationCore','PresentationFramework' | ForEach-Object { "/r:$fx\WPF\$_.dll" }
$sources='Icons','Models','RustBridge','RustScanner','Selection','ScanView','WindowsAreas' |
    ForEach-Object { Join-Path $src "$_.cs" }
$dll=& (Join-Path $src 'build-engine.ps1')
try {
    & "$fx\csc.exe" /nologo "/resource:$dll,cleanc_engine.dll" /optimize+ /platform:x64 /target:exe "/out:$exe" "/r:$fx\System.Xaml.dll" @refs @sources (Join-Path $PSScriptRoot 'SearchTests.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Search test compilation failed.' }
    if($Delta){ & $exe --delta }elseif($IncludeSystem){ & $exe --system }else{ & $exe }
    if ($LASTEXITCODE -ne 0) { throw 'Search tests failed.' }
} finally {
    if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
}
