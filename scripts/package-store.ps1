<#
  Builds the Microsoft Store package (.msix) for Web Archives.

  Usage (from the folder that contains WebArchive.sln, in PowerShell):
      .\scripts\package-store.ps1            # dist\WebArchives-x64.msix  -> upload this in Partner Center
      .\scripts\package-store.ps1 -Arch ARM64
      .\scripts\package-store.ps1 -Test      # signed with a throw-away certificate so you can install it
                                             # on THIS PC first (run PowerShell as Administrator)

  The Store signs the real package for you, so the normal build is deliberately unsigned.
  Needs the Windows 10/11 SDK (makeappx.exe and signtool.exe). It is installed with Visual Studio's
  ".NET desktop" / "Windows application development" workloads.
#>
param(
    [ValidateSet('x64', 'ARM64')] [string]$Arch = 'x64',
    [switch]$Test,
    [switch]$SkipPublish,
    [switch]$NoPri      # skip building resources.pri (use if the packaged app fails to start)
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\WebArchive.csproj'
$publishDir = Join-Path $root "dist\WebArchives-$Arch"

# Values from Partner Center > Product identity
$storeName = 'MHHemati.WebArchive'
$storePublisher = 'CN=4CBCBB0F-3ADF-42AD-B078-C1B0C676B2D1'
$publisherDisplay = 'MH Hemati'

$v = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $v) { $v = '1.0.0' }
$parts = @($v.Split('.')); while ($parts.Count -lt 3) { $parts += '0' }
$version = ($parts[0..2] -join '.') + '.0'   # the Store requires the 4th number to be 0

function Find-SdkTool([string]$name, [string]$archFolder) {
    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $hit = Get-ChildItem $kits -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^10\.' } |
        Sort-Object { [version]$_.Name } -Descending |
        ForEach-Object { Join-Path $_.FullName "$archFolder\$name" } | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $hit) { throw "$name not found. Install the Windows 10/11 SDK (Visual Studio Installer > Individual components > Windows 11 SDK)." }
    $hit
}
if ($Test) {
    $isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $isAdmin) { throw "-Test must run in an Administrator PowerShell (it trusts a throw-away certificate on this PC). Right-click PowerShell > Run as administrator, cd to the project folder and run it again." }
}
$makeappx = Find-SdkTool 'makeappx.exe' 'x64'
$makepri = Find-SdkTool 'makepri.exe' 'x64'

if (-not $SkipPublish -or -not (Test-Path (Join-Path $publishDir 'WebArchive.exe'))) {
    & (Join-Path $PSScriptRoot 'publish.ps1') -Arch $Arch
}

$name = $storeName; $publisher = $storePublisher; $suffix = ''
if ($Test) { $name = "$storeName.Test"; $publisher = 'CN=WebArchive Test'; $suffix = '-test' }

# Stage: the published app + manifest + Store logos
$stage = Join-Path $root "dist\msix-$Arch"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
Copy-Item $publishDir $stage -Recurse
# makeappx silently skips hidden files (coreclr.dll, System.*.dll ...), so clear that flag first.
Get-ChildItem $stage -Recurse -Force -File | Where-Object { $_.Attributes -band [IO.FileAttributes]::Hidden } |
    ForEach-Object { $_.Attributes = $_.Attributes -band (-bnot [IO.FileAttributes]::Hidden) }
New-Item -ItemType Directory -Force (Join-Path $stage 'Assets') | Out-Null
Copy-Item (Join-Path $root 'store\Assets\*.png') (Join-Path $stage 'Assets') -Force

# The Store's metadata validation needs the WebView2 .winmd next to Microsoft.UI.Xaml.winmd
# (Microsoft.UI.Xaml.winmd references the WebView2 types). It lives in the WebView2 NuGet package.
if (-not (Test-Path (Join-Path $stage 'Microsoft.Web.WebView2.Core.winmd'))) {
    $nugetRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
    $winmd = Get-ChildItem (Join-Path $nugetRoot 'microsoft.web.webview2') -Recurse -Filter 'Microsoft.Web.WebView2.Core.winmd' -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1
    if ($winmd) {
        Copy-Item $winmd.FullName $stage -Force
        Write-Host "Added $($winmd.Name) from $($winmd.DirectoryName)" -ForegroundColor Cyan
    } else {
        Write-Warning "Microsoft.Web.WebView2.Core.winmd not found under $nugetRoot - the Store certification check 'Windows Runtime metadata validation' will fail."
    }
}

$manifest = Get-Content (Join-Path $root 'store\AppxManifest.template.xml') -Raw
$manifest = $manifest.Replace('{{NAME}}', $name).Replace('{{PUBLISHER}}', $publisher).Replace('{{VERSION}}', $version).
    Replace('{{ARCH}}', $Arch.ToLower()).Replace('{{PUBLISHER_DISPLAY}}', $publisherDisplay)
Set-Content (Join-Path $stage 'AppxManifest.xml') $manifest -Encoding UTF8

# Resource index: without resources.pri Windows cannot pick the right icon size/variant (blurry, plated icon).
# This is what Visual Studio does when it builds an MSIX. Only the .pri files and the Assets folder are indexed
# (indexing every loose file collides with the copies already inside Microsoft.UI.pri).
if (-not $NoPri) {
    $priSrc = Join-Path $root "dist\pri-src-$Arch"
    if (Test-Path $priSrc) { Remove-Item $priSrc -Recurse -Force }
    New-Item -ItemType Directory $priSrc | Out-Null
    Copy-Item (Join-Path $stage '*.pri') $priSrc
    Copy-Item (Join-Path $stage 'Assets') $priSrc -Recurse
    $priConfig = Join-Path $root "dist\priconfig-$Arch.xml"
    & $makepri createconfig /cf $priConfig /dq en-US /o
    if ($LASTEXITCODE -ne 0) { throw "makepri createconfig failed" }
    $priOut = Join-Path $root "dist\resources-$Arch.pri"
    & $makepri new /pr $priSrc /cf $priConfig /mn (Join-Path $stage 'AppxManifest.xml') /of $priOut /o
    if ($LASTEXITCODE -ne 0) { throw "makepri new failed (re-run with -NoPri to build without it)" }
    Copy-Item $priOut (Join-Path $stage 'resources.pri') -Force
}

$msix = Join-Path $root "dist\WebArchives-$Arch$suffix.msix"
if (Test-Path $msix) { Remove-Item $msix -Force }
& $makeappx pack /d $stage /p $msix /o
if ($LASTEXITCODE -ne 0) { throw "makeappx failed" }

if ($Test) {
    $signtool = Find-SdkTool 'signtool.exe' 'x64'
    $pwd1 = ConvertTo-SecureString 'webarchive-test' -AsPlainText -Force
    $cert = New-SelfSignedCertificate -Type Custom -Subject $publisher -KeyUsage DigitalSignature `
        -FriendlyName 'WebArchive test' -CertStoreLocation 'Cert:\CurrentUser\My' `
        -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
    $pfx = Join-Path $root 'dist\test-cert.pfx'
    Export-PfxCertificate -Cert $cert -FilePath $pfx -Password $pwd1 | Out-Null
    & $signtool sign /fd SHA256 /a /f $pfx /p 'webarchive-test' $msix
    if ($LASTEXITCODE -ne 0) { throw "signtool failed" }
    Export-Certificate -Cert $cert -FilePath (Join-Path $root 'dist\test-cert.cer') | Out-Null
    Import-Certificate -FilePath (Join-Path $root 'dist\test-cert.cer') -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople' | Out-Null
    # Replace any previously installed test copy (same version numbers would otherwise keep the OLD one)
    Get-AppxPackage $name | Remove-AppxPackage
    Add-AppxPackage $msix
    & ie4uinit.exe -show   # refresh Windows' icon cache
    Write-Host "Test package installed. Start 'Web Archives' from the Start menu (unpin/re-pin old shortcuts)." -ForegroundColor Green
    Write-Host "Remove it later with:  Get-AppxPackage $name | Remove-AppxPackage"
} else {
    Write-Host "Store package: $msix" -ForegroundColor Green
    Write-Host "Upload this file in Partner Center > your app > Packages. (Unsigned on purpose: the Store signs it.)"
}
