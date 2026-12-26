using System.Runtime.Versioning;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Msi;

/// <summary>Applies and records raw table changes.</summary>
[SupportedOSPlatform("windows")]
public static class TableEdits
{
    public static void Apply(MsiDatabase database, IEnumerable<TableEdit> edits)
    {
        foreach (var edit in edits)
        {
            try { Apply(database, edit); }
            catch (Exception ex) when (ex is MsiException or FormatException) { throw new BuildException($"The manual change to table '{edit.Table}' could not be applied. {ex.Message}", inner: ex); }
        }
    }

    private static void Apply(MsiDatabase database, TableEdit edit)
    {
        if (!database.HasTable(edit.Table))
        {
            if (edit.Action == TableEditAction.Delete) return;
            if (!MsiSchema.Tables.TryGetValue(edit.Table, out var definition)) throw new BuildException($"Table '{edit.Table}' is not a standard MSI table.");
            database.CreateTable(edit.Table, definition);
            if (database.HasTable("_Validation") && MsiSchema.Tables.ContainsKey(edit.Table))
                database.Insert("_Validation", database.GetColumns("_Validation"), MsiSchema.ValidationRows(edit.Table));
        }
        var columns = database.GetColumns(edit.Table);
        var keys = columns.Where(c => c.IsKey).Select(c => Parse(c, edit.Keys.GetValueOrDefault(c.Name))).ToArray();
        var exists = database.ReadTable(edit.Table).Any(r => MsiRow.KeyOf(r.Keys) == MsiRow.KeyOf(keys));
        if (edit.Action == TableEditAction.Delete) { if (exists) database.Delete(edit.Table, columns, keys); return; }
        if (exists) foreach (var c in columns.Where(c => !c.IsKey && edit.Values.ContainsKey(c.Name))) database.Update(edit.Table, columns, keys, c.Name, Parse(c, edit.Values[c.Name]));
        else database.Insert(edit.Table, columns, [[.. columns.Select(c => Parse(c, c.IsKey ? edit.Keys.GetValueOrDefault(c.Name) : edit.Values.GetValueOrDefault(c.Name)))]]);
    }

    /// <summary>Converts text typed by a user to a cell value. Binary cells take a file path.</summary>
    public static object? Parse(MsiColumn column, string? text)
    {
        if (string.IsNullOrEmpty(text)) return column.Nullable ? null : column.Kind == MsiColumnKind.Text ? "" : throw new FormatException($"{column.Name} needs a value.");
        return column.Kind switch
        {
            MsiColumnKind.Integer => int.TryParse(text, out var number) && (column.Size == 4 || number is >= -32767 and <= 32767) ? number
                : throw new FormatException(column.Size == 4 ? $"{column.Name} must be a whole number." : $"{column.Name} must be a whole number between -32767 and 32767."),
            MsiColumnKind.Stream => File.Exists(text) ? new StreamFile(text) : throw new FormatException($"File not found: {text}"),
            _ => text
        };
    }

    /// <summary>Records an edit, merging it with an earlier change to the same row.</summary>
    public static void Record(IList<TableEdit> edits, TableEdit edit)
    {
        var previous = edits.FirstOrDefault(e => e.Table == edit.Table && e.Keys.Count == edit.Keys.Count && e.Keys.All(k => edit.Keys.TryGetValue(k.Key, out var v) && v == k.Value));
        if (previous is not null)
        {
            edits.Remove(previous);
            if (previous.Action == TableEditAction.Set && edit.Action == TableEditAction.Set)
                foreach (var (column, value) in previous.Values) edit.Values.TryAdd(column, value);
        }
        edit.Id = $"{edit.Table}:{string.Join('|', edit.Keys.Values)}";
        edits.Add(edit);
    }
}
