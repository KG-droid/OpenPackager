using OpenPackager.Core.Services;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using OpenPackager.Msi.Interop;

namespace OpenPackager.Msi;

public enum MsiOpenMode { ReadOnly = 0, Transact = 1, Direct = 2, Create = 3 }

public enum MsiColumnKind { Text, Integer, Stream }

/// <summary>Describes one column. <paramref name="Definition"/> is the installer's own notation, such as s72 or I2.</summary>
public sealed record MsiColumn(string Name, string Definition, bool IsKey)
{
    public bool Nullable => char.IsUpper(Definition[0]);
    public int Size => int.TryParse(Definition.AsSpan(1), out var size) ? size : 0;
    public MsiColumnKind Kind => char.ToLowerInvariant(Definition[0]) switch { 'i' or 'j' => MsiColumnKind.Integer, 'v' or 'o' => MsiColumnKind.Stream, _ => MsiColumnKind.Text };
    public bool Localizable => Definition[0] is 'l' or 'L';
}

/// <summary>Data for a binary column, written from a file.</summary>
public sealed record StreamFile(string Path);

/// <summary>Marks a binary cell that has data without loading it.</summary>
public sealed record StreamMarker(uint Size) { public override string ToString() => $"[Binary data, {Size:N0} bytes]"; }

public sealed class MsiException(uint code, string message) : Exception(message)
{
    public uint Code { get; } = code;
}

/// <summary>
/// An open MSI database. A thin, disposable wrapper over msi.dll that works with plain .NET values:
/// strings, ints, null, and <see cref="StreamFile"/> for binary data.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MsiDatabase : IDisposable
{
    private readonly uint handle;
    // Windows Installer crashes the program when a database is closed while another thread uses it.
    private readonly Lock gate = new();
    private bool disposed;

    private MsiDatabase(uint handle, string path) { this.handle = handle; FilePath = path; }

    public string FilePath { get; }

    public static MsiDatabase Open(string path, MsiOpenMode mode = MsiOpenMode.ReadOnly)
    {
        if (mode != MsiOpenMode.Create && !File.Exists(path)) throw new FileNotFoundException("The MSI file was not found.", path);
        Check(NativeMsi.OpenDatabase(path, (nint)(int)mode, out var handle), $"Could not open '{Path.GetFileName(path)}'");
        return new MsiDatabase(handle, path);
    }

    public void Commit()
    {
        using var guard = gate.EnterScope();
        ObjectDisposedException.ThrowIf(disposed, this);
        Check(NativeMsi.Commit(handle), "Could not save the MSI database");
    }

    public void Dispose()
    {
        using var guard = gate.EnterScope();
        if (disposed) return;
        disposed = true;
        NativeMsi.Close(handle);
    }

    // ---- Queries -------------------------------------------------------------------------------------------------

    public void Execute(string sql, params object?[] parameters)
    {
        using var guard = gate.EnterScope();
        using var view = OpenView(sql);
        using var record = parameters.Length > 0 ? CreateRecord(parameters) : default;
        Check(NativeMsi.Execute(view.Value, record.Value), sql);
    }

    /// <summary>Runs a SELECT and returns each row's values as string, int, <see cref="StreamMarker"/> or null.</summary>
    public List<object?[]> Query(string sql, params object?[] parameters)
    {
        using var guard = gate.EnterScope();
        using var view = OpenView(sql);
        using var parameterRecord = parameters.Length > 0 ? CreateRecord(parameters) : default;
        Check(NativeMsi.Execute(view.Value, parameterRecord.Value), sql);
        var types = GetColumnInfo(view.Value, 1);
        var rows = new List<object?[]>();
        while (true)
        {
            var result = NativeMsi.Fetch(view.Value, out var record);
            if (result == NativeMsi.NoMoreItems) return rows;
            Check(result, sql);
            using var _ = new Handle(record);
            var row = new object?[types.Length];
            for (var i = 0; i < row.Length; i++) row[i] = GetValue(record, (uint)i + 1, types[i]);
            rows.Add(row);
        }
    }

    public string? QueryString(string sql, params object?[] parameters) => Query(sql, parameters).FirstOrDefault()?[0]?.ToString();

    public IReadOnlyList<string> GetTables() => [.. Query("SELECT `Name` FROM `_Tables`").Select(r => (string)r[0]!).Order(StringComparer.Ordinal)];

    /// <summary>The cabinets that are files next to the MSI.</summary>
    public IReadOnlyList<string> ExternalCabinets() => [.. ReadTable("Media").Select(m => m.Text("Cabinet")).Where(c => c.Length > 0 && c[0] != '#')];

    public bool HasTable(string name) => Query("SELECT `Name` FROM `_Tables` WHERE `Name` = ?", name).Count > 0;

    public IReadOnlyList<MsiColumn> GetColumns(string table)
    {
        using var guard = gate.EnterScope();
        using var view = OpenView($"SELECT * FROM {Quote(table)}");
        var names = GetColumnInfo(view.Value, 0);
        var types = GetColumnInfo(view.Value, 1);
        var keys = GetPrimaryKeys(table);
        return [.. names.Zip(types, (n, t) => new MsiColumn(n, t, keys.Contains(n)))];
    }

    public IReadOnlyList<string> GetPrimaryKeys(string table)
    {
        using var guard = gate.EnterScope();
        ObjectDisposedException.ThrowIf(disposed, this);
        Check(NativeMsi.GetPrimaryKeys(handle, table, out var record), $"Could not read the keys of table '{table}'");
        using var _ = new Handle(record);
        return [.. Enumerable.Range(1, (int)NativeMsi.GetFieldCount(record)).Select(i => GetString(record, (uint)i))];
    }

    /// <summary>All rows of a table. Returns an empty list when the table does not exist.</summary>
    public List<MsiRow> ReadTable(string table)
    {
        if (!HasTable(table)) return [];
        var columns = GetColumns(table);
        return [.. Query($"SELECT * FROM {Quote(table)}").Select(values => new MsiRow(columns, values))];
    }

    public void CreateTable(string name, IReadOnlyList<MsiColumn> columns)
    {
        var definitions = columns.Select(c =>
        {
            var type = c.Kind switch
            {
                MsiColumnKind.Integer => c.Size == 4 ? "LONG" : "SHORT",
                MsiColumnKind.Stream => "OBJECT",
                _ => c.Size == 0 ? "LONGCHAR" : $"CHAR({c.Size})"
            };
            return $"{Quote(c.Name)} {type}{(c.Nullable ? "" : " NOT NULL")}{(c.Localizable ? " LOCALIZABLE" : "")}";
        });
        Execute($"CREATE TABLE {Quote(name)} ({string.Join(", ", definitions)} PRIMARY KEY {string.Join(", ", columns.Where(c => c.IsKey).Select(c => Quote(c.Name)))})");
    }

    public void DropTable(string name) => Execute($"DROP TABLE {Quote(name)}");

    /// <summary>Inserts rows given in column order.</summary>
    public void Insert(string table, IReadOnlyList<MsiColumn> columns, IEnumerable<object?[]> rows)
    {
        using var guard = gate.EnterScope();
        var sql = $"INSERT INTO {Quote(table)} ({string.Join(", ", columns.Select(c => Quote(c.Name)))}) VALUES ({string.Join(", ", columns.Select(_ => "?"))})";
        using var view = OpenView(sql);
        foreach (var row in rows)
        {
            using var record = CreateRecord(row);
            Check(NativeMsi.Execute(view.Value, record.Value), $"Could not add {string.Join("/", columns.Zip(row).Where(p => p.First.IsKey).Select(p => p.Second))} to table '{table}'");
            NativeMsi.CloseView(view.Value);
        }
    }

    /// <summary>Changes one non-key cell.</summary>
    public void Update(string table, IReadOnlyList<MsiColumn> columns, object?[] keys, string column, object? value)
    {
        using var guard = gate.EnterScope();
        var where = Where(columns, keys, out var parameters);
        // MSI SQL cannot assign NULL through a parameter to every column type, but it accepts a null field in a record.
        if (value is StreamFile)
        {
            // A row of just a name and a stream, such as in Binary, is made anew. Updating the stream alone does not work everywhere.
            if (columns.Count == keys.Length + 1) { Delete(table, columns, keys); Execute("DELETE FROM `_Streams` WHERE `Name` = ?", $"{table}.{string.Join('.', keys)}"); Insert(table, columns, [[.. columns.Select(c => c.IsKey ? keys[columns.Where(k => k.IsKey).ToList().IndexOf(c)] : value)]]); return; }
            using var view = OpenView($"SELECT {Quote(column)} FROM {Quote(table)} WHERE {where}");
            using var key = CreateRecord(parameters);
            Check(NativeMsi.Execute(view.Value, key.Value), table);
            Check(NativeMsi.Fetch(view.Value, out var row), $"The row was not found in '{table}'");
            using var record = new Handle(row);
            SetValue(row, 1, value);
            Check(NativeMsi.Modify(view.Value, 2, row), $"Could not update '{table}'");
            return;
        }
        Execute($"UPDATE {Quote(table)} SET {Quote(column)} = ? WHERE {where}", [value, .. parameters]);
    }

    public void Delete(string table, IReadOnlyList<MsiColumn> columns, object?[] keys)
    {
        var where = Where(columns, keys, out var parameters);
        Execute($"DELETE FROM {Quote(table)} WHERE {where}", parameters);
    }

    private static string Where(IReadOnlyList<MsiColumn> columns, object?[] keys, out object?[] parameters)
    {
        var keyColumns = columns.Where(c => c.IsKey).ToList();
        parameters = [.. keys.Where(k => k is not null)];
        return string.Join(" AND ", keyColumns.Zip(keys, (c, k) => k is null ? $"{Quote(c.Name)} IS NULL" : $"{Quote(c.Name)} = ?"));
    }

    // ---- Streams -------------------------------------------------------------------------------------------------

    /// <summary>Stores a file, such as a cabinet, as a named stream inside the MSI.</summary>
    /// <summary>Puts a transform into the package. Windows applies one whose name is the number of the user's language by itself.</summary>
    public void AddStorage(string name, string path) => Execute("INSERT INTO `_Storages` (`Name`, `Data`) VALUES (?, ?)", name, new StreamFile(path));

    public void AddStream(string name, string path)
    {
        if (Query("SELECT `Name` FROM `_Streams` WHERE `Name` = ?", name).Count > 0) Execute("DELETE FROM `_Streams` WHERE `Name` = ?", name);
        Execute("INSERT INTO `_Streams` (`Name`, `Data`) VALUES (?, ?)", name, new StreamFile(path));
    }

    /// <summary>Copies the first column of the first matching row to a file. Returns false when there is no data.</summary>
    public bool ExtractStream(string sql, string path, params object?[] parameters) => ExtractStream(sql, path, null, parameters);

    private unsafe bool ExtractStream(string sql, string path, WorkProgress? meter, object?[] parameters)
    {
        using var guard = gate.EnterScope();
        using var view = OpenView(sql);
        using var record = CreateRecord(parameters);
        Check(NativeMsi.Execute(view.Value, record.Value), sql);
        if (NativeMsi.Fetch(view.Value, out var row) != NativeMsi.Success) return false;
        using var _ = new Handle(row);
        if (NativeMsi.IsNull(row, 1)) return false;
        using var file = File.Create(path);
        var buffer = new byte[1 << 16];
        while (true)
        {
            var length = (uint)buffer.Length;
            fixed (byte* p = buffer) Check(NativeMsi.ReadStream(row, 1, p, ref length), "Could not read binary data");
            if (length == 0) return true;
            file.Write(buffer, 0, (int)length);
            meter?.Add(length);
        }
    }

    public bool ExtractNamedStream(string name, string path, WorkProgress? meter = null) => ExtractStream("SELECT `Data` FROM `_Streams` WHERE `Name` = ?", path, meter, [name]);

    // ---- Transforms and text archives ----------------------------------------------------------------------------

    /// <summary>Writes the changes that turn <paramref name="reference"/> into this database. Returns false when there are none.</summary>
    public bool GenerateTransform(MsiDatabase reference, string path, TransformValidation validation = TransformValidation.Default)
    {
        using var guard = gate.EnterScope();
        ObjectDisposedException.ThrowIf(disposed, this);
        var result = NativeMsi.GenerateTransform(handle, reference.handle, path, 0, 0);
        if (result == 232) return false; // ERROR_NO_DATA: the databases are identical.
        Check(result, "Could not create the transform");
        // Suppress the errors that occur when the target already has, or no longer has, the same row.
        Check(NativeMsi.CreateTransformSummary(handle, reference.handle, path, 0x1F, (int)validation), "Could not write the transform's summary");
        return true;
    }

    public void ApplyTransform(string path, bool ignoreConflicts = true)
    {
        using var guard = gate.EnterScope();
        ObjectDisposedException.ThrowIf(disposed, this);
        Check(NativeMsi.ApplyTransform(handle, path, ignoreConflicts ? 0x1F : 0), $"Could not apply '{Path.GetFileName(path)}'");
    }

    public void ExportTable(string table, string path)
    {
        using var guard = gate.EnterScope();
        ObjectDisposedException.ThrowIf(disposed, this);
        Check(NativeMsi.Export(handle, table, Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetFileName(path)), $"Could not export '{table}'");
    }

    public void ImportTable(string path)
    {
        using var guard = gate.EnterScope();
        ObjectDisposedException.ThrowIf(disposed, this);
        Check(NativeMsi.Import(handle, Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetFileName(path)), $"Could not import '{Path.GetFileName(path)}'");
    }

    // ---- Summary information -------------------------------------------------------------------------------------

    public unsafe object? GetSummary(SummaryProperty property)
    {
        using var guard = gate.EnterScope();
        ObjectDisposedException.ThrowIf(disposed, this);
        Check(NativeMsi.GetSummary(handle, null, 0, out var summary), "Could not read the summary information");
        using var _ = new Handle(summary);
        uint length = 0;
        char probe;
        var result = NativeMsi.SummaryGet(summary, (uint)property, out var type, out var integer, out var time, &probe, ref length);
        if (type is 2 or 3) return integer;
        if (type == 64) return time > 0 ? DateTime.FromFileTimeUtc(time) : null;
        if (type != 30 || result is not (NativeMsi.Success or NativeMsi.MoreData)) return null;
        var buffer = new char[++length];
        fixed (char* p = buffer) Check(NativeMsi.SummaryGet(summary, (uint)property, out type, out integer, out time, p, ref length), "Could not read the summary information");
        return new string(buffer, 0, (int)length);
    }

    public void SetSummary(IReadOnlyDictionary<SummaryProperty, object?> values)
    {
        using var guard = gate.EnterScope();
        ObjectDisposedException.ThrowIf(disposed, this);
        Check(NativeMsi.GetSummary(handle, null, 20, out var summary), "Could not open the summary information");
        using var _ = new Handle(summary);
        foreach (var (property, value) in values)
        {
            var (type, integer, time, text) = value switch
            {
                null => (0u, 0, 0L, null),
                int i => (property == SummaryProperty.Codepage ? 2u : 3u, i, 0L, null),
                DateTime d => (64u, 0, d.ToFileTimeUtc(), null),
                _ => (30u, 0, 0L, value.ToString())
            };
            Check(NativeMsi.SummarySet(summary, (uint)property, type, integer, in time, text), $"Could not set {property}");
        }
        Check(NativeMsi.SummaryPersist(summary), "Could not save the summary information");
    }

    // ---- Plumbing ------------------------------------------------------------------------------------------------

    public static string Quote(string name) => name.Contains('`') ? throw new ArgumentException($"'{name}' is not a valid table or column name.") : $"`{name}`";

    private Handle OpenView(string sql)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Check(NativeMsi.OpenView(handle, sql, out var view), sql);
        return new Handle(view);
    }

    private static Handle CreateRecord(object?[] values)
    {
        var record = NativeMsi.CreateRecord((uint)values.Length);
        for (var i = 0; i < values.Length; i++) SetValue(record, (uint)i + 1, values[i]);
        return new Handle(record);
    }

    private static void SetValue(uint record, uint field, object? value) => Check(value switch
    {
        null => NativeMsi.SetString(record, field, null),
        int i => NativeMsi.SetInteger(record, field, i),
        StreamFile s => NativeMsi.SetStream(record, field, s.Path),
        _ => NativeMsi.SetString(record, field, value.ToString())
    }, $"Could not set field {field}");

    private static object? GetValue(uint record, uint field, string type)
    {
        if (NativeMsi.IsNull(record, field)) return null;
        return char.ToLowerInvariant(type[0]) switch
        {
            'i' or 'j' => NativeMsi.GetInteger(record, field),
            'v' or 'o' => new StreamMarker(NativeMsi.DataSize(record, field)),
            _ => GetString(record, field)
        };
    }

    private static unsafe string GetString(uint record, uint field)
    {
        uint length = 0;
        char probe;
        NativeMsi.GetString(record, field, &probe, ref length);
        var buffer = new char[++length];
        fixed (char* p = buffer) Check(NativeMsi.GetString(record, field, p, ref length), "Could not read a value");
        return new string(buffer, 0, (int)length);
    }

    private static string[] GetColumnInfo(uint view, int kind)
    {
        Check(NativeMsi.GetColumnInfo(view, kind, out var record), "Could not read column information");
        using var _ = new Handle(record);
        return [.. Enumerable.Range(1, (int)NativeMsi.GetFieldCount(record)).Select(i => GetString(record, (uint)i))];
    }

    private static unsafe void Check(uint result, string context)
    {
        if (result == NativeMsi.Success) return;
        var detail = "";
        var error = NativeMsi.LastError();
        if (error != 0)
        {
            using var _ = new Handle(error);
            uint length = 1023;
            var buffer = stackalloc char[1024];
            if (NativeMsi.FormatRecord(0, error, buffer, ref length) == 0) detail = " " + new string(buffer, 0, (int)length).Trim();
        }
        throw new MsiException(result, $"{context}. {new System.ComponentModel.Win32Exception((int)result).Message} (error {result.ToString(CultureInfo.InvariantCulture)}){detail}");
    }

    private readonly struct Handle(uint value) : IDisposable
    {
        public uint Value { get; } = value;
        public void Dispose() { if (Value != 0) NativeMsi.Close(Value); }
    }
}

public enum SummaryProperty
{
    Codepage = 1, Title = 2, Subject = 3, Author = 4, Keywords = 5, Comments = 6, Template = 7, LastAuthor = 8,
    PackageCode = 9, Created = 12, LastSaved = 13, Schema = 14, WordCount = 15, CreatingApplication = 18, Security = 19
}

/// <summary>What a transform checks before Windows Installer applies it.</summary>
[Flags]
public enum TransformValidation
{
    None = 0, Language = 1, Product = 2, MajorVersion = 8, MinorVersion = 0x10, UpdateVersion = 0x20,
    NewEqualsBaseVersion = 0x100, UpgradeCode = 0x800,
    /// <summary>The transform only applies to the same product.</summary>
    Default = Product
}

/// <summary>A row read from a table, with values addressable by column name.</summary>
public sealed class MsiRow(IReadOnlyList<MsiColumn> columns, object?[] values)
{
    public IReadOnlyList<MsiColumn> Columns { get; } = columns;
    public object?[] Values { get; } = values;

    public object? this[string column]
    {
        get
        {
            for (var i = 0; i < Columns.Count; i++) if (Columns[i].Name == column) return Values[i];
            return null;
        }
    }

    public string Text(string column) => this[column]?.ToString() ?? "";
    public string? TextOrNull(string column) => this[column]?.ToString();
    public int Int(string column, int fallback = 0) => this[column] is int i ? i : fallback;
    public int? IntOrNull(string column) => this[column] as int?;
    public object?[] Keys => [.. Columns.Select((c, i) => (c, i)).Where(p => p.c.IsKey).Select(p => Values[p.i])];

    /// <summary>One string that identifies the row within its table.</summary>
    public static string KeyOf(IEnumerable<object?> keys) => string.Join('\t', keys.Select(k => k?.ToString() ?? "\u0001"));
}
