using System.Globalization;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi.Building;

namespace OpenPackager.Msi;

// Making the new transform: the changes that stay are made in a copy of the new package, and the difference is the transform.
public sealed partial class TransformReview
{
    /// <summary>Writes a transform for the new version, with the cabinets it needs next to it.</summary>
    public ReviewResult Save(string path, IProgress<BuildProgress>? progress = null)
    {
        path = Path.GetFullPath(path);
        if (string.Equals(path, newPath, StringComparison.OrdinalIgnoreCase)) throw new BuildException("Choose a different file name for the transform.");
        progress?.Report(new("Making the changes in the new version", 0.1));
        var copy = Path.Combine(work, "result.msi");
        var result = SaveCustomized(copy, Path.GetDirectoryName(path)!);
        progress?.Report(new("Writing the transform", 0.8));
        using (var changed = MsiDatabase.Open(copy))
        using (var reference = MsiDatabase.Open(newPath))
        {
            var temp = path + ".saving";
            if (!changed.GenerateTransform(reference, temp)) { File.Delete(temp); throw new BuildException("There is nothing to save: with these choices the transform would be empty."); }
            File.Move(temp, path, true);
        }
        File.Delete(copy);
        progress?.Report(new($"Saved {path}", 1));
        return result with { Path = path };
    }

    /// <summary>Writes the new version with the changes already in it.</summary>
    /// <param name="cabinetFolder">Where the cabinets with added files go.</param>
    public ReviewResult SaveCustomized(string path, string cabinetFolder)
    {
        if (items.FirstOrDefault(i => i is { NeedsDecision: true, Keep: null }) is { } open) throw new BuildException($"Decide first what happens to '{open.Title}'.");
        var editor = new Editor(this);
        editor.Run();
        File.Copy(newPath, path, true);
        File.SetAttributes(path, FileAttributes.Normal);
        using (var database = MsiDatabase.Open(path, MsiOpenMode.Transact))
        using (var customized = MsiDatabase.Open(minePath))
        {
            editor.Write(database, customized);
            database.Commit();
        }
        var cabinets = new List<string>();
        foreach (var name in editor.Cabinets)
        {
            var target = Path.Combine(cabinetFolder, name);
            if (cabinetFolders.Select(f => Path.Combine(f, name)).FirstOrDefault(File.Exists) is not { } source) editor.Notes.Add($"The cabinet {name} with the files that you added was not found. Put it next to the new MSI yourself.");
            else if (!string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) File.Copy(source, target, true);
            cabinets.Add(name);
        }
        return new(path, [.. editor.Notes.Distinct()], cabinets);
    }

    /// <summary>The rows of the new package while the changes are made.</summary>
    private sealed class Editor(TransformReview review)
    {
        private readonly Snapshot old = review.old, mine = review.mine, now = review.now;
        private readonly RowMap map = review.map;
        private readonly Dictionary<string, Table> tables = review.now.Tables.ToDictionary(t => t.Key, t => new Table(t.Value.Columns, t.Value.Rows.ToDictionary(r => r.Key, r => (object?[])r.Value.Clone(), StringComparer.Ordinal)), StringComparer.Ordinal);
        /// <summary>Rows that this made, so only they are taken out again when something is missing.</summary>
        private readonly HashSet<(string Table, string Key)> made = [];
        /// <summary>New and replaced files with the place they had in the old transform's cabinets.</summary>
        private readonly Dictionary<string, int> files = new(StringComparer.Ordinal);
        /// <summary>Marks data that comes from the customized package.</summary>
        private sealed record Copied(string Table, string Name);

        public List<string> Notes { get; } = [];
        public List<string> Cabinets { get; } = [];

        private Table Get(string name)
        {
            if (!tables.TryGetValue(name, out var table)) tables[name] = table = new(mine.Tables[name].Columns, new(StringComparer.Ordinal));
            return table;
        }
        private bool Has(string table, string id) => tables.TryGetValue(table, out var t) && t.Rows.ContainsKey(MsiRow.KeyOf([id]));
        private static string KeyOf(string id) => MsiRow.KeyOf([id]);

        /// <summary>A row of the customized package in the order of columns and with the names of the new one.</summary>
        private object?[] Convert(string name, string mineKey)
        {
            var from = mine.Tables[name];
            var row = map.Row(name, from.Columns, from.Rows[mineKey]);
            for (var i = 0; i < row.Length; i++) if (row[i] is StreamMarker) row[i] = new Copied(name, mine.NameOf(name, mineKey));
            return [.. Get(name).Columns.Select(c => from.IndexOf(c.Name) is >= 0 and var i ? row[i] : null)];
        }

        private void Put(string name, object?[] row)
        {
            var table = Get(name);
            var key = table.KeyOf(row);
            table.Rows[key] = row;
            made.Add((name, key));
        }

        public void Run()
        {
            var kept = review.items.Where(i => i.Keep == true && i.Status != ReviewStatus.AlreadyThere && i.Table is not "Media").ToList();
            foreach (var item in kept.Where(i => i.Kind == ChangeKind.Removed && !i.IsDetail)) tables[item.Table].Rows.Remove(item.NewKey);
            foreach (var item in kept.Where(i => i.Kind == ChangeKind.Changed)) Change(item);
            foreach (var item in kept.Where(i => i.Kind == ChangeKind.Added)) Add(item);
            RemoveSupport(kept.Where(i => i.Kind == ChangeKind.Removed && i.IsDetail).ToList());
            BringNeeds();
            Prune();
            NumberFiles();
            foreach (var name in Sequences) PlaceActions(name, kept);
            ReportLeftovers();
        }

        private static object? Value(ReviewItem item) => item.Edited is not { } text ? item.Value : text.Length == 0 ? null
            : !item.IsNumber ? text : int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : throw new BuildException($"'{text}' is not a number. It is needed for {item.Title}.");

        private void Change(ReviewItem item)
        {
            if (item is { Table: "File", Column: null }) { if (item.Status != ReviewStatus.Missing) ReplaceFile(item.NewKey, item.MineKey); return; }
            var table = Get(item.Table);
            if (!table.Rows.TryGetValue(item.NewKey, out var row) || item.Status == ReviewStatus.Missing)
            {
                if (item.Status != ReviewStatus.Missing) return; // Its row went with another change.
                row = Convert(item.Table, item.MineKey);
                Put(item.Table, row);
            }
            if (item.Column is null || item is { Column: "Sequence" } && Sequences.Contains(item.Table) || table.IndexOf(item.Column) is not (>= 0 and var index)) return;
            row[index] = item.Column == "Data" ? new Copied(item.Table, mine.NameOf(item.Table, item.MineKey)) : Value(item);
        }

        private void Add(ReviewItem item)
        {
            if (item.Table == "_Validation") return; // Comes with its table, see Write.
            var row = Convert(item.Table, item.MineKey);
            var table = Get(item.Table);
            if (item.CanEdit) row[table.IndexOf(item.Column!)] = Value(item);
            if (table.Rows.TryGetValue(item.NewKey, out var theirs))
            {
                if (item.Table == "File") { ReplaceFile(item.NewKey, item.MineKey); return; }
                // The new version's own row takes over what this one does, and stays where it is.
                foreach (var (column, i) in Compared(item.Table, table)) theirs[i] = row[i];
                return;
            }
            Put(item.Table, row);
            if (item.Table == "File") files[(string)row[0]!] = mine.Cell("File", item.MineKey, "Sequence") as int? ?? 0;
        }

        /// <summary>The cabinet knows the file by the name it had, so the new version's file takes that name.</summary>
        private void ReplaceFile(string newKey, string mineKey)
        {
            var table = tables["File"];
            if (!table.Rows.Remove(newKey, out var row)) return;
            var (theirs, own) = (now.NameOf("File", newKey), mine.NameOf("File", mineKey));
            foreach (var column in new[] { "FileSize", "Version", "Language" }) row[table.IndexOf(column)] = mine.Cell("File", mineKey, column);
            row[0] = own;
            table.Rows[KeyOf(own)] = row;
            files[own] = mine.Cell("File", mineKey, "Sequence") as int? ?? 0;
            if (tables.TryGetValue("MsiFileHash", out var hashes)) hashes.Rows.Remove(newKey);
            if (mine.Find("MsiFileHash", mineKey) is not null) { var hash = Convert("MsiFileHash", mineKey); hash[0] = own; Get("MsiFileHash").Rows[KeyOf(own)] = hash; }
            if (own == theirs) return;
            foreach (var (name, other) in tables)
                foreach (var (key, cells) in other.Rows.ToList())
                {
                    var changed = false;
                    for (var i = 0; i < cells.Length; i++)
                    {
                        if (cells[i] is not string text) continue;
                        var value = RowMap.Target(name, other.Columns, cells, i) == "File" ? text == theirs ? own : text : text.Replace($"[#{theirs}]", $"[#{own}]").Replace($"[!{theirs}]", $"[!{own}]");
                        if (value != text) (cells[i], changed) = (value, true);
                    }
                    if (changed && other.KeyOf(cells) is var now && now != key) { other.Rows.Remove(key); other.Rows[now] = cells; }
                }
        }

        private static readonly string[] Hanging = ["FeatureComponents", "CreateFolder", "MsiFileHash", "RemoveFile", "_Validation", "MsiShortcutProperty", "MsiAssembly", "MsiAssemblyName"];

        /// <summary>Components and the like go with what they were for, unless the new version uses them for something else, or somebody decided to keep that.</summary>
        private void RemoveSupport(List<ReviewItem> removed)
        {
            var users = tables.Where(t => !Hanging.Contains(t.Key)).SelectMany(t => t.Value.Rows.Values.SelectMany(r => RowMap.Needs(t.Key, t.Value.Columns, r))).ToHashSet();
            foreach (var item in removed.Where(i => i.Table is "Component" or "Directory" or "Binary" or "Icon"))
                if (!users.Contains((item.Table, now.NameOf(item.Table, item.NewKey)))) tables[item.Table].Rows.Remove(item.NewKey);
            foreach (var item in removed.Where(i => i.Table is not ("Component" or "Directory" or "Binary" or "Icon")))
            {
                var table = tables[item.Table];
                if (!table.Rows.TryGetValue(item.NewKey, out var row)) continue;
                var before = old.Tables[item.Table];
                var wentWith = RowMap.Needs(item.Table, before.Columns, before.Rows[item.MineKey]).Where(n => mine.Find(n.Table, KeyOf(n.Id)) is null).ToList();
                if (wentWith.Count == 0 || RowMap.Needs(item.Table, table.Columns, row).Any(n => !Has(n.Table, n.Id))) table.Rows.Remove(item.NewKey);
            }
        }

        private string? MainFeature => tables.GetValueOrDefault("Feature") is { } t ? t.Rows.Values.Where(r => r[t.IndexOf("Level")] is > 0).OrderBy(r => r[t.IndexOf("Feature_Parent")] is null ? 0 : 1).ThenBy(r => r[t.IndexOf("Level")] as int?).ThenBy(r => r[t.IndexOf("Display")] as int? ?? int.MaxValue).Select(r => r[0] as string).FirstOrDefault() : null;

        /// <summary>Adds folders, components and data that the new version dropped and that a change still needs.</summary>
        private void BringNeeds()
        {
            var open = new Queue<(string Table, string Key)>(made);
            while (open.TryDequeue(out var next))
            {
                var table = tables[next.Table];
                if (!table.Rows.TryGetValue(next.Key, out var row)) continue;
                foreach (var (target, id) in RowMap.Needs(next.Table, table.Columns, row).ToList())
                {
                    if (Has(target, id)) continue;
                    if (target == "Feature")
                    {
                        if (MainFeature is not { } main) continue;
                        // Something of its own for a feature that is gone goes into the main one.
                        for (var i = 0; i < row.Length; i++) if (row[i] as string == id && RowMap.Target(next.Table, table.Columns, row, i) == "Feature") row[i] = main;
                        table.Rows.Remove(next.Key);
                        made.Remove(next);
                        if (!table.Rows.ContainsKey(table.KeyOf(row))) Put(next.Table, row);
                        Notes.Add($"The feature {id} is not in the new version, so what your transform added to it is now part of {(tables["Feature"].Rows[KeyOf(main)][tables["Feature"].IndexOf("Title")] as string is { Length: > 0 } title ? title : main)}.");
                        continue;
                    }
                    if (target is not ("Directory" or "Component" or "Binary" or "Icon") || review.Source(target, id) is not { } source) continue;
                    var added = Convert(target, source.Key);
                    if (target == "Component" && old.Find("Component", source.Key) is not null)
                    {
                        // Under its old identity Windows would take it for the part of the old version.
                        added[tables[target].IndexOf("ComponentId")] = PackageProject.NewGuid();
                        if (added[tables[target].IndexOf("KeyPath")] is string path && !Has(RowMap.Target(target, tables[target].Columns, added, tables[target].IndexOf("KeyPath")) ?? "File", path)) added[tables[target].IndexOf("KeyPath")] = null;
                    }
                    Put(target, added);
                    open.Enqueue((target, KeyOf(id)));
                    if (target != "Component" || !mine.Tables.TryGetValue("FeatureComponents", out var links)) continue;
                    foreach (var link in links.Rows.Keys.Where(k => mine.Text("FeatureComponents", k, "Component_") == mine.NameOf("Component", source.Key)))
                    {
                        var connection = Convert("FeatureComponents", link);
                        Put("FeatureComponents", connection);
                        open.Enqueue(("FeatureComponents", tables["FeatureComponents"].KeyOf(connection)));
                    }
                }
            }
        }

        /// <summary>Takes out what cannot work, and components that are for nothing.</summary>
        private void Prune()
        {
            for (var again = true; again;)
            {
                again = false;
                foreach (var (name, key) in made.ToList())
                {
                    var table = tables[name];
                    if (!table.Rows.TryGetValue(key, out var row)) { made.Remove((name, key)); continue; }
                    var action = Sequences.Contains(name) && row[0] is string id && mine.Find("CustomAction", KeyOf(id)) is not null && !Has("CustomAction", id) ? ("CustomAction", id) : default((string Table, string Id)?);
                    var missing = action ?? RowMap.Needs(name, table.Columns, row).Select(n => ((string Table, string Id)?)n).FirstOrDefault(n => !Has(n!.Value.Table, n.Value.Id));
                    var isUnused = name == "Component" && !tables.Any(t => t.Key != "FeatureComponents" && t.Key != "Component" && t.Value.Rows.Values.Any(r => RowMap.Needs(t.Key, t.Value.Columns, r).Contains(("Component", (string)row[0]!))));
                    if (missing is null && !isUnused) continue;
                    if (missing is { } what && !Supporting.Contains(name)) Notes.Add($"{SectionOf(name)}: {string.Join(", ", table.Keys(row))} was left out, because it needs {what.Id} ({what.Table}).");
                    table.Rows.Remove(key);
                    made.Remove((name, key));
                    again = true;
                }
            }
            foreach (var id in files.Keys.Where(f => !Has("File", f)).ToList()) files.Remove(id);
        }

        /// <summary>Added files come after the new version's own, in cabinets of their own.</summary>
        private void NumberFiles()
        {
            if (files.Count == 0) return;
            var (table, media) = (tables["File"], Get("Media"));
            var sequence = table.IndexOf("Sequence");
            var (disk, end, cabinet) = (media.IndexOf("DiskId"), media.IndexOf("LastSequence"), media.IndexOf("Cabinet"));
            var last = Math.Max(now.Keys("File").Select(k => now.Cell("File", k, "Sequence") as int? ?? 0).DefaultIfEmpty().Max(), media.Rows.Values.Select(r => r[end] as int? ?? 0).DefaultIfEmpty().Max());
            var nextDisk = media.Rows.Values.Select(r => r[disk] as int? ?? 0).DefaultIfEmpty().Max() + 1;
            var own = mine.Keys("Media").Where(k => old.Find("Media", k) is null).OrderBy(k => mine.Cell("Media", k, "LastSequence") as int?).ToList();
            var ordered = files.OrderBy(f => f.Value).ToList();
            // Without a cabinet of the transform's own, files are loose next to the MSI and belong to the last disk.
            var loose = ordered.Where(f => own.All(k => f.Value > (mine.Cell("Media", k, "LastSequence") as int? ?? 0)) || own.Count > 0 && mine.Keys("Media").Except(own).Any(k => (mine.Cell("Media", k, "LastSequence") as int? ?? 0) >= f.Value)).ToList();
            foreach (var f in loose) table.Rows[KeyOf(f.Key)][sequence] = ++last;
            if (loose.Count > 0 && media.Rows.Values.MaxBy(r => r[end] as int? ?? 0) is { } final) final[end] = last;
            foreach (var k in own)
            {
                var limit = mine.Cell("Media", k, "LastSequence") as int? ?? 0;
                var part = ordered.Except(loose).Where(f => f.Value <= limit).ToList();
                foreach (var f in part) { table.Rows[KeyOf(f.Key)][sequence] = ++last; ordered.Remove(f); }
                if (part.Count == 0) continue;
                var row = Convert("Media", k);
                (row[disk], row[end]) = (nextDisk++, last);
                media.Rows[media.KeyOf(row)] = row;
                if (row[cabinet] is string { Length: > 0 } name) { if (name[0] != '#') Cabinets.Add(name); else Notes.Add($"The files that you added are in {name[1..]}, inside the customized MSI. A transform cannot carry them."); }
            }
        }

        /// <summary>Puts actions between the same neighbours that they had, because the numbers differ from version to version.</summary>
        private void PlaceActions(string name, List<ReviewItem> kept)
        {
            if (!mine.Tables.TryGetValue(name, out var from) || !tables.TryGetValue(name, out var table)) return;
            var (theirs, own) = (table.IndexOf("Sequence"), from.IndexOf("Sequence"));
            var moved = kept.Where(i => i.Table == name && (i.Kind == ChangeKind.Added || i.Column is "Sequence" || i.Status == ReviewStatus.Missing)).Select(i => i.NewKey).Where(table.Rows.ContainsKey).ToHashSet(StringComparer.Ordinal);
            if (moved.Count == 0) return;
            var order = from.Rows.Where(r => r.Value[own] is > 0).OrderBy(r => (int)r.Value[own]!).Select(r => r.Key).ToList();
            var placed = table.Rows.Where(r => !moved.Contains(r.Key) && r.Value[theirs] is > 0).ToDictionary(r => r.Key, r => (int)r.Value[theirs]!, StringComparer.Ordinal);
            foreach (var key in order.Where(moved.Contains))
            {
                var number = (int)from.Rows[key][own]!;
                var index = order.IndexOf(key);
                var before = order.Take(index).LastOrDefault(placed.ContainsKey) is { } p ? placed[p] : 0;
                var after = order.Skip(index + 1).FirstOrDefault(placed.ContainsKey) is { } n ? placed[n] : int.MaxValue;
                if (number <= before || number >= after || placed.ContainsValue(number))
                {
                    number = before + 1;
                    // Make room where there is none.
                    var shifted = new Dictionary<string, int>(StringComparer.Ordinal);
                    for (var at = number; placed.Where(x => x.Value == at).Select(x => x.Key).ToList() is { Count: > 0 } there; at++)
                            foreach (var k in there) shifted[k] = at + 1;
                    foreach (var (k, value) in shifted) placed[k] = value;
                }
                placed[key] = number;
            }
            foreach (var (key, number) in placed) table.Rows[key][theirs] = number;
        }

        /// <summary>What the new version uses although the transform removes it.</summary>
        private void ReportLeftovers()
        {
            foreach (var (name, table) in tables)
                foreach (var (key, row) in table.Rows.ToList())
                    foreach (var (target, id) in RowMap.Needs(name, table.Columns, row))
                    {
                        if (Has(target, id) || now.Find(target, KeyOf(id)) is null) continue;
                        if (Supporting.Contains(name)) { table.Rows.Remove(key); break; }
                        Notes.Add($"{SectionOf(name)}: {string.Join(", ", table.Keys(row))} in the new version uses {id}, which your transform removes. Check whether it should go too.");
                    }
        }

        // ---- Writing ---------------------------------------------------------------------------------------------------------

        public void Write(MsiDatabase database, MsiDatabase customized)
        {
            foreach (var (name, table) in tables.OrderBy(t => t.Key == "_Validation"))
            {
                var before = now.Tables.GetValueOrDefault(name);
                if (before is null)
                {
                    if (table.Rows.Count == 0) continue;
                    database.CreateTable(name, table.Columns);
                    if (tables.TryGetValue("_Validation", out var checks) && mine.Tables.TryGetValue("_Validation", out var own))
                        database.Insert("_Validation", checks.Columns, own.Rows.Values.Where(r => r[0] as string == name && !checks.Rows.ContainsKey(own.KeyOf(r))).Select(r => checks.Columns.Select(c => own.IndexOf(c.Name) is >= 0 and var i ? r[i] : null).ToArray()));
                }
                foreach (var (key, row) in before?.Rows ?? [])
                    if (!table.Rows.ContainsKey(key)) database.Delete(name, table.Columns, table.Keys(row));
                foreach (var (key, row) in table.Rows)
                {
                    if (before?.Rows.GetValueOrDefault(key) is not { } original) { database.Insert(name, table.Columns, [[.. row.Select(Load)]]); continue; }
                    for (var i = 0; i < row.Length; i++)
                        if (!table.Columns[i].IsKey && !Equals(row[i], original[i])) database.Update(name, table.Columns, table.Keys(row), table.Columns[i].Name, Load(row[i]));
                }
            }

            object? Load(object? value)
            {
                if (value is not Copied data) return value;
                var path = Path.Combine(review.work, Guid.NewGuid().ToString("N") + ".bin");
                return customized.ExtractStream($"SELECT `Data` FROM {MsiDatabase.Quote(data.Table)} WHERE `Name` = ?", path, data.Name) ? new StreamFile(path) : null;
            }
        }
    }
}
