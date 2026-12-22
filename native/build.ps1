<#
.SYNOPSIS
  Builds ZimBridge.dll (and every libzim dependency DLL) into native\out\<arch>\
  so the WinUI project can copy them next to WebArchive.exe.

.EXAMPLE
  $env:VCPKG_ROOT = "C:\vcpkg"
  .\build.ps1 -Arch x64
  .\build.ps1 -Arch ARM64
#>
param(
    [ValidateSet('x64', 'ARM64')]
    [string]$Arch = 'x64',
    [string]$VcpkgRoot = $env:VCPKG_ROOT,
    [string]$Config = 'Release'
)

$ErrorActionPreference = 'Stop'

if (-not $VcpkgRoot -or -not (Test-Path "$VcpkgRoot\scripts\buildsystems\vcpkg.cmake")) {
    throw "vcpkg not found. Install it (https://vcpkg.io) and set VCPKG_ROOT or pass -VcpkgRoot."
}

$triplet  = if ($Arch -eq 'ARM64') { 'arm64-windows' } else { 'x64-windows' }
$buildDir = Join-Path $PSScriptRoot "build\$Arch"
$outDir   = Join-Path $PSScriptRoot "out\$Arch"

# vcpkg runs in manifest mode (vcpkg.json) during configure and builds
# libzim + xapian + icu + zstd + liblzma the first time (this takes a while).
cmake -S $PSScriptRoot -B $buildDir -A $Arch `
    "-DCMAKE_TOOLCHAIN_FILE=$VcpkgRoot\scripts\buildsystems\vcpkg.cmake" `
    "-DVCPKG_TARGET_TRIPLET=$triplet"
if ($LASTEXITCODE -ne 0) { throw "CMake configure failed." }

cmake --build $buildDir --config $Config
if ($LASTEXITCODE -ne 0) { throw "CMake build failed." }

# The vcpkg toolchain copies dependency DLLs next to ZimBridge.dll ("applocal").
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
Copy-Item (Join-Path $buildDir "$Config\*.dll") $outDir -Force

Write-Host "Native libraries written to $outDir" -ForegroundColor Green
Get-ChildItem $outDir -Filter *.dll | ForEach-Object { Write-Host "  $($_.Name)" }
