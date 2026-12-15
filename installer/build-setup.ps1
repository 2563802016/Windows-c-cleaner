#Requires -Version 5.1
param([string]$Compiler='makensis.exe')
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$tool=(Get-Command $Compiler -CommandType Application -ErrorAction Stop).Source
& "$root\src\build.ps1"
& $tool /V2 "$PSScriptRoot\CleanC.nsi"
if($LASTEXITCODE -ne 0){throw '编译安装包失败'}
Get-Item "$root\CleanC-Setup.exe"
