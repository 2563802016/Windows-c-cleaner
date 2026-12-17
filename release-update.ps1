#Requires -Version 5.1
<#
    自动递增 CleanC 版本号 (+0.0.1)，编译新版 CleanC.exe 与 CleanC-Setup.exe，
    并在仓库根目录同时生成：
      1. CleanC-vX.Y.Z.zip（后台「版本管理」单包上传：内含 app/ 与 setup/，后台自动同步官网安装版与绿色版）
      2. CleanC-Portable-vX.Y.Z.zip（独立免安装绿色压缩包：解压后含 CleanC/ 目录，双击 CleanC.exe 即用）

    用法：
        .\release-update.ps1                 # 自动 +0.0.1 (例如 1.0.0 -> 1.0.1)
        .\release-update.ps1 -Version 1.1.0  # 指定版本号
        .\release-update.ps1 -NoBump         # 保持当前版本号重打
        .\release-update.ps1 -UpdateRootExe  # 同时覆盖根目录 CleanC.exe、CleanC-Setup.exe 与 CleanC-Portable.zip
#>
param(
    [string]$Version = '',
    [switch]$NoBump,
    [switch]$UpdateRootExe
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function New-Utf8ZipFromDirectory {
    param(
        [Parameter(Mandatory = $true)][string]$SourceDir,
        [Parameter(Mandatory = $true)][string]$DestinationZip
    )
    if (Test-Path -LiteralPath $DestinationZip) {
        Remove-Item -LiteralPath $DestinationZip -Force
    }
    $resolvedSource = [System.IO.Path]::GetFullPath($SourceDir).TrimEnd('\', '/')
    $utf8Enc = [System.Text.Encoding]::UTF8
    $fs = [System.IO.File]::Open($DestinationZip, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
    try {
        $archive = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Create, $false, $utf8Enc)
        try {
            $files = Get-ChildItem -LiteralPath $resolvedSource -Recurse -File | Sort-Object FullName
            foreach ($f in $files) {
                $rel = $f.FullName.Substring($resolvedSource.Length).TrimStart('\', '/').Replace('\', '/')
                [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                    $archive,
                    $f.FullName,
                    $rel,
                    [System.IO.Compression.CompressionLevel]::Optimal
                ) | Out-Null
            }
        } finally {
            $archive.Dispose()
        }
    } finally {
        $fs.Dispose()
    }
}

$root = $PSScriptRoot
$appInfoPath = Join-Path $root 'src\AppInfo.cs'
if (-not (Test-Path -LiteralPath $appInfoPath)) {
    throw "未找到 $appInfoPath"
}

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$utf8Bom = New-Object System.Text.UTF8Encoding($true)
$appInfoText = [System.IO.File]::ReadAllText($appInfoPath, [System.Text.Encoding]::UTF8)
$match = [regex]::Match($appInfoText, 'public const string Version = "(\d+)\.(\d+)\.(\d+)";')
if (-not $match.Success) {
    throw "无法从 src\AppInfo.cs 解析当前版本号"
}

$major = [int]$match.Groups[1].Value
$minor = [int]$match.Groups[2].Value
$patch = [int]$match.Groups[3].Value
$currentVersion = "$major.$minor.$patch"

if (-not [string]::IsNullOrWhiteSpace($Version)) {
    $vm = [regex]::Match($Version.Trim(), '^v?(\d+)\.(\d+)\.(\d+)$')
    if (-not $vm.Success) {
        throw "指定版本号格式无效: $Version（应为三段数字如 1.0.1）"
    }
    $targetVersion = "$($vm.Groups[1].Value).$($vm.Groups[2].Value).$($vm.Groups[3].Value)"
} elseif ($NoBump) {
    $targetVersion = $currentVersion
} else {
    $targetVersion = "$major.$minor.$($patch + 1)"
}

Write-Host "  [1/5] version: $currentVersion -> $targetVersion" -ForegroundColor Cyan

# 1. Update src\AppInfo.cs
$appInfoNext = $appInfoText
$appInfoNext = [regex]::Replace($appInfoNext, 'AssemblyVersion\("\d+\.\d+\.\d+\.\d+"\)', "AssemblyVersion(`"$targetVersion.0`")")
$appInfoNext = [regex]::Replace($appInfoNext, 'AssemblyFileVersion\("\d+\.\d+\.\d+\.\d+"\)', "AssemblyFileVersion(`"$targetVersion.0`")")
$appInfoNext = [regex]::Replace($appInfoNext, 'AssemblyInformationalVersion\("\d+\.\d+\.\d+"\)', "AssemblyInformationalVersion(`"$targetVersion`")")
$appInfoNext = [regex]::Replace($appInfoNext, 'public const string Version = "\d+\.\d+\.\d+";', "public const string Version = `"$targetVersion`";")
[System.IO.File]::WriteAllText($appInfoPath, $appInfoNext, $utf8NoBom)

# 2. Update src\App.manifest
$manifestPath = Join-Path $root 'src\App.manifest'
if (Test-Path -LiteralPath $manifestPath) {
    $manifestText = [System.IO.File]::ReadAllText($manifestPath, [System.Text.Encoding]::UTF8)
    $manifestNext = [regex]::Replace($manifestText, '(<assemblyIdentity\s+version=")\d+\.\d+\.\d+\.\d+(")', "`${1}$targetVersion.0`$2")
    [System.IO.File]::WriteAllText($manifestPath, $manifestNext, $utf8NoBom)
}

# 3. Update installer\CleanC.nsi
$nsiPath = Join-Path $root 'installer\CleanC.nsi'
if (Test-Path -LiteralPath $nsiPath) {
    $nsiText = [System.IO.File]::ReadAllText($nsiPath, [System.Text.Encoding]::UTF8)
    $nsiNext = $nsiText
    $nsiNext = [regex]::Replace($nsiNext, 'BrandingText "CleanC\s+/\s+\d+\.\d+\.\d+"', "BrandingText `"CleanC   /   $targetVersion`"")
    $nsiNext = [regex]::Replace($nsiNext, 'VIProductVersion "\d+\.\d+\.\d+\.\d+"', "VIProductVersion `"$targetVersion.0`"")
    $nsiNext = [regex]::Replace($nsiNext, 'VIAddVersionKey "FileVersion" "\d+\.\d+\.\d+"', "VIAddVersionKey `"FileVersion`" `"$targetVersion`"")
    $nsiNext = [regex]::Replace($nsiNext, 'WriteRegStr HKCU "\$\{ARP\}" "DisplayVersion" "\d+\.\d+\.\d+"', "WriteRegStr HKCU `"`${ARP}`" `"DisplayVersion`" `"$targetVersion`"")
    [System.IO.File]::WriteAllText($nsiPath, $nsiNext, $utf8Bom)
}

# 4. Update Cargo.toml & Cargo.lock (cleanc-engine only)
$cargoTomlPath = Join-Path $root 'Cargo.toml'
if (Test-Path -LiteralPath $cargoTomlPath) {
    $toml = [System.IO.File]::ReadAllText($cargoTomlPath, [System.Text.Encoding]::UTF8)
    $tomlNext = [regex]::Replace($toml, '(?s)(name\s*=\s*"cleanc-engine"\s*\r?\n\s*version\s*=\s*")\d+\.\d+\.\d+(")', "`${1}$targetVersion`$2")
    [System.IO.File]::WriteAllText($cargoTomlPath, $tomlNext, $utf8NoBom)
}
$cargoLockPath = Join-Path $root 'Cargo.lock'
if (Test-Path -LiteralPath $cargoLockPath) {
    $lock = [System.IO.File]::ReadAllText($cargoLockPath, [System.Text.Encoding]::UTF8)
    $lockNext = [regex]::Replace($lock, '(?s)(name\s*=\s*"cleanc-engine"\s*\r?\n\s*version\s*=\s*")\d+\.\d+\.\d+(")', "`${1}$targetVersion`$2")
    [System.IO.File]::WriteAllText($cargoLockPath, $lockNext, $utf8NoBom)
}

# 5. Build staged CleanC.exe
$stageRoot = Join-Path $root 'work\release-stage\zip-root'
$appDir = Join-Path $stageRoot 'app'
$setupDir = Join-Path $stageRoot 'setup'
if (Test-Path -LiteralPath $stageRoot) {
    Remove-Item -LiteralPath $stageRoot -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $appDir | Out-Null
$stageExe = Join-Path $appDir 'CleanC.exe'

Write-Host "  [2/5] building CleanC.exe v$targetVersion..." -ForegroundColor Cyan
& (Join-Path $root 'src\build.ps1') -OutFile $stageExe
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $stageExe)) {
    throw '编译 CleanC.exe 失败'
}

# Copy companion documentation files into app/ (used by both portable zip and in-app updates)
$companionFiles = @(
    @{ Src = (Join-Path $root '使用说明.txt'); Dst = '使用说明.txt' },
    @{ Src = (Join-Path $root 'LICENSE'); Dst = 'LICENSE.txt' },
    @{ Src = (Join-Path $root 'THIRD-PARTY-NOTICES.txt'); Dst = 'THIRD-PARTY-NOTICES.txt' }
)
foreach ($item in $companionFiles) {
    if (Test-Path -LiteralPath $item.Src) {
        Copy-Item -LiteralPath $item.Src -Destination (Join-Path $appDir $item.Dst) -Force
    }
}

# 6. Build CleanC-Setup.exe via NSIS if available
$makensis = $null
$cmd = Get-Command makensis.exe -ErrorAction SilentlyContinue
if ($cmd) {
    $makensis = $cmd.Source
} else {
    foreach ($candidate in @('C:\Program Files (x86)\NSIS\makensis.exe', 'C:\Program Files\NSIS\makensis.exe')) {
        if (Test-Path -LiteralPath $candidate) { $makensis = $candidate; break }
    }
}

$hasSetup = $false
if ($makensis -and (Test-Path -LiteralPath $nsiPath)) {
    Write-Host "  [3/5] building CleanC-Setup.exe v$targetVersion..." -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $setupDir | Out-Null
    $stageSetup = Join-Path $setupDir 'CleanC-Setup.exe'
    & $makensis /V2 "/DOUT=$stageSetup" "/DEXE=$stageExe" $nsiPath
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $stageSetup)) {
        throw '编译 CleanC-Setup.exe 失败'
    }
    $hasSetup = $true
    if ($UpdateRootExe) {
        Copy-Item -LiteralPath $stageSetup -Destination (Join-Path $root 'CleanC-Setup.exe') -Force
    }
} else {
    Write-Host '  [3/5] NSIS 未安装，本次跳过 CleanC-Setup.exe 打包' -ForegroundColor Yellow
}

if ($UpdateRootExe) {
    Copy-Item -LiteralPath $stageExe -Destination (Join-Path $root 'CleanC.exe') -Force
}

# 7. Pack standalone portable zip (wrapped in CleanC/ folder) and combined upload zip
$portableStageRoot = Join-Path $root 'work\release-stage\portable-root'
$portableInnerDir = Join-Path $portableStageRoot 'CleanC'
if (Test-Path -LiteralPath $portableStageRoot) {
    Remove-Item -LiteralPath $portableStageRoot -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $portableInnerDir | Out-Null
Copy-Item -Path (Join-Path $appDir '*') -Destination $portableInnerDir -Recurse -Force

$portableZipName = "CleanC-Portable-v$targetVersion.zip"
$portableZipPath = Join-Path $root $portableZipName
$zipName = "CleanC-v$targetVersion.zip"
$zipPath = Join-Path $root $zipName

Write-Host "  [4/5] packing $zipName & $portableZipName..." -ForegroundColor Cyan
New-Utf8ZipFromDirectory -SourceDir $portableStageRoot -DestinationZip $portableZipPath
New-Utf8ZipFromDirectory -SourceDir $stageRoot -DestinationZip $zipPath

if ($UpdateRootExe) {
    Copy-Item -LiteralPath $portableZipPath -Destination (Join-Path $root 'CleanC-Portable.zip') -Force
}

$zipInfo = Get-Item -LiteralPath $zipPath
$sha = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$portableInfo = Get-Item -LiteralPath $portableZipPath
$portableSha = (Get-FileHash -LiteralPath $portableZipPath -Algorithm SHA256).Hash.ToLowerInvariant()

Write-Host ("  [5/5] ready: {0} ({1:N0} KB)" -f $zipInfo.FullName, ($zipInfo.Length / 1KB)) -ForegroundColor Green
Write-Host ("        SHA-256: {0}" -f $sha) -ForegroundColor DarkGray
Write-Host ("        portable: {0} ({1:N0} KB)" -f $portableInfo.FullName, ($portableInfo.Length / 1KB)) -ForegroundColor Green
Write-Host ("        SHA-256: {0}" -f $portableSha) -ForegroundColor DarkGray
if ($hasSetup) {
    Write-Host "        后台上传总包已含 app/（局内更新 + 官网绿色压缩包）与 setup/CleanC-Setup.exe（官网安装版）" -ForegroundColor Cyan
} else {
    Write-Host "        后台上传总包已含 app/（局内更新 + 官网绿色压缩包）" -ForegroundColor Cyan
}
Write-Host "  请到管理后台「版本管理 -> 发布新版本」填写版本号 $targetVersion 并上传 $zipName。" -ForegroundColor Yellow
