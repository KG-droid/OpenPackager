namespace OpenPackager.Msi;

/// <summary>Definitions of the standard MSI tables, including which columns refer to other tables.</summary>
public static class MsiSchema
{
    public static IReadOnlyDictionary<string, IReadOnlyList<MsiColumn>> Tables { get; } = Load();

    private static Dictionary<string, IReadOnlyList<MsiColumn>> Load()
    {
        using var reader = new StreamReader(typeof(MsiSchema).Assembly.GetManifestResourceStream("schema.txt")!);
        var tables = new Dictionary<string, IReadOnlyList<MsiColumn>>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var colon = line.IndexOf(':');
            tables[line[..colon]] = [.. line[(colon + 1)..].Split(',', StringSplitOptions.TrimEntries).Select(ParseColumn)];
        }
        return tables;
    }

    /// <summary>Reads a column such as "*Verb=s32", where the star marks a key.</summary>
    internal static MsiColumn ParseColumn(string text) { var parts = text.TrimStart('*').Split('='); return new(parts[0], parts[1], text[0] == '*'); }

    /// <summary>
    /// The table a column refers to, or null. MSI's convention is that foreign keys are named after the target table
    /// followed by an underscore, for example Component_ or Directory_Parent.
    /// </summary>
    public static string? GetReferencedTable(string table, string column)
    {
        if (column is "KeyPath" or "ProgId_Default" or "Signature_") return null;
        if (table == "Shortcut" && column == "WkDir") return "Directory";
        var underscore = column.IndexOf('_');
        if (underscore <= 0) return null;
        var target = column[..underscore];
        return Tables.ContainsKey(target) ? target : null;
    }

    /// <summary>Rows for the _Validation table that describe the given table.</summary>
    internal static IEnumerable<object?[]> ValidationRows(string table)
    {
        foreach (var c in Tables[table])
        {
            var reference = GetReferencedTable(table, c.Name);
            var category = c.Kind switch
            {
                MsiColumnKind.Stream => "Binary",
                MsiColumnKind.Integer => null,
                _ => c.Name switch
                {
                    "Condition" => "Condition",
                    "ComponentId" or "UpgradeCode" or "CLSID" or "LibID" or "AppId" => "Guid",
                    "DefaultDir" => "DefaultDir",
                    "FileName" when table is "File" or "RemoveFile" => table == "File" ? "Filename" : "WildCardFilename",
                    "Version" or "VersionMin" or "VersionMax" => "Version",
                    "Language" or "Languages" => "Language",
                    "Cabinet" => "Cabinet",
                    "Key" when table is "Registry" => "RegPath",
                    "Target" when table == "Shortcut" => "Shortcut",
                    "Source" when table == "CustomAction" => "CustomSource",
                    _ when reference is not null || (c.IsKey && c.Size == 72) => "Identifier",
                    _ when c.Definition is "S255" or "L255" or "L0" or "S0" or "l0" => "Formatted",
                    _ => "Text"
                }
            };
            var (min, max) = c.Kind != MsiColumnKind.Integer ? ((int?)null, (int?)null) : c.Size == 4 ? (-2147483647, 2147483647) : (-32767, 32767);
            yield return [table, c.Name, c.Nullable ? "Y" : "N", min, max, reference, reference is null ? null : reference == "Control" ? 2 : 1, category, null, null];
        }
    }
}
