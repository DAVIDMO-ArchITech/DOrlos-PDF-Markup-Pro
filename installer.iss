#ifndef AppVersion
#define AppVersion "1.0.0"
#endif

[Setup]
AppId={{DORLO-PDF-MARKUP-PRO}
AppName=D.Orlo's PDF Markup Pro
AppVersion={#AppVersion}
AppPublisher=D.Orlo
AppPublisherURL=https://github.com/DAVIDMO-ArchITech/DOrlos-PDF-Markup-Pro
AppSupportURL=https://github.com/DAVIDMO-ArchITech/DOrlos-PDF-Markup-Pro/discussions
AppUpdatesURL=https://github.com/DAVIDMO-ArchITech/DOrlos-PDF-Markup-Pro/releases
DefaultDirName={autopf}\D.Orlo\PDF Markup Pro
DefaultGroupName=D.Orlo\PDF Markup Pro
OutputDir=dist
OutputBaseFilename=DOrlos-PDF-Markup-Pro-v{#AppVersion}-win-x64-installer
SetupIconFile=src\Assets\app.ico
Compression=lzma2
SolidCompression=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes
DisableReadyPage=no
UninstallDisplayIcon={app}\PdfMarkupPro.exe
CloseApplications=yes
RestartApplications=no
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"

[Files]
Source: "publish\PdfMarkupPro.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "src\Licenses\ALL-LICENSES.txt"; DestDir: "{app}"; DestName: "THIRD-PARTY-LICENSES.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\D.Orlo\PDF Markup Pro"; Filename: "{app}\PdfMarkupPro.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\PDF Markup Pro"; Filename: "{app}\PdfMarkupPro.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\PdfMarkupPro.exe"; Description: "Launch PDF Markup Pro"; Flags: nowait postinstall skipifsilent
