using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Msi.Building;

// Things that an opened package does in another way than this program would. They stay as they are until somebody changes them.
public sealed partial class MsiGenerator
{
    /// <summary>Writes the original rows of an item that nobody changed. False when it has to be written our way.</summary>
    private bool Keep(PackageItem item)
    {
        if (item.Imported is not { } from || !from.IsUnchanged(item)) return false;
        // Where its actions run is part of the sequence, see PrepareSequences.
        foreach (var row in from.Rows.Where(r => r.Table != "InstallExecuteSequence")) Rows.Keep(row);
        return true;
    }

    /// <summary>Writes the file and link types that keep the form of the opened package, and returns the others.</summary>
    private HashSet<PackageItem> WriteImportedAssociations()
    {
        var all = project.FileAssociations.Cast<PackageItem>().Concat(project.Protocols).ToList();
        // The table of extensions has room for everything that can be changed, so those types stay in it.
        var tables = project.FileAssociations.Where(a => a.Imported?.Has("Extension") == true).ToList();
        // Several types can share a row. What somebody changed counts, so it is written last.
        foreach (var (row, _) in tables.SelectMany(PatchExtension).OrderBy(r => r.Changed)) Rows.Keep(row);

        static string KeyOf(ImportedRow row) => row.Table + '\t' + row["Registry"];
        var ours = all.Where(a => a.Imported is null || !tables.Contains(a) && !a.Imported.IsUnchanged(a)).ToHashSet();
        var rest = all.Except(tables).Where(a => !ours.Contains(a)).ToList();
        // Types in the registry that share a program entry with a changed one have to follow it.
        for (var count = -1; count != ours.Count;)
        {
            count = ours.Count;
            var taken = ours.SelectMany(a => a.Imported?.Rows ?? []).Select(KeyOf).ToHashSet();
            ours.UnionWith(rest.Where(a => a.Imported!.Rows.Any(r => taken.Contains(KeyOf(r)))));
        }
        foreach (var row in rest.Where(a => !ours.Contains(a)).SelectMany(a => a.Imported!.Rows)) Rows.Keep(row);
        return ours;
    }

    private IEnumerable<(ImportedRow Row, bool Changed)> PatchExtension(FileAssociationItem a)
    {
        var original = a.Imported!.Rows;
        if (a.Imported.IsUnchanged(a)) { foreach (var row in original) yield return (row, false); yield break; }
        var rows = original.Select(r => r.Copy()).ToList();
        var main = rows.First(r => r.Table == "Extension");
        var (before, after) = (main["Extension"]!, a.Extension.Trim('.', ' '));
        if (!after.Equals(before.Trim('.', ' '), StringComparison.OrdinalIgnoreCase))
        {
            main["Extension"] = after.ToLowerInvariant();
            foreach (var row in rows.Where(r => r.Table is "Verb" or "MIME" && r["Extension_"] == before)) row["Extension_"] = main["Extension"];
        }

        if (a.FileId.Length > 0 && files.TryGetValue(a.FileId, out var file) && a.FileId != a.Imported.KeyFile)
        {
            if (FileComponent(a.FileId, "An association") is var component && component == main["Component_"])
                Diagnostics.Add(new(Severity.Warning, $"'{file.Name}' is installed together with another program, and Windows Installer opens .{after} files with that one.", "associations", a.Id, PackageFormats.Msi));
            (main["Component_"], main["Feature_"]) = (component, file.FeatureId.Length > 0 ? file.FeatureId : DefaultFeature);
        }

        var (oldType, newType) = (main["MIME_"] ?? "", a.ContentType.Trim());
        if (oldType != newType)
        {
            rows.RemoveAll(r => r.Table == "MIME" && r["ContentType"] == oldType);
            main["MIME_"] = newType;
            if (newType.Length > 0) rows.Add(NewRow("MIME", newType, main["Extension"], null));
        }

        var (oldId, newId) = (main["ProgId_"] ?? "", a.ProgId.Trim());
        // The name of a type is where its description and icon are, so it cannot be without one.
        if (newId.Length == 0 && (oldId.Length > 0 || a.Description.Length > 0)) newId = Names.MsiIdentifier($"{project.Product.Name}.{main["Extension"]}").Replace('_', '.');
        main["ProgId_"] = newId;
        var type = rows.FirstOrDefault(r => r.Table == "ProgId" && r["ProgId"] == oldId);
        if (type is null && newId.Length > 0 && (oldId != newId || a.Description.Length > 0)) rows.Add(type = NewRow("ProgId", newId, null, null, null, null, null));
        if (type is not null)
        {
            type["ProgId"] = newId;
            if (oldId != newId) { type["Class_"] = null; foreach (var child in rows.Where(r => r.Table == "ProgId" && r["ProgId_Parent"] == oldId)) child["ProgId_Parent"] = newId; }
            type["Description"] = a.Description;
        }

        if (MainVerb(rows) is { } verb) verb["Argument"] = a.Arguments;
        else if (a.Arguments.Length > 0) rows.Add(NewRow("Verb", main["Extension"], "open", "0", null, a.Arguments));

        foreach (var row in rows) yield return (row, !original.Any(o => o.Table == row.Table && o.Values.SequenceEqual(row.Values)));
    }

    private static ImportedRow NewRow(string table, params string?[] values) => new() { Table = table, Columns = [.. MsiSchema.Tables[table].Select(c => $"{(c.IsKey ? "*" : "")}{c.Name}={c.Definition}")], Values = [.. values] };

    /// <summary>What happens on a double click: the action with the lowest number.</summary>
    internal static ImportedRow? MainVerb(IEnumerable<ImportedRow> rows) => rows.Where(r => r.Table == "Verb").OrderBy(r => int.TryParse(r["Sequence"], out var n) ? n : int.MaxValue).FirstOrDefault();
}
