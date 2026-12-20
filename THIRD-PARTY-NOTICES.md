# Сторонние компоненты / Third-party notices

Arkiva распространяется под лицензией MIT (см. [LICENSE](LICENSE)).
В установщик и сборку входят следующие компоненты со своими лицензиями.

## 7-Zip (7z.dll)

- Copyright (C) 1999-2026 Igor Pavlov
- Лицензия: GNU LGPL 2.1 или новее, с ограничением unRAR (BSD 3-clause для части кода)
- Ограничение unRAR: код распаковки RAR нельзя использовать для разработки программы, создающей RAR-архивы. Arkiva только читает RAR.
- Исходный код: <https://www.7-zip.org> · лицензия: <https://www.7-zip.org/license.txt>
- В сборку попадает из NuGet-пакета [`7z.Libs`](https://www.nuget.org/packages/7z.Libs) (версия 26.6.0, 7-Zip 26.06). Библиотека загружается динамически и может быть заменена пользователем.

## SevenZipSharp

- Пакет [`Squid-Box.SevenZipSharp`](https://github.com/squid-box/SevenZipSharp) 1.6.3.25
- Лицензия: GNU LGPL 3.0
- Используется как отдельная заменяемая сборка (`SevenZipSharp.dll`) для чтения списка файлов и создания архивов.

## .NET Runtime

- Copyright (c) .NET Foundation and Contributors
- Лицензия: MIT · <https://github.com/dotnet/runtime>
- Входит в установщик (self-contained сборка), отдельная установка .NET не требуется.
