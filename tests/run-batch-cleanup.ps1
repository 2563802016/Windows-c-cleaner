#Requires -Version 5.1
param([ValidateRange(1,100000)][int]$Count=20000,[ValidateRange(1,1000)][int]$Folders=100)
$ErrorActionPreference='Stop'
$fx=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$src=Join-Path (Split-Path -Parent $PSScriptRoot) 'src'
$exe=Join-Path $PSScriptRoot ("BatchCleanup-{0}.exe" -f [Guid]::NewGuid().ToString('N'))
$refs='WindowsBase','PresentationCore','PresentationFramework' | ForEach-Object { "/r:$fx\WPF\$_.dll" }
$refs+='System.Xaml','System.Net.Http','System.Web.Extensions','System.IO.Compression','System.IO.Compression.FileSystem' | ForEach-Object { "/r:$fx\$_.dll" }
$sources=(Get-ChildItem -LiteralPath $src -Filter '*.cs').FullName
$dll=& (Join-Path $src 'build-engine.ps1')
try {
    & "$fx\csc.exe" /nologo /optimize+ /platform:x64 /main:CleanC.MainWindowController "/resource:$dll,cleanc_engine.dll" "/out:$exe" @refs @sources (Join-Path $PSScriptRoot 'BatchCleanup.cs')
    if($LASTEXITCODE -ne 0){throw 'Batch test compilation failed'}
    & $exe $Count $Folders
    if($LASTEXITCODE -ne 0){throw 'Batch cleanup test failed'}
} finally {
    if(Test-Path -LiteralPath $exe){Remove-Item -LiteralPath $exe}
}
