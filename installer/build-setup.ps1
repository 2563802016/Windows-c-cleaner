#Requires -Version 5.1
param([string]$Compiler='makensis.exe')
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$cmd=(Get-Command $Compiler -CommandType Application -ErrorAction SilentlyContinue)
$tool=if($cmd){$cmd.Source}else{
    @('C:\Program Files (x86)\NSIS\makensis.exe','C:\Program Files\NSIS\makensis.exe') | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if(-not $tool){throw "未找到 NSIS 编译器: $Compiler"}
& "$root\src\build.ps1"
& $tool /V2 "$PSScriptRoot\CleanC.nsi"
if($LASTEXITCODE -ne 0){throw '编译安装包失败'}
Get-Item "$root\CleanC-Setup.exe"
