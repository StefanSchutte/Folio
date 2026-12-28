#ifndef AppVersion
  #define AppVersion "11.0.0"
#endif

#define AppName "Folio"
#define AppPublisher "Folio Document Suite"
#define AppURL "https://github.com/StefanSchutte/Folio"
#define AppExeName "Folio.exe"

[Setup]
AppId={{8E9A5F1B-4C7D-4B21-9A63-1D2E3F4A5B6C}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}/issues
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=..\src\Folio.Desktop\Assets\folio.ico
UninstallDisplayIcon={app}\{#AppExeName}
OutputDir=..\dist
OutputBaseFilename=Folio-Setup-x64
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ChangesAssociations=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional icons:"; Flags: unchecked
Name: "associate"; Description: "Register &Folio file associations (.fbook, .fdesign, .fsheet) and 'Open with Folio' for documents"; GroupDescription: "Windows integration:"

[Files]
Source: "..\publish\folio-win-x64\{#AppExeName}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Registry]
; Native Folio formats (.fdesign, .fsheet)
Root: HKA; Subkey: "Software\Classes\.fdesign"; ValueType: string; ValueName: ""; ValueData: "Folio.Design"; Flags: uninsdeletevalue; Tasks: associate
Root: HKA; Subkey: "Software\Classes\Folio.Design"; ValueType: string; ValueName: ""; ValueData: "Folio Design File"; Flags: uninsdeletekey; Tasks: associate
Root: HKA; Subkey: "Software\Classes\Folio.Design\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"",0"; Tasks: associate
Root: HKA; Subkey: "Software\Classes\Folio.Design\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" ""%1"""; Tasks: associate

Root: HKA; Subkey: "Software\Classes\.fbook"; ValueType: string; ValueName: ""; ValueData: "Folio.Book"; Flags: uninsdeletevalue; Tasks: associate
Root: HKA; Subkey: "Software\Classes\Folio.Book"; ValueType: string; ValueName: ""; ValueData: "Folio Author Studio Book"; Flags: uninsdeletekey; Tasks: associate
Root: HKA; Subkey: "Software\Classes\Folio.Book\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"",0"; Tasks: associate
Root: HKA; Subkey: "Software\Classes\Folio.Book\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" ""%1"""; Tasks: associate

Root: HKA; Subkey: "Software\Classes\.fsheet"; ValueType: string; ValueName: ""; ValueData: "Folio.Sheet"; Flags: uninsdeletevalue; Tasks: associate
Root: HKA; Subkey: "Software\Classes\Folio.Sheet"; ValueType: string; ValueName: ""; ValueData: "Folio Spreadsheet"; Flags: uninsdeletekey; Tasks: associate
Root: HKA; Subkey: "Software\Classes\Folio.Sheet\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"",0"; Tasks: associate
Root: HKA; Subkey: "Software\Classes\Folio.Sheet\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" ""%1"""; Tasks: associate

; Register Folio in "Open with" menu for common document formats without hijacking user defaults
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExeName}"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "Folio Document Suite"; Flags: uninsdeletekey; Tasks: associate
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExeName}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" ""%1"""; Tasks: associate
Root: HKA; Subkey: "Software\Classes\.pdf\OpenWithProgids"; ValueType: string; ValueName: "Folio.Document"; ValueData: ""; Flags: uninsdeletevalue; Tasks: associate
Root: HKA; Subkey: "Software\Classes\.docx\OpenWithProgids"; ValueType: string; ValueName: "Folio.Document"; ValueData: ""; Flags: uninsdeletevalue; Tasks: associate
Root: HKA; Subkey: "Software\Classes\.xlsx\OpenWithProgids"; ValueType: string; ValueName: "Folio.Document"; ValueData: ""; Flags: uninsdeletevalue; Tasks: associate
Root: HKA; Subkey: "Software\Classes\.pptx\OpenWithProgids"; ValueType: string; ValueName: "Folio.Document"; ValueData: ""; Flags: uninsdeletevalue; Tasks: associate
Root: HKA; Subkey: "Software\Classes\.md\OpenWithProgids"; ValueType: string; ValueName: "Folio.Document"; ValueData: ""; Flags: uninsdeletevalue; Tasks: associate
Root: HKA; Subkey: "Software\Classes\.diff\OpenWithProgids"; ValueType: string; ValueName: "Folio.Document"; ValueData: ""; Flags: uninsdeletevalue; Tasks: associate
Root: HKA; Subkey: "Software\Classes\.patch\OpenWithProgids"; ValueType: string; ValueName: "Folio.Document"; ValueData: ""; Flags: uninsdeletevalue; Tasks: associate
Root: HKA; Subkey: "Software\Classes\Folio.Document"; ValueType: string; ValueName: ""; ValueData: "Folio Document"; Flags: uninsdeletekey; Tasks: associate
Root: HKA; Subkey: "Software\Classes\Folio.Document\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"",0"; Tasks: associate
Root: HKA; Subkey: "Software\Classes\Folio.Document\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" ""%1"""; Tasks: associate

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent
