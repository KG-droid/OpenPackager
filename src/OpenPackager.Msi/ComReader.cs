using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi.Building;

namespace OpenPackager.Msi;

/// <summary>What a COM library writes to the registry when it is registered.</summary>
/// <param name="Values">Text in them is ready for an MSI, and still names the file on this computer. A <see cref="RegistryItem.KeyAction"/> stands for a key without values.</param>
/// <param name="Notes">Things an MSI cannot write.</param>
public sealed record ComContent(IReadOnlyList<RegistryItem> Values, IReadOnlyList<string> Notes)
{
    /// <summary>The names that programs use, such as Scripting.FileSystemObject, or what the class is called when it has none.</summary>
    public IReadOnlyList<string> Classes =>
    [
        .. Values.Where(v => v.Root == RegistryRoot.ClassesRoot && v.Name.Length == 0 && v.Key.Split('\\') is ["CLSID", _]).Select(v => (Id: v.Key[6..], v.Value))
            .Select(c => (Values.FirstOrDefault(v => v.Name.Length == 0 && v.Key.Equals($"CLSID\\{c.Id}\\ProgID", StringComparison.OrdinalIgnoreCase)) ?? Values.FirstOrDefault(v => v.Name.Length == 0 && v.Key.Equals($"CLSID\\{c.Id}\\VersionIndependentProgID", StringComparison.OrdinalIgnoreCase)))?.Value ?? (c.Value.Length > 0 ? c.Value : c.Id))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
    ];
}

/// <summary>
/// Reads the registration of a COM library without registering it. The library runs in a process of its own whose registry leads to a temporary key, see Native/ComReader.c.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ComReader
{
    private const string Folder = @"Software\OpenPackager\Com";
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(1);
    private static readonly ConcurrentDictionary<(string, long, DateTime, PackageArchitecture), ComContent> Known = new();
    private static readonly ConcurrentDictionary<string, string> Tools = new();

    /// <summary>What Windows asks for the location of. They exist on every computer, so they say nothing about the library.</summary>
    private static readonly HashSet<string> Prepared = new(StringComparer.OrdinalIgnoreCase) { "CLSID", "Interface", "TypeLib", "AppID", "Component Categories", @"Software\Classes\CLSID", @"Software\Microsoft\Windows\CurrentVersion" };

    public static ComContent Read(string path, PackageArchitecture package)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new BuildException($"File not found: {path}");
        return Known.GetOrAdd((info.FullName, info.Length, info.LastWriteTimeUtc, package), static k => Find(k.Item1, k.Item4));
    }

    private static ComContent Find(string path, PackageArchitecture package)
    {
        var file = ComLibraries.Inspect(path);
        var is32Bit = (file.Architecture ?? package) == PackageArchitecture.X86;
        if (file.Kind == ComFileKind.FrameworkAssembly) return ReadAssembly(path, is32Bit);
        if (file.Kind is not (ComFileKind.Library or ComFileKind.TypeLibrary)) throw new BuildException($"What {Path.GetFileName(path)} registers cannot be read.");

        var key = Folder + "\\" + Guid.NewGuid().ToString("N");
        try
        {
            var tool = Tools.GetOrAdd(is32Bit ? "ComReader-x86.exe" : "ComReader-x64.exe", WarningFiles.Extract);
            Run(path, tool, [key, path]);
            using var root = Registry.CurrentUser.OpenSubKey(key) ?? throw new BuildException($"What {Path.GetFileName(path)} registers cannot be read.");
            var (values, notes) = (new List<RegistryItem>(), new List<string>());
            foreach (var (name, hive) in new[] { ("HKCR", RegistryRoot.ClassesRoot), ("HKLM", RegistryRoot.LocalMachine), ("HKCU", RegistryRoot.CurrentUser) })
                using (var part = root.OpenSubKey(name)) if (part is not null) Collect(part, hive, "", values, notes);
            if (values.Count == 0) throw new BuildException($"{Path.GetFileName(path)} has nothing to register.");
            return new(values, notes);
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(key, false); }
    }

    private static void Collect(RegistryKey key, RegistryRoot root, string path, List<RegistryItem> values, List<string> notes)
    {
        var count = values.Count;
        foreach (var name in key.GetValueNames())
        {
            var data = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            var item = new RegistryItem { Root = root, Key = path, Name = name };
            switch (key.GetValueKind(name))
            {
                case RegistryValueKind.String: item.Value = MsiText.Escape((string)data!); break;
                case RegistryValueKind.ExpandString: (item.Type, item.Value) = (RegistryValueType.ExpandString, MsiText.Escape((string)data!)); break;
                case RegistryValueKind.MultiString: (item.Type, item.Value) = (RegistryValueType.MultiString, MsiText.Escape(string.Join('\n', (string[])data!))); break;
                case RegistryValueKind.DWord: (item.Type, item.Value) = (RegistryValueType.DWord, unchecked((uint)(int)data!).ToString()); break;
                case RegistryValueKind.Binary: (item.Type, item.Value) = (RegistryValueType.Binary, Convert.ToHexString((byte[])data!)); break;
                default: notes.Add($"An MSI cannot write the value {name} in {path}."); continue;
            }
            // An empty default value is the same as none.
            if (name.Length > 0 || item.Value.Length > 0) values.Add(item);
        }
        foreach (var name in key.GetSubKeyNames()) using (var child = key.OpenSubKey(name)!) Collect(child, root, path.Length == 0 ? name : path + "\\" + name, values, notes);
        if (values.Count == count && path.Length > 0 && !Prepared.Contains(path) && key.SubKeyCount == 0) values.Add(new() { Root = root, Key = path, KeyAction = "+" });
    }

    private static ComContent ReadAssembly(string path, bool is32Bit)
    {
        var tool = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Microsoft.NET", is32Bit ? "Framework" : "Framework64", "v4.0.30319", "RegAsm.exe");
        if (!File.Exists(tool)) throw new BuildException($"{Path.GetFileName(path)} is made with .NET Framework, which this computer does not have.");
        var folder = Directory.CreateTempSubdirectory("opkg-");
        try
        {
            var result = Path.Combine(folder.FullName, "com.reg");
            Run(path, tool, [path, "/regfile:" + result, "/codebase", "/nologo"]);
            if (!File.Exists(result)) throw new BuildException($"{Path.GetFileName(path)} has nothing to register. Its classes need the attribute ComVisible.");
            return new(RegFile.Parse(File.ReadAllText(result), out var skipped), skipped);
        }
        finally { try { folder.Delete(true); } catch (IOException) { } }
    }

    private static void Run(string path, string tool, string[] arguments)
    {
        var start = new ProcessStartInfo(tool, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(path)! };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(Longest)) { process.Kill(true); throw new BuildException($"{Path.GetFileName(path)} did not finish telling what it registers. Let it register itself instead."); }
        if (process.ExitCode == 0) return;
        var text = (output.Result.Trim() + " " + errors.Result.Trim()).Trim();
        var code = process.ExitCode;
        // A crash has the code of an exception, such as 0xC0000005.
        var reason = (uint)code >= 0xC0000000 || text.Length == 0 ? "It stopped working while it was being read." : text;
        var detail = (uint)code >= 0xC0000000 || text.Length == 0 || tool.EndsWith("RegAsm.exe", StringComparison.OrdinalIgnoreCase) ? "" : $" ({new Win32Exception(code).Message})";
        throw new BuildException($"What {Path.GetFileName(path)} registers cannot be read. {reason}{detail} You can let it register itself instead.");
    }
}

/// <summary>Turns what a library wrote on this computer into what it has to be on another one.</summary>
internal static partial class ComRows
{
    private static readonly string[] SplitClasses = ["CLSID", "Interface", "Media Type", "DirectShow", "MediaFoundation"];

    /// <param name="fileId">The library in the package.</param>
    /// <param name="is32BitIn64Bit">A 32-bit library in a 64-bit package, whose rows would otherwise go where only 64-bit programs look.</param>
    public static IEnumerable<RegistryItem> Place(ComContent content, string path, string fileId, string directoryId, bool perUser, bool is32BitIn64Bit)
    {
        (string From, string To)[] names = [.. Names(path).SelectMany(p => new[] { (p.File, $"[#{fileId}]"), (p.File.Replace('\\', '/'), $"[#{fileId}]"), (p.Folder + "\\", $"[{directoryId}]"), (p.Folder, $"[{directoryId}]") }).Select(n => (MsiText.Escape(n.Item1), n.Item2)).Distinct().OrderByDescending(n => n.Item1.Length)];
        foreach (var value in content.Values)
        {
            var (root, key) = (value.Root, value.Key);
            const string classes = @"Software\Classes\";
            var isClass = root == RegistryRoot.ClassesRoot;
            if (!isClass && root != RegistryRoot.Users && key.StartsWith(classes, StringComparison.OrdinalIgnoreCase)) (isClass, key) = (true, key[classes.Length..]);
            if (isClass)
            {
                (root, var first) = (perUser ? RegistryRoot.CurrentUser : RegistryRoot.LocalMachine, key.Split('\\')[0]);
                key = classes + (is32BitIn64Bit && SplitClasses.Contains(first, StringComparer.OrdinalIgnoreCase) ? "WOW6432Node\\" : "") + key;
            }
            else if (is32BitIn64Bit && root == RegistryRoot.LocalMachine && key.StartsWith(@"Software\", StringComparison.OrdinalIgnoreCase)) key = @"Software\WOW6432Node\" + key[9..];
            var text = value.Value;
            if (value.Type is RegistryValueType.String or RegistryValueType.ExpandString or RegistryValueType.MultiString)
                foreach (var (from, to) in names) text = text.Replace(from, to, StringComparison.OrdinalIgnoreCase);
            // A key below the library's own class goes with everything in it. One that others may use too stays when it is not empty.
            var action = value.KeyAction is null ? null : key.Contains("\\{") && !key.Contains("Component Categories", StringComparison.OrdinalIgnoreCase) ? "*" : value.KeyAction;
            yield return new() { Root = root, Key = key, Name = value.Name, Type = value.Type, Value = text, KeyAction = action };
        }
    }

    /// <summary>The path as it was given, and in the short form that older libraries write.</summary>
    private static IEnumerable<(string File, string Folder)> Names(string path)
    {
        yield return (path, Path.GetDirectoryName(path)!);
        var buffer = new char[1024];
        var length = GetShortPathName(path, buffer, buffer.Length);
        if (length <= 0 || length >= buffer.Length) yield break;
        var shorter = new string(buffer, 0, length);
        if (!shorter.Equals(path, StringComparison.OrdinalIgnoreCase)) yield return (shorter, Path.GetDirectoryName(shorter)!);
    }

    [LibraryImport("kernel32", EntryPoint = "GetShortPathNameW", StringMarshalling = StringMarshalling.Utf16)] private static partial int GetShortPathName(string path, [Out] char[] buffer, int size);
}
