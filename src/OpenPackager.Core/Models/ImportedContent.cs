using System.Reflection;

namespace OpenPackager.Core.Models;

/// <summary>A row of an opened MSI. Columns are written as in the schema, for example "*Verb=s32" for a key.</summary>
public sealed class ImportedRow
{
    public string Table { get; set; } = "";
    public List<string> Columns { get; set; } = [];
    public List<string?> Values { get; set; } = [];

    private int IndexOf(string column) => Columns.FindIndex(c => c.AsSpan().TrimStart('*').StartsWith(column + "=", StringComparison.Ordinal));
    public string? this[string column]
    {
        get => IndexOf(column) is >= 0 and var i ? Values[i] : null;
        set { if (IndexOf(column) is >= 0 and var i) Values[i] = string.IsNullOrEmpty(value) ? null : value; }
    }

    public ImportedRow Copy() => new() { Table = Table, Columns = Columns, Values = [.. Values] };
}

/// <summary>
/// What an item was in the package it came from. As long as nobody changes the item, its rows stay exactly as they are.
/// </summary>
public sealed class ImportedContent
{
    public List<ImportedRow> Rows { get; set; } = [];
    /// <summary>The settings of the item when it was read.</summary>
    public string State { get; set; } = "";
    /// <summary>The program that Windows Installer starts for a file type, which is the main file of its component.</summary>
    public string KeyFile { get; set; } = "";

    public bool Has(string table) => Rows.Any(r => r.Table == table);
    public bool IsUnchanged(PackageItem item) => State == StateOf(item);

    private static readonly HashSet<string> Ignored = [nameof(PackageItem.Id), nameof(PackageItem.IsImported), nameof(PackageItem.ComponentId), nameof(PackageItem.FeatureId), nameof(PackageItem.Imported)];
    public static string StateOf(PackageItem item) => string.Join('\n', item.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.SetMethod is { IsPublic: true } && !Ignored.Contains(p.Name)).OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => $"{p.Name}={p.GetValue(item)}"));
}
