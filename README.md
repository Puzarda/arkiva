<div align="center">

<img src="src/Arkiva/Assets/arkiva.png" width="96" alt="Arkiva logo">

# Arkiva

**A fast, open-source archiver for Windows**

Built on the 7-Zip engine, with an archive file manager, Explorer integration and a one-click installer.

[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![Latest release](https://img.shields.io/github/v/release/Puzarda/arkiva?label=release)](https://github.com/Puzarda/arkiva/releases/latest)
![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D6)
![.NET](https://img.shields.io/badge/.NET-10-512BD4)

[**Download**](https://github.com/Puzarda/arkiva/releases/latest) · [Features](#features) · [Performance](#performance) · [Building](#building-from-source)

</div>

---

## Features

- **Opens** 7z, ZIP, RAR / RAR5, TAR, GZ, BZ2, XZ, LZMA, CAB, ISO, UDF, WIM, ARJ, LZH, CPIO, RPM, DEB, DMG, VHD, MSI, CHM and multi-volume archives (`.7z.001`, `.part1.rar`).
- **ZIP-based containers:** 3MF, JAR, APK, DOCX / XLSX / PPTX, ODT, EPUB, NUPKG, VSIX, MSIX, CBZ and more.
- **Creates** 7z, ZIP (AES-256 encryption), TAR, TAR.GZ, TAR.XZ, TAR.BZ2, GZ, XZ, BZ2 and WIM, with passwords, encrypted file names and split volumes.
- **Works inside archives:** browse folders, open nested archives with a double-click, drag files in and out, delete and rename entries (7z / zip / tar / wim), test integrity.
- **Explorer integration:** *Extract here*, *Extract to "name\\"*, *Test*, *Add to archive*, *Add to "name.7z" / "name.zip"*, a *Send to* shortcut and file associations. Selecting several files in Explorer produces a single operation.
- **Safe extraction:** entries that try to escape the destination folder (zip-slip, absolute paths) are kept inside it.

## Performance

- Extraction talks to `7z.dll` directly over its COM interfaces: a single pass even for solid archives, 600–1200 MB/s on fast data.
- For 7z / LZMA2 the block size is tuned to the number of CPU cores, so the *Normal* level runs about 4× faster than stock 7-Zip settings for roughly 1 % larger output.

| 94 MB of DLL files, 12 threads | Time | Archive size |
|---|---:|---:|
| ZIP, normal | 2.0 s | 37.4 % |
| 7z, normal | 3.7 s | 26.9 % |
| 7z, ultra | 3.8 s | 26.6 % |

## Installation

Download `Arkiva-Setup-*.exe` from [Releases](https://github.com/Puzarda/arkiva/releases/latest) and run it. By default it installs for the current user and needs no administrator rights.

> [!NOTE]
> The installer is not code-signed, so Windows SmartScreen may show a warning: click **More info → Run anyway**.

Windows 10/11 does not let applications make themselves the default handler for `.zip` and `.3mf`. Arkiva is listed under *Open with* and *Settings → Default apps*, where you can pick it. On Windows 11 the Arkiva menu entries live under *Show more options* (Shift+F10).

> The application interface is currently in Russian.

## Command line

```
Arkiva.exe [archive or folder]
Arkiva.exe --extract-here   <archives...>
Arkiva.exe --extract-smart  <archives...>   extract into a "name\" folder
Arkiva.exe --extract-dialog <archives...>
Arkiva.exe --test <archives...>
Arkiva.exe --add | --add-7z | --add-zip <files...>
Arkiva.exe --register [--default] | --unregister | --settings
```

## Building from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) and, for the installer, [Inno Setup 6](https://jrsoftware.org/isinfo.php).

```powershell
winget install Microsoft.DotNet.SDK.10
winget install JRSoftware.InnoSetup
.\build.ps1 -Test
```

The output is `publish\` (the application) and `dist\Arkiva-Setup-*.exe` (the installer). `7z.dll` is restored from NuGet automatically.

Engine tests only (they generate sample archives in a temporary folder, about a minute):

```powershell
dotnet run -c Release --project tests\Arkiva.EngineTests
```

## Project layout

```
src/Arkiva/Engine   engine: opening, extraction (direct COM to 7z.dll), creating and editing archives
src/Arkiva/Shell    Windows integration: associations, context menu, Send to
src/Arkiva/UI       main window, dialogs, progress window
installer/          Inno Setup script
tests/              end-to-end engine tests
```

## License

Arkiva's source code is released under the [MIT License](LICENSE). Third-party components (7-Zip, SevenZipSharp, .NET) keep their own licenses, see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
