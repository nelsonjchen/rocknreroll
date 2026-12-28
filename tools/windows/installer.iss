; The Windows installer, for Inno Setup 7. tools/windows_installer.py compiles it and gives it, with /D:
;   Version, AppName, DataName   from csgame/project.godot and tools/windows_export.py
;   Payload                      the unzipped release folder, with installed-files.txt (its file list) in it
;   Art                          the folder with the icon and the two pictures
;   Stamp                        the date the installed files get, so the same zip gives the same installer
;   Out, OutName                 where the installer goes
; A test build also sets AppId, RunParameters and AllowedArchitectures, so that it can't touch a real install.
#ifndef AppId
  #define AppId "{7664BD43-FCDE-498A-BE03-5F67B9144464}"
#endif
#ifndef RunParameters
  #define RunParameters ""
#endif
#ifndef AllowedArchitectures
  #define AllowedArchitectures "x64compatible"
#endif
#define Exe "rocknreroll.exe"
#define FileList "installed-files.txt"
#define Libraries "data_KatamariReroll_windows_x86_64"

[Setup]
AppId={{#AppId}
AppName={#AppName}
AppVersion={#Version}
AppVerName={#AppName} {#Version}
AppPublisher=mindflakes
AppPublisherURL=https://github.com/nelsonjchen/rocknreroll
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\{#Exe}
VersionInfoVersion={#Version}
VersionInfoDescription={#AppName} setup
VersionInfoCopyright=Copyright (C) 2026 Nelson Chen
; For this user only, so Windows never asks for an administrator. {autopf} is then %LOCALAPPDATA%\Programs.
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
DisableWelcomePage=no
; ShouldSkipPage leaves the folder page out of an update, as Inno's own "auto" does, unless the drive is gone.
DisableDirPage=no
AlwaysShowDirOnReadyPage=yes
; The setup program itself stays 32-bit, so that a 32-bit Windows shows our message instead of its own error.
ArchitecturesAllowed={#AllowedArchitectures}
ArchitecturesInstallIn64BitMode={#AllowedArchitectures}
MinVersion=10.0
; Inno's own way closes a running game without asking in a silent update. PrepareToInstall asks instead.
CloseApplications=no
RestartApplications=no
ShowLanguageDialog=auto
WizardStyle=modern
SetupIconFile={#Art}\RockAndReroll.ico
WizardImageFile={#Art}\wizard.png
WizardSmallImageFile={#Art}\wizard-small.png
Compression=lzma2/max
SolidCompression=yes
TimeStampsInUTC=yes
TouchDate={#Stamp}
TouchTime=00:00
OutputDir={#Out}
OutputBaseFilename={#OutName}

[Languages]
; REROLL's languages. The first is for everyone else.
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "it"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"

[Messages]
en.WelcomeLabel2=This installs [name/ver] on your computer.%n%nYou need your own copy of Katamari Damacy REROLL to play.
ja.WelcomeLabel2=[name/ver] をこのコンピューターにインストールします。%n%nプレイするには、お手持ちの「塊魂アンコール」が必要です。
fr.WelcomeLabel2=Ce programme installe [name/ver] sur votre ordinateur.%n%nPour jouer, il vous faut votre propre exemplaire de Katamari Damacy REROLL.
de.WelcomeLabel2=Dieses Programm installiert [name/ver] auf Ihrem Computer.%n%nZum Spielen brauchen Sie Ihr eigenes Exemplar von Katamari Damacy REROLL.
it.WelcomeLabel2=Questo programma installa [name/ver] sul computer.%n%nPer giocare serve la propria copia di Katamari Damacy REROLL.
es.WelcomeLabel2=Este programa instala [name/ver] en su equipo.%n%nPara jugar necesita su propia copia de Katamari Damacy REROLL.
en.WindowsVersionNotSupported={#AppName} needs a 64-bit Windows 10 or 11. This Windows is not one, so nothing was installed.
ja.WindowsVersionNotSupported={#AppName} には 64 ビット版の Windows 10 または 11 が必要です。この Windows は対応していないため、何もインストールしていません。
fr.WindowsVersionNotSupported={#AppName} a besoin de Windows 10 ou 11 en version 64 bits. Ce Windows ne convient pas : rien n'a été installé.
de.WindowsVersionNotSupported={#AppName} braucht ein 64-Bit-Windows 10 oder 11. Dieses Windows passt nicht, deshalb wurde nichts installiert.
it.WindowsVersionNotSupported={#AppName} richiede Windows 10 o 11 a 64 bit. Questo Windows non è adatto, quindi non è stato installato nulla.
es.WindowsVersionNotSupported={#AppName} necesita Windows 10 u 11 de 64 bits. Este Windows no sirve, así que no se ha instalado nada.
en.ConfirmUninstall=Remove %1 from this computer?%n%nYour saves and settings are kept.
ja.ConfirmUninstall=%1 をこのコンピューターから削除しますか？%n%nセーブデータと設定は残ります。
fr.ConfirmUninstall=Supprimer %1 de cet ordinateur ?%n%nVos sauvegardes et vos réglages sont conservés.
de.ConfirmUninstall=%1 von diesem Computer entfernen?%n%nIhre Spielstände und Einstellungen bleiben erhalten.
it.ConfirmUninstall=Rimuovere %1 da questo computer?%n%nI salvataggi e le impostazioni vengono conservati.
es.ConfirmUninstall=¿Quitar %1 de este equipo?%n%nSus partidas guardadas y ajustes se conservan.

[CustomMessages]
en.StartGame=Start {#AppName}
ja.StartGame={#AppName} を起動する
fr.StartGame=Démarrer {#AppName}
de.StartGame={#AppName} starten
it.StartGame=Avvia {#AppName}
es.StartGame=Iniciar {#AppName}
en.Running={#AppName} is running, or its files are in use.%n%nClose it, then choose Retry.
ja.Running={#AppName} が起動中か、ファイルが使用中です。%n%n終了してから「再試行」を選んでください。
fr.Running={#AppName} est ouvert, ou ses fichiers sont utilisés.%n%nFermez-le, puis choisissez Réessayer.
de.Running={#AppName} läuft noch, oder seine Dateien werden benutzt.%n%nBeenden Sie es und wählen Sie dann „Wiederholen“.
it.Running={#AppName} è aperto oppure i suoi file sono in uso.%n%nChiuderlo, poi scegliere Riprova.
es.Running={#AppName} está abierto o sus archivos están en uso.%n%nCiérrelo y elija Reintentar.
en.StillRunning={#AppName} is still running. Nothing was changed.
ja.StillRunning={#AppName} がまだ起動しています。何も変更していません。
fr.StillRunning={#AppName} est toujours ouvert. Rien n'a été modifié.
de.StillRunning={#AppName} läuft noch. Es wurde nichts geändert.
it.StillRunning={#AppName} è ancora aperto. Non è stato modificato nulla.
es.StillRunning={#AppName} sigue abierto. No se ha cambiado nada.
en.Older=A newer version of {#AppName} (%1) is installed.%n%nReplace it with the older version {#Version}?
ja.Older=新しいバージョンの {#AppName} (%1) がインストールされています。%n%n古いバージョン {#Version} に置き換えますか？
fr.Older=Une version plus récente de {#AppName} (%1) est installée.%n%nLa remplacer par l'ancienne version {#Version} ?
de.Older=Eine neuere Version von {#AppName} (%1) ist installiert.%n%nDurch die ältere Version {#Version} ersetzen?
it.Older=È installata una versione più recente di {#AppName} (%1).%n%nSostituirla con la versione precedente {#Version}?
es.Older=Hay una versión más reciente de {#AppName} (%1) instalada.%n%n¿Reemplazarla por la versión anterior {#Version}?
en.DeleteGameData=Also delete the game data built from your copy of REROLL?%n%nThe game can build it again.%2%n%nYour saves and settings are kept either way, in:%n%1
ja.DeleteGameData=お手持ちの「塊魂アンコール」から作成したゲームデータも削除しますか？%n%nあとでゲームが作り直せます。%2%n%nどちらを選んでも、セーブデータと設定は次の場所に残ります：%n%1
fr.DeleteGameData=Supprimer aussi les données de jeu créées à partir de votre exemplaire de REROLL ?%n%nLe jeu peut les recréer.%2%n%nDans tous les cas, vos sauvegardes et vos réglages sont conservés dans :%n%1
de.DeleteGameData=Auch die Spieldaten löschen, die aus Ihrem Exemplar von REROLL erstellt wurden?%n%nDas Spiel kann sie neu erstellen.%2%n%nIhre Spielstände und Einstellungen bleiben in jedem Fall erhalten, in:%n%1
it.DeleteGameData=Eliminare anche i dati di gioco creati dalla propria copia di REROLL?%n%nIl gioco può ricrearli.%2%n%nIn ogni caso i salvataggi e le impostazioni vengono conservati in:%n%1
es.DeleteGameData=¿Eliminar también los datos del juego creados a partir de su copia de REROLL?%n%nEl juego puede volver a crearlos.%2%n%nEn cualquier caso, sus partidas guardadas y ajustes se conservan en:%n%1
en.DiscAgain=The extras from your US PS2 disc need the disc again.
ja.DiscAgain=北米版 PS2 ディスクの追加データを戻すには、もう一度そのディスクが必要です。
fr.DiscAgain=Pour les suppléments de votre disque PS2 américain, il faudra de nouveau le disque.
de.DiscAgain=Für die Extras von Ihrer US-PS2-Disc wird die Disc wieder gebraucht.
it.DiscAgain=Per gli extra del disco PS2 americano servirà di nuovo il disco.
es.DiscAgain=Para los extras de su disco de PS2 de EE. UU. hará falta de nuevo el disco.
en.DataLeft=Some game data could not be deleted. It is in:%n%1
ja.DataLeft=一部のゲームデータを削除できませんでした。場所：%n%1
fr.DataLeft=Certaines données de jeu n'ont pas pu être supprimées. Elles sont dans :%n%1
de.DataLeft=Einige Spieldaten konnten nicht gelöscht werden. Sie sind in:%n%1
it.DataLeft=Non è stato possibile eliminare alcuni dati di gioco. Si trovano in:%n%1
es.DataLeft=No se han podido eliminar algunos datos del juego. Están en:%n%1

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Dirs]
; The uninstaller removes the program folder if it is empty then, also after a repair, when Setup found it already there.
Name: "{app}"; Flags: uninsalwaysuninstall

[Files]
; ignoreversion: installing again also replaces a damaged file of the same version.
Source: "{#Payload}\*"; Excludes: "\{#FileList}"; DestDir: "{app}"; Flags: ignoreversion overwritereadonly uninsremovereadonly recursesubdirs touch
; Last: after an update that was cut short, the old list still names the old files.
Source: "{#Payload}\{#FileList}"; DestDir: "{app}"; Flags: ignoreversion overwritereadonly uninsremovereadonly touch

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#Exe}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#Exe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#Exe}"; Parameters: "{#RunParameters}"; WorkingDir: "{app}"; Description: "{cm:StartGame}"; Flags: postinstall nowait skipifsilent

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#AppId}_is1';
  ReparsePoint = $400;
  GenericWrite = $40000000;
  SharedByAll = 7;
  OpenExisting = 3;
  SharingViolation = 32;

var
  OldFiles: TArrayOfString;
  DeleteGameData: Boolean;

function CreateFile(Name: String; Access, Share, Security, Disposition, Flags, Template: LongWord): LongInt;
  external 'CreateFileW@kernel32.dll stdcall';
function CloseHandle(Handle: LongInt): LongBool;
  external 'CloseHandle@kernel32.dll stdcall';
function SetFileAttributes(Name: String; Attributes: LongWord): LongBool;
  external 'SetFileAttributesW@kernel32.dll stdcall';

function IsLink(const Path: String): Boolean;
var
  Found: TFindRec;
begin
  Result := FindFirst(RemoveBackslashUnlessRoot(Path), Found);
  if Result then begin
    Result := Found.Attributes and ReparsePoint <> 0;
    FindClose(Found);
  end;
end;

{ A name from a file list may only be a file below the program folder, whatever happened to that list. }
function IsPlainName(const Name: String): Boolean;
begin
  Result := (Name <> '') and (Name[1] <> '\') and (Pos('..', Name) = 0) and (Pos(':', Name) = 0) and (Pos('/', Name) = 0)
    and (Pos('*', Name) = 0) and (Pos('?', Name) = 0);
end;

function Listed(const Name: String; const Names: TArrayOfString): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 0 to GetArrayLength(Names) - 1 do
    if CompareText(Name, Names[I]) = 0 then
      Result := True;
end;

{ The installed copy's own file list. Empty if there is none, or if a file of that name is somebody else's. }
procedure LoadFileList(var Names: TArrayOfString);
begin
  if not LoadStringsFromFile(ExpandConstant('{app}\{#FileList}'), Names) or not Listed('{#Exe}', Names) or not Listed('{#FileList}', Names) then
    SetArrayLength(Names, 0);
end;

procedure ClearReadOnly(const Path: String);
var
  Found: TFindRec;
begin
  if FindFirst(Path, Found) then begin
    FindClose(Found);
    if Found.Attributes and FILE_ATTRIBUTE_READONLY <> 0 then
      SetFileAttributes(Path, Found.Attributes and not FILE_ATTRIBUTE_READONLY);
  end;
end;

{ Windows refuses to open a running program for writing. A virus scanner can also hold a new file for a moment, so wait a little. }
function InUse(const Path: String): Boolean;
var
  Handle: LongInt;
  Tries: Integer;
begin
  Tries := 0;
  repeat
    if Tries > 0 then
      Sleep(300);
    Handle := CreateFile(Path, GenericWrite, SharedByAll, 0, OpenExisting, 0, 0);
    Result := (Handle = -1) and (DLLGetLastError = SharingViolation);
    if Handle <> -1 then
      CloseHandle(Handle);
    Tries := Tries + 1;
  until not Result or (Tries = 10);
end;

function AnyInUse: Boolean;
var
  Names: TArrayOfString;
  I: Integer;
begin
  { For a read-only program Windows gives another error, whether it runs or not. }
  ClearReadOnly(ExpandConstant('{app}\{#Exe}'));
  Result := InUse(ExpandConstant('{app}\{#Exe}'));
  LoadFileList(Names);
  for I := 0 to GetArrayLength(Names) - 1 do
    if not Result and IsPlainName(Names[I]) then
      Result := InUse(ExpandConstant('{app}\') + Names[I]);
end;

{ Asks to close the game; False if it still runs and the player gave up (or nobody is there to ask). }
function GameClosed: Boolean;
begin
  Result := True;
  while Result and AnyInUse do
    Result := SuppressibleMsgBox(CustomMessage('Running'), mbError, MB_RETRYCANCEL, IDCANCEL) = IDRETRY;
end;

{ A folder below the program folder, and those above it, as far as they are empty. }
procedure RemoveEmptyFolders(Folder: String);
begin
  while (Folder <> '') and RemoveDir(ExpandConstant('{app}\') + Folder) do
    Folder := ExtractFileDir(Folder);
end;

{ ---- install ---- }

function InitializeSetup: Boolean;
var
  Installed: String;
  Old, New: Int64;
begin
  Result := True;
  if RegQueryStringValue(HKCU, UninstallKey, 'DisplayVersion', Installed)
    and StrToVersion(Installed, Old) and StrToVersion('{#Version}', New) and (ComparePackedVersion(Old, New) > 0) then
    Result := SuppressibleMsgBox(FmtMessage(CustomMessage('Older'), [Installed]), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES;
end;

{ Installed before, on a drive (or a network folder) that isn't there now: an update can't go there. }
function InstalledOnLostDrive: Boolean;
var
  Folder: String;
begin
  Result := RegQueryStringValue(HKCU, UninstallKey, 'Inno Setup: App Path', Folder) and (ExtractFileDrive(Folder) <> '')
    and not DirExists(AddBackslash(ExtractFileDrive(Folder)));
end;

procedure InitializeWizard;
var
  Folder: String;
begin
  { Only the folder Inno took from the last install: one given with /DIR stays. }
  if InstalledOnLostDrive and RegQueryStringValue(HKCU, UninstallKey, 'Inno Setup: App Path', Folder)
    and (CompareText(RemoveBackslashUnlessRoot(WizardForm.DirEdit.Text), RemoveBackslashUnlessRoot(Folder)) = 0) then
    WizardForm.DirEdit.Text := ExpandConstant('{autopf}\{#AppName}');
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = wpSelectDir) and RegValueExists(HKCU, UninstallKey, 'Inno Setup: App Path') and not InstalledOnLostDrive;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if not GameClosed then
    Result := CustomMessage('StillRunning')
  else begin
    ClearReadOnly(ExpandConstant('{app}\unins000.exe'));
    ClearReadOnly(ExpandConstant('{app}\unins000.dat'));
  end;
end;

{ Deletes one file of the old version, then the folders this leaves empty. Goes through no link. }
procedure DeleteOldFile(const Name: String);
var
  App, Folder: String;
  Linked: Boolean;
begin
  App := ExpandConstant('{app}\');
  Linked := False;
  Folder := ExtractFileDir(Name);
  while Folder <> '' do begin
    Linked := Linked or IsLink(App + Folder);
    Folder := ExtractFileDir(Folder);
  end;
  Log('Not in this version: ' + Name);
  if not Linked then begin
    ClearReadOnly(App + Name);
    DeleteFile(App + Name);
    RemoveEmptyFolders(ExtractFileDir(Name));
  end;
  { Inno's uninstaller remembers it too, so ours must know about the link then. }
  if FileExists(App + Name) then
    SaveStringToFile(App + '{#FileList}', Name + #13#10, True);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  NewFiles: TArrayOfString;
  Uninstaller: String;
  I: Integer;
begin
  if CurStep = ssInstall then begin
    LoadFileList(OldFiles);
    { Our uninstaller without its log is of no use; Inno would put a second one beside it. }
    if RegQueryStringValue(HKCU, UninstallKey, 'UninstallString', Uninstaller) then begin
      Uninstaller := RemoveQuotes(Uninstaller);
      if (CompareText(Uninstaller, ExpandConstant('{app}\unins000.exe')) = 0) and not FileExists(ExpandConstant('{app}\unins000.dat')) then
        DeleteFile(Uninstaller);
    end;
  end
  else if CurStep = ssPostInstall then begin
    LoadFileList(NewFiles);
    for I := 0 to GetArrayLength(OldFiles) - 1 do
      { Without a new list there is no telling which files are old. }
      if (GetArrayLength(NewFiles) > 0) and IsPlainName(OldFiles[I]) and not Listed(OldFiles[I], NewFiles) then
        DeleteOldFile(OldFiles[I]);
  end;
end;

{ ---- uninstall ---- }

{ Where the game keeps saves, settings and game data: %APPDATA% as it reads it (csgame/Platform/AppFolder.cs). }
function DataFolder: String;
begin
  Result := GetEnv('APPDATA');
  if Trim(Result) = '' then
    Result := ExpandConstant('{userappdata}');
  Result := AddBackslash(Result) + '{#DataName}';
end;

function InitializeUninstall: Boolean;
begin
  Result := GameClosed;
end;

{ One of our folders, or one above it, may be a link by now: remove the link itself, so that nothing behind it is deleted.
  Folders that are not ours are left alone. }
procedure RemoveLinks(const Folder: String);
begin
  if Folder <> '' then begin
    RemoveLinks(ExtractFileDir(Folder));
    if IsLink(ExpandConstant('{app}\') + Folder) then
      RemoveDir(ExpandConstant('{app}\') + Folder);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  GameData, Disc: String;
  I: Integer;
begin
  GameData := DataFolder + '\game-data';
  if CurUninstallStep = usUninstall then begin
    LoadFileList(OldFiles);
    for I := 0 to GetArrayLength(OldFiles) - 1 do
      if IsPlainName(OldFiles[I]) then
        RemoveLinks(ExtractFileDir(OldFiles[I]));
    { The big one, even if the list is lost. }
    RemoveLinks('{#Libraries}');
    ClearReadOnly(ExpandConstant('{uninstallexe}'));
    { A silent uninstall deletes no data, and nothing is deleted where the folder is a link to another place. }
    if not UninstallSilent and DirExists(GameData) and not IsLink(DataFolder) and not IsLink(GameData) then begin
      { What a US disc added can't be built from REROLL. }
      if DirExists(GameData + '\us') then
        Disc := #13#10 + CustomMessage('DiscAgain');
      DeleteGameData := MsgBox(FmtMessage(CustomMessage('DeleteGameData'), [DataFolder, Disc]), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
      { The game, started again since the first check, or another copy of it, has its code open, or the lock file while its setup
        still builds the data (csgame/Import/GameImport.cs): Windows would delete all but that. }
      while DeleteGameData and (InUse(GameData + '\code\Recovered.dll') or InUse(GameData + '\.import.lock')) do
        DeleteGameData := MsgBox(CustomMessage('Running'), mbError, MB_RETRYCANCEL) = IDRETRY;
    end;
  end
  else if CurUninstallStep = usPostUninstall then begin
    { Inno forgets the folders of an install whose uninstall log was lost. }
    for I := 0 to GetArrayLength(OldFiles) - 1 do
      if IsPlainName(OldFiles[I]) then
        RemoveEmptyFolders(ExtractFileDir(OldFiles[I]));
    { DelTree removes a link it meets, never what is behind it. }
    if DeleteGameData and not DelTree(GameData, True, True, True) then
      MsgBox(FmtMessage(CustomMessage('DataLeft'), [GameData]), mbError, MB_OK);
  end;
end;
