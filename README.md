# Kubo

Floating taskbar folders for Windows 10 and Windows 11. Group applications, games, and web shortcuts into pinned taskbar icons with live running-state detection, custom themes, and optional taskbar decluttering.

## Download / Descargar

### [⬇ Download Kubo for Windows / Descargar Kubo para Windows](https://github.com/suebern21/kubo/releases/latest)

Open the link and get the `Kubo_Setup` `.exe` file under **Assets**. It is free, and needs neither .NET nor administrator rights. The installer is not signed, so Windows may show a warning: choose **More info**, then **Run anyway**.

Abre el enlace y baja el archivo `.exe` `Kubo_Setup` que está en **Assets**. Es gratis y no necesita .NET ni permisos de administrador. El instalador no está firmado, así que Windows puede mostrar un aviso: pulsa **Más información** y luego **Ejecutar de todas formas**.

## Features

- **Pinned taskbar folders:** Each folder generates a multi-resolution `.ico` and `.lnk` shortcut that can be pinned directly to the Windows taskbar.
- **Floating popup panel:** Grid, horizontal, and vertical layouts with smooth animations, hover-to-open, auto-close on cursor leave, and system light/dark theme detection.
- **Drag to reorder:** Hold an icon inside the popup and drag it to a new place. The order is saved.
- **Live window controls:** Highlights running apps inside each folder so you can focus, minimize, or close them directly from the popup.
- **Taskbar decluttering with Alt+Tab bridge:** Optionally hide open folder apps from the taskbar while keeping them accessible via `Alt+Tab`. Hidden windows are restored when Kubo exits, or the next time it starts if it was killed.
- **Kubo Studio:** Built-in visual editor with live preview, HSV color wheel with recent color history, persistent internal image gallery (`SavedImages`) with rename/delete support, and per-app icon/name customization.
- **Lightweight footprint:** Pure WPF (.NET 10) without Windows Forms or DLR (`dynamic`) dependencies, using Win32 event hooks for minimal idle CPU and RAM usage.

## Requirements

- Windows 10 or Windows 11 (64-bit)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (to build from source)
- [Inno Setup 6](https://jrsoftware.org/isinfo.php) (optional, to build the Windows installer)

## Building from Source

```powershell
dotnet build Kubo.sln -c Release
```

Run the tests:

```powershell
dotnet test Kubo.sln -c Release
```

Run directly:

```powershell
dotnet run --project src/Kubo/Kubo.csproj
```

Publish a self-contained Windows x64 build:

```powershell
dotnet publish src/Kubo/Kubo.csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -p:DebugType=None -p:DebugSymbols=false -o publish/win-x64
```

To build the installer with Inno Setup 6, compile `installer/Kubo.iss` after publishing into `publish/win-x64`.

## User Data

Configuration, generated folder icons, shortcuts, and saved gallery images are stored per user in:

```text
%LocalAppData%\Kubo
```

Each save keeps the previous configuration in `grupos.bak.json`. If `grupos.json` becomes unreadable, Kubo renames it to `grupos.damaged-<date>.json` and recovers from that backup.

Set the `KUBO_DATA_DIR` environment variable to use a different folder during development.

## License

Released under the [MIT License](LICENSE).
