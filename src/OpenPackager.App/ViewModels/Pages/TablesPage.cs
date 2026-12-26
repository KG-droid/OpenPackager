using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Services;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;

namespace OpenPackager.App.ViewModels.Pages;

public sealed record TableInfo(string Name, int Changes) { public bool IsChanged => Changes > 0; }

public sealed class TableRow(MsiRow row, bool isChanged)
{
    public MsiRow Row { get; } = row;
    public string[] Cells { get; } = [.. row.Values.Select(v => v?.ToString()?.ReplaceLineEndings(" ") ?? "")];
    public bool IsChanged { get; } = isChanged;
}

/// <summary>One column of the row being edited.</summary>
public sealed partial class CellEditor(MsiColumn column, string text, string? reference, IReadOnlyList<string> suggestions, bool isStream) : ObservableObject
{
    public MsiColumn Column { get; } = column;
    public string Name => Column.Name;
    public string Original { get; } = text;
    public string Kind => (Column.IsKey ? "Key, " : "") + Column.Kind switch { MsiColumnKind.Integer => "number", MsiColumnKind.Stream => "binary file", _ => Column.Size > 0 ? $"text up to {Column.Size}" : "text" } + (Column.Nullable ? "" : ", required") + (reference is null ? "" : $", from {reference}");
    public IReadOnlyList<string> Suggestions { get; } = suggestions;
    public bool IsStream { get; } = isStream;
    [ObservableProperty] public partial string Value { get; set; } = text;
    public bool IsChanged => Value != Original;
}

/// <summary>
/// Direct access to every table, like Orca. In a project the changes are recorded and replayed on each build; in an
/// opened package they go straight to the working copy.
/// </summary>
public sealed partial class TablesPage(WorkspaceViewModel workspace) : PageViewModel(workspace)
{
    public override string Key => "tables";
    public override string Title => "Tables";
    public override string Description => Workspace.IsProject ? "The MSI database the build will create. Your changes here are applied again on every build." : "Every table in the MSI database.";
    public override string Icon => "Tables";
    public override string Group => "Setup behavior";
    public override PackageFormats Formats => PackageFormats.Msi;
    public override int Count => Model.TableEdits.Count;
    protected override bool CountsContent => false;
    private string? wanted;

    /// <summary>Selects a table, now or once the tables have been read.</summary>
    public void Show(string table)
    {
        wanted = table;
        if (TableFilter.Length > 0) TableFilter = "";
        SelectWanted();
    }

    private void SelectWanted()
    {
        if (wanted is null || Tables.FirstOrDefault(t => t.Name == wanted) is not { } found) return;
        wanted = null;
        SelectedTable = found;
    }

    private MsiDatabase? preview;
    private string? previewPath;
    private bool stale = true;
    private MsiDatabase? Database => Workspace.Document is MsiDocument msi ? msi.Database : preview;

    [ObservableProperty] public partial IReadOnlyList<TableInfo> Tables { get; set; } = [];
    [ObservableProperty] public partial TableInfo? SelectedTable { get; set; }
    [ObservableProperty] public partial string TableFilter { get; set; } = "";
    [ObservableProperty] public partial string RowFilter { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<MsiColumn> Columns { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<TableRow> Rows { get; set; } = [];
    [ObservableProperty] public partial TableRow? SelectedRow { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing))]
    public partial IReadOnlyList<CellEditor> Cells { get; set; } = [];
    [ObservableProperty] public partial bool IsNewRow { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string Problem { get; set; } = "";
    [ObservableProperty] public partial bool IsLoading { get; set; }
    public bool HasProblem => Problem.Length > 0;
    public bool IsEditing => Cells.Count > 0;
    public bool HasTableChanges => SelectedTable?.IsChanged == true;
    public IReadOnlyList<string> MissingTables => Database is null ? [] : [.. MsiSchema.Tables.Keys.Except(allTables).Where(t => !t.StartsWith('_')).Order()];
    private IReadOnlyList<string> allTables = [];

    partial void OnTableFilterChanged(string value) => ShowTables();
    partial void OnRowFilterChanged(string value) => LoadRows();
    partial void OnSelectedTableChanged(TableInfo? oldValue, TableInfo? newValue)
    {
        if (newValue is null) return;
        if (oldValue?.Name != newValue.Name) { if (RowFilter.Length > 0) RowFilter = ""; }
        LoadRows();
        OnPropertyChanged(nameof(HasTableChanges));
    }
    partial void OnSelectedRowChanged(TableRow? value) { if (value is not null) Edit(value.Row, false); else if (!IsNewRow) Cells = []; }

    public override void Activated() { if (stale) _ = LoadAsync(); }
    public override void ProjectChanged()
    {
        base.ProjectChanged();
        stale = true;
        if (IsCurrent && !applying) _ = LoadAsync();
    }
    private bool applying;

    public async Task LoadAsync()
    {
        stale = false;
        IsLoading = true;
        Problem = "";
        try
        {
            if (Workspace.Document is MsiDocument msi) await Task.Run(msi.Synchronize);
            else
            {
                var (copy, paths, path) = (ProjectSerializer.Clone(Model), Workspace.Paths, Path.Combine(Path.GetTempPath(), $"openpackager-{Guid.NewGuid():N}.msi"));
                var built = await Task.Run(() =>
                {
                    MsiBuilder.BuildPreview(copy, paths, path);
                    return MsiDatabase.Open(path, MsiOpenMode.Transact);
                });
                Release();
                (preview, previewPath) = (built, path);
            }
            ReadTables();
            SelectWanted();
        }
        catch (Exception ex) when (ex is BuildException or IOException or MsiException or DllNotFoundException or UnauthorizedAccessException or ArgumentException or FormatException)
        {
            Problem = ex.Message + (ex is BuildException { Diagnostics: { Count: > 0 } d } ? "\n" + string.Join('\n', d.Where(x => x.Severity == Severity.Error).Select(x => x.Message)) : "");
        }
        finally { IsLoading = false; }
    }

    private void Release()
    {
        preview?.Dispose();
        preview = null;
        try { if (previewPath is not null) File.Delete(previewPath); } catch (IOException) { }
    }
    public void Close() => Release();

    private void ReadTables()
    {
        allTables = [.. Database!.GetTables().Where(t => !t.StartsWith('_') || t == "_Validation")];
        ShowTables();
        OnPropertyChanged(nameof(MissingTables));
    }

    private void ShowTables()
    {
        var current = SelectedTable?.Name;
        var changes = Model.TableEdits.CountBy(e => e.Table).ToDictionary();
        Tables = [.. allTables.Where(t => t.Contains(TableFilter.Trim(), StringComparison.OrdinalIgnoreCase)).Select(t => new TableInfo(t, changes.GetValueOrDefault(t)))];
        SelectedTable = Tables.FirstOrDefault(t => t.Name == current) ?? (TableFilter.Length == 0 ? Tables.FirstOrDefault(t => t.Name == "Property") ?? Tables.FirstOrDefault() : Tables.FirstOrDefault());
    }

    private void LoadRows()
    {
        if (Database is null || SelectedTable is null) return;
        var columns = Database.GetColumns(SelectedTable.Name);
        if (!columns.SequenceEqual(Columns)) Columns = columns;
        var edited = Model.TableEdits.Where(e => e.Table == SelectedTable.Name).Select(e => string.Join('\t', columns.Where(c => c.IsKey).Select(c => e.Keys.GetValueOrDefault(c.Name) ?? ""))).ToHashSet();
        var filter = RowFilter.Trim();
        (SelectedRow, Cells, IsNewRow) = (null, [], false);
        Rows = [.. Database.ReadTable(SelectedTable.Name).Select(r => new TableRow(r, edited.Contains(string.Join('\t', r.Keys)))).Where(r => filter.Length == 0 || r.Cells.Any(c => c.Contains(filter, StringComparison.OrdinalIgnoreCase)))];
    }

    // ---- Editing a row -----------------------------------------------------------------------------------------------------

    private void Edit(MsiRow? row, bool isNew)
    {
        IsNewRow = isNew;
        Problem = "";
        Cells = [.. Columns.Select((c, i) =>
        {
            var reference = MsiSchema.GetReferencedTable(SelectedTable!.Name, c.Name);
            IReadOnlyList<string> keys = reference is not null && allTables.Contains(reference) ? [.. Database!.ReadTable(reference).Select(r => r.Values[0]?.ToString() ?? "").Distinct().Order()] : [];
            return new CellEditor(c, isNew && c.Kind == MsiColumnKind.Stream ? "" : row?.Values[i]?.ToString() ?? "", reference, keys, c.Kind == MsiColumnKind.Stream);
        })];
    }

    [RelayCommand] private void NewRow() { SelectedRow = null; Edit(null, true); }
    [RelayCommand] private void CopyRow() { if (SelectedRow is { } r) { var row = r.Row; SelectedRow = null; Edit(row, true); } }
    [RelayCommand] private void CancelRow() { IsNewRow = false; if (SelectedRow is { } r) Edit(r.Row, false); else Cells = []; }
    [RelayCommand] private async Task BrowseCell(CellEditor cell) { if ((await Shell.PickFilesAsync("Choose a file", false, FileKind.Any)).FirstOrDefault() is { } path) cell.Value = path; }

    [RelayCommand]
    private void ApplyRow()
    {
        if (SelectedTable is null || Cells.Count == 0) return;
        try
        {
            foreach (var cell in Cells.Where(c => c.IsChanged || IsNewRow)) TableEdits.Parse(cell.Column, cell.Value);
            var keys = Cells.Where(c => c.Column.IsKey).ToDictionary(c => c.Name, c => Null(c.Value));
            var edits = new List<TableEdit>();
            if (IsNewRow || Cells.Any(c => c.Column.IsKey && c.IsChanged))
            {
                var key = MsiRow.KeyOf(Cells.Where(c => c.Column.IsKey).Select(c => TableEdits.Parse(c.Column, c.Value)));
                if (Database!.ReadTable(SelectedTable.Name).Any(r => MsiRow.KeyOf(r.Keys) == key)) throw new FormatException("A row with this key already exists.");
                if (!IsNewRow)
                {
                    if (Cells.Any(c => c.IsStream && !c.IsChanged)) throw new FormatException("Choose the binary file again when changing the key.");
                    edits.Add(new() { Table = SelectedTable.Name, Action = TableEditAction.Delete, Keys = Cells.Where(c => c.Column.IsKey).ToDictionary(c => c.Name, c => Null(c.Original)) });
                }
                edits.Add(new() { Table = SelectedTable.Name, Keys = keys, Values = Cells.Where(c => !c.Column.IsKey).ToDictionary(c => c.Name, c => Null(c.Value)) });
            }
            else edits.Add(new() { Table = SelectedTable.Name, Keys = keys, Values = Cells.Where(c => c.IsChanged).ToDictionary(c => c.Name, c => Null(c.Value)) });
            if (edits.Any(e => e.Action == TableEditAction.Set && (e.Values.Count > 0 || IsNewRow))) Commit(edits, string.Join('\t', keys.Values));
        }
        catch (Exception ex) when (ex is FormatException or MsiException or BuildException) { Problem = ex.Message; }
        static string? Null(string value) => value.Length == 0 ? null : value;
    }

    [RelayCommand]
    private void RemoveRow()
    {
        if (SelectedTable is null || SelectedRow is not { } row) return;
        try { Commit([new() { Table = SelectedTable.Name, Action = TableEditAction.Delete, Keys = row.Row.Columns.Where(c => c.IsKey).ToDictionary(c => c.Name, c => row.Row.TextOrNull(c.Name)) }], null); }
        catch (Exception ex) when (ex is MsiException or BuildException) { Problem = ex.Message; }
    }

    private void Commit(IReadOnlyList<TableEdit> edits, string? select)
    {
        var before = ProjectSerializer.Serialize(Model);
        TableEdits.Apply(Database!, edits);
        if (Workspace.Document is MsiDocument) Workspace.RecordDirectEdit(new(before, edits));
        Finish(() => { foreach (var edit in edits) TableEdits.Record(Model.TableEdits, edit); });
        if (select is not null) { var page = Workspace.Page<TablesPage>()!; page.SelectedRow = page.Rows.FirstOrDefault(r => string.Join('\t', r.Row.Keys) == select); }
    }

    /// <summary>Records the change in a project, or reads the changed package again.</summary>
    private void Finish(Action record)
    {
        if (Workspace.Document is MsiDocument msi)
        {
            var (table, filter) = (SelectedTable?.Name, TableFilter);
            msi.Reload();
            Workspace.ModelReplaced();
            Workspace.MarkDirty();
            // The pages were rebuilt for the new model; put the same table back on screen.
            var page = Workspace.Page<TablesPage>()!;
            page.stale = false;
            page.TableFilter = filter;
            page.ReadTables();
            page.SelectedTable = page.Tables.FirstOrDefault(t => t.Name == table) ?? page.SelectedTable;
            return;
        }
        applying = true;
        record();
        Workspace.Settle();
        applying = false;
        stale = false;
        ReadTables();
        LoadRows();
    }

    [RelayCommand]
    private void AddTable(string name)
    {
        if (Database is null) return;
        if (Workspace.Document is MsiDocument msi) { Workspace.RecordDirectEdit(new(ProjectSerializer.Serialize(Model), NewTable: name)); msi.CreateTable(name); Finish(() => { }); }
        else Database.CreateTable(name, MsiSchema.Tables[name]);
        var page = Workspace.Page<TablesPage>()!;
        page.TableFilter = "";
        page.ReadTables();
        page.SelectedTable = page.Tables.FirstOrDefault(t => t.Name == name);
        page.NewRow();
    }

    /// <summary>Forgets the manual changes to the current table (projects only).</summary>
    [RelayCommand]
    private void DiscardChanges()
    {
        foreach (var edit in Model.TableEdits.Where(e => e.Table == SelectedTable?.Name).ToList()) Model.TableEdits.Remove(edit);
    }
}
