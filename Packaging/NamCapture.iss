; SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
; SPDX-License-Identifier: GPL-3.0-only

; NAM Capture's Windows installer (Inno Setup 6), built by the Package workflow, which passes:
;   AppVersion  the version (NamCaptureVersion in Directory.Build.props)
;   SourceDir   the assembled folder: both plugins' bundles in clap\ and vst3\, README.txt, LICENSE.txt,
;               THIRD-PARTY-NOTICES.txt and licenses\
;   OutputDir   where the installer goes

#ifndef AppVersion
  #error AppVersion isn't defined: pass /DAppVersion=<version> (the Package workflow does).
#endif

[Setup]
; Never change it: a newer version finds the older one by it
AppId={{B0C5E1D7-52F8-4A39-9E64-7D13A8F2C06B}
AppName=NAM Capture
AppVersion={#AppVersion}
AppPublisher=Mike Oliphant
AppPublisherURL=https://github.com/mikeoliphant
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Only the README, the licenses and the uninstaller go here, so there is nothing to choose
DefaultDirName={autopf}\NAM Capture
DisableDirPage=yes
DisableProgramGroupPage=yes
; For everyone (needs administrator rights) or just the current user, as chosen.
PrivilegesRequiredOverridesAllowed=dialog
SetupIconFile=..\Dependencies\nam-cpu-trainer\gui\NamTrainerGui\Icon.ico
UninstallDisplayName=NAM Capture
LicenseFile={#SourceDir}\LICENSE.txt
Compression=lzma2
SolidCompression=yes
OutputDir={#OutputDir}
OutputBaseFilename=NamCapture-{#AppVersion}-setup
WizardStyle=modern

[Tasks]
Name: "clap"; Description: "CLAP"; GroupDescription: "Install the plugins (NAM Capture and NAM AB) as:"
Name: "vst3"; Description: "VST3"; GroupDescription: "Install the plugins (NAM Capture and NAM AB) as:"

; The bundles' old files: a newer version may not have them all, and both plugins have to be from the same version
[InstallDelete]
Type: filesandordirs; Name: "{autocf64}\CLAP\NamCapturePlugin"
Type: filesandordirs; Name: "{autocf64}\CLAP\NamABPlugin"
Type: filesandordirs; Name: "{autocf64}\VST3\NamCapturePlugin.vst3"
Type: filesandordirs; Name: "{autocf64}\VST3\NamABPlugin.vst3"

[Files]
Source: "{#SourceDir}\README.txt"; DestDir: "{app}"; Flags: ignoreversion isreadme
Source: "{#SourceDir}\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion recursesubdirs createallsubdirs
; The plugins go where DAWs look for them: Common Files\CLAP and Common Files\VST3, in Program Files for everyone, or
; in %LOCALAPPDATA%\Programs\Common for the current user ({autocf64} is whichever the installation is).
Source: "{#SourceDir}\clap\*"; DestDir: "{autocf64}\CLAP"; Flags: ignoreversion recursesubdirs createallsubdirs; Tasks: clap
Source: "{#SourceDir}\vst3\*"; DestDir: "{autocf64}\VST3"; Flags: ignoreversion recursesubdirs createallsubdirs; Tasks: vst3

; What the plugins need, offered on the last page if it isn't there
[Run]
Filename: "https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe"; Description: "Download the .NET 10 Desktop Runtime from Microsoft (needed, and not found)"; Flags: postinstall shellexec nowait skipifsilent; Check: NeedsDotNet
Filename: "https://github.com/mikeoliphant/nam-cpu-trainer/releases/latest"; Description: "Open the download page of nam-cpu-trainer (needed to train models, and not found)"; Flags: postinstall shellexec nowait skipifsilent; Check: NeedsTrainer

[Code]
// The plugins run on .NET 10 or later
function NeedsDotNet: Boolean;
var
  Found: TFindRec;
  Major: Integer;
begin
  Result := True;

  if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\*'), Found) then
  begin
    try
      repeat
        Major := StrToIntDef(Copy(Found.Name, 1, Pos('.', Found.Name) - 1), 0);

        if Major >= 10 then
          Result := False;
      until not FindNext(Found);
    finally
      FindClose(Found);
    end;
  end;
end;

// Where the plugin looks for it (TrainerFinder.FindInstalled)
function NeedsTrainer: Boolean;
begin
  Result := not FileExists(ExpandConstant('{commonpf64}\nam-cpu-trainer\nam-cpu-trainer.exe'))
    and not FileExists(ExpandConstant('{localappdata}\Programs\nam-cpu-trainer\nam-cpu-trainer.exe'));
end;
