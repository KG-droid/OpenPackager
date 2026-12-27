using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi.Building;

namespace OpenPackager.Msi;

public enum ReviewStatus
{
    /// <summary>The new version left this alone, so the change can stay as it is.</summary>
    Fits,
    /// <summary>The new version is already the way the transform wants it.</summary>
    AlreadyThere,
    /// <summary>The new version changed the same thing.</summary>
    Conflict,
    /// <summary>What the transform changes, or what it needs, is not in the new version, but can be added again.</summary>
    Missing,
    /// <summary>What the transform changes, or what it needs, is not in the new version, and nothing can bring it back.</summary>
    Gone
}

/// <summary>One change that a transform makes, held against a new version of the package.</summary>
public sealed class ReviewItem
{
    internal string Table = "", MineKey = "", NewKey = "";
    /// <summary>Null for a whole row.</summary>
    internal string? Column;
    internal object? Value;
    internal bool IsNumber;

    /// <summary>The page or the table that it belongs to, such as Registry.</summary>
    public string Section { get; internal set; } = "";
    public string Title { get; internal set; } = "";
    public ChangeKind Kind { get; internal set; }
    public ReviewStatus Status { get; internal set; }
    /// <summary>Why it needs a look. Empty when it fits.</summary>
    public string Reason { get; internal set; } = "";
    /// <summary>What it was in the old version, what the transform makes of it, and what it is in the new version. Null when it is not there at all.</summary>
    public string? Old { get; internal set; }
    public string? Mine { get; internal set; }
    public string? New { get; internal set; }
    /// <summary>Whether another value than <see cref="Mine"/> can be given.</summary>
    public bool CanEdit { get; internal set; }
    public bool CanKeep => Status != ReviewStatus.Gone;
    /// <summary>Rows that only support others, such as a component. They need no attention.</summary>
    public bool IsDetail { get; internal set; }
    public bool NeedsDecision => Status is ReviewStatus.Conflict or ReviewStatus.Missing;

    /// <summary>True to make the change in the new version too, false to leave the new version as the vendor made it, null while nobody has decided.</summary>
    public bool? Keep { get; set; }
    /// <summary>A value to use instead of the transform's own.</summary>
    public string? Edited { get; set; }
}

/// <summary>Something in the new version that nobody could have considered when the transform was made.</summary>
public sealed record ReviewNews(string Section, string Title, string Detail);

/// <param name="Notes">What was left out or adapted.</param>
/// <param name="Cabinets">Files that have to be next to the MSI together with the transform.</param>
public sealed record ReviewResult(string Path, IReadOnlyList<string> Notes, IReadOnlyList<string> Cabinets);

/// <summary>
/// Moves a transform to a new version of the package it was made for. A transform is a list of changes to rows, so it can be compared
/// with what the vendor changed in the same rows. What only one of them touched is taken over. The rest is for somebody to decide.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class TransformReview : IDisposable
{
    private readonly string work;
    private readonly string minePath, newPath;
    private readonly string[] cabinetFolders;
    private readonly Snapshot old, mine, now;
    private readonly RowMap map;
    private readonly List<ReviewItem> items = [];

    public IReadOnlyList<ReviewItem> Items => items;
    public IReadOnlyList<ReviewNews> News { get; private set; } = [];
    public string OldVersion => old.Property("ProductVersion");
    public string NewVersion => now.Property("ProductVersion");
    /// <summary>True when both packages are different products, which usually means that the wrong file was chosen.</summary>
    public bool IsOtherProduct => old.Property("UpgradeCode") != now.Property("UpgradeCode") && old.Property("ProductName") != now.Property("ProductName");

    public static TransformReview Open(string oldMsi, string transform, string newMsi, IProgress<BuildProgress>? progress = null)
    {
        if (string.Equals(Path.GetFullPath(oldMsi), Path.GetFullPath(newMsi), StringComparison.OrdinalIgnoreCase)) throw new BuildException("Choose the new version of the MSI, not the one that the transform was made for.");
        var folder = NewFolder();
        try
        {
            var copy = Path.Combine(folder, "customized.msi");
            new WorkProgress(WorkProgress.Part(progress, 0, 0.5), "Reading the packages", new FileInfo(oldMsi).Length).Copy(oldMsi, copy);
            File.SetAttributes(copy, FileAttributes.Normal);
            using (var database = MsiDatabase.Open(copy, MsiOpenMode.Transact))
            {
                try { database.ApplyTransform(transform); }
                catch (MsiException ex) { throw new BuildException($"{Path.GetFileName(transform)} cannot be applied to {Path.GetFileName(oldMsi)}. Choose the MSI that it was made for.\n\n{ex.Message}"); }
                database.Commit();
            }
            return new(folder, oldMsi, copy, newMsi, [Path.GetDirectoryName(Path.GetFullPath(transform))!, Path.GetDirectoryName(Path.GetFullPath(oldMsi))!], progress);
        }
        catch { Delete(folder); throw; }
    }

    /// <summary>The same for a customized copy of the old package in place of a transform.</summary>
    public static TransformReview Compare(string oldMsi, string customizedMsi, string newMsi) => new(NewFolder(), oldMsi, customizedMsi, newMsi, [Path.GetDirectoryName(Path.GetFullPath(customizedMsi))!], null);

    private static string NewFolder() => Directory.CreateTempSubdirectory("opkg-review-").FullName;

    private TransformReview(string work, string oldMsi, string customizedMsi, string newMsi, string[] cabinetFolders, IProgress<BuildProgress>? progress)
    {
        try
        {
            (this.work, minePath, newPath, this.cabinetFolders) = (work, Path.GetFullPath(customizedMsi), Path.GetFullPath(newMsi), cabinetFolders);
            progress?.Report(new("Comparing", 0.6));
            using (var a = MsiDatabase.Open(oldMsi))
            using (var b = MsiDatabase.Open(customizedMsi))
            using (var c = MsiDatabase.Open(newMsi))
            {
                (old, mine, now) = (new(a), new(b), new(c));
                map = new RowMap(old, mine, now);
                progress?.Report(new("Comparing", 0.8));
                Analyse(a, b, c);
            }
            FindNews();
        }
        catch { Dispose(); throw; }
    }

    public void Dispose() => Delete(work);
    private static void Delete(string folder) { try { Directory.Delete(folder, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }

    // ---- What is in a package ---------------------------------------------------------------------------------------------

    internal sealed record Table(IReadOnlyList<MsiColumn> Columns, Dictionary<string, object?[]> Rows)
    {
        public int IndexOf(string column) { for (var i = 0; i < Columns.Count; i++) if (Columns[i].Name == column) return i; return -1; }
        public object?[] Keys(object?[] row) => [.. row.Where((_, i) => Columns[i].IsKey)];
        public string KeyOf(object?[] row) => MsiRow.KeyOf(Keys(row));
    }

    internal sealed class Snapshot
    {
        public Dictionary<string, Table> Tables { get; } = new(StringComparer.Ordinal);

        public Snapshot(MsiDatabase database)
        {
            foreach (var name in database.GetTables().Where(t => !t.StartsWith('_') || t == "_Validation"))
            {
                var columns = database.GetColumns(name);
                var table = new Table(columns, new(StringComparer.Ordinal));
                // Windows Installer does not tell an empty text from none.
                foreach (var row in database.ReadTable(name)) table.Rows[MsiRow.KeyOf(row.Keys)] = [.. row.Values.Select(v => v is "" ? null : v)];
                Tables[name] = table;
            }
        }

        public object?[]? Find(string table, string key) => Tables.TryGetValue(table, out var t) && t.Rows.TryGetValue(key, out var row) ? row : null;
        public object? Cell(string table, string key, string column) => Tables.TryGetValue(table, out var t) && t.Rows.TryGetValue(key, out var row) && t.IndexOf(column) is >= 0 and var i ? row[i] : null;
        public string Text(string table, string key, string column) => Cell(table, key, column)?.ToString() ?? "";
        public string Property(string name) => Text("Property", MsiRow.KeyOf([name]), "Value");
        public IEnumerable<string> Keys(string table) => Tables.TryGetValue(table, out var t) ? t.Rows.Keys : [];
        public string NameOf(string table, string key) => Tables[table].Rows[key] is var row && Tables[table].Keys(row) is [string id] ? id : key;

        private Dictionary<string, string>? folders;
        /// <summary>Where a folder is, for example ProgramFilesFolder\Contoso\bin.</summary>
        public string Folder(string id)
        {
            folders ??= new(StringComparer.Ordinal);
            if (folders.TryGetValue(id, out var known)) return known;
            folders[id] = id; // For folders that lead back to themselves.
            var key = MsiRow.KeyOf([id]);
            var parent = Text("Directory", key, "Directory_Parent");
            if (parent.Length == 0 || parent == id || WellKnownFolders.Find(id) is not null) return id;
            var name = MsiReader.LongName(Text("Directory", key, "DefaultDir").Split(':')[0]);
            return folders[id] = Folder(parent) + (name == "." ? "" : "\\" + name);
        }

        public string FilePath(string key) => Folder(Text("Component", MsiRow.KeyOf([Cell("File", key, "Component_")]), "Directory_")) + "\\" + MsiReader.LongName(Text("File", key, "FileName"));
        public string RegistryPath(string key) => $"{Text("Registry", key, "Root") switch { "0" => "HKCR", "1" => "HKCU", "2" => "HKLM", "3" => "HKU", _ => "HKMU" }}\\{Text("Registry", key, "Key")}\\{(Text("Registry", key, "Name") is { Length: > 0 } name ? name : "(Default)")}";
    }

    // ---- Which row of the new version is which of the old one ----------------------------------------------------------------

    /// <summary>
    /// Many tools give rows new names with every build. What a row stands for, such as the path of a file, shows which ones belong together.
    /// </summary>
    internal sealed partial class RowMap
    {
        [GeneratedRegex(@"\d+(?:[._]\d+)*")] private static partial Regex Numbers();
        [GeneratedRegex(@"\[([#!$]?)([A-Za-z_][^\[\]\\]*)\]")] private static partial Regex References();
        [GeneratedRegex(@"([$?&!])([A-Za-z_][\w.]*)")] private static partial Regex States();

        private readonly Dictionary<(string Table, string Id), string> ids = [];
        // Rows whose name means something else in the new version.
        private readonly HashSet<(string Table, string Id)> unrelated = [];

        public RowMap(Snapshot old, Snapshot mine, Snapshot now)
        {
            // Folders first, because files and shortcuts are known by them, and components by their files.
            Match("Directory", (s, k) => s.Folder(s.NameOf("Directory", k)));
            Match("File", (s, k) => s.FilePath(k));
            Match("Component", (s, k) => s.Text("Component", k, "ComponentId"), (s, k) => s.Find("File", MsiRow.KeyOf([s.Text("Component", k, "KeyPath")])) is not null ? s.FilePath(MsiRow.KeyOf([s.Text("Component", k, "KeyPath")])) : "");
            Match("Registry", (s, k) => s.RegistryPath(k), strict: true);
            Match("Shortcut", (s, k) => s.Folder(s.Text("Shortcut", k, "Directory_")) + "\\" + MsiReader.LongName(s.Text("Shortcut", k, "Name")));
            Match("Feature", (s, k) => s.Text("Feature", k, "Title"));
            Match("ServiceInstall", (s, k) => s.Text("ServiceInstall", k, "Name"));
            Match("ServiceControl", (s, k) => s.Text("ServiceControl", k, "Name") + "|" + s.Text("ServiceControl", k, "Event"));
            Match("Environment", (s, k) => s.Text("Environment", k, "Name").TrimStart('=', '+', '-', '!', '*') + "|" + s.Text("Environment", k, "Value"));

            void Match(string table, Func<Snapshot, string, string> identity, Func<Snapshot, string, string>? second = null, bool strict = false)
            {
                // The transform's own rows count too: the vendor may have added the same thing since.
                var ours = mine.Keys(table).Select(k => (Key: k, In: old.Find(table, k) is null ? mine : old)).Concat(old.Keys(table).Where(k => mine.Find(table, k) is null).Select(k => (Key: k, In: old))).ToList();
                var free = now.Keys(table).ToHashSet(StringComparer.Ordinal);
                var open = ours.ToList();
                foreach (var row in ours.Where(r => free.Contains(r.Key) && identity(r.In, r.Key) is { Length: > 0 } name && name.Equals(identity(now, r.Key), StringComparison.OrdinalIgnoreCase))) { free.Remove(row.Key); open.Remove(row); }
                foreach (var name in second is null ? [identity] : new[] { identity, second })
                    foreach (var loose in new[] { false, true })
                    {
                        string Name(Snapshot s, string k) => name(s, k).ToLowerInvariant() is var text && loose ? Numbers().Replace(text, "#") : text;
                        var there = free.Select(k => (Key: k, Name: Name(now, k))).Where(r => r.Name.Length > 0).GroupBy(r => r.Name).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First().Key);
                        foreach (var group in open.Select(o => (Row: o, Name: Name(o.In, o.Key))).Where(r => r.Name.Length > 0).GroupBy(r => r.Name).Where(g => g.Count() == 1).ToList())
                        {
                            var row = group.First().Row;
                            if (!there.TryGetValue(group.Key, out var key)) continue;
                            // The same name and nearly the same meaning is more likely than another name.
                            if (loose && free.Contains(row.Key) && row.Key != key) continue;
                            free.Remove(key);
                            open.Remove(row);
                            if (key != row.Key) ids[(table, old.Find(table, row.Key) is null ? mine.NameOf(table, row.Key) : old.NameOf(table, row.Key))] = now.NameOf(table, key);
                        }
                    }
                // Numbered rows, such as Registry12, mean something else in every version.
                foreach (var row in open.Where(r => now.Find(table, r.Key) is not null))
                {
                    var id = row.In.NameOf(table, row.Key);
                    if (ids.ContainsKey((table, id)) || free.Contains(row.Key) && !strict && old.Find(table, row.Key) is not null) continue;
                    // What the transform added gets another name. A file cannot: it has the same name in its cabinet.
                    if (old.Find(table, row.Key) is null && table is "Registry" or "Component" or "Shortcut" or "Environment" or "Directory") ids[(table, id)] = Unused(table, id);
                    else if (old.Find(table, row.Key) is not null || table == "File") unrelated.Add((table, id));
                }
                string Unused(string table, string id) { for (var i = 2; ; i++) if (Names.MsiIdentifier($"{id}_{i}") is var other && now.Find(table, other) is null && mine.Find(table, other) is null) return other; }
            }
        }

        public string Id(string table, string id) => ids.GetValueOrDefault((table, id), id);
        public bool IsUnrelated(string table, string id) => unrelated.Contains((table, id));

        /// <summary>A row of the old package with the names of the new one.</summary>
        public object?[] Row(string table, IReadOnlyList<MsiColumn> columns, object?[] row)
        {
            var result = (object?[])row.Clone();
            for (var i = 0; i < columns.Count; i++)
                if (row[i] is string text) result[i] = Target(table, columns, row, i) is { } target ? Id(target, text) : Text(text, columns[i].Name is "Condition");
            // What the row itself is called.
            if (columns.Count(c => c.IsKey) == 1 && row[0] is string id && columns[0].IsKey) result[0] = Id(table, id);
            return result;
        }

        public string Text(string text, bool isCondition)
        {
            if (ids.Count == 0) return text;
            text = References().Replace(text, m => $"[{m.Groups[1].Value}{Id(m.Groups[1].Value switch { "#" or "!" => "File", "$" => "Component", _ => "Directory" }, m.Groups[2].Value)}]");
            return isCondition ? States().Replace(text, m => m.Groups[1].Value + Id(m.Groups[1].Value is "$" or "?" ? "Component" : "Feature", m.Groups[2].Value)) : text;
        }

        /// <summary>Everything that has to be there for a row to work.</summary>
        public static IEnumerable<(string Table, string Id)> Needs(string table, IReadOnlyList<MsiColumn> columns, object?[] row)
        {
            for (var i = 0; i < columns.Count; i++)
            {
                if (row[i] is not string text) continue;
                if (Target(table, columns, row, i) is { } target) { if (!(target == table && columns[i].IsKey) && target is not "Dialog") yield return (target, text); }
                else if (!columns[i].IsKey && !(table == "Component" && columns[i].Name == "KeyPath"))
                    foreach (Match m in References().Matches(text)) if (m.Groups[1].Length > 0) yield return (m.Groups[1].Value == "$" ? "Component" : "File", m.Groups[2].Value);
            }
        }

        /// <summary>The table that a cell refers to, or null.</summary>
        public static string? Target(string table, IReadOnlyList<MsiColumn> columns, object?[] row, int index)
        {
            var name = columns[index].Name;
            object? Cell(string column) { for (var i = 0; i < columns.Count; i++) if (columns[i].Name == column) return row[i]; return null; }
            switch (table, name)
            {
                case ("Component", "KeyPath"): return Cell("Attributes") is int attributes ? (attributes & 0x24) switch { 0 => "File", 4 => "Registry", _ => null } : "File";
                case ("CustomAction", "Source"):
                    return Cell("Type") is not int type ? null : (type & 0x3F) switch { 1 or 2 or 5 or 6 => "Binary", 17 or 18 or 21 or 22 => "File", 34 or 35 => "Directory", _ => null };
                case ("Shortcut", "Target"): return row[index] is string text && text.Contains('[') ? null : "Feature";
                // An action in a sequence can also be a dialog or one of Windows Installer's own.
                case (_, "Action"): return null;
                case ("AppSearch" or "Control" or "ControlEvent" or "ControlCondition" or "EventMapping" or "_Validation", _): return null;
            }
            return MsiSchema.GetReferencedTable(table, name) is { } target && target != "Property" ? target : null;
        }
    }

    // ---- Comparing -----------------------------------------------------------------------------------------------------------

    private static readonly string[] Sequences = ["InstallExecuteSequence", "InstallUISequence", "AdminExecuteSequence", "AdminUISequence", "AdvtExecuteSequence"];
    private static readonly HashSet<string> Supporting = new(StringComparer.Ordinal) { "Component", "FeatureComponents", "Directory", "CreateFolder", "Media", "MsiFileHash", "_Validation", "Binary", "Icon", "RemoveFile", "ServiceControl", "MsiServiceConfig", "MsiAssembly", "MsiAssemblyName", "Signature", "RegLocator", "AppSearch", "MsiShortcutProperty" };

    /// <summary>What says nothing about whether a removed row is still the same thing: another version always has other sizes and numbers.</summary>
    private static readonly Dictionary<string, HashSet<string>> Changing = new(StringComparer.Ordinal)
    {
        ["File"] = ["FileName", "FileSize", "Version", "Language", "Sequence", "Attributes"], ["Shortcut"] = ["Icon_", "IconIndex", "Description", "Target", "Arguments", "WkDir"], ["Component"] = ["ComponentId", "Attributes", "Condition", "KeyPath"],
        ["Feature"] = ["Display", "Description", "Title"]
    };

    private static readonly Dictionary<string, string> Sections = new(StringComparer.Ordinal)
    {
        ["Property"] = "Properties", ["Registry"] = "Registry", ["RemoveRegistry"] = "Registry", ["Shortcut"] = "Shortcuts", ["OpenPackagerLink"] = "Junctions and symlinks", ["File"] = "Files", ["MsiFileHash"] = "Files", ["Directory"] = "Folders", ["CreateFolder"] = "Folders", ["Feature"] = "Features", ["ServiceInstall"] = "Services", ["ServiceControl"] = "Services", ["Environment"] = "Environment variables",
        ["CustomAction"] = "Custom actions", ["LaunchCondition"] = "Requirements", ["AppSearch"] = "Requirements", ["RegLocator"] = "Requirements", ["MsiLockPermissionsEx"] = "Permissions", ["LockPermissions"] = "Permissions", ["Upgrade"] = "Upgrades",
        ["InstallExecuteSequence"] = "Order of actions", ["InstallUISequence"] = "Order of actions", ["AdminExecuteSequence"] = "Order of actions", ["AdminUISequence"] = "Order of actions", ["AdvtExecuteSequence"] = "Order of actions"
    };

    private void Analyse(MsiDatabase a, MsiDatabase b, MsiDatabase c)
    {
        foreach (var (name, table) in mine.Tables.OrderBy(t => Array.IndexOf(Order, t.Key) is >= 0 and var i ? i : 99).ThenBy(t => t.Key, StringComparer.Ordinal))
        {
            var before = old.Tables.GetValueOrDefault(name);
            foreach (var (key, row) in table.Rows)
            {
                if (before?.Rows.GetValueOrDefault(key) is not { } original) { Added(name, table, key, row); continue; }
                foreach (var (i, column) in table.Columns.Index())
                {
                    if (column.IsKey || before.IndexOf(column.Name) is not (>= 0 and var j) || Equals(original[j], row[i])) continue;
                    Changed(name, table, key, row, i, original[j]);
                }
            }
            if (before is null) continue;
            foreach (var (key, row) in before.Rows) if (!table.Rows.ContainsKey(key)) Removed(name, before, key, row);
        }
        CompareStreams(a, b, c);
        FollowNeeds();
        foreach (var item in items) item.Keep = item.Status switch { ReviewStatus.Fits => true, ReviewStatus.AlreadyThere or ReviewStatus.Gone => false, _ => null };
    }

    private static readonly string[] Order = ["Property", "Feature", "File", "Directory", "Registry", "Shortcut", "ServiceInstall", "Environment", "CustomAction"];

    /// <summary>Pictures and programs inside the package can differ although they have the same size.</summary>
    private void CompareStreams(MsiDatabase a, MsiDatabase b, MsiDatabase c)
    {
        foreach (var table in new[] { "Binary", "Icon" })
        {
            if (!old.Tables.TryGetValue(table, out var before) || !mine.Tables.TryGetValue(table, out var after)) continue;
            foreach (var (key, row) in after.Rows)
            {
                if (!before.Rows.TryGetValue(key, out var original)) continue;
                var name = mine.NameOf(table, key);
                var hash = Equals(original[1], row[1]) ? Hash(b, table, name) : "";
                if (hash.Length > 0 && Hash(a, table, name) == hash) continue;
                items.RemoveAll(i => i.Table == table && i.MineKey == key);
                var theirs = now.Find(table, key) is null ? null : Hash(c, table, name);
                var status = theirs is null ? ReviewStatus.Missing : theirs == Hash(b, table, name) ? ReviewStatus.AlreadyThere : theirs == Hash(a, table, name) ? ReviewStatus.Fits : ReviewStatus.Conflict;
                Add(new()
                {
                    Table = table, MineKey = key, NewKey = key, Column = "Data", Kind = ChangeKind.Changed, Status = status, Section = table == "Icon" ? "Icons" : "Pictures and programs inside the MSI", Title = name, Old = original[1]?.ToString(), Mine = row[1]?.ToString(),
                    New = theirs is null ? null : now.Find(table, key)![1]?.ToString(), Reason = status switch { ReviewStatus.Conflict => "The new version has another one, and so has your transform.", ReviewStatus.Missing => "The new version no longer has it.", _ => "" }
                });
            }
        }

        string Hash(MsiDatabase database, string table, string name)
        {
            var path = Path.Combine(work, "stream");
            if (!database.ExtractStream($"SELECT `Data` FROM `{table}` WHERE `Name` = ?", path, name)) return "";
            using var file = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(file));
        }
    }

    private void Added(string name, Table table, string key, object?[] row)
    {
        var mapped = map.Row(name, table.Columns, row);
        var newKey = table.KeyOf(mapped);
        var item = new ReviewItem { Table = name, MineKey = key, NewKey = newKey, Kind = ChangeKind.Added, Section = SectionOf(name), Title = Title(mine, name, key), Mine = Describe(name, table, row), IsDetail = Supporting.Contains(name) || Sequences.Contains(name) && old.Find("CustomAction", key) is null && mine.Find("CustomAction", key) is not null };
        if (Editable.Contains(name)) (item.CanEdit, item.Column, item.Value, item.IsNumber) = (true, "Value", mapped[table.IndexOf("Value")], false);
        if (table.Keys(row) is [string id] && map.IsUnrelated(name, id)) (item.Status, item.Reason) = (ReviewStatus.Gone, "The new version uses the same internal name for something else. Add it again in the editor.");
        else if (now.Find(name, newKey) is { } theirs)
        {
            var other = now.Tables[name];
            var differs = Compared(name, table).Any(p => other.IndexOf(p.Column.Name) is >= 0 and var j && !Alike(mapped[p.Index], theirs[j]));
            item.New = Describe(name, other, theirs);
            item.Status = !differs || item.IsDetail && name is not ("Binary" or "Icon") ? ReviewStatus.AlreadyThere : ReviewStatus.Conflict;
            if (item.Status == ReviewStatus.Conflict) { item.Reason = "You added this, and the new version has it too, but not the same."; item.IsDetail = false; }
        }
        Add(item);
    }

    /// <summary>The columns that say what a row does. Its other names and where it hangs do not count when both sides added the same thing.</summary>
    private static IEnumerable<(MsiColumn Column, int Index)> Compared(string name, Table table) => table.Columns.Select((c, i) => (c, i)).Where(p => !p.c.IsKey && p.c.Name is not ("Component_" or "Sequence" or "ShortName" or "Display") && !(name == "File" && p.c.Name is "Attributes" or "Language"));

    private static readonly HashSet<string> Editable = ["Property", "Registry"];

    private static bool Alike(object? x, object? y) => x is StreamMarker a && y is StreamMarker b ? a.Size == b.Size : Equals(x, y) || (x ?? 0).ToString() == (y ?? 0).ToString();

    private void Changed(string name, Table table, string key, object?[] row, int index, object? original)
    {
        var column = table.Columns[index];
        if (name == "File" && column.Name != "Sequence" && items.Any(i => i.Table == "File" && i.MineKey == key)) return;
        var item = new ReviewItem { Table = name, MineKey = key, Kind = ChangeKind.Changed, Column = column.Name, Section = SectionOf(name), IsNumber = column.Kind == MsiColumnKind.Integer };
        var (before, after) = (map.Row(name, table.Columns, Original(row, index, original))[index], map.Row(name, table.Columns, row)[index]);
        item.NewKey = table.KeyOf(map.Row(name, table.Columns, row));
        item.Value = after;
        (item.Old, item.Mine) = (Show(original), Show(row[index]));
        item.Title = Title(old, name, key) + (IsMain(name, column.Name) ? "" : $": {Label(column.Name)}");
        item.IsDetail = name is "_Validation" or "Media" or "MsiFileHash";
        item.CanEdit = column.Kind != MsiColumnKind.Stream && RowMap.Target(name, table.Columns, row, index) is null;
        var isUnrelated = table.Keys(row) is [string id] && map.IsUnrelated(name, id);

        // A replaced file is one change, although it touches the size, the version, the place in the cabinet and the hash.
        if (name == "File" && column.Name is "FileSize" or "Version" or "Sequence" or "Language" or "FileName" or "Attributes" && name == "File" && IsReplaced(key))
        {
            if (items.Any(i => i.Table == "File" && i.MineKey == key)) return;
            string Facts(Snapshot s, string k) => $"{(s.Text("File", k, "Version") is { Length: > 0 } v ? $"version {v}, " : "")}{s.Cell("File", k, "FileSize"):N0} bytes";
            (item.Column, item.CanEdit, item.Title, item.Old, item.Mine) = (null, false, old.FilePath(key), Facts(old, key), Facts(mine, key));
            if (now.Find("File", item.NewKey) is null || isUnrelated) (item.Status, item.Reason) = (ReviewStatus.Gone, "You replaced this file, and the new version no longer has it.");
            else
            {
                item.New = Facts(now, item.NewKey);
                var isSame = item.New == item.Old && SameHash(old, key, now, item.NewKey);
                if (!isSame) (item.Status, item.Reason) = (ReviewStatus.Conflict, "You replaced this file, and the new version comes with another one. Check that yours still works with it.");
            }
            Add(item);
            return;
        }
        if (name == "MsiFileHash") return; // Goes with its file.
        if (name == "Media") { item.IsDetail = true; }

        if (now.Find(name, item.NewKey) is not { } theirs || isUnrelated)
        {
            item.Status = ReviewStatus.Missing;
            item.Reason = $"You changed this, and the new version no longer has it.";
            // One row is brought back once, with all its changes.
            if (items.FirstOrDefault(i => i.Table == name && i.MineKey == key && i.Status == ReviewStatus.Missing) is { } first) { if (first.Column is not null) (first.Column, first.CanEdit, first.Title, first.Mine, first.Old) = (null, false, Title(old, name, key), Describe(name, table, row), Describe(name, old.Tables[name], old.Find(name, key)!)); return; }
            (item.Column, item.CanEdit) = (IsMain(name, column.Name) ? column.Name : null, IsMain(name, column.Name));
            Add(item);
            return;
        }
        var other = now.Tables[name];
        if (other.IndexOf(column.Name) is not (>= 0 and var j)) return;
        var current = theirs[j];
        item.New = Show(current);
        if (Sequences.Contains(name) && column.Name == "Sequence") { item.Status = ReviewStatus.Fits; Add(item); return; }
        if (Equals(current, after)) item.Status = ReviewStatus.AlreadyThere;
        else if (Equals(current, before)) item.Status = ReviewStatus.Fits;
        else if (Merge(name, key, column.Name, before, after, current) is { } merged) (item.Status, item.Value, item.Mine) = (ReviewStatus.Fits, merged, Show(merged));
        else (item.Status, item.Reason) = (ReviewStatus.Conflict, "You changed this, and so did the new version.");
        Add(item);

        static object?[] Original(object?[] row, int index, object? value) { var copy = (object?[])row.Clone(); copy[index] = value; return copy; }
    }

    private bool IsReplaced(string key) => !SameHash(old, key, mine, key) || !Equals(old.Cell("File", key, "FileSize"), mine.Cell("File", key, "FileSize")) || !Equals(old.Cell("File", key, "Sequence"), mine.Cell("File", key, "Sequence"));
    private static bool SameHash(Snapshot x, string a, Snapshot y, string b) => Enumerable.Range(1, 4).All(i => Equals(x.Cell("MsiFileHash", a, "HashPart" + i), y.Cell("MsiFileHash", b, "HashPart" + i)));

    /// <summary>Two changes that do not touch each other: other bits of a number, or other names in a list.</summary>
    private object? Merge(string table, string key, string column, object? before, object? after, object? current)
    {
        if (column == "Attributes" && before is int b && after is int m && current is int t && ((b ^ m) & (b ^ t)) == 0) return t ^ (b ^ m);
        if (table != "Property" || mine.NameOf("Property", key) is not ("SecureCustomProperties" or "MsiHiddenProperties")) return null;
        string[] Names(object? value) => ProjectResolver.Split(value as string ?? "");
        return string.Join(';', Names(current).Except(Names(before).Except(Names(after))).Concat(Names(after).Except(Names(before))).Distinct());
    }

    private void Removed(string name, Table table, string key, object?[] row)
    {
        var mapped = map.Row(name, table.Columns, row);
        var item = new ReviewItem { Table = name, MineKey = key, NewKey = table.KeyOf(mapped), Kind = ChangeKind.Removed, Section = SectionOf(name), Title = Title(old, name, key), Old = Describe(name, table, row), IsDetail = Supporting.Contains(name) || Sequences.Contains(name) };
        if (now.Find(name, item.NewKey) is not { } theirs || table.Keys(row) is [string id] && map.IsUnrelated(name, id)) item.Status = ReviewStatus.AlreadyThere;
        else
        {
            var other = now.Tables[name];
            item.New = Describe(name, other, theirs);
            var ignored = Changing.GetValueOrDefault(name);
            if (!item.IsDetail && table.Columns.Index().Any(c => !c.Item.IsKey && c.Item.Name is not "Component_" && ignored?.Contains(c.Item.Name) != true && other.IndexOf(c.Item.Name) is >= 0 and var j && !Alike(mapped[c.Index], theirs[j])))
                (item.Status, item.Reason) = (ReviewStatus.Conflict, "You removed this, and the new version changed it.");
        }
        Add(item);
    }

    private void Add(ReviewItem item) => items.Add(item);

    /// <summary>Finds additions that need something the new version does not have.</summary>
    private void FollowNeeds()
    {
        for (var again = true; again;)
        {
            again = false;
            var available = items.Where(i => i.Kind == ChangeKind.Added && i.Status is not ReviewStatus.Gone).Select(i => (i.Table, i.NewKey)).ToHashSet();
            var removed = items.Where(i => i.Kind == ChangeKind.Removed && i.Status == ReviewStatus.Fits).Select(i => (i.Table, i.NewKey)).ToHashSet();
            foreach (var item in items.Where(i => i.Status is ReviewStatus.Fits or ReviewStatus.Missing && (i.Kind == ChangeKind.Added || i.Status == ReviewStatus.Missing)).ToList())
            {
                var table = mine.Tables[item.Table];
                var row = map.Row(item.Table, table.Columns, table.Rows[item.MineKey]);
                if (Sequences.Contains(item.Table) && row[0] is string action && mine.Find("CustomAction", MsiRow.KeyOf([action])) is not null && !Has("CustomAction", action)) { Set(item, ReviewStatus.Gone, $"It belongs to the action {action}, which the new version no longer has."); continue; }
                foreach (var (target, id) in RowMap.Needs(item.Table, table.Columns, row))
                {
                    if (Has(target, id) || target == "Feature") continue; // Features are replaced by the main one.
                    if (CanBring(target, id)) { if (item.Status == ReviewStatus.Fits) Set(item, ReviewStatus.Missing, $"It needs {Name(target, id)}, which the new version no longer has. If you keep it, that is added again."); }
                    else { Set(item, ReviewStatus.Gone, $"It needs {Name(target, id)}, which the new version no longer has."); break; }
                }
                void Set(ReviewItem i, ReviewStatus status, string reason) { if (i.Status == status) return; (i.Status, i.Reason) = (status, reason); if (status == ReviewStatus.Gone) (again, i.CanEdit) = (true, false); }
            }
            bool Has(string table, string id) => MsiRow.KeyOf([id]) is var key && (now.Find(table, key) is not null && !removed.Contains((table, key)) || available.Contains((table, key)) || table == "Directory" && WellKnownFolders.Find(id) is not null);
        }
        // What only supports a row that needs a decision says nothing by itself.
        foreach (var item in items.Where(i => i.IsDetail && i.Status is ReviewStatus.Missing or ReviewStatus.Conflict && i.IsDetail)) item.Status = ReviewStatus.Fits;

        static string Name(string table, string id) => table switch { "Directory" => $"the folder {id}", "File" => $"the file {id}", "Component" => $"the component {id}", "CustomAction" => $"the action {id}", "Binary" or "Icon" => $"the data {id}", _ => $"{id} in the table {table}" };
        bool CanBring(string table, string id) => table is "Directory" or "Component" or "Binary" or "Icon" && Source(table, id) is not null;
    }

    /// <summary>A row by the name that it has in the new package.</summary>
    private (string Key, object?[] Row)? Source(string table, string newId)
    {
        if (!mine.Tables.TryGetValue(table, out var rows)) return null;
        foreach (var (key, row) in rows.Rows) if (rows.Keys(row) is [string id] && map.Id(table, id) == newId) return (key, row);
        return null;
    }

    // ---- Words ---------------------------------------------------------------------------------------------------------------

    private static string SectionOf(string table) => Sections.GetValueOrDefault(table, "Table " + table);
    private static bool IsMain(string table, string column) => (table, column) is ("Property", "Value") or ("Registry", "Value");
    private static string? Show(object? value) => value is null ? "" : Convert.ToString(value, CultureInfo.InvariantCulture);
    private static string Label(string column) => column.TrimEnd('_') switch { "WkDir" => "start folder", "StartType" => "start", "Directory" => "folder", "Target" => "target", var c => Regex.Replace(c, "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant() };

    private static string Title(Snapshot s, string table, string key) => table switch
    {
        "Property" => s.NameOf(table, key), "Registry" => s.RegistryPath(key), "File" => s.FilePath(key), "Shortcut" => s.Folder(s.Text(table, key, "Directory_")) + "\\" + MsiReader.LongName(s.Text(table, key, "Name")),
        "MsiFileHash" when s.Find("File", key) is not null => s.FilePath(key), "Directory" => s.Folder(s.NameOf(table, key)), "Feature" => s.Text(table, key, "Title") is { Length: > 0 } title ? title : s.NameOf(table, key), "ServiceInstall" or "ServiceControl" => s.Text(table, key, "Name"),
        "Environment" => s.Text(table, key, "Name").TrimStart('=', '+', '-', '!', '*'), "LaunchCondition" => s.Text(table, key, "Description"),
        "InstallExecuteSequence" => s.NameOf(table, key), "InstallUISequence" => s.NameOf(table, key) + " (with windows)", _ => string.Join(", ", s.Tables[table].Keys(s.Tables[table].Rows[key]))
    };

    private static string Describe(string name, Table table, object?[] row)
    {
        if (name is "Property" or "Registry") return Show(row[table.IndexOf("Value")]) ?? "";
        if (name == "LaunchCondition") return Show(row[0]) ?? "";
        return string.Join(", ", table.Columns.Index().Where(c => !c.Item.IsKey && row[c.Index] is not (null or 0) && c.Item.Name is not ("Component_" or "Sequence" or "Attributes" or "Hotkey" or "Display") && !(name == "Shortcut" && c.Item.Name is "Directory_" or "Name")).Select(c => $"{Label(c.Item.Name)}: {Show(row[c.Index])}"));
    }

    private void FindNews()
    {
        var news = new List<ReviewNews>();
        var known = new[] { "Shortcut", "ServiceInstall", "LaunchCondition", "Property", "Feature" }.Where(now.Tables.ContainsKey).ToDictionary(t => t, t => old.Keys(t).Select(k => MsiRow.KeyOf([map.Id(t, old.NameOf(t, k))])).ToHashSet());
        foreach (var (table, before) in known)
            foreach (var key in now.Keys(table).Where(k => !before.Contains(k) && mine.Find(table, k) is null))
            {
                var name = now.NameOf(table, key);
                // Only properties in capitals can be set from outside, and only those are interesting here.
                if (table == "Property" && (name != name.ToUpperInvariant() || !name.Any(char.IsLetter) || name.StartsWith("WIX", StringComparison.Ordinal))) continue;
                news.Add(new(SectionOf(table), Title(now, table, key), table == "Shortcut" ? "" : Describe(table, now.Tables[table], now.Tables[table].Rows[key])));
            }
        News = news;
    }
}
