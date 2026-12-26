using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Msix;

/// <summary>
/// Reads and writes the registry hives inside an MSIX. Registry.dat holds machine settings under REGISTRY\MACHINE and
/// User.dat holds the current user's settings. Windows opens them as private hives, so no admin rights are needed.
/// </summary>
[SupportedOSPlatform("windows")]
public static partial class MsixRegistry
{
    public const string MachineHive = "Registry.dat", UserHive = "User.dat";

    [LibraryImport("advapi32.dll", EntryPoint = "RegLoadAppKeyW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegLoadAppKey(string file, out nint key, int access, int options, int reserved);

    private static RegistryKey Open(string path)
    {
        var result = RegLoadAppKey(path, out var handle, 0xF003F, 0, 0);
        if (result != 0) throw new BuildException($"Could not open the package's registry file. {new System.ComponentModel.Win32Exception(result).Message}");
        return RegistryKey.FromHandle(new SafeRegistryHandle(handle, true), RegistryView.Default);
    }

    /// <summary>Which hive and key an entry belongs to, or null when MSIX cannot represent it.</summary>
    public static (string Hive, string Key)? Locate(RegistryItem item, bool perUser = false)
    {
        var root = item.Root == RegistryRoot.MachineOrUser ? perUser ? RegistryRoot.CurrentUser : RegistryRoot.LocalMachine : item.Root;
        return root switch
        {
            RegistryRoot.LocalMachine when item.Key.StartsWith("SOFTWARE", StringComparison.OrdinalIgnoreCase) => (MachineHive, @"REGISTRY\MACHINE\" + item.Key),
            RegistryRoot.ClassesRoot => (MachineHive, @"REGISTRY\MACHINE\Software\Classes\" + item.Key),
            RegistryRoot.CurrentUser => (UserHive, item.Key),
            _ => null
        };
    }

    /// <summary>Applies changes to the hives in a folder, creating them when needed. Returns the hive files that exist afterwards.</summary>
    public static void Update(string folder, IEnumerable<RegistryItem> removed, IEnumerable<RegistryItem> written, bool perUser = false)
    {
        var changes = removed.Select(i => (Item: i, Delete: true)).Concat(written.Select(i => (Item: i, Delete: false)))
            .Select(c => (c.Item, c.Delete, Target: Locate(c.Item, perUser))).Where(c => c.Target is not null).GroupBy(c => c.Target!.Value.Hive);
        foreach (var group in changes)
        {
            using var hive = Open(Path.Combine(folder, group.Key));
            foreach (var (item, delete, target) in group)
            {
                if (delete) { using var key = hive.OpenSubKey(target!.Value.Key, true); key?.DeleteValue(item.Name, false); continue; }
                using var created = hive.CreateSubKey(target!.Value.Key, true);
                if (item.KeyAction is not null) continue;
                var text = Expand(item.Value);
                switch (item.Type)
                {
                    case RegistryValueType.DWord: created.SetValue(item.Name, ProjectValidator.TryParseDword(text, out var number) ? unchecked((int)number) : 0, RegistryValueKind.DWord); break;
                    case RegistryValueType.Binary: created.SetValue(item.Name, Convert.FromHexString(text.Replace(" ", "").Replace(",", "").Replace("-", "")), RegistryValueKind.Binary); break;
                    case RegistryValueType.MultiString: created.SetValue(item.Name, text.ReplaceLineEndings("\n").Split('\n'), RegistryValueKind.MultiString); break;
                    case RegistryValueType.ExpandString: created.SetValue(item.Name, text, RegistryValueKind.ExpandString); break;
                    default: created.SetValue(item.Name, text, RegistryValueKind.String); break;
                }
            }
            hive.Flush();
        }
        // Windows leaves transaction logs next to a hive. They must not end up in the package.
        foreach (var log in Directory.EnumerateFiles(folder).Where(f => Path.GetFileName(f) is var n && (n.StartsWith(MachineHive) || n.StartsWith(UserHive)) && n is not (MachineHive or UserHive)).ToList())
            try { File.Delete(log); } catch (IOException) { }
    }

    /// <summary>Package files have no fixed drive path, so the install folder becomes the package root token.</summary>
    private static string Expand(string value) => value.Replace("[INSTALLDIR]", "[{AppVPackageRoot}]\\").Replace(@"[\[]", "[").Replace(@"[\]]", "]").Replace(@"[\{]", "{").Replace(@"[\}]", "}");

    public static List<RegistryItem> Read(string folder)
    {
        var items = new List<RegistryItem>();
        var temp = Directory.CreateTempSubdirectory("openpackager-").FullName;
        try
        {
            foreach (var (file, root, start) in new[] { (MachineHive, RegistryRoot.LocalMachine, @"REGISTRY\MACHINE"), (UserHive, RegistryRoot.CurrentUser, "") })
            {
                if (!File.Exists(Path.Combine(folder, file))) continue;
                File.Copy(Path.Combine(folder, file), Path.Combine(temp, file));
                using var hive = Open(Path.Combine(temp, file));
                using var key = start.Length == 0 ? null : hive.OpenSubKey(start);
                if (start.Length == 0 || key is not null) Collect(key ?? hive, "", root);
            }
        }
        finally { try { Directory.Delete(temp, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
        return items;

        void Collect(RegistryKey key, string path, RegistryRoot root)
        {
            foreach (var name in key.GetValueNames())
            {
                var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                (RegistryValueType Type, string Text)? data = key.GetValueKind(name) switch
                {
                    RegistryValueKind.String => (RegistryValueType.String, (string)value!), RegistryValueKind.ExpandString => (RegistryValueType.ExpandString, (string)value!),
                    RegistryValueKind.DWord => (RegistryValueType.DWord, unchecked((uint)(int)value!).ToString()), RegistryValueKind.MultiString => (RegistryValueType.MultiString, string.Join('\n', (string[])value!)),
                    RegistryValueKind.Binary => (RegistryValueType.Binary, Convert.ToHexString((byte[])value!)), _ => null // Other types stay in the hive but are not listed.
                };
                if (data is { } d) items.Add(new() { Id = "reg_" + Names.Hash($"{root}|{path}|{name}"), IsImported = true, Root = root, Key = path, Name = name, Type = d.Type, Value = d.Text });
            }
            foreach (var name in key.GetSubKeyNames()) { using var child = key.OpenSubKey(name); if (child is not null) Collect(child, path.Length == 0 ? name : path + "\\" + name, root); }
        }
    }
}
