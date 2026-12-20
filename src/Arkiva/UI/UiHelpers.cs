using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Text.Json;
using Arkiva.Shell;

namespace Arkiva.UI;

public sealed class AppSettings
{
    public string Format { get; set; } = "7z";
    public int Level { get; set; } = 5;
    public bool Solid { get; set; } = true;
    public bool OpenFolderAfterExtract { get; set; } = false;
    public string LastFolder { get; set; } = "";
    public int WindowWidth { get; set; } = 1000;
    public int WindowHeight { get; set; } = 640;
    public bool Maximized { get; set; }
    public List<int> ColumnWidths { get; set; } = new();

    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Arkiva", "settings.json");
    static AppSettings? _current;
    public static AppSettings Current => _current ??= Load();

    static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}

/// <summary>System file icons (cached by extension) and Fluent glyph icons for toolbars.</summary>
public static class Icons
{
    static readonly Dictionary<string, int> _cache = new(StringComparer.OrdinalIgnoreCase);
    public static ImageList Small { get; } = new() { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(16, 16) };

    public static void Init(int size)
    {
        Small.ImageSize = new Size(size, size);
        Small.Images.Clear();
        _cache.Clear();
    }

    public static int For(string name, bool isDir, string? realPath = null)
    {
        var key = isDir ? "<dir>" : (realPath != null && IsSpecial(realPath) ? realPath : Path.GetExtension(name));
        if (_cache.TryGetValue(key, out var i)) return i;
        var info = new Native.SHFILEINFO();
        uint flags = Native.SHGFI_ICON | (Small.ImageSize.Width <= 16 ? Native.SHGFI_SMALLICON : Native.SHGFI_LARGEICON);
        string path;
        if (realPath != null && IsSpecial(realPath)) path = realPath;
        else { flags |= Native.SHGFI_USEFILEATTRIBUTES; path = isDir ? "folder" : "file" + Path.GetExtension(name); }
        Native.SHGetFileInfo(path, isDir ? Native.FILE_ATTRIBUTE_DIRECTORY : Native.FILE_ATTRIBUTE_NORMAL, ref info, (uint)System.Runtime.InteropServices.Marshal.SizeOf(info), flags);
        if (info.hIcon == IntPtr.Zero) { _cache[key] = -1; return -1; }
        using (var ico = Icon.FromHandle(info.hIcon))
            Small.Images.Add(new Bitmap(ico.ToBitmap(), Small.ImageSize));
        Native.DestroyIcon(info.hIcon);
        return _cache[key] = Small.Images.Count - 1;
    }

    // exe/ico/lnk files and drives have their own icons
    static bool IsSpecial(string p) =>
        p.Length <= 3 || p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".ico", StringComparison.OrdinalIgnoreCase);

    static string? _glyphFont;
    static string GlyphFont => _glyphFont ??= new InstalledFontCollection().Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    public static Bitmap Glyph(char glyph, Color color, int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var font = new Font(GlyphFont, size * 0.68f, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(glyph.ToString(), font, brush, new RectangleF(0, 1, size, size), sf);
        return bmp;
    }

    public static Icon AppIcon
    {
        get
        {
            using var s = typeof(Icons).Assembly.GetManifestResourceStream("arkiva.ico");
            return s != null ? new Icon(s) : SystemIcons.Application;
        }
    }
}

public static class Fmt
{
    static readonly string[] Units = { "B", "KB", "MB", "GB", "TB" };

    public static string Size(ulong bytes)
    {
        if (bytes < 1024) return bytes + " B";
        double v = bytes; int u = 0;
        while (v >= 1024 && u < Units.Length - 1) { v /= 1024; u++; }
        return v.ToString(v < 10 ? "0.##" : v < 100 ? "0.#" : "0") + " " + Units[u];
    }

    public static string Exact(ulong bytes) => bytes.ToString("N0");

    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");

    public static long? ParseSize(string s)
    {
        s = s.Trim().ToUpperInvariant().Replace(" ", "");
        if (s.Length == 0) return 0;
        long mul = 1;
        char last = s[^1];
        if (last is 'K' or 'К') mul = 1024;
        else if (last is 'M' or 'М') mul = 1024 * 1024;
        else if (last is 'G' or 'Г') mul = 1024L * 1024 * 1024;
        if (mul > 1 || last == 'B' || last == 'Б') s = s[..^1];
        if (s.EndsWith("B") || s.EndsWith("Б")) s = s[..^1];
        return double.TryParse(s.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? (long)(v * mul) : null;
    }
}

/// <summary>Small form-building helpers for code-only dialogs.</summary>
public static class Ui
{
    public static readonly Font Base = new("Segoe UI", 9f);

    public static Label Label(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 8, 3) };

    public static TableLayoutPanel Grid(int cols)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = cols, AutoSize = true, Padding = new Padding(12) };
        return t;
    }

    public static FlowLayoutPanel Buttons(params Button[] buttons)
    {
        var p = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(10, 6, 10, 10) };
        foreach (var b in buttons) { b.MinimumSize = new Size(96, 30); b.AutoSize = true; p.Controls.Add(b); }
        return p;
    }

    public static void Prepare(Form f, string title)
    {
        f.Text = title;
        f.Font = Base;
        f.Icon = Icons.AppIcon;
        f.AutoScaleMode = AutoScaleMode.Dpi;
        f.StartPosition = FormStartPosition.CenterParent;
        f.FormBorderStyle = FormBorderStyle.FixedDialog;
        f.MaximizeBox = false; f.MinimizeBox = false;
        f.ShowInTaskbar = false;
    }

    public static void Error(IWin32Window? owner, string message) =>
        MessageBox.Show(owner, message, "Arkiva", MessageBoxButtons.OK, MessageBoxIcon.Error);

    public static string Describe(Exception e)
    {
        var x = e;
        while (x.InnerException != null && (x is AggregateException || x.Message.Length < 4)) x = x.InnerException;
        return x.Message;
    }
}
