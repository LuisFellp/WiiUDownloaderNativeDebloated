# WiiUDownloader (WinUI 3 fork)

Fork of [Xpl0itU/WiiUDownloader](https://github.com/Xpl0itU/WiiUDownloader) for Windows:

- The GTK4 interface is replaced by a WinUI 3 one (Mica, native Windows 11 controls).
- The donation banner, the post-download donation prompt and the Ko-fi request at startup are gone.
- Windows only. For Linux and macOS use the original project.

![Main window](screenshots/main-window.png)

## Layout

| Path | Contents |
|---|---|
| `*.go`, `internal/` | Download and decryption library, unchanged from upstream |
| `cmd/backend/` | Process that exposes the library as line-delimited JSON over stdin/stdout |
| `app/` | WinUI 3 front end (C#) |

Settings and the queue stay in `%APPDATA%\WiiUDownloader`, in the same format as the original.

Not ported from the original: the first-run setup assistant.

## Build

Needs Go and the .NET 10 SDK.

```powershell
./build.ps1
./dist/WiiUDownloader.exe
```

## License

GPLv3, same as the original. Copyright 2022-2026 Xpl0itU for the original code.
