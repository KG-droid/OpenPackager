namespace OpenPackager.Msi.Building;

/// <summary>MSI rows held in memory, keyed by table and primary key. Lets package content be generated and compared without a database.</summary>
public sealed class RowSet
{
    private readonly Dictionary<string, Dictionary<string, object?[]>> tables = new(StringComparer.Ordinal);

    public IEnumerable<string> Tables => tables.Keys;
    public IEnumerable<object?[]> Rows(string table) => tables.TryGetValue(table, out var rows) ? rows.Values : [];
    public int Count(string table) => tables.TryGetValue(table, out var rows) ? rows.Count : 0;

    /// <summary>Adds a row in the column order of <see cref="MsiSchema"/>. Missing trailing values are null.</summary>
    public void Set(string table, params object?[] values)
    {
        var columns = MsiSchema.Tables[table];
        if (values.Length > columns.Count) throw new ArgumentException($"Too many values for table {table}.");
        var row = new object?[columns.Count];
        // MSI does not distinguish between an empty string and null.
        for (var i = 0; i < values.Length; i++) row[i] = values[i] is "" ? null : values[i];
        for (var i = 0; i < row.Length; i++)
            if (row[i] is null && !columns[i].Nullable) throw new InvalidOperationException($"{table}.{columns[i].Name} needs a value.");
        if (!tables.TryGetValue(table, out var rows)) tables[table] = rows = new(StringComparer.Ordinal);
        rows[Key(table, row)] = row;
    }

    /// <summary>For tables that Windows Installer reads whether or not they have rows.</summary>
    public void Need(string table) => tables.TryAdd(table, new(StringComparer.Ordinal));

    public object?[]? Find(string table, string key) => tables.TryGetValue(table, out var rows) && rows.TryGetValue(key, out var row) ? row : null;
    public bool Contains(string table, string key) => Find(table, key) is not null;

    public static string Key(string table, object?[] row) => MsiRow.KeyOf(MsiSchema.Tables[table].Select((c, i) => (c, i)).Where(p => p.c.IsKey).Select(p => row[p.i]));

    public sealed record Change(string Table, object?[]? Before, object?[]? After);

    /// <summary>The row changes that turn <paramref name="before"/> into <paramref name="after"/>.</summary>
    public static IEnumerable<Change> Compare(RowSet before, RowSet after)
    {
        foreach (var table in before.tables.Keys.Union(after.tables.Keys))
        {
            var old = before.tables.GetValueOrDefault(table) ?? [];
            var current = after.tables.GetValueOrDefault(table) ?? [];
            foreach (var (key, row) in old) if (!current.ContainsKey(key)) yield return new(table, row, null);
            foreach (var (key, row) in current)
            {
                if (!old.TryGetValue(key, out var previous)) yield return new(table, null, row);
                else if (!row.SequenceEqual(previous)) yield return new(table, previous, row);
            }
        }
    }
}
