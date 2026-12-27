using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Core.Capture;

/// <summary>Turns captured changes into a project with its own copy of the files.</summary>
[SupportedOSPlatform("windows")]
public static class CaptureProject
{
    internal sealed record Root(string Path, string Id);

    /// <summary>Folders with a name in Windows Installer, the most specific first.</summary>
    private static readonly IReadOnlyList<Root> Roots = FindRoots();
    private static IReadOnlyList<Root> FindRoots()
    {
        static string Folder(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var windows = Folder(Environment.SpecialFolder.Windows);
        (string Path, string Id)[] all =
        [
            (Environment.GetEnvironmentVariable("ProgramW6432") ?? Folder(Environment.SpecialFolder.ProgramFiles), "ProgramFiles64Folder"), (Folder(Environment.SpecialFolder.ProgramFilesX86), "ProgramFilesFolder"),
            (Environment.GetEnvironmentVariable("CommonProgramW6432") ?? Folder(Environment.SpecialFolder.CommonProgramFiles), "CommonFiles64Folder"), (Folder(Environment.SpecialFolder.CommonProgramFilesX86), "CommonFilesFolder"),
            (Folder(Environment.SpecialFolder.CommonApplicationData), "CommonAppDataFolder"), (Folder(Environment.SpecialFolder.LocalApplicationData), "LocalAppDataFolder"), (Folder(Environment.SpecialFolder.ApplicationData), "AppDataFolder"),
            (System.IO.Path.Combine(windows, "Fonts"), "FontsFolder"), (System.IO.Path.Combine(windows, "System32"), "System64Folder"), (System.IO.Path.Combine(windows, "SysWOW64"), "SystemFolder"), (windows, "WindowsFolder"),
            (Folder(Environment.SpecialFolder.CommonStartup), "StartupFolder"), (Folder(Environment.SpecialFolder.Startup), "StartupFolder"), (Folder(Environment.SpecialFolder.CommonPrograms), "ProgramMenuFolder"), (Folder(Environment.SpecialFolder.Programs), "ProgramMenuFolder"),
            (Folder(Environment.SpecialFolder.CommonDesktopDirectory), "DesktopFolder"), (Folder(Environment.SpecialFolder.DesktopDirectory), "DesktopFolder")
        ];
        return [.. all.Where(r => r.Path.Length > 3).DistinctBy(r => r.Path.ToUpperInvariant()).OrderByDescending(r => r.Path.Length).Select(r => new Root(r.Path, r.Id))];
    }
    internal static Root? FindRoot(string path) => Roots.FirstOrDefault(r => path.Equals(r.Path, StringComparison.OrdinalIgnoreCase) || path.StartsWith(r.Path + "\\", StringComparison.OrdinalIgnoreCase));

    /// <summary>Creates the project file too, and a list of what to check when there is something.</summary>
    public static string Save(CapturedChanges changes, string folder, List<string> notes, IProgress<BuildProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        notes.AddRange(changes.Notes);
        var project = Create(changes, folder, notes, progress, cancellationToken);
        System.IO.Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, Names.FileSystemSafe(project.Product.Name) + ProjectSerializer.Extension);
        ProjectSerializer.Save(project, path);
        if (notes.Count > 0) File.WriteAllLines(Path.Combine(folder, "Capture notes.txt"), notes);
        return path;
    }

    /// <param name="folder">Where the project's copy of the files goes.</param>
    /// <param name="notes">Gets what needs a look afterwards.</param>
    public static PackageProject Create(CapturedChanges changes, string folder, List<string> notes, IProgress<BuildProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var files = changes.Included(CapturedKind.Files).ToList();
        var values = changes.IncludedValues().ToList();
        var x86Folder = Roots.FirstOrDefault(r => r.Id == "ProgramFilesFolder")?.Path;
        // The program's folder: what it said itself, or the one with the most files.
        var home = changes.Program?.InstallLocation is { Length: > 3 } said && files.Any(f => f.StartsWith(said + "\\", StringComparison.OrdinalIgnoreCase)) ? said : files.Select(f => HomeOf(f)).OfType<string>().GroupBy(f => f, StringComparer.OrdinalIgnoreCase).MaxBy(g => g.Count())?.Key;
        var only32 = home is not null && x86Folder is not null && home.StartsWith(x86Folder + "\\", StringComparison.OrdinalIgnoreCase)
            && !files.Any(f => FindRoot(f)?.Id is "ProgramFiles64Folder" or "CommonFiles64Folder" or "System64Folder") && !values.Any(v => v.Key.StartsWith(@"HKLM\SOFTWARE\", StringComparison.OrdinalIgnoreCase) && !v.Key.StartsWith(@"HKLM\SOFTWARE\WOW6432Node", StringComparison.OrdinalIgnoreCase) && !v.Key.StartsWith(@"HKLM\SOFTWARE\Classes", StringComparison.OrdinalIgnoreCase));

        var name = changes.Program?.Name is { Length: > 0 } n ? n : home is null ? "Captured program" : Path.GetFileName(home);
        // Many programs put their version at the end of their name, where it would be wrong after the next update.
        if (changes.Program?.Version is { Length: > 0 } version && name.EndsWith(version, StringComparison.OrdinalIgnoreCase)) name = System.Text.RegularExpressions.Regex.Replace(name[..^version.Length], @"[\s-]*(version|v)?\s*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Length: > 0 } shorter ? shorter : name;
        var project = PackageProject.CreateNew(name, changes.Program?.Publisher is { Length: > 0 } p ? p : "Unknown");
        project.Msix.PublisherDisplayName = project.Product.Manufacturer;
        project.Product.Architecture = only32 ? PackageArchitecture.X86 : PackageArchitecture.X64;
        project.Product.Version = Simplify(changes.Program?.Version ?? "");
        if (home is not null && FindRoot(home) is { Id: "LocalAppDataFolder" or "AppDataFolder" } && !values.Any(v => v.Key.StartsWith("HKLM", StringComparison.Ordinal))) project.Msi.Scope = InstallScope.PerUser;

        // The install folder keeps the place it had.
        if (home is not null)
        {
            var parent = Directory(Path.GetDirectoryName(home)!);
            var install = project.Directories.First(d => d.Id == PackageProject.InstallDirId);
            (install.ParentId, install.Name) = (parent, Path.GetFileName(home));
        }

        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var taken = new HashSet<string>();
        var unread = new List<string>();
        static long SizeOf(string path) { try { return new FileInfo(path).Length; } catch (IOException) { return 0; } }
        var meter = new WorkProgress(WorkProgress.Part(progress, 0, 0.95), "Copying files", progress is null ? 0 : files.Sum(SizeOf));
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = home is not null && file.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase) ? Path.Combine("App", file[(home.Length + 1)..])
                : FindRoot(file) is { } root ? Path.Combine("Other", WellKnownFolders.Find(root.Id)!.DisplayName, Path.GetRelativePath(root.Path, file)) : Path.Combine("Other", "Drive", file[Path.GetPathRoot(file)!.Length..]);
            var copy = Path.Combine(folder, relative);
            try { System.IO.Directory.CreateDirectory(Path.GetDirectoryName(copy)!); meter.Copy(file, copy, cancellationToken); File.SetAttributes(copy, FileAttributes.Normal); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unread.Add(file); continue; }
            var id = Names.UniqueId(Names.MsiIdentifier($"{Path.GetFileName(file)}_{Names.Hash(relative.ToLowerInvariant())[..8]}"), taken);
            taken.Add(id);
            ids[file] = id;
            project.Files.Add(new() { Id = id, SourcePath = relative, DirectoryId = Directory(Path.GetDirectoryName(file)!), Name = Path.GetFileName(file) });
        }
        if (unread.Count > 0) notes.Add($"{(unread.Count == 1 ? "This file" : $"These {unread.Count} files")} could not be read, so close the program and capture again if it matters: {string.Join(", ", unread.Take(5))}{(unread.Count > 5 ? " and others" : "")}");

        progress?.Report(new("Adding settings", 0.95));
        AddRegistry();
        AddLinks();
        AddServices();
        AddVariables();
        AddShortcuts();
        return project;

        string Directory(string path)
        {
            if (home is not null && path.Equals(home, StringComparison.OrdinalIgnoreCase)) return PackageProject.InstallDirId;
            if (home is not null && path.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase)) return project.GetOrAddDirectory(PackageProject.InstallDirId + "\\" + path[(home.Length + 1)..]).Id;
            return project.GetOrAddDirectory(FindRoot(path) is { } root ? path.Length > root.Path.Length ? root.Id + "\\" + path[(root.Path.Length + 1)..] : root.Id : "WindowsVolume\\" + path[Path.GetPathRoot(path)!.Length..]).Id;
        }

        // Paths follow the install folder when it is chosen during setup.
        string Portable(string text)
        {
            if (home is null || !text.Contains(home, StringComparison.OrdinalIgnoreCase)) return MsiText.Escape(text);
            var result = new StringBuilder();
            for (var at = 0; ;)
            {
                var next = text.IndexOf(home, at, StringComparison.OrdinalIgnoreCase);
                var end = next + home.Length;
                if (next < 0) return result.Append(MsiText.Escape(text[at..])).ToString();
                // C:\Program Files\App2 is another folder. A property for a folder ends in a backslash already.
                var whole = end == text.Length || text[end] is '\\' or '"' or ';' or ',';
                result.Append(MsiText.Escape(text[at..next])).Append(whole ? "[INSTALLDIR]" : MsiText.Escape(text[next..end]));
                at = whole && end < text.Length && text[end] == '\\' ? end + 1 : end;
            }
        }

        void AddLinks()
        {
            foreach (var (path, kind, target) in changes.IncludedLinks())
                project.Links.Add(new() { Id = $"Link{project.Links.Count + 1}", Kind = kind, DirectoryId = Directory(Path.GetDirectoryName(path)!), Name = Path.GetFileName(path), Target = PortablePath(target) });
        }

        // A link can lead into any of the folders that have another path on another computer.
        string PortablePath(string path) => Portable(path) is var text && text.StartsWith("[INSTALLDIR]", StringComparison.Ordinal) ? text
            : FindRoot(path) is { } root ? $"[{root.Id}]" + MsiText.Escape(path[root.Path.Length..].TrimStart('\\')) : text;

        void AddRegistry()
        {
            var classes = 0;
            foreach (var (path, valueName) in values)
            {
                using var key = ComputerSnapshot.OpenKey(path);
                if (key is null) continue;
                var parts = path.Split('\\', 2);
                var target = parts[1];
                // A 32-bit package is sent to this key by Windows.
                if (only32 && target.StartsWith(@"SOFTWARE\WOW6432Node\", StringComparison.OrdinalIgnoreCase)) target = @"SOFTWARE\" + target[21..];
                if (only32 && target.StartsWith(@"SOFTWARE\Classes\WOW6432Node\", StringComparison.OrdinalIgnoreCase)) target = @"SOFTWARE\Classes\" + target[29..];
                if (target.StartsWith(@"SOFTWARE\Classes\", StringComparison.OrdinalIgnoreCase)) classes++;
                var item = new RegistryItem { Id = $"Reg{project.Registry.Count + 1}", Root = parts[0] == "HKCU" ? RegistryRoot.CurrentUser : RegistryRoot.LocalMachine, Key = target, Name = valueName };
                var value = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                switch (value)
                {
                    case null: item.KeyAction = "+"; item.Name = ""; break;
                    case int number: item.Type = RegistryValueType.DWord; item.Value = ((uint)number).ToString(); break;
                    case byte[] bytes when key.GetValueKind(valueName) == RegistryValueKind.Binary: item.Type = RegistryValueType.Binary; item.Value = Convert.ToHexString(bytes); break;
                    case string[] many: item.Type = RegistryValueType.MultiString; item.Value = string.Join('\n', many.Select(Portable)); break;
                    case string text: item.Type = key.GetValueKind(valueName) == RegistryValueKind.ExpandString ? RegistryValueType.ExpandString : RegistryValueType.String; item.Value = Portable(text); break;
                    default: notes.Add($"An MSI cannot write this registry value, which has the type {key.GetValueKind(valueName)}: {path}\\{valueName}"); continue;
                }
                project.Registry.Add(item);
            }
            if (classes > 0) notes.Add("File types and links were captured as registry values. That is enough for an MSI. For an MSIX, add them on the File types and links page.");
        }

        void AddServices()
        {
            foreach (var service in changes.Included(CapturedKind.Services))
            {
                using var key = ComputerSnapshot.OpenKey($@"HKLM\SYSTEM\CurrentControlSet\Services\{service}");
                if (key is null) continue;
                var command = key.GetValue("ImagePath") as string ?? "";
                if (key.GetValue("Type") is not int type || (type & 0x30) == 0) { notes.Add($"{service} is a driver. Add it on the Drivers page with its .inf file."); continue; }
                if (CapturedChanges.ProgramOf(command) is not { } exe || !ids.TryGetValue(exe, out var file)) { notes.Add($"The service {service} runs a program that is not in the capture: {command}"); continue; }
                var account = key.GetValue("ObjectName") as string ?? "LocalSystem";
                var kind = account.ToUpperInvariant() switch { "LOCALSYSTEM" => ServiceAccount.LocalSystem, @"NT AUTHORITY\LOCALSERVICE" => ServiceAccount.LocalService, @"NT AUTHORITY\NETWORKSERVICE" => ServiceAccount.NetworkService, _ => ServiceAccount.Custom };
                if (kind == ServiceAccount.Custom) notes.Add($"The service {service} runs as {account}. Enter that account's password on the Services page.");
                var after = command.IndexOf(exe, StringComparison.OrdinalIgnoreCase) is >= 0 and var at ? command[(at + exe.Length)..].TrimStart('"').Trim() : "";
                project.Services.Add(new()
                {
                    Id = Names.UniqueId(Names.MsiIdentifier(service), project.Services.Select(s => s.Id)), Name = service, DisplayName = Text("DisplayName", service), Description = Text("Description", ""), FileId = file, Arguments = Portable(after), Account = kind, UserName = kind == ServiceAccount.Custom ? account : "",
                    Start = key.GetValue("Start") switch { 2 when key.GetValue("DelayedAutostart") is 1 => ServiceStart.AutomaticDelayed, 2 => ServiceStart.Automatic, 4 => ServiceStart.Disabled, _ => ServiceStart.Manual },
                    StartOnInstall = key.GetValue("Start") is 2, Dependencies = string.Join(';', key.GetValue("DependOnService") as string[] ?? []), RestartOnFailure = key.GetValue("FailureActions") is byte[]
                });
                string Text(string value, string otherwise) => key.GetValue(value) is string { Length: > 0 } text && !text.StartsWith('@') ? text : otherwise;
            }
        }

        void AddVariables()
        {
            foreach (var (variable, machine) in changes.IncludedVariables())
            {
                using var key = ComputerSnapshot.OpenKey(machine ? @"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Environment" : @"HKCU\Environment");
                if (key?.GetValue(variable, null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() is not { } value) continue;
                if (!variable.Equals("Path", StringComparison.OrdinalIgnoreCase)) { Add(variable, Portable(value), EnvironmentAction.Set); continue; }
                // Only the program's part of the path, not all of this computer's.
                foreach (var part in value.Split(';').Where(v => home is not null && (v.TrimEnd('\\') + "\\").StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase))) Add(variable, Portable(part.TrimEnd('\\')), EnvironmentAction.Append);
                void Add(string name, string text, EnvironmentAction action) => project.Environment.Add(new() { Id = $"Env{project.Environment.Count + 1}", Name = name, Value = text, Action = action, IsSystem = machine });
            }
        }

        void AddShortcuts()
        {
            foreach (var path in changes.Included(CapturedKind.Shortcuts))
            {
                var shortcutName = Path.GetFileNameWithoutExtension(path);
                string target = "", arguments = "", description = "";
                if (Path.GetExtension(path).Equals(".url", StringComparison.OrdinalIgnoreCase)) { try { target = File.ReadLines(path).FirstOrDefault(l => l.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))?[4..] ?? ""; } catch (IOException) { } }
                else (target, arguments, description) = ShellLink.Read(path);
                if (target.Length == 0) { notes.Add($"The shortcut {shortcutName} could not be read."); continue; }
                if (Path.GetFileName(target).StartsWith("unins", StringComparison.OrdinalIgnoreCase)) continue;
                var item = new ShortcutItem { Id = Names.UniqueId(Names.MsiIdentifier(shortcutName), project.Shortcuts.Select(s => s.Id)), Name = shortcutName, DirectoryId = Directory(Path.GetDirectoryName(path)!), Arguments = Portable(arguments), Description = description };
                if (ids.TryGetValue(target, out var file)) item.TargetFileId = file; else item.CustomTarget = Portable(target);
                // The same one for everyone and for the user would otherwise come twice.
                if (project.Shortcuts.Any(s => s.Name == item.Name && s.DirectoryId == item.DirectoryId)) continue;
                project.Shortcuts.Add(item);
                if (file is not null && FindRoot(path)?.Id == "ProgramMenuFolder" && project.Applications.All(a => a.FileId != file))
                    project.Applications.Add(new() { Id = Names.UniqueId(project.Applications.Count == 0 ? "App" : "App" + (project.Applications.Count + 1), project.Applications.Select(a => a.Id)), DisplayName = shortcutName, FileId = file });
            }
            if (project.Applications.Count == 0 && project.Files.Any(f => f.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))) notes.Add("No Start menu shortcut to a captured program was found. For an MSIX, choose the program on the Applications page.");
        }
    }

    /// <summary>The folder of a program in Program Files or in the place for programs of one user.</summary>
    private static string? HomeOf(string file)
    {
        if (FindRoot(file) is not { Id: "ProgramFiles64Folder" or "ProgramFilesFolder" or "LocalAppDataFolder" } root) return null;
        var parts = file[(root.Path.Length + 1)..].Split('\\');
        var skip = root.Id == "LocalAppDataFolder" && parts[0].Equals("Programs", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
        return parts.Length > skip ? Path.Combine([root.Path, .. parts.Take(skip)]) : null;
    }

    /// <summary>Three numbers that an MSI accepts.</summary>
    private static string Simplify(string version)
    {
        var numbers = System.Text.RegularExpressions.Regex.Matches(version, @"\d+").Take(3).Select(m => int.TryParse(m.Value, out var n) ? n : 0).ToList();
        while (numbers.Count < 3) numbers.Add(0);
        var text = string.Join('.', numbers);
        return version.Length > 0 && Names.IsMsiVersion(text, out _) ? text : "1.0.0";
    }
}

/// <summary>Reads .lnk files.</summary>
[SupportedOSPlatform("windows")]
internal static class ShellLink
{
    public static (string Target, string Arguments, string Description) Read(string path)
    {
        (string, string, string) result = ("", "", "");
        // The shell's objects belong to a thread of this kind.
        var thread = new Thread(() =>
        {
            object? link = null;
            try
            {
                link = Activator.CreateInstance(Type.GetTypeFromCLSID(new("00021401-0000-0000-C000-000000000046"))!);
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)link!).Load(path, 0);
                var (target, arguments, description) = (new StringBuilder(1024), new StringBuilder(4096), new StringBuilder(1024));
                var shell = (IShellLinkW)link;
                shell.GetPath(target, target.Capacity, 0, 0);
                shell.GetArguments(arguments, arguments.Capacity);
                shell.GetDescription(description, description.Capacity);
                // A web page or an app is not a file.
                if (target.Length == 0)
                {
                    shell.GetIDList(out var list);
                    if (list != 0) { if (SHGetNameFromIDList(list, 0x80068000, out var address) == 0) { target.Append(Marshal.PtrToStringUni(address)); Marshal.FreeCoTaskMem(address); } Marshal.FreeCoTaskMem(list); }
                }
                result = (target.ToString(), arguments.ToString(), description.ToString());
            }
            catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidCastException) { }
            finally { if (link is not null) Marshal.FinalReleaseComObject(link); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    [DllImport("shell32.dll")] private static extern int SHGetNameFromIDList(nint list, uint kind, out nint name);

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, nint data, uint flags);
        void GetIDList(out nint list);
        void SetIDList(nint list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder folder, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int size);
    }
}
