<h1 align="center">WiiUDownloader Native Debloated</h1>

<p align="center">
  A Windows-native, nag-free fork of <a href="https://github.com/Xpl0itU/WiiUDownloader">Xpl0itU/WiiUDownloader</a>.<br>
  Same download engine, new WinUI 3 interface.
</p>

<p align="center">
  <a href="https://github.com/LuisFellp/WiiUDownloaderNativeDebloated/releases/latest"><b>Download the latest release</b></a>
</p>

![Main window with two titles in the queue](screenshots/main-window.png)

## What changed

- **WinUI 3 interface** instead of GTK4: Mica, native Windows 11 controls, dark and light themes.
- **No donation prompts:** the bottom banner and the "you just grabbed $80+ of games" message are gone.
- **No Ko-fi request at startup:** the original fetched the supporter count every time it opened.
- **Windows only.** For Linux or macOS, use the [original project](https://github.com/Xpl0itU/WiiUDownloader).

## Features

- Browse and search games, updates, DLC and demos, filtered by region
- Download queue with sizes, per-title version selection and pause / cancel
- Suggestions for related game, update and DLC entries
- Download specific files from a title
- Decrypt after downloading, or decrypt existing folders
- Generate a fake ticket and certificate from a TMD

Not ported from the original: the first-run setup assistant.

## Install

1. Download `WiiUDownloader-Windows.zip` from the [releases page](https://github.com/LuisFellp/WiiUDownloaderNativeDebloated/releases/latest).
2. Extract the whole zip to a folder.
3. Run `WiiUDownloader.exe`.

Needs 64-bit Windows 10 (1809) or later. Mica needs Windows 11. .NET and the Windows App SDK are bundled.

`WiiUDownloader-Windows-light.zip` is much smaller and bundles neither. It needs the [.NET 10 runtime](https://dotnet.microsoft.com/download/dotnet/10.0) and the [Windows App Runtime 2.7](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads) already installed.

Coming from the original app? Settings and queue are read from the same place, `%APPDATA%\WiiUDownloader`.

## Status

This interface is new. Browsing, queue actions, size lookup, settings, the file picker and error reporting have been exercised. A complete title download, decryption, pause / cancel and ticket generation have **not** yet been verified in this fork. Please [open an issue](https://github.com/LuisFellp/WiiUDownloaderNativeDebloated/issues) if something breaks, and report it here, not upstream.

## How it is put together

| Path | Contents |
|---|---|
| `*.go`, `internal/` | Download and decryption library, unchanged from upstream |
| `cmd/backend/` | Process exposing the library as line-delimited JSON over stdin/stdout |
| `app/` | WinUI 3 front end in C# |

## Build

Needs Go and the .NET 10 SDK.

```powershell
./build.ps1
./dist/WiiUDownloader.exe
```

The title database is fetched on the first build.

## Credits and license

The original app and download engine are by [Xpl0itU](https://github.com/Xpl0itU) and contributors. This fork is licensed under the [GNU GPL v3](LICENSE), same as the original. It is not affiliated with or endorsed by the original author or Nintendo.

Download only titles you have the right to use.
