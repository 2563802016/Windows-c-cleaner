#Requires -Version 5.1
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$refs='WindowsBase','PresentationCore','PresentationFramework' | ForEach-Object { "/r:$fx\WPF\$_.dll" }
Push-Location $root
try {
    New-Item -ItemType Directory -Force -Path work | Out-Null
    & .\src\build.ps1 (Join-Path $root 'work\CleanC.exe')
    & "$fx\csc.exe" /nologo /optimize+ /platform:x64 /out:work\LeftoverTests.exe "/r:$fx\System.Xaml.dll" @refs /r:work\CleanC.exe tests\LeftoverTests.cs
    if($LASTEXITCODE -ne 0){throw '残留清理测试编译失败'}
    & .\work\LeftoverTests.exe work\qa.leftover-dialog.png
    if($LASTEXITCODE -ne 0){throw '残留清理测试未通过'}
} finally { Pop-Location }
