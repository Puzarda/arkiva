using System.Diagnostics;
using SevenZip;

namespace Arkiva.Engine;

public enum OverwriteMode { Ask, Overwrite, Skip, Rename }
public enum OverwriteAnswer { Yes, YesAll, No, NoAll, Rename, Cancel }

/// <summary>Receives progress from long-running operations and answers questions (implemented by the UI).</summary>
public interface IProgressSink
{
    CancellationToken Token { get; }
    void Report(double fraction, string? currentItem = null);
    void SetStage(string text);
    OverwriteAnswer AskOverwrite(string targetPath, ArchiveEntry incoming);
    string? AskPassword(string archiveName, bool retry);
}

public sealed class WrongPasswordException(string message) : Exception(message);

public sealed class CreateOptions
{
    public string OutPath { get; set; } = "";
    public string Format { get; set; } = "7z";      // 7z, zip, tar, tar.gz, tar.xz, tar.bz2, gz, xz, bz2, wim
    public int Level { get; set; } = 5;              // 0,1,3,5,7,9
    public CompressionMethod Method { get; set; } = CompressionMethod.Default;
    public string? Password { get; set; }
    public bool EncryptNames { get; set; }
    public long VolumeSize { get; set; }
    public int Threads { get; set; } = Environment.ProcessorCount;
    public bool DeleteSources { get; set; }
    public bool Solid { get; set; } = true;
    /// <summary>Total input size; used to pick an LZMA2 block size that keeps all cores busy.</summary>
    public long TotalBytes { get; set; }
}

public static class ArchiveEngine
{
    static bool _initialized;

    public static void Init()
    {
        if (_initialized) return;
        var dll = Path.Combine(AppContext.BaseDirectory, "7z.dll");
        if (!File.Exists(dll)) throw new FileNotFoundException("Не найден движок 7z.dll", dll);
        SevenZipBase.SetLibraryPath(dll);
        _initialized = true;
    }

    static SevenZipExtractor NewExtractor(string path, string? password)
    {
        Init();
        var fmt = Formats.Sniff(path);
        SevenZipExtractor ex;
        if (fmt.HasValue)
        {
            try
            {
                ex = string.IsNullOrEmpty(password) ? new SevenZipExtractor(path, fmt.Value) : new SevenZipExtractor(path, password, fmt.Value);
                _ = ex.FilesCount; // force open
                ex.EventSynchronization = EventSynchronizationStrategy.AlwaysSynchronous;
                return ex;
            }
            catch (Exception e) when (e is not WrongPasswordException && !IsPasswordProblem(e)) { /* fall back to auto-detection */ }
        }
        ex = string.IsNullOrEmpty(password) ? new SevenZipExtractor(path) : new SevenZipExtractor(path, password);
        ex.EventSynchronization = EventSynchronizationStrategy.AlwaysSynchronous;
        return ex;
    }

    static bool IsPasswordProblem(Exception e)
    {
        for (var x = e; x != null; x = x.InnerException)
        {
            var m = x.Message;
            if (m.Contains("password", StringComparison.OrdinalIgnoreCase) || m.Contains("encrypted", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- open

    public static ArchiveModel Open(string path, Func<bool, string?>? askPassword = null)
    {
        string? password = null;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var ex = NewExtractor(path, password);
                var data = ex.ArchiveFileData; // throws for 7z archives with encrypted headers
                var entries = new List<ArchiveEntry>(data.Count);
                foreach (var f in data)
                {
                    var name = NormalizeEntryPath(f.FileName);
                    if (string.IsNullOrEmpty(name))
                        name = Formats.IsStreamFormat(ex.Format) ? StreamItemName(path) : $"[{f.Index}]";
                    else if (name == "[no name]" && Formats.IsStreamFormat(ex.Format))
                        name = StreamItemName(path);
                    entries.Add(new ArchiveEntry
                    {
                        Index = f.Index, Path = name, IsDir = f.IsDirectory, Size = f.Size,
                        Modified = f.LastWriteTime, Crc = f.Crc, Method = f.Method ?? "", Encrypted = f.Encrypted,
                        Attributes = f.Attributes,
                    });
                }
                var model = new ArchiveModel
                {
                    FilePath = path, Format = ex.Format, Password = password, Entries = entries,
                    IsSolid = SafeGet(() => ex.IsSolid), PackedSize = new FileInfo(path).Length,
                };
                model.BuildTree();
                return model;
            }
            catch (Exception e) when (IsPasswordProblem(e) && askPassword != null)
            {
                password = askPassword(attempt > 0);
                if (password == null) throw new OperationCanceledException();
            }
        }
    }

    static T SafeGet<T>(Func<T> f) { try { return f(); } catch { return default!; } }

    /// <summary>Name of the single file inside .gz/.xz/.bz2: "a.tar.xz" → "a.tar", "a.tgz" → "a.tar".</summary>
    static string StreamItemName(string archivePath)
    {
        var name = Path.GetFileName(archivePath);
        var ext = Path.GetExtension(name).ToLowerInvariant();
        var stem = Path.GetFileNameWithoutExtension(name);
        return ext is ".tgz" or ".txz" or ".tbz" or ".tbz2" or ".taz" ? stem + ".tar" : stem;
    }

    internal static string NormalizeEntryPath(string? p) =>
        (p ?? "").Replace('/', '\\').Trim('\\');

    /// <summary>Makes an archive path safe to write under destDir (blocks "..", drive letters, invalid chars).</summary>
    public static string SafeRelativePath(string entryPath)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var parts = NormalizeEntryPath(entryPath).Split('\\', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p != "." && p != "..")
            .Select(p =>
            {
                var chars = p.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
                var s = new string(chars).TrimEnd(' ', '.');
                return s.Length == 0 ? "_" : s;
            });
        return string.Join('\\', parts);
    }

    // ---------------------------------------------------------------- extract

    /// <summary>
    /// Extracts entries to destDir. indexes == null extracts everything. stripPrefix removes a folder
    /// prefix (the folder currently shown in the UI) so selected items land directly in destDir.
    /// Returns number of files written.
    /// </summary>
    public static int Extract(ArchiveModel model, string destDir, IReadOnlyCollection<int>? indexes, string stripPrefix,
        OverwriteMode mode, IProgressSink sink)
    {
        Directory.CreateDirectory(destDir);
        var destFull = Path.GetFullPath(destDir).TrimEnd('\\') + "\\";
        var wanted = indexes == null ? null : new HashSet<int>(indexes);
        var byIndex = model.Entries.ToDictionary(e => e.Index);
        stripPrefix = NormalizeEntryPath(stripPrefix);

        ulong total = 0;
        foreach (var e in model.Entries)
            if (!e.IsDir && (wanted == null || wanted.Contains(e.Index))) total += e.Size;
        if (total == 0) total = 1;

        if (model.HasEncrypted && string.IsNullOrEmpty(model.Password))
        {
            model.Password = sink.AskPassword(Path.GetFileName(model.FilePath), false)
                             ?? throw new OperationCanceledException();
        }

        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return ExtractCore(model, destFull, wanted, byIndex, stripPrefix, mode, total, sink);
            }
            catch (Exception e) when (!sink.Token.IsCancellationRequested && model.HasEncrypted && IsDataError(e) && attempt < 5)
            {
                model.Password = sink.AskPassword(Path.GetFileName(model.FilePath), true)
                                 ?? throw new OperationCanceledException();
            }
        }
    }

    static bool IsDataError(Exception e)
    {
        for (var x = e; x != null; x = x.InnerException)
            if (x is WrongPasswordException || x.Message.Contains("password", StringComparison.OrdinalIgnoreCase)
                || x.Message.Contains("CRC", StringComparison.OrdinalIgnoreCase) || x.Message.Contains("data error", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    static int ExtractCore(ArchiveModel model, string destFull, HashSet<int>? wanted, Dictionary<int, ArchiveEntry> byIndex,
        string stripPrefix, OverwriteMode mode, ulong total, IProgressSink sink)
    {
        int written = 0;
        var dirTimes = new List<(string, DateTime)>();
        string? failure = null;
        bool wrongPassword = false;
        var lastReport = Stopwatch.StartNew();
        FileStream? current = null;
        string? currentPath = null;
        ArchiveEntry? currentEntry = null;

        string? TargetFor(ArchiveEntry e)
        {
            var rel = e.Path;
            if (stripPrefix.Length > 0)
            {
                if (rel.Equals(stripPrefix, StringComparison.OrdinalIgnoreCase)) return null;
                if (rel.StartsWith(stripPrefix + "\\", StringComparison.OrdinalIgnoreCase)) rel = rel[(stripPrefix.Length + 1)..];
            }
            rel = SafeRelativePath(rel);
            if (rel.Length == 0) return null;
            var full = Path.GetFullPath(Path.Combine(destFull, rel));
            return full.StartsWith(destFull, StringComparison.OrdinalIgnoreCase) ? full : null;
        }

        // Create directories first (also covers empty folders).
        foreach (var e in model.Entries)
        {
            if (!e.IsDir || (wanted != null && !wanted.Contains(e.Index))) continue;
            var t = TargetFor(e);
            if (t == null) continue;
            Directory.CreateDirectory(t);
            if (e.Modified != default) dirTimes.Add((t, e.Modified));
        }

        var cb = new ExtractCallback
        {
            Token = sink.Token,
            Password = () => model.Password ?? (model.Password = sink.AskPassword(Path.GetFileName(model.FilePath), false)),
            Progress = f =>
            {
                if (lastReport.ElapsedMilliseconds < 50) return;
                lastReport.Restart();
                sink.Report(f, currentEntry?.Path);
            },
            OpenItem = idx =>
            {
                if (!byIndex.TryGetValue((int)idx, out var entry) || entry.IsDir) return null;
                if (wanted != null && !wanted.Contains(entry.Index)) return null;
                var target = TargetFor(entry);
                if (target == null) return null;
                if (File.Exists(target))
                {
                    var m = mode;
                    if (m == OverwriteMode.Ask)
                    {
                        switch (sink.AskOverwrite(target, entry))
                        {
                            case OverwriteAnswer.Yes: m = OverwriteMode.Overwrite; break;
                            case OverwriteAnswer.YesAll: m = mode = OverwriteMode.Overwrite; break;
                            case OverwriteAnswer.No: m = OverwriteMode.Skip; break;
                            case OverwriteAnswer.NoAll: m = mode = OverwriteMode.Skip; break;
                            case OverwriteAnswer.Rename: m = OverwriteMode.Rename; break;
                            default: throw new OperationCanceledException();
                        }
                    }
                    if (m == OverwriteMode.Skip) return null;
                    if (m == OverwriteMode.Rename) target = UniqueName(target);
                    else
                    {
                        var attr = File.GetAttributes(target);
                        if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(target, attr & ~FileAttributes.ReadOnly);
                    }
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                current = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 18);
                if (entry.Size > 0 && entry.Size < (1UL << 40)) { try { current.SetLength((long)entry.Size); } catch { } }
                currentPath = target;
                currentEntry = entry;
                return current;
            },
            ItemDone = (idx, res) =>
            {
                if (current == null) return;
                try { current.SetLength(current.Position); } catch { }
                current.Dispose();
                current = null;
                var e = currentEntry!;
                if (res != OpResult.Ok)
                {
                    TryDelete(currentPath!);
                    if (res == OpResult.WrongPassword || (e.Encrypted && res is OpResult.DataError or OpResult.CrcError)) wrongPassword = true;
                    failure ??= $"{e.Path}: " + res switch
                    {
                        OpResult.UnsupportedMethod => "неподдерживаемый метод сжатия",
                        OpResult.CrcError => "ошибка CRC",
                        OpResult.DataError => "ошибка данных",
                        OpResult.UnexpectedEnd => "неожиданный конец архива",
                        OpResult.WrongPassword => "неверный пароль",
                        _ => res.ToString(),
                    };
                    return;
                }
                try
                {
                    if (e.Modified != default) File.SetLastWriteTime(currentPath!, e.Modified);
                    var a = (FileAttributes)(e.Attributes & 0x7FFF);
                    a &= FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;
                    if (a != 0 && (e.Attributes & 0x8000) == 0) File.SetAttributes(currentPath!, a);
                }
                catch { }
                written++;
            },
        };

        uint[]? indices = wanted?.Select(i => (uint)i).OrderBy(i => i).ToArray();
        try
        {
            SevenZipNative.WithArchive(model.FilePath, model.Format, () => model.Password, arc =>
            {
                int hr = arc.Extract(indices, indices == null ? uint.MaxValue : (uint)indices.Length, 0, cb);
                if (cb.Error != null) throw cb.Error;
                sink.Token.ThrowIfCancellationRequested();
                if (wrongPassword) throw new WrongPasswordException("Неверный пароль");
                if (hr != Hr.S_OK && failure == null) failure = $"код ошибки 0x{hr:X8}";
            });
        }
        finally
        {
            if (current != null) { current.Dispose(); TryDelete(currentPath!); }
        }
        foreach (var (d, t) in dirTimes) try { Directory.SetLastWriteTime(d, t); } catch { }
        if (failure != null) throw new IOException("Извлечение завершено с ошибками: " + failure);
        sink.Report(1);
        return written;
    }

    /// <summary>Extract the whole archive, unwrapping .tar.gz / .tar.xz / .tar.bz2 in one go.</summary>
    public static int ExtractAll(ArchiveModel model, string destDir, OverwriteMode mode, IProgressSink sink)
    {
        if (Formats.IsStreamFormat(model.Format) && model.Entries.Count == 1 &&
            (model.Entries[0].Path.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) || model.FilePath.EndsWith("tgz", StringComparison.OrdinalIgnoreCase)
             || model.FilePath.EndsWith("txz", StringComparison.OrdinalIgnoreCase) || model.FilePath.EndsWith("tbz2", StringComparison.OrdinalIgnoreCase)))
        {
            var tmp = TempDir();
            try
            {
                sink.SetStage("Распаковка внешнего слоя…");
                Extract(model, tmp, null, "", OverwriteMode.Overwrite, new ScaledSink(sink, 0, 0.4));
                var inner = Directory.GetFiles(tmp).FirstOrDefault();
                if (inner != null)
                {
                    try
                    {
                        var tar = Open(inner);
                        if (tar.Format == InArchiveFormat.Tar)
                        {
                            sink.SetStage("Извлечение файлов…");
                            return Extract(tar, destDir, null, "", mode, new ScaledSink(sink, 0.4, 0.6));
                        }
                    }
                    catch (SevenZipException) { }
                }
            }
            finally { TryDeleteDir(tmp); }
        }
        return Extract(model, destDir, null, "", mode, sink);
    }

    public static bool Test(ArchiveModel model, IProgressSink sink)
    {
        if (model.HasEncrypted && string.IsNullOrEmpty(model.Password))
            model.Password = sink.AskPassword(Path.GetFileName(model.FilePath), false) ?? throw new OperationCanceledException();
        bool ok = true;
        var cb = new ExtractCallback
        {
            Test = true,
            Token = sink.Token,
            Password = () => model.Password ?? "",
            Progress = f => sink.Report(f),
            ItemDone = (_, res) => { if (res != OpResult.Ok) ok = false; },
        };
        try
        {
            SevenZipNative.WithArchive(model.FilePath, model.Format, () => model.Password, arc =>
            {
                int hr = arc.Extract(null, uint.MaxValue, 1, cb);
                if (hr != Hr.S_OK) ok = false;
            });
        }
        catch (Exception) when (!sink.Token.IsCancellationRequested) { ok = false; }
        sink.Token.ThrowIfCancellationRequested();
        sink.Report(1);
        return ok;
    }

    /// <summary>Extracts a single entry into a fresh temp folder and returns the path (for opening/drag-out).</summary>
    public static string ExtractToTemp(ArchiveModel model, IReadOnlyCollection<ArchiveNode> nodes, string stripPrefix, IProgressSink sink)
    {
        var tmp = TempDir();
        var idx = nodes.SelectMany(n => n.AllIndexes()).Distinct().ToList();
        Extract(model, tmp, idx, stripPrefix, OverwriteMode.Overwrite, sink);
        return tmp;
    }

    // ---------------------------------------------------------------- create / modify

    public static void Create(CreateOptions o, IReadOnlyList<string> sources, IProgressSink sink)
    {
        Init();
        var dict = BuildFileDictionary(sources, "", sink.Token);
        if (dict.Count == 0) throw new InvalidOperationException("Нет файлов для добавления.");
        var outDir = Path.GetDirectoryName(Path.GetFullPath(o.OutPath))!;
        Directory.CreateDirectory(outDir);
        if (File.Exists(o.OutPath)) File.Delete(o.OutPath);

        switch (o.Format)
        {
            case "tar.gz": case "tar.xz": case "tar.bz2":
            {
                var tmp = TempDir();
                try
                {
                    var baseName = Path.GetFileNameWithoutExtension(o.OutPath);
                    if (!baseName.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)) baseName += ".tar";
                    var tarPath = Path.Combine(tmp, baseName);
                    sink.SetStage("Упаковка в TAR…");
                    RunCompressor(MakeCompressor(OutArchiveFormat.Tar, 0, o), dict, tarPath, null, new ScaledSink(sink, 0, 0.3));
                    sink.SetStage("Сжатие…");
                    var fmt = o.Format switch { "tar.gz" => OutArchiveFormat.GZip, "tar.xz" => OutArchiveFormat.XZ, _ => OutArchiveFormat.BZip2 };
                    RunCompressor(MakeCompressor(fmt, o.Level, o), new Dictionary<string, string?> { [Path.GetFileName(tarPath)] = tarPath }, o.OutPath, null, new ScaledSink(sink, 0.3, 0.7));
                }
                finally { TryDeleteDir(tmp); }
                break;
            }
            case "gz": case "xz": case "bz2":
            {
                var files = dict.Where(kv => kv.Value != null).ToList();
                if (files.Count != 1) throw new InvalidOperationException("Форматы GZ/XZ/BZ2 сжимают только один файл. Выберите tar.gz / tar.xz или 7z.");
                var fmt = o.Format switch { "gz" => OutArchiveFormat.GZip, "xz" => OutArchiveFormat.XZ, _ => OutArchiveFormat.BZip2 };
                RunCompressor(MakeCompressor(fmt, o.Level, o), new Dictionary<string, string?> { [files[0].Key] = files[0].Value }, o.OutPath, null, sink);
                break;
            }
            default:
            {
                var fmt = o.Format switch
                {
                    "zip" => OutArchiveFormat.Zip, "tar" => OutArchiveFormat.Tar, "wim" => OutArchiveFormat.Wim, _ => OutArchiveFormat.SevenZip,
                };
                o.TotalBytes = dict.Values.Where(v => v != null).Sum(v => { try { return new FileInfo(v!).Length; } catch { return 0L; } });
                var c = MakeCompressor(fmt, o.Level, o);
                RunCompressor(c, dict, o.OutPath, string.IsNullOrEmpty(o.Password) ? null : o.Password, sink);
                break;
            }
        }

        if (o.DeleteSources)
        {
            foreach (var s in sources)
            {
                try
                {
                    if (Directory.Exists(s)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(s, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    else if (File.Exists(s)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(s, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                }
                catch { }
            }
        }
    }

    /// <summary>Adds files into an existing archive under the given folder.</summary>
    public static void Add(ArchiveModel model, IReadOnlyList<string> sources, string folderInArchive, IProgressSink sink)
    {
        if (!model.CanModify || model.OutFormat == null) throw new NotSupportedException("Этот формат нельзя изменять. Поддерживаются 7z, zip, tar, wim.");
        var dict = BuildFileDictionary(sources, NormalizeEntryPath(folderInArchive), sink.Token);
        var o = new CreateOptions { Level = 5, Password = model.Password };
        var c = MakeCompressor(model.OutFormat.Value, model.Format == InArchiveFormat.Tar ? 0 : 5, o);
        c.CompressionMode = CompressionMode.Append;
        // Files with the same name are replaced: delete them first.
        var existing = model.Entries.Where(e => dict.ContainsKey(e.Path)).Select(e => e.Index).ToList();
        if (existing.Count > 0) Delete(model, existing, new ScaledSink(sink, 0, 0.1));
        RunCompressor(c, dict, model.FilePath, string.IsNullOrEmpty(model.Password) ? null : model.Password, existing.Count > 0 ? new ScaledSink(sink, 0.1, 0.9) : sink);
    }

    public static void Delete(ArchiveModel model, IEnumerable<int> indexes, IProgressSink sink)
    {
        if (!model.CanModify) throw new NotSupportedException("Этот формат нельзя изменять. Поддерживаются 7z, zip, tar, wim.");
        Init();
        var c = new SevenZipCompressor { EventSynchronization = EventSynchronizationStrategy.AlwaysSynchronous, ArchiveFormat = model.OutFormat!.Value };
        c.Compressing += (_, e) => sink.Report(e.PercentDone / 100.0);
        var map = indexes.Distinct().ToDictionary(i => i, _ => (string)null!);
        c.ModifyArchive(model.FilePath, map, model.Password ?? "");
        sink.Report(1);
    }

    public static void Rename(ArchiveModel model, ArchiveNode node, string newName, IProgressSink sink)
    {
        if (!model.CanModify) throw new NotSupportedException("Этот формат нельзя изменять.");
        Init();
        var parent = node.Parent?.FullPath ?? "";
        var newFull = parent.Length == 0 ? newName : parent + "\\" + newName;
        var map = new Dictionary<int, string>();
        foreach (var n in new[] { node }.Concat(node.Descendants()))
            if (n.Entry != null)
                map[n.Entry.Index] = (newFull + n.FullPath[node.FullPath.Length..]).Replace('\\', '/');
        if (map.Count == 0) throw new InvalidOperationException("Пустую виртуальную папку нельзя переименовать.");
        var c = new SevenZipCompressor { EventSynchronization = EventSynchronizationStrategy.AlwaysSynchronous, ArchiveFormat = model.OutFormat!.Value };
        c.Compressing += (_, e) => sink.Report(e.PercentDone / 100.0);
        c.ModifyArchive(model.FilePath, map, model.Password ?? "");
    }

    static SevenZipCompressor MakeCompressor(OutArchiveFormat fmt, int level, CreateOptions o)
    {
        var c = new SevenZipCompressor
        {
            ArchiveFormat = fmt,
            CompressionLevel = level switch
            {
                0 => CompressionLevel.None, 1 => CompressionLevel.Fast, 2 or 3 => CompressionLevel.Low,
                4 or 5 => CompressionLevel.Normal, 6 or 7 => CompressionLevel.High, _ => CompressionLevel.Ultra,
            },
            EventSynchronization = EventSynchronizationStrategy.AlwaysSynchronous,
            IncludeEmptyDirectories = true,
            PreserveDirectoryRoot = true,
            DirectoryStructure = true,
            FastCompression = false,
        };
        if (fmt is OutArchiveFormat.SevenZip or OutArchiveFormat.Zip or OutArchiveFormat.XZ or OutArchiveFormat.BZip2)
        {
            if (o.Method != CompressionMethod.Default) c.CompressionMethod = o.Method;
            c.CustomParameters["mt"] = Math.Max(1, o.Threads).ToString();
        }
        if (fmt == OutArchiveFormat.SevenZip)
        {
            if (!o.Solid) c.CustomParameters["s"] = "off";
            // LZMA2 compresses independent blocks in parallel (2 threads per block). Its default block is
            // 4x the dictionary (64 MB at "normal"), so mid-sized inputs only use 1-2 blocks. Split the input
            // so every pair of cores gets a block: ~5x faster for ~1% larger output.
            if (level >= 3 && o.TotalBytes > 0 && o.Method is CompressionMethod.Default or CompressionMethod.Lzma2)
            {
                long dict = level switch { 3 or 4 => 4L << 20, 5 or 6 => 16L << 20, 7 or 8 => 32L << 20, _ => 64L << 20 };
                int blocks = Math.Max(1, o.Threads / 2);
                long block = Math.Max(8L << 20, (o.TotalBytes + blocks - 1) / blocks);
                block = (block + (1 << 20) - 1) >> 20 << 20;
                if (block < dict * 4) c.CustomParameters["c"] = (block >> 20) + "m";
            }
            if (!string.IsNullOrEmpty(o.Password)) c.EncryptHeaders = o.EncryptNames;
        }
        if (fmt == OutArchiveFormat.Zip)
        {
            c.ZipEncryptionMethod = ZipEncryptionMethod.Aes256;
            c.CustomParameters["cu"] = "on"; // UTF-8 file names
        }
        if (o.VolumeSize > 0 && fmt is OutArchiveFormat.SevenZip or OutArchiveFormat.Zip) c.VolumeSize = o.VolumeSize;
        return c;
    }

    static void RunCompressor(SevenZipCompressor c, Dictionary<string, string?> dict, string outPath, string? password, IProgressSink sink)
    {
        string? cur = null;
        c.FileCompressionStarted += (_, e) =>
        {
            cur = e.FileName;
            if (sink.Token.IsCancellationRequested) e.Cancel = true;
        };
        c.Compressing += (_, e) =>
        {
            sink.Report(e.PercentDone / 100.0, cur);
        };
        try
        {
            c.CompressFileDictionary(dict!, outPath, password ?? "");
        }
        catch when (sink.Token.IsCancellationRequested)
        {
            if (c.CompressionMode == CompressionMode.Create) TryDelete(outPath);
            throw new OperationCanceledException();
        }
        if (sink.Token.IsCancellationRequested)
        {
            if (c.CompressionMode == CompressionMode.Create) TryDelete(outPath);
            throw new OperationCanceledException();
        }
        sink.Report(1);
    }

    /// <summary>entry name -> file path (null value = directory entry).</summary>
    static Dictionary<string, string?> BuildFileDictionary(IEnumerable<string> sources, string prefix, CancellationToken token)
    {
        var dict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        string Join(string a, string b) => a.Length == 0 ? b : a + "\\" + b;
        foreach (var raw in sources)
        {
            var s = raw.TrimEnd('\\');
            if (File.Exists(s)) { dict[Join(prefix, Path.GetFileName(s))] = Path.GetFullPath(s); continue; }
            if (!Directory.Exists(s)) continue;
            var rootName = Join(prefix, Path.GetFileName(s).Length > 0 ? Path.GetFileName(s) : "disk");
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            bool any = false;
            foreach (var d in Directory.EnumerateDirectories(s, "*", opts))
            {
                token.ThrowIfCancellationRequested();
                dict[Join(rootName, Path.GetRelativePath(s, d))] = null;
                any = true;
            }
            foreach (var f in Directory.EnumerateFiles(s, "*", opts))
            {
                token.ThrowIfCancellationRequested();
                dict[Join(rootName, Path.GetRelativePath(s, f))] = f;
                any = true;
            }
            if (!any) dict[rootName] = null;
        }
        // directories implied by files don't need explicit entries; keep only empty ones
        var dirsWithContent = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in dict.Keys)
        {
            var p = Path.GetDirectoryName(k);
            while (!string.IsNullOrEmpty(p)) { dirsWithContent.Add(p); p = Path.GetDirectoryName(p); }
        }
        foreach (var k in dict.Where(kv => kv.Value == null && dirsWithContent.Contains(kv.Key)).Select(kv => kv.Key).ToList())
            dict.Remove(k);
        return dict;
    }

    // ---------------------------------------------------------------- helpers

    public static string TempDir()
    {
        var p = Path.Combine(Path.GetTempPath(), "Arkiva", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(p);
        return p;
    }

    public static void CleanupTemp()
    {
        try
        {
            var root = Path.Combine(Path.GetTempPath(), "Arkiva");
            if (!Directory.Exists(root)) return;
            foreach (var d in Directory.GetDirectories(root))
                if (Directory.GetLastWriteTime(d) < DateTime.Now.AddDays(-1)) TryDeleteDir(d);
        }
        catch { }
    }

    public static string UniqueName(string path)
    {
        var dir = Path.GetDirectoryName(path)!; var name = Path.GetFileNameWithoutExtension(path); var ext = Path.GetExtension(path);
        for (int i = 1; ; i++)
        {
            var p = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(p) && !Directory.Exists(p)) return p;
        }
    }

    static void TryDelete(string p) { try { File.Delete(p); } catch { } }
    public static void TryDeleteDir(string p) { try { Directory.Delete(p, true); } catch { } }

    /// <summary>Folder name for "Extract to &lt;name&gt;\" (handles .tar.gz and multi-volume names).</summary>
    public static string SmartFolderName(string archivePath)
    {
        var name = Path.GetFileName(archivePath);
        foreach (var suffix in new[] { ".tar.gz", ".tar.xz", ".tar.bz2", ".tar.zst", ".tar.lz", ".7z.001", ".zip.001", ".part1.rar", ".part01.rar", ".part001.rar" })
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return name[..^suffix.Length];
        return Path.GetFileNameWithoutExtension(name);
    }
}

/// <summary>Write-through stream that reports the number of bytes written.</summary>
sealed class ProgressStream(Stream inner, Action<int> onWrite) : Stream
{
    public override bool CanRead => false;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => true;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => inner.Position = value; }
    public override void Flush() => inner.Flush();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
    public override void SetLength(long value) => inner.SetLength(value);
    public override void Write(byte[] buffer, int offset, int count) { inner.Write(buffer, offset, count); onWrite(count); }
    public override void Write(ReadOnlySpan<byte> buffer) { inner.Write(buffer); onWrite(buffer.Length); }
}

/// <summary>Maps progress of a sub-operation into a slice [start, start+len] of the parent.</summary>
sealed class ScaledSink(IProgressSink parent, double start, double len) : IProgressSink
{
    public CancellationToken Token => parent.Token;
    public void Report(double fraction, string? currentItem = null) => parent.Report(start + Math.Clamp(fraction, 0, 1) * len, currentItem);
    public void SetStage(string text) => parent.SetStage(text);
    public OverwriteAnswer AskOverwrite(string targetPath, ArchiveEntry incoming) => parent.AskOverwrite(targetPath, incoming);
    public string? AskPassword(string archiveName, bool retry) => parent.AskPassword(archiveName, retry);
}
