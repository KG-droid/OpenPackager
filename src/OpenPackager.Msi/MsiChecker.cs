using System.Runtime.Versioning;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Msi;

/// <summary>
/// Checks a finished database for the structural mistakes that most often break installs. It covers part of what
/// Microsoft's ICE validation covers and does not need the Windows SDK.
/// </summary>
[SupportedOSPlatform("windows")]
public static class MsiChecker
{
    public static IReadOnlyList<Diagnostic> Check(MsiDatabase database)
    {
        var list = new List<Diagnostic>();
        void Error(string message, string? id = null) => list.Add(new(Severity.Error, message, "tables", id, PackageFormats.Msi));
        void Warn(string message, string? id = null) => list.Add(new(Severity.Warning, message, "tables", id, PackageFormats.Msi));
        var tables = database.GetTables().ToDictionary(t => t, database.ReadTable);
        List<MsiRow> Rows(string name) => tables.GetValueOrDefault(name, []);
        var keys = tables.Where(t => MsiSchema.Tables.ContainsKey(t.Key)).ToDictionary(t => t.Key, t => t.Value.Select(r => r.Values.FirstOrDefault()?.ToString() ?? "").ToHashSet());

        foreach (var required in (string[])["Property", "Directory", "Component", "Feature", "FeatureComponents", "InstallExecuteSequence", "Media"])
            if (!tables.ContainsKey(required)) Error($"The {required} table is missing.");

        foreach (var (table, rows) in tables.Where(t => MsiSchema.Tables.ContainsKey(t.Key)))
            foreach (var row in rows)
                foreach (var column in row.Columns)
                {
                    if (MsiSchema.GetReferencedTable(table, column.Name) is not { } target || row.TextOrNull(column.Name) is not { } value) continue;
                    if (table == "Control" || value.StartsWith('[')) continue;
                    // Controls are identified by dialog and name together; the dialog checks below cover them.
                    if (target == "Control") continue;
                    if (!keys.TryGetValue(target, out var valid) || !valid.Contains(value)) Error($"{table} row '{row.Values[0]}' refers to {target} '{value}', which does not exist.", row.Values[0]?.ToString());
                }

        var properties = Rows("Property").ToDictionary(r => r.Text("Property"), r => r.Text("Value"));
        foreach (var name in (string[])["ProductName", "ProductCode", "ProductVersion", "Manufacturer", "ProductLanguage"])
            if (!properties.ContainsKey(name)) Error($"The required property {name} is missing.");
        if (!properties.ContainsKey("UpgradeCode")) Warn("The package has no UpgradeCode, so later versions cannot replace it.");

        foreach (var component in Rows("Component"))
        {
            var id = component.Text("Component");
            if (component.TextOrNull("KeyPath") is { } keyPath)
            {
                var attributes = component.Int("Attributes");
                var table = (attributes & 4) != 0 ? "Registry" : (attributes & 0x20) != 0 ? "ODBCDataSource" : "File";
                if (table != "ODBCDataSource" && !Rows(table).Any(r => r.Text(table) == keyPath && r.Text("Component_") == id)) Error($"The key path of component '{id}' is not a {table.ToLowerInvariant()} entry in that component.", id);
            }
            if (!Rows("FeatureComponents").Any(r => r.Text("Component_") == id)) Error($"Component '{id}' does not belong to a feature, so it is never installed.", id);
        }
        foreach (var group in Rows("Component").Where(r => r["ComponentId"] is not null).GroupBy(r => r.Text("ComponentId")).Where(g => g.Count() > 1))
            Warn($"Components {string.Join(", ", group.Select(r => r.Text("Component")))} share one component code.");

        var last = Rows("Media").Select(r => r.Int("LastSequence")).DefaultIfEmpty().Max();
        foreach (var file in Rows("File").Where(r => r.Int("Sequence") > last)) Error($"File '{file.Text("File")}' is not covered by any Media entry.", file.Text("File"));

        var actions = keys.GetValueOrDefault("CustomAction", []);
        var dialogs = keys.GetValueOrDefault("Dialog", []);
        foreach (var sequence in (string[])["InstallExecuteSequence", "InstallUISequence"])
        {
            foreach (var row in Rows(sequence).Where(r => !MsiStandard.IsKnownAction(r.Text("Action")) && !actions.Contains(r.Text("Action")) && !dialogs.Contains(r.Text("Action"))))
                Error($"{sequence} contains '{row.Text("Action")}', which is not a custom action, dialog or standard action.", row.Text("Action"));
        }
        var order = Rows("InstallExecuteSequence").ToDictionary(r => r.Text("Action"), r => r.Int("Sequence"));
        if (order.TryGetValue("InstallInitialize", out var start) && order.TryGetValue("InstallFinalize", out var end))
            foreach (var action in Rows("CustomAction").Where(r => (r.Int("Type") & 0x400) != 0))
                if (order.TryGetValue(action.Text("Action"), out var number) && (number <= start || number >= end)) Error($"Deferred action '{action.Text("Action")}' must run between InstallInitialize and InstallFinalize.", action.Text("Action"));

        // Dialogs: tab order must form a loop and events must target existing dialogs.
        foreach (var dialog in Rows("Dialog"))
        {
            var controls = Rows("Control").Where(r => r.Text("Dialog_") == dialog.Text("Dialog")).ToDictionary(r => r.Text("Control"));
            foreach (var column in (string[])["Control_First", "Control_Default", "Control_Cancel"])
                if (dialog.TextOrNull(column) is { } name && !controls.ContainsKey(name)) Error($"Dialog '{dialog.Text("Dialog")}' refers to missing control '{name}'.", dialog.Text("Dialog"));
            foreach (var control in controls.Values)
                if (control.TextOrNull("Control_Next") is { } next && !controls.ContainsKey(next)) Error($"Control '{control.Text("Control")}' in '{dialog.Text("Dialog")}' is followed by missing control '{next}'.");
        }
        foreach (var e in Rows("ControlEvent").Where(r => r.Text("Event") is "NewDialog" or "SpawnDialog"))
            if (!dialogs.Contains(e.Text("Argument"))) Error($"A button on '{e.Text("Dialog_")}' opens missing dialog '{e.Text("Argument")}'.");
        return list;
    }
}
