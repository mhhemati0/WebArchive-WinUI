<#
.SYNOPSIS
  One-shot setup for the native libzim bridge (ZimBridge.dll + libzim, xapian, icu, zstd, lzma DLLs).
  Installs vcpkg if needed, builds everything, and puts the DLLs in native\out\<Arch>\
  so the next "winapp run" / "dotnet build" copies them next to WebArchive.exe.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\scripts\setup-native.ps1
#>
param(
    [ValidateSet('x64', 'ARM64')]
    [string]$Arch = 'x64',
    # vcpkg must live in a path WITHOUT spaces (your user folder has one), so default to C:\vcpkg.
    [string]$VcpkgRoot = $(if ($env:VCPKG_ROOT) { $env:VCPKG_ROOT } else { 'C:\vcpkg' })
)
$ErrorActionPreference = 'Stop'

if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    throw "Git is required. Install it with:  winget install Git.Git   (then reopen the terminal)"
}

# --- Visual Studio C++ toolchain ---------------------------------------------------------
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vsPath = $null
if (Test-Path $vswhere) {
    $vsPath = & $vswhere -latest -products * `
        -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
}
if (-not $vsPath) {
    throw @"
The Visual Studio C++ build tools are missing. Install them with:
  winget install Microsoft.VisualStudio.2022.BuildTools --override "--passive --wait --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended"
then run this script again.
"@
}

# --- CMake (use the copy bundled with Visual Studio if it is not on PATH) -----------------
if (-not (Get-Command cmake -ErrorAction SilentlyContinue)) {
    $vsCmake = Join-Path $vsPath 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin'
    if (Test-Path "$vsCmake\cmake.exe") { $env:PATH = "$vsCmake;$env:PATH" }
    else { throw "CMake not found. Install it with:  winget install Kitware.CMake" }
}

# --- vcpkg --------------------------------------------------------------------------------
if (-not (Test-Path (Join-Path $VcpkgRoot 'vcpkg.exe'))) {
    if (-not (Test-Path $VcpkgRoot)) {
        Write-Host "Cloning vcpkg into $VcpkgRoot ..." -ForegroundColor Cyan
        git clone https://github.com/microsoft/vcpkg.git $VcpkgRoot
        if ($LASTEXITCODE -ne 0) { throw "git clone failed." }
    }
    & (Join-Path $VcpkgRoot 'bootstrap-vcpkg.bat') -disableMetrics
    if ($LASTEXITCODE -ne 0) { throw "vcpkg bootstrap failed." }
}
$env:VCPKG_ROOT = $VcpkgRoot

# --- Build libzim + the bridge (first run takes roughly 10-30 minutes) ---------------------
Write-Host "Building libzim and ZimBridge.dll for $Arch (first run is slow, later runs are cached)..." -ForegroundColor Cyan
& (Join-Path $PSScriptRoot '..\native\build.ps1') -Arch $Arch -VcpkgRoot $VcpkgRoot

Write-Host "`nDone. Now run:  winapp run" -ForegroundColor Green
