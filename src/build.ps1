#Requires -Version 5.1
<#
    Build CleanC.exe using the built-in 64-bit .NET Framework 4.8 C# compiler.
    Requires a Windows x64 Rust toolchain for the embedded native engine.

    Usage:
        powershell -NoProfile -ExecutionPolicy Bypass -File src\build.ps1
#>
param(
    [string]$OutFile = (Join-Path (Split-Path -Parent $PSScriptRoot) 'CleanC.exe'),
    [string]$EngineDll = ''
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$fx = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fx 'csc.exe'
if (-not (Test-Path $csc)) {
    throw "未找到 64 位 .NET Framework 编译器: $csc"
}

$ico = Join-Path $PSScriptRoot 'CleanC.ico'
$iconScript = Join-Path (Split-Path -Parent $PSScriptRoot) 'icon\make-icon.ps1'
if (-not (Test-Path $ico) -and (Test-Path $iconScript)) {
    Write-Host '  [1/3] generating green icon...' -ForegroundColor Green
    & powershell -NoProfile -ExecutionPolicy Bypass -File $iconScript -Out $ico | Out-Null
}
if (-not (Test-Path $ico)) {
    throw "未找到图标文件: $ico"
}

$refs = @('WindowsBase', 'PresentationCore', 'PresentationFramework') | ForEach-Object { "/r:$fx\WPF\$_.dll" }
$refs += @("/r:$fx\System.Net.Http.dll", "/r:$fx\System.Web.Extensions.dll", "/r:$fx\System.IO.Compression.dll", "/r:$fx\System.IO.Compression.FileSystem.dll")
$sources = @(
    (Join-Path $PSScriptRoot 'AppInfo.cs'),
    (Join-Path $PSScriptRoot 'Cleanup.cs'),
    (Join-Path $PSScriptRoot 'LeftoverScanner.cs'),
    (Join-Path $PSScriptRoot 'LeftoverDialog.cs'),
    (Join-Path $PSScriptRoot 'Removal.cs'),
    (Join-Path $PSScriptRoot 'RustBridge.cs'),
    (Join-Path $PSScriptRoot 'ManualDialog.cs'),
    (Join-Path $PSScriptRoot 'FeedbackDialog.cs'),
    (Join-Path $PSScriptRoot 'UpdateDialog.cs'),
    (Join-Path $PSScriptRoot 'Categories.cs'),
    (Join-Path $PSScriptRoot 'RustScanner.cs'),
    (Join-Path $PSScriptRoot 'Selection.cs'),
    (Join-Path $PSScriptRoot 'Icons.cs'),
    (Join-Path $PSScriptRoot 'Models.cs'),
    (Join-Path $PSScriptRoot 'AppIcons.cs'),
    (Join-Path $PSScriptRoot 'ScanView.cs'),
    (Join-Path $PSScriptRoot 'WindowsAreas.cs'),
    (Join-Path $PSScriptRoot 'SpaceMap.cs'),

    (Join-Path $PSScriptRoot 'Features.cs'),
    (Join-Path $PSScriptRoot 'MainWindow.cs'),
    (Join-Path $PSScriptRoot 'Program.cs')
)

$manifest = Join-Path $PSScriptRoot 'App.manifest'
$xaml = Join-Path $PSScriptRoot 'MainWindow.xaml'
$appPng = Join-Path (Split-Path -Parent $PSScriptRoot) 'docs\icon.png'

Write-Host '  [2/3] compiling CleanC (x64 WPF)...' -ForegroundColor Cyan
$root = Split-Path -Parent $PSScriptRoot
$native = $EngineDll
if (-not $native -or -not (Test-Path -LiteralPath $native)) {
    . (Join-Path $PSScriptRoot 'rust-env.ps1')
    if (Get-Command cargo.exe -ErrorAction SilentlyContinue) {
        $native = & (Join-Path $PSScriptRoot 'build-engine.ps1')
    } else {
        $cachedDll = Join-Path $root 'work\cleanc_engine.dll'
        if (-not (Test-Path -LiteralPath $cachedDll)) {
            $existingExe = Join-Path $root 'CleanC.exe'
            if (Test-Path -LiteralPath $existingExe) {
                New-Item -ItemType Directory -Force -Path (Split-Path -Parent $cachedDll) | Out-Null
                $asm = [System.Reflection.Assembly]::ReflectionOnlyLoadFrom($existingExe)
                $stream = $asm.GetManifestResourceStream('cleanc_engine.dll')
                if ($stream) {
                    $fs = [System.IO.File]::Create($cachedDll)
                    try { $stream.CopyTo($fs) } finally { $fs.Dispose(); $stream.Dispose() }
                }
            }
        }
        if (-not (Test-Path -LiteralPath $cachedDll)) {
            throw '未找到 Rust 工具链或预编译的 cleanc_engine.dll'
        }
        $native = $cachedDll
    }
}
$guide = Join-Path $root '使用说明.txt'
$resArgs = @("/resource:$guide,Guide.txt", "/resource:$native,cleanc_engine.dll", "/resource:$xaml,MainWindow.xaml",
    "/resource:$root\THIRD-PARTY-NOTICES.txt,THIRD-PARTY-NOTICES.txt", "/resource:$root\LICENSE,LICENSE")
if (Test-Path $appPng) { $resArgs += "/resource:$appPng,AppIcon.png" }

& $csc /nologo /optimize+ /platform:x64 /target:winexe `
    "/out:$OutFile" `
    "/win32icon:$ico" `
    "/win32manifest:$manifest" `
    @resArgs `
    "/r:$fx\System.Xaml.dll" `
    @refs `
    @sources

if ($LASTEXITCODE -ne 0) {
    throw '编译失败'
}

$fi = Get-Item $OutFile
Write-Host ("  [3/3] built: {0} ({1:N0} KB)" -f $fi.FullName, ($fi.Length / 1KB)) -ForegroundColor Green
try { & ie4uinit.exe -show 2>$null } catch { }
