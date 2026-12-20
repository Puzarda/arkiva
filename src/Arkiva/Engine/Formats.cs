using SevenZip;

namespace Arkiva.Engine;

/// <summary>Known archive extensions and format helpers.</summary>
public static class Formats
{
    /// <summary>Containers that are really ZIP files under another name (3MF, Office, Java, Android...).</summary>
    public static readonly string[] ZipFamily =
    {
        ".zip", ".3mf", ".jar", ".war", ".ear", ".apk", ".aab", ".xapk", ".ipa",
        ".docx", ".xlsx", ".pptx", ".docm", ".xlsm", ".pptm", ".odt", ".ods", ".odp", ".odg",
        ".epub", ".nupkg", ".vsix", ".appx", ".appxbundle", ".msix", ".msixbundle",
        ".xpi", ".crx", ".kmz", ".sketch", ".fig", ".cbz", ".amf", ".usdz", ".mcpack", ".mcworld",
    };

    /// <summary>Extensions offered for file association (main archive types).</summary>
    public static readonly (string Ext, string Description)[] Associable =
    {
        (".7z", "Архив 7-Zip"), (".zip", "Архив ZIP"), (".rar", "Архив RAR"),
        (".tar", "Архив TAR"), (".gz", "Архив GZip"), (".tgz", "Архив TAR.GZ"),
        (".bz2", "Архив BZip2"), (".tbz2", "Архив TAR.BZ2"), (".xz", "Архив XZ"), (".txz", "Архив TAR.XZ"),
        (".lzma", "Архив LZMA"), (".zst", "Архив Zstandard"), (".cab", "Архив CAB"), (".iso", "Образ диска ISO"),
        (".wim", "Образ WIM"), (".arj", "Архив ARJ"), (".lzh", "Архив LZH"), (".cpio", "Архив CPIO"),
        (".rpm", "Пакет RPM"), (".deb", "Пакет DEB"), (".z", "Архив Z"), (".vhd", "Диск VHD"),
        (".3mf", "3D-модель 3MF"), (".jar", "Архив Java"), (".apk", "Пакет Android"), (".cbz", "Комикс CBZ"), (".cbr", "Комикс CBR"),
        (".epub", "Книга EPUB"), (".nupkg", "Пакет NuGet"),
    };

    /// <summary>Extensions associated by default (those Windows normally has no handler for, plus .zip/.3mf as "open with").</summary>
    public static readonly HashSet<string> DefaultOn = new(StringComparer.OrdinalIgnoreCase)
    {
        ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".tbz2", ".xz", ".txz", ".lzma", ".zst", ".arj", ".lzh", ".cpio", ".rpm", ".deb", ".z", ".cbr", ".wim",
    };

    public static bool IsZipFamily(string path) =>
        ZipFamily.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    static readonly HashSet<string> AllArchiveExt = new(
        Associable.Select(a => a.Ext).Concat(ZipFamily).Concat(new[] { ".tbz", ".taz", ".lz", ".lha", ".chm", ".msi", ".dmg", ".hfs", ".xar", ".squashfs", ".vhdx", ".img", ".001" }),
        StringComparer.OrdinalIgnoreCase);

    public static bool LooksLikeArchive(string path) => AllArchiveExt.Contains(Path.GetExtension(path));

    /// <summary>Formats that hold a single compressed stream (and usually wrap a .tar).</summary>
    public static bool IsStreamFormat(InArchiveFormat f) =>
        f is InArchiveFormat.GZip or InArchiveFormat.BZip2 or InArchiveFormat.XZ or InArchiveFormat.Lzma or InArchiveFormat.Lzw;

    /// <summary>Guess an InArchiveFormat by the file signature, or null to let 7-Zip detect.</summary>
    public static InArchiveFormat? Sniff(string path)
    {
        try
        {
            Span<byte> h = stackalloc byte[8];
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            int n = fs.Read(h);
            if (n >= 4 && h[0] == 'P' && h[1] == 'K' && (h[2] == 3 || h[2] == 5 || h[2] == 7)) return InArchiveFormat.Zip;
            if (n >= 6 && h[0] == '7' && h[1] == 'z' && h[2] == 0xBC && h[3] == 0xAF) return InArchiveFormat.SevenZip;
            if (n >= 7 && h[0] == 'R' && h[1] == 'a' && h[2] == 'r' && h[3] == '!')
                return h[6] == 1 ? InArchiveFormat.Rar : InArchiveFormat.Rar4;
            if (n >= 2 && h[0] == 0x1F && h[1] == 0x8B) return InArchiveFormat.GZip;
            if (n >= 3 && h[0] == 'B' && h[1] == 'Z' && h[2] == 'h') return InArchiveFormat.BZip2;
            if (n >= 6 && h[0] == 0xFD && h[1] == '7' && h[2] == 'z' && h[3] == 'X' && h[4] == 'Z') return InArchiveFormat.XZ;
            if (n >= 4 && h[0] == 'M' && h[1] == 'S' && h[2] == 'C' && h[3] == 'F') return InArchiveFormat.Cab;
        }
        catch { }
        if (IsZipFamily(path)) return InArchiveFormat.Zip;
        return null;
    }

    public static string FormatName(InArchiveFormat f) => f switch
    {
        InArchiveFormat.SevenZip => "7z",
        InArchiveFormat.Rar => "RAR5",
        InArchiveFormat.Rar4 => "RAR",
        InArchiveFormat.GZip => "GZip",
        InArchiveFormat.BZip2 => "BZip2",
        InArchiveFormat.XZ => "XZ",
        _ => f.ToString().ToUpperInvariant(),
    };
}
