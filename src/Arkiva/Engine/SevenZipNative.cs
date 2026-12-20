using System.Reflection;
using System.Runtime.InteropServices;
using SevenZip;

namespace Arkiva.Engine;

/*
 * Direct COM bindings to 7z.dll for extraction. Gives a single decoding pass for solid archives,
 * full control over output paths (path-traversal safe), multi-volume support and cancellation.
 * Interface layouts follow 7-Zip's IArchive.h / IStream.h / IPassword.h / IProgress.h.
 */

[ComImport, Guid("23170F69-40C1-278A-0000-000300010000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISequentialInStream
{
    [PreserveSig] int Read(IntPtr data, uint size, IntPtr processedSize);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000300020000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISequentialOutStream
{
    [PreserveSig] int Write(IntPtr data, uint size, IntPtr processedSize);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000300030000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IInStream
{
    [PreserveSig] int Read(IntPtr data, uint size, IntPtr processedSize);
    [PreserveSig] int Seek(long offset, uint seekOrigin, IntPtr newPosition);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000500100000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ICryptoGetTextPassword
{
    [PreserveSig] int CryptoGetTextPassword([MarshalAs(UnmanagedType.BStr)] out string password);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000600100000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IArchiveOpenCallback
{
    [PreserveSig] int SetTotal(IntPtr files, IntPtr bytes);
    [PreserveSig] int SetCompleted(IntPtr files, IntPtr bytes);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000600300000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IArchiveOpenVolumeCallback
{
    [PreserveSig] int GetProperty(uint propId, IntPtr value);
    [PreserveSig] int GetStream([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.Interface)] out IInStream? inStream);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000600200000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IArchiveExtractCallback
{
    [PreserveSig] int SetTotal(ulong total);
    [PreserveSig] int SetCompleted(IntPtr completeValue);
    [PreserveSig] int GetStream(uint index, [MarshalAs(UnmanagedType.Interface)] out ISequentialOutStream? outStream, int askExtractMode);
    [PreserveSig] int PrepareOperation(int askExtractMode);
    [PreserveSig] int SetOperationResult(int opRes);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000600600000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IInArchive
{
    [PreserveSig] int Open(IInStream stream, ref ulong maxCheckStartPosition, IArchiveOpenCallback? openCallback);
    [PreserveSig] int Close();
    [PreserveSig] int GetNumberOfItems(out uint numItems);
    [PreserveSig] int GetProperty(uint index, uint propId, IntPtr value);
    [PreserveSig] int Extract([In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] uint[]? indices, uint numItems, int testMode, IArchiveExtractCallback extractCallback);
    // remaining methods are not used
}

static class Hr
{
    public const int S_OK = 0, S_FALSE = 1, E_ABORT = unchecked((int)0x80004004), E_FAIL = unchecked((int)0x80004005);
}

/// <summary>Seekable input stream over a file (also used for additional volumes).</summary>
sealed class InStreamWrapper(FileStream fs) : IInStream, ISequentialInStream, IDisposable
{
    public unsafe int Read(IntPtr data, uint size, IntPtr processedSize)
    {
        try
        {
            int total = 0;
            var span = new Span<byte>((void*)data, (int)size);
            while (total < size)
            {
                int n = fs.Read(span[total..]);
                if (n == 0) break;
                total += n;
            }
            if (processedSize != IntPtr.Zero) *(uint*)processedSize = (uint)total;
            return Hr.S_OK;
        }
        catch { return Hr.E_FAIL; }
    }

    public unsafe int Seek(long offset, uint seekOrigin, IntPtr newPosition)
    {
        try
        {
            long pos = fs.Seek(offset, (SeekOrigin)seekOrigin);
            if (newPosition != IntPtr.Zero) *(ulong*)newPosition = (ulong)pos;
            return Hr.S_OK;
        }
        catch { return Hr.E_FAIL; }
    }

    public void Dispose() => fs.Dispose();
}

sealed class OutStreamWrapper(Stream s, Func<bool> cancelled) : ISequentialOutStream
{
    public unsafe int Write(IntPtr data, uint size, IntPtr processedSize)
    {
        if (cancelled()) return Hr.E_ABORT;
        try
        {
            s.Write(new ReadOnlySpan<byte>((void*)data, (int)size));
            if (processedSize != IntPtr.Zero) *(uint*)processedSize = size;
            return Hr.S_OK;
        }
        catch { return Hr.E_FAIL; }
    }
}

/// <summary>Open callback: supplies the password for encrypted headers and further volumes (.7z.002, .part2.rar).</summary>
sealed class OpenCallback(string firstVolume, Func<string?> password) : IArchiveOpenCallback, IArchiveOpenVolumeCallback, ICryptoGetTextPassword, IDisposable
{
    readonly List<InStreamWrapper> _volumes = new();
    public bool PasswordRequested { get; private set; }

    public int SetTotal(IntPtr files, IntPtr bytes) => Hr.S_OK;
    public int SetCompleted(IntPtr files, IntPtr bytes) => Hr.S_OK;

    public int GetProperty(uint propId, IntPtr value)
    {
        if (propId == 4 /* kpidName */)
        {
            Marshal.WriteInt64(value, 0);
            Marshal.WriteInt64(value, 8, 0);
            Marshal.WriteInt16(value, 8 /* VT_BSTR */);
            Marshal.WriteIntPtr(value, 8, Marshal.StringToBSTR(Path.GetFileName(firstVolume)));
        }
        return Hr.S_OK;
    }

    public int GetStream(string name, out IInStream? inStream)
    {
        inStream = null;
        var path = Path.Combine(Path.GetDirectoryName(firstVolume)!, Path.GetFileName(name));
        if (!File.Exists(path)) return Hr.S_FALSE;
        try
        {
            var w = new InStreamWrapper(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16));
            _volumes.Add(w);
            inStream = w;
            return Hr.S_OK;
        }
        catch { return Hr.S_FALSE; }
    }

    public int CryptoGetTextPassword(out string pwd)
    {
        PasswordRequested = true;
        var p = password();
        pwd = p ?? "";
        return p == null ? Hr.E_ABORT : Hr.S_OK;
    }

    public void Dispose() { foreach (var v in _volumes) v.Dispose(); }
}

/// <summary>Operation results reported by 7-Zip for each item.</summary>
enum OpResult { Ok = 0, UnsupportedMethod, DataError, CrcError, Unavailable, UnexpectedEnd, DataAfterEnd, IsNotArc, HeadersError, WrongPassword }

/// <summary>Extract callback driven by delegates supplied by ArchiveEngine.</summary>
sealed class ExtractCallback : IArchiveExtractCallback, ICryptoGetTextPassword
{
    public Func<uint, Stream?>? OpenItem;               // null result => skip item
    public Action<uint, OpResult>? ItemDone;
    public Action<double>? Progress;
    public Func<string?>? Password;
    public CancellationToken Token;
    public bool Test;

    ulong _total;
    uint _current;
    Stream? _stream;
    public Exception? Error;

    public int SetTotal(ulong total) { _total = total; return Hr.S_OK; }

    public unsafe int SetCompleted(IntPtr completeValue)
    {
        if (Token.IsCancellationRequested) return Hr.E_ABORT;
        if (completeValue != IntPtr.Zero && _total > 0) Progress?.Invoke((double)*(ulong*)completeValue / _total);
        return Hr.S_OK;
    }

    public int GetStream(uint index, out ISequentialOutStream? outStream, int askExtractMode)
    {
        outStream = null;
        if (Token.IsCancellationRequested) return Hr.E_ABORT;
        _current = index;
        _stream = null;
        if (askExtractMode != 0 && !Test) return Hr.S_OK; // skip
        try
        {
            if (Test) { _stream = Stream.Null; outStream = new OutStreamWrapper(Stream.Null, () => Token.IsCancellationRequested); return Hr.S_OK; }
            _stream = OpenItem?.Invoke(index);
            if (_stream != null) outStream = new OutStreamWrapper(_stream, () => Token.IsCancellationRequested);
            return Hr.S_OK;
        }
        catch (OperationCanceledException) { return Hr.E_ABORT; }
        catch (Exception e) { Error = e; return Hr.E_ABORT; }
    }

    public int PrepareOperation(int askExtractMode) => Hr.S_OK;

    public int SetOperationResult(int opRes)
    {
        if (_stream == null) return Hr.S_OK;
        try { ItemDone?.Invoke(_current, (OpResult)opRes); }
        catch (Exception e) { Error = e; return Hr.E_ABORT; }
        _stream = null;
        return Hr.S_OK;
    }

    public int CryptoGetTextPassword(out string pwd)
    {
        var p = Password?.Invoke();
        pwd = p ?? "";
        return p == null ? Hr.E_ABORT : Hr.S_OK;
    }
}

static class SevenZipNative
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int CreateObjectFn(ref Guid clsid, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object obj);

    static CreateObjectFn? _create;
    static Dictionary<InArchiveFormat, Guid>? _guids;

    static void Init()
    {
        if (_create != null) return;
        var lib = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, "7z.dll"));
        _create = Marshal.GetDelegateForFunctionPointer<CreateObjectFn>(NativeLibrary.GetExport(lib, "CreateObject"));
        var field = typeof(SevenZipExtractor).Assembly.GetType("SevenZip.Formats")!
            .GetField("InFormatGuids", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        _guids = (Dictionary<InArchiveFormat, Guid>)field.GetValue(null)!;
    }

    /// <summary>Opens the archive with 7z.dll and runs <paramref name="body"/> against it.</summary>
    public static void WithArchive(string path, InArchiveFormat format, Func<string?> password, Action<IInArchive> body)
    {
        Init();
        var clsid = _guids![format];
        var iid = typeof(IInArchive).GUID;
        int hr = _create!(ref clsid, ref iid, out var obj);
        if (hr != 0) Marshal.ThrowExceptionForHR(hr);
        var archive = (IInArchive)obj;
        using var stream = new InStreamWrapper(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16));
        using var openCb = new OpenCallback(path, password);
        try
        {
            ulong maxCheck = 1 << 23;
            hr = archive.Open(stream, ref maxCheck, openCb);
            if (hr != Hr.S_OK)
                throw new IOException(openCb.PasswordRequested ? "Неверный пароль" : "Не удалось открыть архив (повреждён или неподдерживаемый формат)");
            body(archive);
        }
        finally
        {
            archive.Close();
            Marshal.ReleaseComObject(archive);
        }
    }
}
