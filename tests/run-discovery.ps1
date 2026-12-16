#Requires -Version 5.1
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$refs='WindowsBase','PresentationCore','PresentationFramework' | ForEach-Object { "/r:$fx\WPF\$_.dll" }
Push-Location $root
try {
    New-Item -ItemType Directory -Force -Path work | Out-Null
    & .\src\build.ps1 (Join-Path $root 'work\CleanC.exe')
    & "$fx\csc.exe" /nologo /optimize+ /platform:x64 /out:work\DiscoveryQA.exe "/r:$fx\System.Xaml.dll" @refs /r:work\CleanC.exe tests\DiscoveryQA.cs
    if($LASTEXITCODE -ne 0){throw '测试程序编译失败'}
    & .\work\DiscoveryQA.exe work\qa
    if($LASTEXITCODE -ne 0){throw '界面扫描测试未通过'}
} finally { Pop-Location }
