; Instalador de Liquidación de Fletes · G&T Logística (Inno Setup 6)
; Se compila con publicar.ps1, o abriendo este archivo en Inno Setup y tocando Compile
; (antes hay que publicar la app en ..\publish).

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#define AppName "Liquidación de Fletes"
#define AppExe "GyT.Fletes.exe"
#ifexist "MicrosoftEdgeWebview2Setup.exe"
  #define ExisteWebView2Setup
#endif

[Setup]
; No cambiar el AppId: es lo que permite actualizar instalando encima.
AppId={{8F3C2A10-5B7E-4C1D-9A2F-6E4B7C9D1A23}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Royal Tech
AppPublisherURL=https://royaltech.com.ar
DefaultDirName={autopf}\GyT Fletes
DefaultGroupName=GyT Fletes
DisableProgramGroupPage=yes
OutputDir=..\dist
OutputBaseFilename=GyTFletes_Setup_{#AppVersion}
#if FileExists(AddBackslash(SourcePath) + "..\src\GyT.Fletes\Assets\gyt.ico")
SetupIconFile=..\src\GyT.Fletes\Assets\gyt.ico
#endif
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName} - G&T Logística
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
MinVersion=10.0.17763
; Si la app está abierta, el instalador pide cerrarla (mismo nombre que el Mutex de App.xaml.cs).
AppMutex=GyTFletes_InstanciaUnica

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[Tasks]
Name: "desktopicon"; Description: "Crear acceso directo en el escritorio"; GroupDescription: "Accesos directos:"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
#ifexist "MicrosoftEdgeWebview2Setup.exe"
Source: "MicrosoftEdgeWebview2Setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: not WebView2Instalado
#endif

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
#ifexist "MicrosoftEdgeWebview2Setup.exe"
Filename: "{tmp}\MicrosoftEdgeWebview2Setup.exe"; Parameters: "/silent /install"; StatusMsg: "Instalando Microsoft WebView2..."; Check: not WebView2Instalado; Flags: waituntilterminated
#endif
Filename: "{app}\{#AppExe}"; Description: "Abrir {#AppName}"; Flags: nowait postinstall skipifsilent

; Los datos (base, configuración) están en %LOCALAPPDATA%\GyTFletes y en la carpeta de backup:
; desinstalar NO los borra, a propósito.

[Code]
const
  WebView2Clave = '\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';

function WebView2Instalado: Boolean;
var
  Version: String;
begin
  Result :=
    (RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node' + WebView2Clave, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0')) or
    (RegQueryStringValue(HKLM, 'SOFTWARE' + WebView2Clave, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0')) or
    (RegQueryStringValue(HKCU, 'Software' + WebView2Clave, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0'));
end;

function InitializeSetup: Boolean;
begin
  Result := True;
#ifndef ExisteWebView2Setup
  if not WebView2Instalado then
    MsgBox('Esta PC no tiene Microsoft WebView2, que la app necesita para mostrar las pantallas.' + #13#10 +
           'Se instala igual, pero después descargá e instalá "WebView2 Runtime" desde el sitio de Microsoft.',
           mbInformation, MB_OK);
#endif
end;
