using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Core.Capture;

/// <summary>Where a capture looks for changes. Places that Windows and other programs write to all the time are left out.</summary>
public sealed record CaptureScope(IReadOnlyList<string> Folders, IReadOnlyList<string> SkippedFolders, IReadOnlyList<string> FlatFolders, IReadOnlyList<string> Keys)
{
    /// <summary>Keys to leave out. A name may stand anywhere below the scanned keys.</summary>
    public IReadOnlyList<string> SkippedKeys { get; init; } = [];

    /// <summary>The whole computer, as far as programs usually change it.</summary>
    [SupportedOSPlatform("windows")]
    public static CaptureScope Default()
    {
        static string Folder(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var windows = Folder(Environment.SpecialFolder.Windows);
        var drive = Path.GetPathRoot(windows)!;
        var (local, roaming, data) = (Folder(Environment.SpecialFolder.LocalApplicationData), Folder(Environment.SpecialFolder.ApplicationData), Folder(Environment.SpecialFolder.CommonApplicationData));
        return new(
            [drive, local, roaming, Folder(Environment.SpecialFolder.DesktopDirectory), Folder(Environment.SpecialFolder.CommonDesktopDirectory), Folder(Environment.SpecialFolder.CommonStartMenu), Folder(Environment.SpecialFolder.StartMenu), Path.Combine(windows, "Fonts"), Path.Combine(windows, @"System32\Tasks")],
            [
                windows, Path.Combine(drive, "Users"), Path.Combine(drive, "Recovery"), Path.Combine(drive, "PerfLogs"), Path.Combine(drive, "System Volume Information"), Path.Combine(drive, "$Recycle.Bin"), Path.Combine(drive, "$WinREAgent"), Path.Combine(drive, "Windows.old"), Path.Combine(drive, "WindowsAzure"),
                Path.Combine(data, "Microsoft"), Path.Combine(data, "Package Cache"), Path.Combine(data, "Packages"), Path.Combine(data, "USOShared"), Path.Combine(data, "USOPrivate"), Path.Combine(data, "NVIDIA Corporation"), Path.Combine(drive, @"Program Files\WindowsApps"), Path.Combine(drive, @"Program Files\Windows Defender"),
                Path.Combine(local, "Temp"), Path.Combine(local, "Microsoft"), Path.Combine(local, "Packages"), Path.Combine(local, "ConnectedDevicesPlatform"), Path.Combine(local, "D3DSCache"), Path.Combine(local, "CrashDumps"), Path.Combine(local, "OpenPackager"), Path.Combine(local, "Google"), Path.Combine(local, "Mozilla"), Path.Combine(local, "NVIDIA"),
                Path.Combine(roaming, "Microsoft"), Path.Combine(roaming, "Mozilla"), Path.Combine(windows, @"System32\Tasks\Microsoft")
            ],
            [Path.Combine(windows, "System32"), Path.Combine(windows, "SysWOW64"), windows],
            [@"HKLM\SOFTWARE", @"HKCU\Software", @"HKCU\Environment", @"HKLM\SYSTEM\CurrentControlSet\Services", @"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Environment"])
        { SkippedKeys = [@"\Classes\Local Settings", @"\Classes\Installer", @"\Classes\VirtualStore", @"\Classes\ActivatableClasses", @"\Classes\AppX*", @"\Classes\PackagedCom", @"\Classes\Extensions", @"SOFTWARE\OpenPackager", @"SOFTWARE\Policies", @"SOFTWARE\WOW6432Node\Classes", @"CurrentControlSet\Services\bam", @"CurrentControlSet\Services\*\Enum", @"CurrentControlSet\Services\SharedAccess", @"CurrentControlSet\Services\Tcpip", @"CurrentControlSet\Services\W32Time", @"CurrentControlSet\Services\*_*"] };
    }

    // Windows keeps its own state under Microsoft. Only these keys below it are places where programs announce themselves.
    private static readonly string[] MicrosoftKeys =
    [
        @"Windows\CurrentVersion\Run", @"Windows\CurrentVersion\RunOnce", @"Windows\CurrentVersion\App Paths", @"Windows\CurrentVersion\Uninstall", @"Windows\CurrentVersion\Shell Extensions", @"Windows\CurrentVersion\Explorer\ShellIconOverlayIdentifiers",
        @"Windows\CurrentVersion\Explorer\Browser Helper Objects", @"Windows NT\CurrentVersion\Fonts", "Office", @"Internet Explorer\Extensions", ".NETFramework"
    ];

    /// <summary>Whether to look at a key, given with its short root such as HKLM\SOFTWARE\Contoso.</summary>
    public bool IncludesKey(string key)
    {
        foreach (var skipped in SkippedKeys) if (Matches(key, skipped)) return false;
        // On the way to one of the keys, or below it.
        return UnderMicrosoft(key) is not { } rest || rest == "\\" || MicrosoftKeys.Any(k => (k + "\\").StartsWith(rest, StringComparison.OrdinalIgnoreCase) || rest.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase));

        static bool Matches(string key, string pattern)
        {
            if (pattern.Contains('*')) return FileSystemName.MatchesSimpleExpression("*" + pattern.Replace("\\", "\\\\"), key);
            var at = key.IndexOf(pattern, StringComparison.OrdinalIgnoreCase);
            return at >= 0 && (at + pattern.Length == key.Length || key[at + pattern.Length] == '\\');
        }
    }

    /// <summary>Whether the values of a key matter, rather than only those of the keys below it.</summary>
    internal bool IncludesValues(string key) => UnderMicrosoft(key) is not { } rest || MicrosoftKeys.Any(k => rest.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase));

    /// <summary>The part of a key below Microsoft's own one, with a backslash at the end. Null for the keys of others.</summary>
    private static string? UnderMicrosoft(string key)
    {
        foreach (var parent in (string[])[@"SOFTWARE\WOW6432Node\Microsoft", @"SOFTWARE\Microsoft"])
            if (key.IndexOf(parent, StringComparison.OrdinalIgnoreCase) is >= 0 and var at && (at + parent.Length == key.Length || key[at + parent.Length] == '\\')) return key[(at + parent.Length)..].TrimStart('\\') + "\\";
        return null;
    }
}

/// <summary>What is on the computer at one moment: the size and time of every file and a hash of every registry value.</summary>
[SupportedOSPlatform("windows")]
public sealed class ComputerSnapshot
{
    internal sealed record Value(string Name, ulong Hash);

    public DateTime Taken { get; private init; } = DateTime.Now;
    internal Dictionary<string, (long Size, long Time)> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Junctions and symbolic links. What they lead to is only looked at in its own place.</summary>
    internal Dictionary<string, (LinkKind Kind, string Target)> Links { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, Value[]> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Where the app and the command line keep the snapshot between the two halves of a capture.</summary>
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenPackager", "Capture", "before.bin");
    public int FileCount => Files.Count;
    public int KeyCount => Keys.Count;
    public TimeSpan FilesTook { get; private set; }
    public TimeSpan KeysTook { get; private set; }

    /// <param name="expected">How many files an earlier look found, which tells how far this one is.</param>
    public static ComputerSnapshot Take(CaptureScope scope, IProgress<BuildProgress>? progress = null, CancellationToken cancellationToken = default, int expected = 0)
    {
        var (snapshot, clock) = (new ComputerSnapshot(), System.Diagnostics.Stopwatch.StartNew());
        progress?.Report(new("Looking at files and the registry"));
        // Files and registry are independent, and each of them takes a while.
        Parallel.Invoke(new ParallelOptions { CancellationToken = cancellationToken }, () => { snapshot.ReadFiles(scope, progress, expected, cancellationToken); snapshot.FilesTook = clock.Elapsed; }, () => { snapshot.ReadRegistry(scope, cancellationToken); snapshot.KeysTook = clock.Elapsed; });
        return snapshot;
    }

    private void ReadFiles(CaptureScope scope, IProgress<BuildProgress>? progress, int expected, CancellationToken cancel)
    {
        var skipped = scope.SkippedFolders.Concat(scope.Folders).Concat(scope.FlatFolders).Select(Path.TrimEndingDirectorySeparator).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Every folder near the top is a piece of work of its own, so several can be read at once.
        var work = new List<(string Folder, bool Deep)>();
        foreach (var folder in scope.Folders.Where(Directory.Exists).DistinctBy(Path.TrimEndingDirectorySeparator, StringComparer.OrdinalIgnoreCase)) Split(folder, 2);
        work.AddRange(scope.FlatFolders.Where(Directory.Exists).Select(f => (f, false)));
        void Split(string folder, int levels)
        {
            if (levels == 0) { work.Add((folder, true)); return; }
            work.Add((folder, false));
            foreach (var child in new DirectoryInfo(folder).EnumerateDirectories("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })) if (!skipped.Contains(child.FullName)) Split(child.FullName, levels - 1);
        }
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(work, System.Collections.Concurrent.EnumerablePartitionerOptions.NoBuffering), new() { CancellationToken = cancel, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount * 2, 4, 16) }, unit =>
        {
            var batch = new List<(string, long, long)>();
            var links = new List<string>();
            try
            {
                var files = new FileSystemEnumerable<(string Path, long Size, long Time, bool IsLink)>(unit.Folder, (ref e) => (e.ToFullPath(), e.Length, e.LastWriteTimeUtc.UtcTicks, (e.Attributes & FileAttributes.ReparsePoint) != 0),
                    new() { IgnoreInaccessible = true, RecurseSubdirectories = unit.Deep, AttributesToSkip = 0, BufferSize = 1 << 16 })
                {
                    ShouldIncludePredicate = (ref e) => !e.IsDirectory || (e.Attributes & FileAttributes.ReparsePoint) != 0,
                    // The other folders of the scope are read on their own.
                    ShouldRecursePredicate = (ref e) => (e.Attributes & FileAttributes.ReparsePoint) == 0 && !skipped.Contains(e.ToFullPath())
                };
                foreach (var file in files) { if (file.IsLink) links.Add(file.Path); else batch.Add((file.Path, file.Size, file.Time)); if (batch.Count % 2048 == 0) cancel.ThrowIfCancellationRequested(); }
            }
            catch (DirectoryNotFoundException) { } // Deleted meanwhile.
            foreach (var link in links.Where(l => !skipped.Contains(l))) if (ReadLink(link) is { } found) lock (Links) Links[link] = found;
            lock (Files) { foreach (var (path, size, time) in batch) Files[path] = (size, time); if (batch.Count > 500) progress?.Report(new($"{Files.Count:N0} files", expected > 0 ? Math.Min(1, (double)Files.Count / expected) : null)); }
        });
    }

    /// <summary>Null for what Windows only marks in the same way, such as files that are kept in the cloud and drives in a folder.</summary>
    internal static (LinkKind, string)? ReadLink(string path)
    {
        const uint junction = 0xA0000003, symbolic = 0xA000000C;
        try
        {
            var handle = FindFirstFile(path, out var data);
            if (handle == -1) return null;
            FindClose(handle);
            if (data.Tag is not (junction or symbolic)) return null;
            var isFolder = (data.Attributes & (uint)FileAttributes.Directory) != 0;
            var target = (isFolder ? new DirectoryInfo(path) : (FileSystemInfo)new FileInfo(path)).LinkTarget;
            if (string.IsNullOrEmpty(target) || target.StartsWith(@"\\?\Volume", StringComparison.OrdinalIgnoreCase)) return null;
            return (data.Tag == junction ? LinkKind.Junction : isFolder ? LinkKind.FolderLink : LinkKind.FileLink, target.Length > 3 ? target.TrimEnd('\\') : target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    private struct FindData
    {
        public uint Attributes; public long Created, Accessed, Written; public uint SizeHigh, SizeLow, Tag, Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string ShortName;
    }
    [DllImport("kernel32", EntryPoint = "FindFirstFileW", CharSet = CharSet.Unicode)] private static extern nint FindFirstFile(string path, out FindData data);
    [DllImport("kernel32")] private static extern bool FindClose(nint handle);

    private void ReadRegistry(CaptureScope scope, CancellationToken cancel)
    {
        Parallel.ForEach(scope.Keys, new ParallelOptions { CancellationToken = cancel }, name => { using var key = OpenKey(name); if (key is not null) Read(key, name, 0); });

        void Read(RegistryKey key, string path, int depth)
        {
            cancel.ThrowIfCancellationRequested();
            Value[] values = scope.IncludesValues(path) ? [.. key.GetValueNames().Select(n => new Value(n, HashOf(key, n)))] : [];
            lock (Keys) Keys[path] = values;
            var children = key.GetSubKeyNames();
            if (depth < 2 && children.Length > 1) Parallel.ForEach(children, new ParallelOptions { CancellationToken = cancel }, ReadChild); else foreach (var child in children) ReadChild(child);
            void ReadChild(string child)
            {
                var childPath = path + "\\" + child;
                if (!scope.IncludesKey(childPath)) return;
                try { using var opened = key.OpenSubKey(child); if (opened is not null) Read(opened, childPath, depth + 1); }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { } // Some keys are for the system only, and some go away meanwhile.
            }
        }
    }

    /// <summary>Opens a key written with its short root, such as HKLM\SOFTWARE\Contoso.</summary>
    internal static RegistryKey? OpenKey(string path)
    {
        var parts = path.Split('\\', 2);
        using var root = RegistryKey.OpenBaseKey(parts[0] == "HKCU" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, RegistryView.Registry64);
        try { return root.OpenSubKey(parts[1]); } catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { return null; }
    }

    private static ulong HashOf(RegistryKey key, string name)
    {
        try
        {
            var bytes = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) switch
            {
                byte[] b => b, string s => Encoding.Unicode.GetBytes(s), string[] many => Encoding.Unicode.GetBytes(string.Join('\0', many)), int i => BitConverter.GetBytes(i), long l => BitConverter.GetBytes(l), _ => []
            };
            var hash = 14695981039346656037UL ^ (ulong)bytes.Length;
            foreach (var b in bytes) hash = (hash ^ b) * 1099511628211UL;
            return hash;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return 0; }
    }

    // ---- Kept on disk, so a setup that restarts Windows can be captured too ----

    private const int Format = 2;

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var writer = new BinaryWriter(File.Create(path + ".tmp"), Encoding.UTF8))
        {
            writer.Write(Format); writer.Write(Taken.ToBinary());
            writer.Write(Files.Count);
            foreach (var (name, (size, time)) in Files) { writer.Write(name); writer.Write(size); writer.Write(time); }
            writer.Write(Links.Count);
            foreach (var (name, (kind, target)) in Links) { writer.Write(name); writer.Write((int)kind); writer.Write(target); }
            writer.Write(Keys.Count);
            foreach (var (name, values) in Keys) { writer.Write(name); writer.Write(values.Length); foreach (var v in values) { writer.Write(v.Name); writer.Write(v.Hash); } }
        }
        File.Move(path + ".tmp", path, true);
    }

    public static ComputerSnapshot Load(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path), Encoding.UTF8);
        if (reader.ReadInt32() != Format) throw new InvalidDataException("The snapshot was made by another version of OpenPackager.");
        var snapshot = new ComputerSnapshot { Taken = DateTime.FromBinary(reader.ReadInt64()) };
        for (var n = reader.ReadInt32(); n > 0; n--) snapshot.Files[reader.ReadString()] = (reader.ReadInt64(), reader.ReadInt64());
        for (var n = reader.ReadInt32(); n > 0; n--) snapshot.Links[reader.ReadString()] = ((LinkKind)reader.ReadInt32(), reader.ReadString());
        for (var n = reader.ReadInt32(); n > 0; n--)
        {
            var name = reader.ReadString();
            var values = new Value[reader.ReadInt32()];
            for (var i = 0; i < values.Length; i++) values[i] = new(reader.ReadString(), reader.ReadUInt64());
            snapshot.Keys[name] = values;
        }
        return snapshot;
    }
}
