using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Msi;

/// <summary>Puts an MSI and what it needs into one setup .exe. The program itself is Native/Setup.c.</summary>
[SupportedOSPlatform("windows")]
public static partial class SetupBuilder
{
    private const char Separator = '\x1f';

    /// <summary>What the setup program says, in the order its source lists. {0} and {1} are filled in and | starts a new line.</summary>
    public static readonly IReadOnlyList<string> Texts =
    [
        "{0} Setup", "Before {0}, setup installs what it needs:", "Install", "Cancel", "Close", "Downloading {0}", "Installing {0}", "{0} is installed.", "{0} is installed. Restart Windows to finish.",
        "{0} could not be installed. Code {1}.", "{0} could not be downloaded. Check the internet connection, then try again.||{1}", "The download of {0} is not the expected file, so setup did not run it.", "This setup file is damaged. Download or copy it again.",
        "{0} is for computers with another type of processor ({1}).", "Removing {0}", "{0} was removed.", "Setup was cancelled."
    ];

    /// <param name="project">A resolved project.</param>
    public static void Build(PackageProject project, string msiPath, string output)
    {
        using (var template = typeof(SetupBuilder).Assembly.GetManifestResourceStream("Setup.exe")!)
        using (var file = File.Create(output)) template.CopyTo(file);
        using (var database = MsiDatabase.Open(msiPath))
        {
            var properties = database.ReadTable("Property").ToDictionary(r => r.Text("Property"), r => r.Text("Value"));
            var perUser = project.Msi.Scope == InstallScope.PerUser;
            WriteResources(output, project, perUser);

            var files = new List<(string Name, string Path)> { ("package.msi", msiPath) };
            var text = new StringBuilder();
            foreach (var (i, p) in project.Prerequisites.Index())
            {
                var included = $"prerequisite-{i}{Path.GetExtension(p.SourcePath).ToLowerInvariant()}";
                if (p.Source == PrerequisiteSource.Include) files.Add((included, p.SourcePath));
                Line("P", p.Name, p.Check switch { PrerequisiteCheck.VersionFolder => "V", PrerequisiteCheck.File => "F", _ => "R" }, p.Root == RegistryRoot.CurrentUser ? "HKCU" : "HKLM", p.Location.Trim('\\'), p.ValueName, p.MinVersion,
                    p.Source == PrerequisiteSource.Include ? "I" : "D", p.Source == PrerequisiteSource.Include ? included : p.Url, p.Sha256, p.Signer, p.Arguments, p.SuccessCodes);
            }
            Line("N", project.Msi.Language.ToString());
            foreach (var (i, t) in Texts.Index())
            {
                Line("T", i.ToString(), SetupTexts.Get(project, project.Msi.Language, t));
                foreach (var language in project.SetupLanguages) Line("L", i.ToString(), language.Code.ToString(), SetupTexts.Get(project, language.Code, t));
            }
            Line("M", "package.msi", project.Product.Name, project.Msi.Ui == InstallerUi.Wizard ? "1" : "0", properties["ProductCode"], perUser ? "1" : "0", project.Product.Architecture.ToString(), "", "");
            void Line(params string[] fields) => text.Append(string.Join(Separator, fields.Select(f => f.Replace('\n', ' ').Replace(Separator, ' ')))).Append('\n');

            using var exe = new FileStream(output, FileMode.Open, FileAccess.ReadWrite);
            var program = new byte[exe.Length];
            exe.ReadExactly(program);
            var marker = program.AsSpan().IndexOf("OPENPACKAGERDATA"u8);
            exe.Position = marker + 16;
            exe.Write(BitConverter.GetBytes(program.LongLength));
            exe.Position = program.LongLength;
            using var writer = new BinaryWriter(exe);
            var instructions = Encoding.Unicode.GetBytes(text.ToString());
            writer.Write(instructions.Length);
            writer.Write(instructions);
            writer.Write(files.Count);
            foreach (var (name, path) in files)
            {
                writer.Write((ushort)name.Length);
                writer.Write(Encoding.Unicode.GetBytes(name));
                using var source = File.OpenRead(path);
                writer.Write(source.Length);
                writer.Flush();
                source.CopyTo(exe);
            }
        }
    }

    // ---- Icon, version information and manifest ----

    private const int RtIcon = 3, RtGroupIcon = 14, RtVersion = 16, RtManifest = 24;

    private static void WriteResources(string path, PackageProject project, bool perUser)
    {
        var update = BeginUpdateResource(path, false);
        if (update == 0) throw new Win32Exception();
        var ok = true;
        void Set(int type, int name, int language, byte[] data) => ok = ok && UpdateResource(update, type, name, (ushort)language, data, data.Length);

        using (var reader = new StreamReader(typeof(SetupBuilder).Assembly.GetManifestResourceStream("Setup.manifest")!))
        {
            var manifest = reader.ReadToEnd();
            // The template's own manifest came from windres, in US English.
            Set(RtManifest, 1, 1033, Encoding.UTF8.GetBytes(perUser ? manifest.Replace("requireAdministrator", "asInvoker") : manifest));
        }
        Set(RtVersion, 1, 1033, VersionResource(project));
        if (Path.GetExtension(project.Product.IconPath).Equals(".ico", StringComparison.OrdinalIgnoreCase) && File.Exists(project.Product.IconPath)) AddIcon(File.ReadAllBytes(project.Product.IconPath));
        if (!EndUpdateResource(update, !ok) || !ok) throw new Win32Exception();

        void AddIcon(byte[] icon)
        {
            // The group is the header of an .ico file with resource numbers in place of offsets.
            var count = BitConverter.ToUInt16(icon, 4);
            using var group = new MemoryStream();
            group.Write(icon.AsSpan(0, 6));
            for (var i = 0; i < count; i++)
            {
                var entry = icon.AsSpan(6 + i * 16, 16);
                group.Write(entry[..12]);
                group.Write(BitConverter.GetBytes((ushort)(i + 1)));
                Set(RtIcon, i + 1, 1033, icon.AsSpan(BitConverter.ToInt32(entry[12..]), BitConverter.ToInt32(entry[8..])).ToArray());
            }
            Set(RtGroupIcon, 1, 1033, group.ToArray());
        }
    }

    private static byte[] VersionResource(PackageProject project)
    {
        var numbers = project.Product.Version.Split('.').Select(p => ushort.TryParse(p, out var n) ? n : (ushort)0).Concat(new ushort[4]).Take(4).ToArray();
        var @fixed = new uint[] { 0xFEEF04BD, 0x10000, (uint)numbers[0] << 16 | numbers[1], (uint)numbers[2] << 16 | numbers[3], (uint)numbers[0] << 16 | numbers[1], (uint)numbers[2] << 16 | numbers[3], 0x3F, 0, 0x40004, 1, 0, 0, 0 };
        byte[] Text(string key, string value) => Block(key, 1, Encoding.Unicode.GetBytes(value + "\0"), value.Length + 1);
        var strings = Block("StringFileInfo", 1, [], 0, Block("040904b0", 1, [], 0,
            Text("CompanyName", project.Product.Manufacturer), Text("FileDescription", $"{project.Product.Name} Setup"), Text("FileVersion", project.Product.Version), Text("ProductName", project.Product.Name), Text("ProductVersion", project.Product.Version)));
        return Block("VS_VERSION_INFO", 0, MemoryMarshal.AsBytes(@fixed.AsSpan()).ToArray(), 52, strings, Block("VarFileInfo", 1, [], 0, Block("Translation", 0, [0x09, 0x04, 0xB0, 0x04], 4)));

        // Length, value length, type, name, value, children; everything starts on a multiple of four.
        static byte[] Block(string key, ushort type, byte[] value, int valueLength, params byte[][] children)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write((ushort)0); writer.Write((ushort)valueLength); writer.Write(type);
            writer.Write(Encoding.Unicode.GetBytes(key + "\0"));
            Align(); writer.Write(value);
            foreach (var child in children) { Align(); writer.Write(child); }
            var bytes = stream.ToArray();
            BitConverter.TryWriteBytes(bytes, (ushort)bytes.Length);
            return bytes;
            void Align() { while (stream.Length % 4 != 0) writer.Write((byte)0); }
        }
    }

    [LibraryImport("kernel32", EntryPoint = "BeginUpdateResourceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] private static partial nint BeginUpdateResource(string path, [MarshalAs(UnmanagedType.Bool)] bool deleteExisting);
    [LibraryImport("kernel32", EntryPoint = "UpdateResourceW", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool UpdateResource(nint update, nint type, nint name, ushort language, byte[] data, int size);
    [LibraryImport("kernel32", EntryPoint = "EndUpdateResourceW", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool EndUpdateResource(nint update, [MarshalAs(UnmanagedType.Bool)] bool discard);
}
