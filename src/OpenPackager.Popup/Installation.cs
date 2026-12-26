using System.Runtime.InteropServices;
using System.Text;

namespace OpenPackager.Popup;

/// <summary>The installation that is waiting for the decision, as told by the library inside the MSI.</summary>
public sealed class Installation(IReadOnlyDictionary<string, string> values)
{
    /// <summary>Set by us when a delayed installation starts again.</summary>
    public const string ResumeProperty = "OPENPACKAGERRESUME";

    // Set by Windows Installer itself, or meaningless the next time.
    private static readonly HashSet<string> NotFromTheCommandLine =
    [
        "ACTION", "CLIENTPROCESSID", "CLIENTUILEVEL", "CURRENTDIRECTORY", "DATABASE", "EXECUTEACTION", "EXECUTEMODE", "LOGACTION", "MSICLIENTPROCESSID", "MSICLIENTUSESEMBEDDEDUI", "MSICLIENTUSESEXTERNALUI",
        "MSIRESTARTMANAGERSESSIONKEY", "MSISYSTEMREBOOTPENDING", "ORIGINALDATABASE", "PACKAGECODE", "PRESELECTED", "PRIMARYFOLDER", "PRODUCTCODE", "PRODUCTLANGUAGE", "PRODUCTTOBEREGISTERED", "REBOOT", "RESUME", "ROOTDRIVE",
        "SECONDSEQUENCE", "SHELLADVTSUPPORT", "SOURCEDIR", "SOURCELIST", "TRANSFORMS", "UILEVEL", "UPGRADINGPRODUCTCODE", "USERNAME", "COMPANYNAME", ResumeProperty
    ];

    public string this[string name] => values.GetValueOrDefault(name) ?? "";
    public string ProductName => this["ProductName"];
    public string ProductVersion => this["ProductVersion"];
    public string ProductCode => this["ProductCode"];
    public string Package => this["OriginalDatabase"];
    /// <summary>Every version of a product shares this, so that a newer one replaces what an older one left waiting.</summary>
    public string Key => this["UpgradeCode"].Length > 0 ? this["UpgradeCode"] : ProductCode;

    /// <summary>Reads name and value pairs, each ended by a zero.</summary>
    public static Installation Read(Stream input)
    {
        using var reader = new StreamReader(input, new UnicodeEncoding(false, false));
        var parts = reader.ReadToEnd().Split('\0');
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i + 1 < parts.Length; i += 2) values[parts[i]] = parts[i + 1];
        return new(values);
    }

    /// <summary>The properties that were given on the command line: public ones that differ from what the package itself says.</summary>
    public Dictionary<string, string> CommandLine(IReadOnlyDictionary<string, string> authored, IReadOnlySet<string> computed) => values
        .Where(v => IsPublic(v.Key) && !NotFromTheCommandLine.Contains(v.Key) && !computed.Contains(v.Key) && authored.GetValueOrDefault(v.Key, "") != v.Value)
        .ToDictionary(StringComparer.Ordinal);

    private static bool IsPublic(string name) => name.Length > 0 && !name.Any(c => c is >= 'a' and <= 'z');

    /// <summary>Quotes a value the way msiexec reads it.</summary>
    public static string Argument(string name, string value) => $"{name}=\"{value.Replace("\"", "\"\"")}\"";
}

/// <summary>Reads what is needed to copy a package and start it again.</summary>
public sealed partial class PackageFile : IDisposable
{
    private readonly uint database;

    public PackageFile(string path)
    {
        // 0 opens for reading only.
        if (MsiOpenDatabase(path, 0, out database) is not 0 and var error) throw new IOException($"The package could not be opened (error {error}).");
    }

    public Dictionary<string, string> Properties => Rows("SELECT `Property`, `Value` FROM `Property`", 2).ToDictionary(r => r[0], r => r[1], StringComparer.Ordinal);

    /// <summary>Properties that the package fills in while it runs.</summary>
    public HashSet<string> Computed =>
    [
        .. Rows("SELECT `ActionProperty` FROM `Upgrade`", 1).Concat(Rows("SELECT `Property` FROM `AppSearch`", 1)).Concat(Rows("SELECT `Source` FROM `CustomAction`", 1)).Concat(Rows("SELECT `Directory` FROM `Directory`", 1)).Select(r => r[0])
    ];

    /// <summary>The files beside the package that it needs, or null when that can be any file.</summary>
    public IReadOnlyList<string>? FilesBeside()
    {
        // The word count in the summary says whether files are compressed. A row in File can say otherwise.
        const int compressed = 2, notCompressed = 0x2000;
        if ((WordCount() & compressed) == 0 && Rows("SELECT `File` FROM `File`", 1).Any()) return null;
        if (Rows("SELECT `Attributes` FROM `File`", 1).Any(r => int.TryParse(r[0], out var a) && (a & notCompressed) != 0)) return null;
        return [.. Rows("SELECT `Cabinet` FROM `Media`", 1).Select(r => r[0]).Where(c => c.Length > 0 && c[0] != '#')];
    }

    private int WordCount()
    {
        if (MsiGetSummaryInformation(database, null, 0, out var summary) != 0) return 2;
        try { return MsiSummaryInfoGetProperty(summary, 15, out _, out var value, 0, 0, 0) == 0 ? value : 2; }
        finally { _ = MsiCloseHandle(summary); }
    }

    private List<string[]> Rows(string query, int columns)
    {
        List<string[]> rows = [];
        // Not every package has every table.
        if (MsiDatabaseOpenView(database, query, out var view) != 0) return rows;
        try
        {
            if (MsiViewExecute(view, 0) != 0) return rows;
            while (MsiViewFetch(view, out var record) == 0)
            {
                rows.Add([.. Enumerable.Range(1, columns).Select(i => Text(record, (uint)i))]);
                _ = MsiCloseHandle(record);
            }
        }
        finally { _ = MsiCloseHandle(view); }
        return rows;
    }

    private static string Text(uint record, uint field)
    {
        var length = 0;
        _ = MsiRecordGetString(record, field, [], ref length);
        var buffer = new char[++length];
        return MsiRecordGetString(record, field, buffer, ref length) == 0 ? new(buffer, 0, length) : "";
    }

    public void Dispose() => _ = MsiCloseHandle(database);

    [LibraryImport("msi.dll", EntryPoint = "MsiOpenDatabaseW", StringMarshalling = StringMarshalling.Utf16)] private static partial int MsiOpenDatabase(string path, nint mode, out uint database);
    [LibraryImport("msi.dll", EntryPoint = "MsiDatabaseOpenViewW", StringMarshalling = StringMarshalling.Utf16)] private static partial int MsiDatabaseOpenView(uint database, string query, out uint view);
    [LibraryImport("msi.dll")] private static partial int MsiViewExecute(uint view, uint record);
    [LibraryImport("msi.dll")] private static partial int MsiViewFetch(uint view, out uint record);
    [LibraryImport("msi.dll", EntryPoint = "MsiRecordGetStringW", StringMarshalling = StringMarshalling.Utf16)] private static partial int MsiRecordGetString(uint record, uint field, [Out] char[] buffer, ref int length);
    [LibraryImport("msi.dll", EntryPoint = "MsiGetSummaryInformationW", StringMarshalling = StringMarshalling.Utf16)] private static partial int MsiGetSummaryInformation(uint database, string? path, uint updates, out uint summary);
    [LibraryImport("msi.dll", EntryPoint = "MsiSummaryInfoGetPropertyW")] private static partial int MsiSummaryInfoGetProperty(uint summary, uint property, out uint type, out int value, nint time, nint text, nint length);
    [LibraryImport("msi.dll")] private static partial int MsiCloseHandle(uint handle);
}
