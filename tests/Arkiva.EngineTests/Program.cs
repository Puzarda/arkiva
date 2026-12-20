using System.Diagnostics;
using System.Security.Cryptography;
using Arkiva.Engine;

// Headless end-to-end tests for Arkiva.Engine.
// Usage: dotnet run -c Release --project tests/Arkiva.EngineTests [workDir]
var root = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "ArkivaTests");
var samples = Path.Combine(root, "samples");
var work = Path.Combine(root, "work");
foreach (var d in new[] { samples, work }) { if (Directory.Exists(d)) Directory.Delete(d, true); Directory.CreateDirectory(d); }
Samples.Create(samples);
int fails = 0;
void Check(bool cond, string what) { Console.WriteLine((cond ? "  PASS " : "  FAIL ") + what); if (!cond) fails++; }

var src = Path.Combine(samples, "Данные");
var srcHashes = HashTree(src);
Console.WriteLine($"source files: {srcHashes.Count}");

// ---- create + roundtrip for each format
foreach (var (fmt, pass) in new[] { ("7z", (string?)null), ("zip", null), ("tar", null), ("tar.gz", null), ("tar.xz", null), ("tar.bz2", null), ("wim", null), ("7z", "секрет123"), ("zip", "pa$$") })
{
    var name = $"test_{fmt}{(pass != null ? "_enc" : "")}.{fmt}";
    var outPath = Path.Combine(work, name);
    Console.WriteLine($"[{name}]");
    var sw = Stopwatch.StartNew();
    ArchiveEngine.Create(new CreateOptions { OutPath = outPath, Format = fmt, Level = 5, Password = pass, EncryptNames = pass != null }, new[] { src }, new Sink(pass));
    Console.WriteLine($"  created {new FileInfo(outPath).Length:N0} bytes in {sw.ElapsedMilliseconds} ms");
    var m = ArchiveEngine.Open(outPath, retry => retry ? null : pass);
    Check(m.Entries.Count > 0, $"opened as {m.Format}, entries={m.Entries.Count}");
    var dest = Path.Combine(work, "x_" + name);
    sw.Restart();
    ArchiveEngine.ExtractAll(m, dest, OverwriteMode.Overwrite, new Sink(pass));
    Console.WriteLine($"  extracted in {sw.ElapsedMilliseconds} ms");
    var got = HashTree(Path.Combine(dest, "Данные"));
    Check(Same(srcHashes, got), "content identical (incl. Cyrillic names)");
    Check(Directory.Exists(Path.Combine(dest, "Данные", "пустая")) || fmt == "wim", "empty folder preserved");
    Check(ArchiveEngine.Test(m, new Sink(pass)), "integrity test ok");
}

// ---- wrong password then right one
{
    Console.WriteLine("[password retry]");
    var p = Path.Combine(work, "test_7z_enc.7z");
    int asks = 0;
    var m = ArchiveEngine.Open(p, retry => { asks++; return asks == 1 ? "wrong" : "секрет123"; });
    Check(asks == 2 && m.Entries.Count > 0, $"encrypted headers: asked {asks} times, opened");
    var zm = ArchiveEngine.Open(Path.Combine(work, "test_zip_enc.zip"));
    var sink = new Sink("pa$$", firstWrong: true);
    ArchiveEngine.ExtractAll(zm, Path.Combine(work, "zip_retry"), OverwriteMode.Overwrite, sink);
    Check(sink.Asks >= 2 && Same(srcHashes, HashTree(Path.Combine(work, "zip_retry", "Данные"))), $"zip AES wrong→right password, asks={sink.Asks}");
}

// ---- 3MF
{
    Console.WriteLine("[3mf]");
    var m = ArchiveEngine.Open(Path.Combine(samples, "cube.3mf"));
    Check(m.Format == SevenZip.InArchiveFormat.Zip && m.Entries.Any(e => e.Path == @"3D\3dmodel.model"), $"3mf opened as {m.Format}: " + string.Join(", ", m.Entries.Select(e => e.Path)));
    var dest = Path.Combine(work, "x3mf");
    ArchiveEngine.ExtractAll(m, dest, OverwriteMode.Overwrite, new Sink(null));
    Check(File.ReadAllText(Path.Combine(dest, "3D", "3dmodel.model")).Contains("<vertex"), "3mf model extracted");
}

// ---- zip slip
{
    Console.WriteLine("[zip-slip]");
    var dest = Path.Combine(work, "slip", "a", "b");
    var m = ArchiveEngine.Open(Path.Combine(samples, "evil.zip"));
    ArchiveEngine.ExtractAll(m, dest, OverwriteMode.Overwrite, new Sink(null));
    Check(!File.Exists(Path.Combine(work, "slip", "evil_escape.txt")) && !File.Exists(Path.Combine(work, "evil_escape.txt")), "no file written outside destination");
    Check(File.Exists(Path.Combine(dest, "evil_escape.txt")) && File.Exists(Path.Combine(dest, "ok", "inside.txt")), "entries kept inside destination");
}

// ---- partial extract with prefix strip
{
    Console.WriteLine("[partial extract]");
    var m = ArchiveEngine.Open(Path.Combine(work, "test_7z.7z"));
    var node = m.Find(@"Данные\вложенная папка")!;
    var dest = Path.Combine(work, "partial");
    ArchiveEngine.Extract(m, dest, node.Children["глубже"].AllIndexes().ToList(), node.FullPath, OverwriteMode.Overwrite, new Sink(null));
    Check(File.Exists(Path.Combine(dest, "глубже", "data.bin")) && !Directory.Exists(Path.Combine(dest, "Данные")), "selected folder extracted relative to current folder");
}

// ---- modify: add / rename / delete
foreach (var fmt in new[] { "7z", "zip" })
{
    Console.WriteLine($"[modify {fmt}]");
    var p = Path.Combine(work, $"test_{fmt}.{fmt}");
    var extra = Path.Combine(work, "новый файл.txt");
    File.WriteAllText(extra, "добавлено");
    var m = ArchiveEngine.Open(p);
    int before = m.Entries.Count(e => !e.IsDir);
    ArchiveEngine.Add(m, new[] { extra }, "Данные", new Sink(null));
    m = ArchiveEngine.Open(p);
    Check(m.Find(@"Данные\новый файл.txt") != null && m.Entries.Count(e => !e.IsDir) == before + 1, "file added into folder");
    ArchiveEngine.Add(m, new[] { extra }, "Данные", new Sink(null));
    m = ArchiveEngine.Open(p);
    Check(m.Entries.Count(e => !e.IsDir) == before + 1, "re-adding replaces, no duplicate");
    ArchiveEngine.Rename(m, m.Find(@"Данные\вложенная папка")!, "переименовано", new Sink(null));
    m = ArchiveEngine.Open(p);
    Check(m.Find(@"Данные\переименовано\глубже\data.bin") != null && m.Find(@"Данные\вложенная папка\log.csv") == null, "folder renamed with contents");
    ArchiveEngine.Delete(m, m.Find(@"Данные\переименовано")!.AllIndexes(), new Sink(null));
    m = ArchiveEngine.Open(p);
    Check(m.Find(@"Данные\переименовано") == null && m.Find(@"Данные\текст.txt") != null, "folder deleted, rest intact");
    Check(ArchiveEngine.Test(m, new Sink(null)), "archive still valid after edits");
}

// ---- corruption detection
{
    Console.WriteLine("[corruption]");
    var p = Path.Combine(work, "corrupt.7z");
    File.Copy(Path.Combine(work, "test_7z_enc.7z").Replace("_enc",""), p); ArchiveEngine.Create(new CreateOptions { OutPath = p, Format = "7z", Solid = false }, new[] { src }, new Sink(null));
    var bytes = File.ReadAllBytes(p);
    for (int i = 300000; i < 300400; i++) bytes[i] ^= 0x5A;
    File.WriteAllBytes(p, bytes);
    bool ok;
    try { ok = ArchiveEngine.Test(ArchiveEngine.Open(p), new Sink(null)); } catch { ok = false; }
    Check(!ok, "damaged archive reported as broken");
}

// ---- cancellation
{
    Console.WriteLine("[cancel]");
    var big = Path.Combine(work, "big.bin");
    using (var fs = File.Create(big)) { var buf = new byte[1 << 20]; var r = new Random(5); for (int i = 0; i < 200; i++) { r.NextBytes(buf); fs.Write(buf); } }
    var sink = new Sink(null) { CancelAt = 0.2 };
    var outp = Path.Combine(work, "cancel.7z");
    try { ArchiveEngine.Create(new CreateOptions { OutPath = outp, Format = "7z", Level = 5 }, new[] { big }, sink); Check(false, "should cancel"); }
    catch (OperationCanceledException) { Check(!File.Exists(outp), "cancelled compress removed partial archive"); }
}

// ---- speed benchmark (compressible data)
{
    Console.WriteLine("[speed]");
    var bench = Path.Combine(work, "bench");
    Directory.CreateDirectory(bench);
    var line = string.Concat(Enumerable.Range(0, 50).Select(i => $"row {i}; lorem ipsum dolor sit amet {i * 7};"));
    using (var w = new StreamWriter(Path.Combine(bench, "big.log"))) for (int i = 0; i < 120_000; i++) w.WriteLine(i + line);
    long size = new FileInfo(Path.Combine(bench, "big.log")).Length;
    foreach (var (fmt, lvl) in new[] { ("zip", 5), ("7z", 1), ("7z", 5), ("7z", 9) })
    {
        var o = Path.Combine(work, $"bench_{lvl}.{fmt}");
        var sw = Stopwatch.StartNew();
        ArchiveEngine.Create(new CreateOptions { OutPath = o, Format = fmt, Level = lvl }, new[] { bench }, new Sink(null));
        var t = sw.Elapsed.TotalSeconds;
        Console.WriteLine($"  {fmt} level {lvl}: {size / 1048576.0:0} MB -> {new FileInfo(o).Length / 1048576.0:0.0} MB, {t:0.00}s, {size / 1048576.0 / t:0} MB/s");
        sw.Restart();
        ArchiveEngine.ExtractAll(ArchiveEngine.Open(o), Path.Combine(work, "bx" + lvl + fmt), OverwriteMode.Overwrite, new Sink(null));
        Console.WriteLine($"     extract {sw.Elapsed.TotalSeconds:0.00}s ({size / 1048576.0 / sw.Elapsed.TotalSeconds:0} MB/s)");
    }
}

Console.WriteLine(fails == 0 ? "ALL PASSED" : $"{fails} FAILED");
return fails;

static Dictionary<string, string> HashTree(string dir) =>
    Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(dir, f), f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

static bool Same(Dictionary<string, string> a, Dictionary<string, string> b) =>
    a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);

sealed class Sink(string? password, bool firstWrong = false) : IProgressSink
{
    readonly CancellationTokenSource _cts = new();
    public int Asks;
    public double CancelAt = 2;
    public CancellationToken Token => _cts.Token;
    public void Report(double f, string? item = null) { if (f >= CancelAt) _cts.Cancel(); }
    public void SetStage(string text) { }
    public OverwriteAnswer AskOverwrite(string t, ArchiveEntry e) => OverwriteAnswer.Yes;
    public string? AskPassword(string a, bool retry) { Asks++; return firstWrong && Asks == 1 ? "wrong" : password; }
}

static class Samples
{
    /// <summary>Creates a Cyrillic-named source tree, a real-structured 3MF and a path-traversal ("zip-slip") archive.</summary>
    public static void Create(string dir)
    {
        var src = Path.Combine(dir, "Данные");
        Directory.CreateDirectory(Path.Combine(src, "вложенная папка", "глубже"));
        Directory.CreateDirectory(Path.Combine(src, "пустая"));
        File.WriteAllText(Path.Combine(src, "текст.txt"), string.Concat(Enumerable.Repeat("Привет, мир! ", 20000)));
        var rnd = new Random(1); var bin = new byte[300_000]; rnd.NextBytes(bin);
        File.WriteAllBytes(Path.Combine(src, "вложенная папка", "глубже", "data.bin"), bin);
        File.WriteAllLines(Path.Combine(src, "вложенная папка", "log.csv"),
            Enumerable.Range(0, 200000).Select(i => $"{i},value_{i % 97},{(i * 3.14).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}"));

        using (var z = System.IO.Compression.ZipFile.Open(Path.Combine(dir, "cube.3mf"), System.IO.Compression.ZipArchiveMode.Create))
        {
            Add(z, "[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"model\" ContentType=\"application/vnd.ms-package.3dmanufacturing-3dmodel+xml\"/></Types>");
            Add(z, "_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Target=\"/3D/3dmodel.model\" Id=\"rel0\" Type=\"http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel\"/></Relationships>");
            Add(z, "3D/3dmodel.model", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><model unit=\"millimeter\" xmlns=\"http://schemas.microsoft.com/3dmanufacturing/core/2015/02\"><resources><object id=\"1\" type=\"model\"><mesh><vertices><vertex x=\"0\" y=\"0\" z=\"0\"/><vertex x=\"10\" y=\"0\" z=\"0\"/><vertex x=\"0\" y=\"10\" z=\"0\"/></vertices><triangles><triangle v1=\"0\" v2=\"1\" v3=\"2\"/></triangles></mesh></object></resources><build><item objectid=\"1\"/></build></model>");
            Add(z, "Metadata/thumbnail.png", new string('x', 2560));
        }
        using (var z = System.IO.Compression.ZipFile.Open(Path.Combine(dir, "evil.zip"), System.IO.Compression.ZipArchiveMode.Create))
        {
            Add(z, "../../evil_escape.txt", "should not escape");
            Add(z, "ok/inside.txt", "fine");
        }
    }

    static void Add(System.IO.Compression.ZipArchive z, string name, string text)
    {
        using var w = new StreamWriter(z.CreateEntry(name).Open());
        w.Write(text);
    }
}
