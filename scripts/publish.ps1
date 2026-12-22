<#
  Builds a ready-to-share copy of Web Archives.

  Usage (from the folder that contains WebArchive.sln):
      .\scripts\publish.ps1                 # x64 build -> dist\WebArchives-x64  and  dist\WebArchives-x64.zip
      .\scripts\publish.ps1 -Arch ARM64
      .\scripts\publish.ps1 -Installer      # additionally builds an installer (needs Inno Setup 6: https://jrsoftware.org/isinfo.php)

  The result is self-contained: it needs no .NET, Windows App SDK or WebView2 installer on the target PC
  (WebView2 itself ships with Windows 10/11).
#>
param(
    [ValidateSet('x64', 'ARM64')] [string]$Arch = 'x64',
    [switch]$Installer
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\WebArchive.csproj'
$native = Join-Path $root "native\out\$Arch"
$out = Join-Path $root "dist\WebArchives-$Arch"
$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { $version = '1.0.0' }

# The native libzim bridge is built with the Visual C++ compiler and needs the VC++ runtime.
# Many PCs do not have it, so the runtime DLLs are copied next to the exe ("app-local" deployment,
# which Microsoft allows) and the app works without any extra installer.
function Copy-VcRuntime([string]$dest, [string]$archFolder) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $vs = $null
    if (Test-Path $vswhere) {
        $vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    }
    if ($vs) {
        $redist = Join-Path $vs 'VC\Redist\MSVC'
        $crt = Get-ChildItem $redist -Directory -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -match '^\d' } | Sort-Object Name -Descending |
            ForEach-Object { Get-ChildItem (Join-Path $_.FullName $archFolder) -Directory -Filter 'Microsoft.VC*.CRT' -ErrorAction SilentlyContinue } |
            Select-Object -First 1
        if ($crt) {
            Copy-Item (Join-Path $crt.FullName '*.dll') $dest -Force
            Write-Host "Bundled the Visual C++ runtime from $($crt.FullName)" -ForegroundColor Cyan
            return
        }
    }
    Write-Warning "Visual C++ runtime DLLs not found - PCs without the VC++ Redistributable will not be able to open archives."
}

if (-not (Test-Path (Join-Path $native 'ZimBridge.dll'))) {
    Write-Host "Native libzim bridge missing - building it first (setup-native.ps1)..." -ForegroundColor Yellow
    & (Join-Path $PSScriptRoot 'setup-native.ps1')
}

Write-Host "Publishing ($Arch, Release, self-contained, ReadyToRun)..." -ForegroundColor Cyan
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
dotnet publish $project -c Release -r "win-$Arch" --self-contained true `
    -p:Platform=$Arch -p:PublishReadyToRun=true -p:DebugType=none -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

Copy-VcRuntime $out $(if ($Arch -eq 'ARM64') { 'arm64' } else { 'x64' })

# Some of the runtime files (coreclr.dll, System.*.dll, ...) can come out of the build flagged "Hidden".
# Zip/MSIX tools skip hidden files, which would leave the package unable to start, so clear the flag.
Get-ChildItem $out -Recurse -Force -File | Where-Object { $_.Attributes -band [IO.FileAttributes]::Hidden } |
    ForEach-Object { $_.Attributes = $_.Attributes -band (-bnot [IO.FileAttributes]::Hidden) }

# License texts travel with the program (the app and libzim are GPL).
foreach ($f in 'LICENSE', 'THIRD-PARTY.md', 'README.md') {
    if (Test-Path (Join-Path $root $f)) { Copy-Item (Join-Path $root $f) $out -Force }
}

# Fail loudly if something the app needs is missing from the output.
foreach ($needed in 'WebArchive.exe', 'ZimBridge.dll', 'vcruntime140.dll') {
    if (-not (Test-Path (Join-Path $out $needed))) { Write-Warning "Missing from the build: $needed" }
}

$zip = Join-Path $root "dist\WebArchives-$Arch.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
Write-Host "Portable build: $zip" -ForegroundColor Green

if ($Installer) {
    $iscc = Get-Command iscc.exe -ErrorAction SilentlyContinue
    if (-not $iscc) {
        $candidate = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
        if (Test-Path $candidate) { $iscc = Get-Item $candidate }
    }
    if (-not $iscc) { throw "Inno Setup 6 not found. Install it from https://jrsoftware.org/isinfo.php and run again." }
    & $iscc.Source "/DSourceDir=$out" "/DArch=$Arch" "/DAppVersion=$version" "/O$(Join-Path $root 'dist')" (Join-Path $PSScriptRoot 'installer.iss')
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed" }
    Write-Host "Installer: dist\WebArchives-Setup-$Arch.exe" -ForegroundColor Green
}
