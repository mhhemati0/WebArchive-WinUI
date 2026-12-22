; Inno Setup script for Web Archives. Built by publish.ps1 -Installer
; (SourceDir and Arch are passed in on the command line.)

#ifndef SourceDir
  #define SourceDir "dist\WebArchives-x64"
#endif
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef Arch
  #define Arch "x64"
#endif

[Setup]
AppId={{6B1C2A1E-3D54-4C7E-9B7B-5E0F7C8A21D4}
AppName=Web Archives
AppVersion={#AppVersion}
LicenseFile=..\LICENSE
AppPublisher=Web Archives
DefaultDirName={autopf}\Web Archives
DefaultGroupName=Web Archives
OutputBaseFilename=WebArchives-Setup-{#Arch}
SetupIconFile=..\src\Assets\AppIcon.ico
UninstallDisplayIcon={app}\WebArchive.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequiredOverridesAllowed=dialog
#if Arch == "ARM64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Web Archives"; Filename: "{app}\WebArchive.exe"
Name: "{autodesktop}\Web Archives"; Filename: "{app}\WebArchive.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"

[Run]
Filename: "{app}\WebArchive.exe"; Description: "Start Web Archives"; Flags: nowait postinstall skipifsilent
