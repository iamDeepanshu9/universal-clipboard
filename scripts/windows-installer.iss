[Setup]
AppId=UniversalClipboard
AppName=Universal Clipboard
AppVersion=0.1.0
DefaultDirName={localappdata}\Programs\Universal Clipboard
DefaultGroupName=Universal Clipboard
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts
OutputBaseFilename=UniversalClipboard-Windows-x64
Compression=lzma2

[Files]
Source: "..\artifacts\windows\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\Universal Clipboard"; Filename: "{app}\UniversalClipboard.exe"
