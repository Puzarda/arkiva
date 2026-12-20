# Third-party notices

Arkiva is released under the MIT License (see [LICENSE](LICENSE)).
The build and the installer include the following components, each under its own license.

## 7-Zip (7z.dll)

- Copyright (C) 1999-2026 Igor Pavlov
- License: GNU LGPL 2.1 or later, with the unRAR restriction (parts under BSD 3-clause)
- unRAR restriction: the RAR decompression code may not be used to develop a RAR (WinRAR) compatible archiver. Arkiva only reads RAR archives.
- Source code: <https://www.7-zip.org> · license: <https://www.7-zip.org/license.txt>
- Included from the NuGet package [`7z.Libs`](https://www.nuget.org/packages/7z.Libs) (version 26.6.0, 7-Zip 26.06). The library is loaded dynamically and can be replaced by the user.

## SevenZipSharp

- Package [`Squid-Box.SevenZipSharp`](https://github.com/squid-box/SevenZipSharp) 1.6.3.25
- License: GNU LGPL 3.0
- Used as a separate, replaceable assembly (`SevenZipSharp.dll`) for listing archive contents and creating archives.

## .NET Runtime

- Copyright (c) .NET Foundation and Contributors
- License: MIT · <https://github.com/dotnet/runtime>
- Bundled with the installer (self-contained build), so no separate .NET installation is needed.
