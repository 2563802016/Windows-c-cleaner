#Requires -Version 5.1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fx = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fx 'csc.exe'
$exe = Join-Path $PSScriptRoot 'SafetyTests.exe'
$refs = @('WindowsBase', 'PresentationCore', 'PresentationFramework') | ForEach-Object { "/r:$fx\WPF\$_.dll" }

& $csc /nologo /platform:x64 /target:exe "/out:$exe" "/r:$fx\System.Xaml.dll" @refs `
    (Join-Path $PSScriptRoot 'SafetyTests.cs') `
    (Join-Path $root 'src\Icons.cs') `
    (Join-Path $root 'src\Models.cs') `
    (Join-Path $root 'src\Cleaner.cs') `
    (Join-Path $root 'src\Discovery.cs') `
    (Join-Path $root 'src\Evidence.cs') `
    (Join-Path $root 'src\Manual.cs') `
    (Join-Path $root 'src\CacheScan.cs') `
    (Join-Path $root 'src\Inventory.cs') `
    (Join-Path $root 'src\Engine.cs')

if ($LASTEXITCODE -ne 0) { throw '测试编译失败' }
try {
    & $exe
    if ($LASTEXITCODE -ne 0) { throw '安全测试未通过' }
} finally {
    Remove-Item $exe -Force -ErrorAction SilentlyContinue
}
