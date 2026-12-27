using OpenPackager.Core.Models;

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

    private readonly Dictionary<string, IReadOnlyList<MsiColumn>> others = new(StringComparer.Ordinal);
    private IReadOnlyList<MsiColumn>? Columns(string table) => MsiSchema.Tables.GetValueOrDefault(table) ?? others.GetValueOrDefault(table);

    /// <summary>Adds a row as an opened package has it, also in the tables of other authoring tools.</summary>
    public void Keep(ImportedRow row)
    {
        var own = row.Columns.Select(MsiSchema.ParseColumn).ToList();
        if (Columns(row.Table) is not { } columns) others[row.Table] = columns = own;
        var values = new object?[columns.Count];
        for (var i = 0; i < values.Length; i++)
            if (own.FindIndex(c => c.Name == columns[i].Name) is >= 0 and var at && row.Values[at] is { Length: > 0 } text)
                values[i] = own[at].Kind == MsiColumnKind.Integer ? int.Parse(text, System.Globalization.CultureInfo.InvariantCulture) : text;
        if (!tables.TryGetValue(row.Table, out var rows)) tables[row.Table] = rows = new(StringComparer.Ordinal);
        rows[MsiRow.KeyOf(columns.Index().Where(c => c.Item.IsKey).Select(c => values[c.Index]))] = values;
    }

    /// <summary>For tables that Windows Installer reads whether or not they have rows.</summary>
    public void Need(string table) => tables.TryAdd(table, new(StringComparer.Ordinal));

    public object?[]? Find(string table, string key) => tables.TryGetValue(table, out var rows) && rows.TryGetValue(key, out var row) ? row : null;
    public bool Contains(string table, string key) => Find(table, key) is not null;

    public static string Key(string table, object?[] row) => MsiRow.KeyOf(MsiSchema.Tables[table].Select((c, i) => (c, i)).Where(p => p.c.IsKey).Select(p => row[p.i]));

    public sealed record Change(string Table, IReadOnlyList<MsiColumn> Columns, object?[]? Before, object?[]? After);

    /// <summary>The row changes that turn <paramref name="before"/> into <paramref name="after"/>.</summary>
    public static IEnumerable<Change> Compare(RowSet before, RowSet after)
    {
        foreach (var table in before.tables.Keys.Union(after.tables.Keys))
        {
            var columns = after.Columns(table) ?? before.Columns(table)!;
            var old = before.tables.GetValueOrDefault(table) ?? [];
            var current = after.tables.GetValueOrDefault(table) ?? [];
            foreach (var (key, row) in old) if (!current.ContainsKey(key)) yield return new(table, columns, row, null);
            foreach (var (key, row) in current)
            {
                if (!old.TryGetValue(key, out var previous)) yield return new(table, columns, null, row);
                else if (!row.SequenceEqual(previous)) yield return new(table, columns, previous, row);
            }
        }
    }
}
