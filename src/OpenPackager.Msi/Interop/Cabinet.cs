using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using OpenPackager.Core.Services;

namespace OpenPackager.Msi.Interop;

/// <summary>Creates and extracts cabinet files with cabinet.dll, the compression engine built into Windows.</summary>
[SupportedOSPlatform("windows")]
public static unsafe class Cabinet
{
    public sealed record Entry(string SourcePath, string Name);

    public const ushort CompressNone = 0, CompressMsZip = 1, CompressLzx = 0x1503;

    /// <summary>Compresses files, in order, into one cabinet.</summary>
    public static void Create(string cabinetPath, IReadOnlyList<Entry> files, ushort compression, WorkProgress? meter = null, CancellationToken cancellation = default)
    {
        using var io = new StreamTable(name => name) { Meter = meter, Measured = "src" };
        var error = new Erf();
        var parameters = new Ccab
        {
            MaxCabinetSize = int.MaxValue, FolderThreshold = int.MaxValue, SetId = 1, CabinetNumber = 1
        };
        Write(parameters.CabinetName, Path.GetFileName(cabinetPath), 256);
        Write(parameters.CabinetPath, "", 256);
        // cabinet.dll works with 8-bit paths, so it only ever sees short tokens that StreamTable maps to real paths.
        io.Map(Path.GetFileName(cabinetPath), cabinetPath);

        FilePlaced placed = (_, _, _, _, _) => 0;
        GetNextCabinet next = (_, _, _) => 0;
        Status status = (_, _, _, _) => cancellation.IsCancellationRequested ? -1 : 0;
        FciOpen open = (name, flags, _, err, _) => io.Open(Read(name), (flags & 0x100) != 0 || (flags & 3) != 0, err);
        FciIo read = (h, buffer, count, err, _) => io.Read(h, buffer, count, err);
        FciIo write = (h, buffer, count, err, _) => io.Write(h, buffer, count, err);
        FciClose close = (h, err, _) => io.Close(h);
        FciSeek seek = (h, distance, origin, err, _) => io.Seek(h, distance, origin);
        FciDelete delete = (name, err, _) => io.Delete(Read(name));
        GetTempFile temp = (name, size, _) => { Write(name, io.CreateTemp(), size); return 1; };
        GetOpenInfo info = (byte* name, ushort* date, ushort* time, ushort* attributes, int* err, nint _) =>
        {
            var token = Read(name);
            var modified = File.GetLastWriteTime(io.Resolve(token));
            if (modified.Year < 1980) modified = new DateTime(1980, 1, 1);
            *date = (ushort)(((modified.Year - 1980) << 9) | (modified.Month << 5) | modified.Day);
            *time = (ushort)((modified.Hour << 11) | (modified.Minute << 5) | (modified.Second / 2));
            *attributes = 0x20;
            return io.Open(token, false, err);
        };
        Alloc alloc = AllocMemory;
        Free free = FreeMemory;

        var context = FCICreate(ref error, placed, alloc, free, open, read, write, close, seek, delete, temp, ref parameters, 0);
        if (context == 0) throw new IOException($"The cabinet engine could not start (error {error.Operation}).");
        try
        {
            for (var i = 0; i < files.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var token = "src" + i;
                io.Map(token, files[i].SourcePath);
                if (!FCIAddFile(context, token, files[i].Name, false, next, status, info, compression)) Fail($"Could not compress '{files[i].SourcePath}'");
            }
            if (!FCIFlushCabinet(context, false, next, status)) Fail("Could not write the cabinet");
        }
        finally
        {
            FCIDestroy(context);
            GC.KeepAlive((placed, next, status, open, read, write, close));
            GC.KeepAlive((seek, delete, temp, info, alloc, free));
        }

        void Fail(string message)
        {
            cancellation.ThrowIfCancellationRequested();
            throw new IOException($"{message}. {io.LastException?.Message ?? $"Cabinet error {error.Operation}/{error.Type}."}", io.LastException);
        }
    }

    /// <summary>Extracts files. <paramref name="selectPath"/> returns where to write an entry, or null to skip it.</summary>
    public static void Extract(string cabinetPath, Func<string, string?> selectPath, CancellationToken cancellation = default, WorkProgress? meter = null)
    {
        using var io = new StreamTable(name => name) { Meter = meter, Measured = "in.cab" };
        var error = new Erf();
        io.Map("in.cab", cabinetPath);
        Alloc alloc = AllocMemory;
        Free free = FreeMemory;
        FdiOpen open = (name, flags, _) => { int e; return io.Open(Read(name), false, &e); };
        FdiIo read = (h, buffer, count) => { int e; return io.Read(h, buffer, (uint)count, &e); };
        FdiIo write = (h, buffer, count) => { int e; return io.Write(h, buffer, (uint)count, &e); };
        FdiClose close = h => io.Close(h);
        FdiSeek seek = (h, distance, origin) => io.Seek(h, distance, origin);
        Exception? failure = null;
        var tokens = 0;
        Notify notify = (type, n) =>
        {
            if (cancellation.IsCancellationRequested) return -1;
            try
            {
                switch (type)
                {
                    case 2: // fdintCOPY_FILE
                        var name = (n->Attributes & 0x80) != 0 ? Encoding.UTF8.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(n->Text1)) : Read(n->Text1);
                        var path = selectPath(name);
                        if (path is null) return 0;
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        var token = "out" + tokens++;
                        io.Map(token, path);
                        int e;
                        return io.Open(token, true, &e);
                    case 3: // fdintCLOSE_FILE_INFO
                        io.Close(n->Handle);
                        return 1;
                    case 4: // fdintNEXT_CABINET
                        throw new NotSupportedException("The files continue in another cabinet, which is not supported.");
                    default:
                        return 0;
                }
            }
            catch (Exception ex) { failure = ex; return -1; }
        };
        var context = FDICreate(alloc, free, open, read, write, close, seek, -1, ref error);
        if (context == 0) throw new IOException("The cabinet engine could not start.");
        try
        {
            if (!FDICopy(context, "in.cab", "", 0, notify, 0, 0))
            {
                cancellation.ThrowIfCancellationRequested();
                throw failure ?? new IOException($"Could not extract the cabinet. {io.LastException?.Message ?? $"Cabinet error {error.Operation}."}");
            }
        }
        finally
        {
            FDIDestroy(context);
            GC.KeepAlive((alloc, free, open, read, write, close, seek));
            GC.KeepAlive(notify);
        }
    }

    // ---- Callback support ----------------------------------------------------------------------------------------

    private static nint AllocMemory(uint size) => (nint)NativeMemory.Alloc(size);
    private static void FreeMemory(nint pointer) => NativeMemory.Free((void*)pointer);
    private static string Read(byte* text) => Encoding.Latin1.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(text));
    private static void Write(byte* target, string text, int size)
    {
        var bytes = Encoding.Latin1.GetBytes(text);
        if (bytes.Length >= size) throw new ArgumentException("The name is too long.");
        bytes.CopyTo(new Span<byte>(target, size));
        target[bytes.Length] = 0;
    }

    /// <summary>Gives cabinet.dll integer handles for .NET file streams.</summary>
    private sealed class StreamTable(Func<string, string> fallback) : IDisposable
    {
        private readonly Dictionary<string, string> paths = [];
        private readonly Dictionary<nint, FileStream> streams = [];
        private readonly List<string> temporary = [];
        private readonly HashSet<nint> measured = [];
        private nint nextHandle = 1;

        /// <summary>Counts what is read from the files whose token starts with <see cref="Measured"/>.</summary>
        public WorkProgress? Meter { get; init; }
        public string Measured { get; init; } = "";

        public Exception? LastException { get; private set; }
        public void Map(string token, string path) => paths[token] = path;
        public string Resolve(string token) => paths.TryGetValue(token, out var path) ? path : fallback(token);

        public string CreateTemp()
        {
            var path = Path.GetTempFileName();
            var token = "tmp" + temporary.Count;
            temporary.Add(path);
            paths[token] = path;
            return token;
        }

        public nint Open(string token, bool write, int* error)
        {
            try
            {
                var stream = new FileStream(Resolve(token), write ? FileMode.Create : FileMode.Open, write ? FileAccess.ReadWrite : FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
                streams[nextHandle] = stream;
                if (Meter is not null && token.StartsWith(Measured, StringComparison.Ordinal)) measured.Add(nextHandle);
                return nextHandle++;
            }
            catch (Exception ex) { LastException = ex; *error = 2; return -1; }
        }

        public uint Read(nint handle, byte* buffer, uint count, int* error)
        {
            try
            {
                var read = streams[handle].ReadAtLeast(new Span<byte>(buffer, (int)count), (int)count, false);
                if (measured.Contains(handle)) Meter!.Add(read);
                return (uint)read;
            }
            catch (Exception ex) { LastException = ex; *error = 5; return uint.MaxValue; }
        }

        public uint Write(nint handle, byte* buffer, uint count, int* error)
        {
            try { streams[handle].Write(new ReadOnlySpan<byte>(buffer, (int)count)); return count; }
            catch (Exception ex) { LastException = ex; *error = 28; return uint.MaxValue; }
        }

        public int Seek(nint handle, int distance, int origin) => (int)streams[handle].Seek(distance, (SeekOrigin)origin);

        public int Close(nint handle)
        {
            measured.Remove(handle);
            if (streams.Remove(handle, out var stream)) stream.Dispose();
            return 0;
        }

        public int Delete(string token)
        {
            try { File.Delete(Resolve(token)); return 0; } catch (IOException) { return -1; }
        }

        public void Dispose()
        {
            foreach (var stream in streams.Values) stream.Dispose();
            foreach (var path in temporary) try { File.Delete(path); } catch (IOException) { }
        }
    }

    // ---- cabinet.dll --------------------------------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)] private struct Erf { public int Operation, Type, Set; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Ccab
    {
        public uint MaxCabinetSize, FolderThreshold, ReserveHeader, ReserveFolder, ReserveData;
        public int CabinetNumber, DiskNumber, FailOnIncompressible;
        public ushort SetId;
        public fixed byte DiskNameData[256];
        public fixed byte CabinetNameData[256];
        public fixed byte CabinetPathData[256];
        [System.Diagnostics.CodeAnalysis.UnscopedRef] public byte* CabinetName => (byte*)System.Runtime.CompilerServices.Unsafe.AsPointer(ref CabinetNameData[0]);
        [System.Diagnostics.CodeAnalysis.UnscopedRef] public byte* CabinetPath => (byte*)System.Runtime.CompilerServices.Unsafe.AsPointer(ref CabinetPathData[0]);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Notification
    {
        public int Size;
        public byte* Text1, Text2, Text3;
        public nint User, Handle;
        public ushort Date, Time, Attributes, SetId, Cabinet, Folder;
        public int Error;
    }

    private const CallingConvention C = CallingConvention.Cdecl;
    [UnmanagedFunctionPointer(C)] private delegate nint Alloc(uint size);
    [UnmanagedFunctionPointer(C)] private delegate void Free(nint pointer);
    [UnmanagedFunctionPointer(C)] private delegate int FilePlaced(nint ccab, byte* file, int size, int continuation, nint user);
    [UnmanagedFunctionPointer(C)] private delegate int GetNextCabinet(nint ccab, uint previousSize, nint user);
    [UnmanagedFunctionPointer(C)] private delegate int Status(uint type, uint a, uint b, nint user);
    [UnmanagedFunctionPointer(C)] private delegate nint FciOpen(byte* name, int flags, int mode, int* error, nint user);
    [UnmanagedFunctionPointer(C)] private delegate uint FciIo(nint handle, byte* buffer, uint count, int* error, nint user);
    [UnmanagedFunctionPointer(C)] private delegate int FciClose(nint handle, int* error, nint user);
    [UnmanagedFunctionPointer(C)] private delegate int FciSeek(nint handle, int distance, int origin, int* error, nint user);
    [UnmanagedFunctionPointer(C)] private delegate int FciDelete(byte* name, int* error, nint user);
    [UnmanagedFunctionPointer(C)] private delegate int GetTempFile(byte* name, int size, nint user);
    [UnmanagedFunctionPointer(C)] private delegate nint GetOpenInfo(byte* name, ushort* date, ushort* time, ushort* attributes, int* error, nint user);
    [UnmanagedFunctionPointer(C)] private delegate nint FdiOpen(byte* name, int flags, int mode);
    [UnmanagedFunctionPointer(C)] private delegate uint FdiIo(nint handle, byte* buffer, int count);
    [UnmanagedFunctionPointer(C)] private delegate int FdiClose(nint handle);
    [UnmanagedFunctionPointer(C)] private delegate int FdiSeek(nint handle, int distance, int origin);
    [UnmanagedFunctionPointer(C)] private delegate nint Notify(int type, Notification* notification);

    [DllImport("cabinet.dll", CallingConvention = C)] private static extern nint FCICreate(ref Erf error, FilePlaced placed, Alloc alloc, Free free, FciOpen open, FciIo read, FciIo write, FciClose close, FciSeek seek, FciDelete delete, GetTempFile temp, ref Ccab parameters, nint user);
    [DllImport("cabinet.dll", CallingConvention = C)] private static extern bool FCIAddFile(nint context, [MarshalAs(UnmanagedType.LPStr)] string source, [MarshalAs(UnmanagedType.LPStr)] string name, bool execute, GetNextCabinet next, Status status, GetOpenInfo open, ushort compression);
    [DllImport("cabinet.dll", CallingConvention = C)] private static extern bool FCIFlushCabinet(nint context, bool getNext, GetNextCabinet next, Status status);
    [DllImport("cabinet.dll", CallingConvention = C)] private static extern bool FCIDestroy(nint context);
    [DllImport("cabinet.dll", CallingConvention = C)] private static extern nint FDICreate(Alloc alloc, Free free, FdiOpen open, FdiIo read, FdiIo write, FdiClose close, FdiSeek seek, int cpu, ref Erf error);
    [DllImport("cabinet.dll", CallingConvention = C)] private static extern bool FDICopy(nint context, [MarshalAs(UnmanagedType.LPStr)] string cabinet, [MarshalAs(UnmanagedType.LPStr)] string path, int flags, Notify notify, nint decrypt, nint user);
    [DllImport("cabinet.dll", CallingConvention = C)] private static extern bool FDIDestroy(nint context);
}
