using System.Runtime.Versioning;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi.Building;
using OpenPackager.Msi.Interop;

namespace OpenPackager.Msi;

/// <summary>
/// An existing MSI open for editing, optionally with transforms applied. Edits happen in a private working copy; the
/// original file is only touched by <see cref="Save"/>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class MsiDocument : PackageDocument
{
    private readonly string work = Directory.CreateTempSubdirectory("openpackager-").FullName;
    private MsiDatabase database = null!;
    private RowSet synced = null!;
    private ExistingPackage? existing;
    private List<FilePayload> payloads = [];

    private MsiDocument(string basePath, DocumentKind kind) { BasePath = basePath; Kind = kind; }

    private readonly Lock gate = new();
    public override DocumentKind Kind { get; }
    public override PackageFormats SupportedFormats => PackageFormats.Msi;

    /// <summary>The unmodified MSI that the document started from.</summary>
    public string BasePath { get; private set; }
    public IReadOnlyList<string> AppliedTransforms { get; private set; } = [];

    /// <summary>The working copy, for direct table access. Call <see cref="Synchronize"/> before reading it and <see cref="Reload"/> after changing it.</summary>
    public MsiDatabase Database => database;

    public static MsiDocument Open(string path, params string[] transforms) => Open(path, null, transforms);

    public static MsiDocument Open(string path, IProgress<BuildProgress>? progress, params string[] transforms)
    {
        var document = new MsiDocument(Path.GetFullPath(path), DocumentKind.Msi) { FilePath = Path.GetFullPath(path) };
        document.Initialize(transforms, progress);
        return document;
    }

    /// <summary>Starts a new transform for an MSI, or continues an existing one.</summary>
    /// <param name="savePath">Where to save when that differs from <paramref name="transformPath"/>.</param>
    public static MsiDocument OpenTransform(string msiPath, string? transformPath = null, string? savePath = null, IProgress<BuildProgress>? progress = null)
    {
        var document = new MsiDocument(Path.GetFullPath(msiPath), DocumentKind.Transform) { FilePath = (savePath ?? transformPath) is { } file ? Path.GetFullPath(file) : null };
        document.Initialize(transformPath is null ? [] : [transformPath], progress);
        return document;
    }

    private void Initialize(IReadOnlyList<string> transforms, IProgress<BuildProgress>? progress = null)
    {
        try
        {
            var copy = Path.Combine(work, Guid.NewGuid().ToString("N") + ".msi");
            new WorkProgress(WorkProgress.Part(progress, 0, 0.9), "Reading the package", new FileInfo(BasePath).Length).Copy(BasePath, copy);
            File.SetAttributes(copy, FileAttributes.Normal);
            database = MsiDatabase.Open(copy, MsiOpenMode.Transact);
            foreach (var transform in transforms) database.ApplyTransform(transform);
            AppliedTransforms = [.. transforms];
            Reload();
        }
        catch { Dispose(); throw; }
    }

    /// <summary>Reads the model from the working copy again, discarding unsynchronized model edits.</summary>
    public void Reload()
    {
        using var guard = gate.EnterScope();
        var model = MsiReader.Read(database);
        // Files added in this session are already rows in the working copy, but their content still comes from disk.
        foreach (var file in model.Files) if (payloads.FirstOrDefault(p => p.FileId == file.Id) is { } pending) file.SourcePath = pending.SourcePath;
        var (sequence, disk, cabinet) = existing is null
            ? (Math.Max(database.ReadTable("File").Select(r => r.Int("Sequence")).DefaultIfEmpty().Max(), database.ReadTable("Media").Select(r => r.Int("LastSequence")).DefaultIfEmpty().Max()),
               database.ReadTable("Media").Select(r => r.Int("DiskId")).DefaultIfEmpty().Max() + 1, $"op{Guid.NewGuid():N}"[..12] + ".cab")
            : (existing.LastFileSequence, existing!.NextDiskId, existing.CabinetName);
        var pictures = new Dictionary<string, string?>();
        var ownIcon = new Lazy<string?>(ExtractIcon);
        existing = new ExistingPackage(
            new Dictionary<string, IReadOnlyList<SequenceRow>>
            {
                ["InstallExecuteSequence"] = MsiReader.ReadSequence(database, "InstallExecuteSequence"),
                ["InstallUISequence"] = MsiReader.ReadSequence(database, "InstallUISequence"),
                ["CustomActions"] = [.. database.ReadTable("CustomAction").Select(r => new SequenceRow(r.Text("Action"), null, 0))]
            },
            sequence, disk, cabinet, () => ownIcon.Value, Picture);
        synced = MsiGenerator.Generate(model, existing).Rows;
        Model = model;
        string? Picture(string name)
        {
            if (pictures.TryGetValue(name, out var known)) return known;
            var path = Path.Combine(work, $"{Guid.NewGuid():N}.png");
            return pictures[name] = database.HasTable("Binary") && database.ExtractStream("SELECT `Data` FROM `Binary` WHERE `Name` = ?", path, name) ? path : null;
        }
    }

    /// <summary>Saves the icon shown in Installed apps to a file and returns its path, or null when there is none.</summary>
    public string? ExtractIcon()
    {
        if (database.ReadTable("Property").FirstOrDefault(r => r.Text("Property") == "ARPPRODUCTICON")?.Text("Value") is not { Length: > 0 } name) return null;
        var path = Path.Combine(work, "current-icon" + (Path.GetExtension(name).ToLowerInvariant() is ".exe" or ".dll" ? ".exe" : ".ico"));
        if (!database.ExtractStream("SELECT `Data` FROM `Icon` WHERE `Name` = ?", path, name)) return null;
        // Some tools name programs .ico and icons .exe.
        using (var file = File.OpenRead(path)) if (file.ReadByte() == 'M' != path.EndsWith(".exe", StringComparison.Ordinal)) { file.Dispose(); var other = Path.ChangeExtension(path, path.EndsWith(".exe", StringComparison.Ordinal) ? ".ico" : ".exe"); File.Move(path, other, true); return other; }
        return path;
    }

    private Dictionary<string, string>? hashes;
    public override string? GetContentHash(FileItem file)
    {
        // Windows Installer keeps the hash of files without a version, as four numbers.
        hashes ??= database.ReadTable("MsiFileHash").ToDictionary(r => r.Text("File_"), r => string.Concat(Enumerable.Range(1, 4).Select(i => Convert.ToHexString(BitConverter.GetBytes(r.Int("HashPart" + i))))));
        return hashes.GetValueOrDefault(file.Id);
    }

    /// <summary>Tables whose contents the pages show, or that only number and connect other rows.</summary>
    private static readonly HashSet<string> ShownTables = ["File", "MsiFileHash", "Component", "FeatureComponents", "Feature", "Directory", "Media", "Registry", "Shortcut", "ServiceInstall", "Environment", "Property", "LaunchCondition", "CustomAction",
        "InstallExecuteSequence", "InstallUISequence", "AdminExecuteSequence", "AdminUISequence", "AdvtExecuteSequence", "AdvtUISequence", "Binary", "Icon", "RegLocator", "AppSearch", "Signature", "MsiDigitalSignature", "MsiDigitalCertificate"];

    public override IEnumerable<TableContent> GetOtherContent()
    {
        foreach (var table in database.GetTables().Where(t => !ShownTables.Contains(t) && !t.StartsWith('_')))
        {
            var columns = database.GetColumns(table);
            foreach (var row in database.ReadTable(table))
            {
                string Join(bool keys) => string.Join(" | ", columns.Index().Where(c => c.Item.IsKey == keys).Select(c => row.Values[c.Index]?.ToString() ?? ""));
                yield return new(table, Join(true), Join(false));
            }
        }
    }

    /// <summary>True when the model has edits that are not yet in the working copy, or the working copy differs from the original.</summary>
    public bool HasPendingFiles => payloads.Count > 0;

    /// <summary>Writes model edits to the tables of the working copy, touching only the cells that changed.</summary>
    public IReadOnlyList<Diagnostic> Synchronize()
    {
        using var guard = gate.EnterScope();
        var paths = new PathResolver(BaseFolder);
        var resolved = ProjectResolver.Resolve(Model, paths);
        LogoImages.PrepareIcon(resolved, work);
        var generator = MsiGenerator.Generate(resolved, existing!);
        payloads = generator.Payloads;
        var changes = RowSet.Compare(synced, generator.Rows).ToList();
        foreach (var change in changes) Apply(change);
        if (changes.Any(c => c is { Table: "Property", Before: not null, After: not null } && Equals(c.After[0], WarningFiles.Name))) RenewPopup();
        if (changes.Any(c => c.Table is "AppSearch") && database.HasTable("AppSearch") && !database.HasTable("Signature")) CreateTable("Signature");
        RemoveDependents(changes, generator.Rows);
        RemoveOrphans(changes);
        WritePendingMedia();
        synced = generator.Rows;
        database.Commit();
        return generator.Diagnostics;
    }

    /// <summary>A popup from an older version of OpenPackager does not know all settings, so it is replaced together with them.</summary>
    private void RenewPopup()
    {
        foreach (var (name, file) in new[] { (WarningFiles.Name, WarningFiles.Library), (WarningFiles.Files, WarningFiles.PopupCabinet) })
        {
            var present = Path.Combine(work, "present-popup");
            if (!database.ExtractStream("SELECT `Data` FROM `Binary` WHERE `Name` = ?", present, name) || File.ReadAllBytes(present).AsSpan().SequenceEqual(File.ReadAllBytes(file))) continue;
            database.Update("Binary", database.GetColumns("Binary"), [name], "Data", new StreamFile(file));
        }
    }

    /// <summary>A logo in the user warning of this package as a file, or null when there is none.</summary>
    public string? ExtractWarningLogo(bool company)
    {
        var path = Path.Combine(work, company ? "warning-company.png" : "warning-app.png");
        return database.HasTable("Binary") && database.ExtractStream("SELECT `Data` FROM `Binary` WHERE `Name` = ?", path, company ? WarningFiles.Logo : WarningFiles.Icon) ? path : null;
    }

    private void Apply(RowSet.Change change)
    {
        var table = change.Table;
        var schema = change.Columns;
        if (!database.HasTable(table)) { if (change.After is null) return; CreateTable(table); }
        var actual = database.GetColumns(table);
        object?[] Keys(object?[] row) => [.. actual.Where(c => c.IsKey).Select(c => row[IndexOf(c.Name)])];
        int IndexOf(string column) { for (var i = 0; i < schema.Count; i++) if (schema[i].Name == column) return i; return -1; }

        if (change.After is null) { database.Delete(table, actual, Keys(change.Before!)); return; }
        if (change.Before is not null)
        {
            foreach (var column in actual.Where(c => !c.IsKey))
                if (IndexOf(column.Name) is >= 0 and var i && !Equals(change.Before[i], change.After[i])) database.Update(table, actual, Keys(change.Before), column.Name, change.After[i]);
            return;
        }
        // A row the model did not know about may already be there, such as a well-known folder. Replace it.
        var keys = Keys(change.After);
        if (database.ReadTable(table).Any(r => MsiRow.KeyOf(r.Keys) == MsiRow.KeyOf(keys))) database.Delete(table, actual, keys);
        database.Insert(table, actual, [[.. actual.Select(c => IndexOf(c.Name) is >= 0 and var i ? change.After[i] : null)]]);
    }

    /// <summary>Removes rows in other tables that only make sense together with a deleted or replaced row, such as a file's hash.</summary>
    private void RemoveDependents(List<RowSet.Change> changes, RowSet current)
    {
        var deleted = changes.Where(c => c.After is null && c.Table is "File" or "Shortcut" or "Feature" or "ServiceInstall" && c.After is null).Select(c => (c.Table, Key: (string)c.Before![0]!)).ToHashSet();
        foreach (var file in payloads.Where(p => !current.Contains("MsiFileHash", p.FileId))) deleted.Add(("MsiFileHash", file.FileId));
        if (deleted.Count == 0) return;
        foreach (var table in database.GetTables().Where(t => MsiSchema.Tables.ContainsKey(t) && t != "_Validation"))
        {
            var columns = database.GetColumns(table);
            foreach (var row in database.ReadTable(table))
                if (columns.Any(c => c.IsKey && row.TextOrNull(c.Name) is { } value && ((table == "MsiFileHash" && deleted.Contains((table, value))) || (MsiSchema.GetReferencedTable(table, c.Name) is { } target && deleted.Contains((target, value))))))
                    database.Delete(table, columns, row.Keys);
        }
    }

    /// <summary>Adds one of the standard tables to the working copy.</summary>
    /// <summary>The property that is set when an older version is found.</summary>
    public override string PackageCode => database.GetSummary(SummaryProperty.PackageCode) as string ?? "";
    public string UpgradeProperty => database.ReadTable("Upgrade").FirstOrDefault(r => (r.Int("Attributes") & 2) == 0)?.Text("ActionProperty") ?? "OLDPRODUCTFOUND";

    public void CreateTable(string table)
    {
        database.CreateTable(table, MsiSchema.Tables[table]);
        if (!database.HasTable("_Validation")) return;
        var columns = database.GetColumns("_Validation");
        var present = database.ReadTable("_Validation").Where(r => r.Text("Table") == table).Select(r => r.Text("Column")).ToHashSet();
        database.Insert("_Validation", columns, MsiSchema.ValidationRows(table).Where(r => !present.Contains((string)r[1]!)).Select(r => r[..columns.Count]));
    }

    /// <summary>Removes or repairs components whose last file or registry value was deleted.</summary>
    private void RemoveOrphans(List<RowSet.Change> changes)
    {
        var touched = changes.Where(c => c.After is null).Select(c => (Row: c.Before!, Index: c.Columns.ToList().FindIndex(x => x.Name == "Component_"), c.Table)).Where(c => c.Index >= 0 && c.Table is not "FeatureComponents").Select(c => c.Row[c.Index] as string).OfType<string>().Distinct().ToList();
        if (touched.Count == 0) return;
        var owners = database.GetTables().Where(t => t is not ("Component" or "FeatureComponents" or "_Validation"))
            .Select(t => (Table: t, Columns: database.GetColumns(t))).Where(t => t.Columns.Any(c => c.Name == "Component_"))
            .SelectMany(t => database.ReadTable(t.Table).Select(r => (t.Table, Component: r.Text("Component_"), Key: r.Values[0]?.ToString()))).ToLookup(r => r.Component);
        foreach (var row in database.ReadTable("Component").Where(r => touched.Contains(r.Text("Component"))))
        {
            var id = row.Text("Component");
            if (!owners[id].Any())
            {
                database.Delete("Component", row.Columns, [id]);
                database.Execute("DELETE FROM `FeatureComponents` WHERE `Component_` = ?", id);
            }
            else if (row.TextOrNull("KeyPath") is { } keyPath)
            {
                var isRegistry = (row.Int("Attributes") & 4) != 0;
                if ((row.Int("Attributes") & 0x20) != 0 || owners[id].Any(o => o.Table == (isRegistry ? "Registry" : "File") && o.Key == keyPath)) continue;
                var replacement = owners[id].FirstOrDefault(o => o.Table == "File").Key ?? owners[id].FirstOrDefault(o => o.Table == "Registry").Key;
                var useRegistry = replacement is not null && !owners[id].Any(o => o.Table == "File");
                database.Update("Component", row.Columns, [id], "KeyPath", replacement);
                database.Update("Component", row.Columns, [id], "Attributes", row.Int("Attributes") & ~4 | (useRegistry ? 4 : 0));
            }
        }
    }

    private void WritePendingMedia()
    {
        if (!database.HasTable("Media")) CreateTable("Media");
        var columns = database.GetColumns("Media");
        foreach (var row in database.ReadTable("Media").Where(r => r.Int("DiskId") >= existing!.NextDiskId).ToList()) database.Delete("Media", columns, row.Keys);
        var plans = MsiBuilder.PlanCabinets(payloads, CabCompression.High, existing!.LastFileSequence);
        foreach (var (index, plan) in plans.Index())
            database.Insert("Media", columns, [[.. columns.Select(object? (c) => c.Name switch { "DiskId" => existing!.NextDiskId + index, "LastSequence" => plan.LastSequence, "Cabinet" => (Kind == DocumentKind.Msi ? "#" : "") + CabinetName(index), _ => null })]]);
    }

    private string CabinetName(int index) => index == 0 ? existing!.CabinetName : $"{index}{existing!.CabinetName}";

    // ---- Saving --------------------------------------------------------------------------------------------------------

    public override void Save(string path, IProgress<BuildProgress>? progress = null, CancellationToken cancellationToken = default) => Save(path, CabCompression.High, progress, cancellationToken);

    /// <summary>Saves an MSI, or a transform when the document was opened as one.</summary>
    public void Save(string path, CabCompression compression, IProgress<BuildProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        path = Path.GetFullPath(path);
        progress?.Report(new("Updating tables", 0.01));
        Synchronize();
        var plans = MsiBuilder.PlanCabinets(payloads, compression, existing!.LastFileSequence);
        var folder = Directory.CreateDirectory(Path.Combine(work, "cab")).FullName;
        // Compressing a megabyte takes as long as copying many.
        var (added, size) = (payloads.Sum(f => new FileInfo(f.SourcePath).Length), Kind == DocumentKind.Transform ? 0 : new FileInfo(database.FilePath).Length);
        var packed = added == 0 ? 0.01 : 0.01 + 0.98 * added * 12 / (added * 13.0 + size);
        MsiBuilder.CreateCabinets(plans, folder, compression, WorkProgress.Part(progress, 0.01, packed), cancellationToken);
        if (Kind == DocumentKind.Transform)
        {
            if (string.Equals(path, BasePath, StringComparison.OrdinalIgnoreCase)) throw new BuildException("Choose a different file name for the transform.");
            database.Commit();
            using var reference = MsiDatabase.Open(BasePath);
            var temp = path + ".saving";
            if (!database.GenerateTransform(reference, temp)) { File.Delete(temp); throw new BuildException("There is nothing to save yet: the transform would be empty."); }
            File.Move(temp, path, true);
            // A transform cannot hold cabinets, so new files travel in one placed next to the MSI.
            foreach (var (index, _) in plans.Index()) File.Copy(Path.Combine(folder, $"{index}.cab"), Path.Combine(Path.GetDirectoryName(path)!, CabinetName(index)), true);
            FilePath = path;
            progress?.Report(new(plans.Count > 0 ? $"Saved {path}. Keep {CabinetName(0)} in the same folder as the MSI." : $"Saved {path}", 1));
            return;
        }

        foreach (var (index, _) in plans.Index()) database.AddStream(CabinetName(index), Path.Combine(folder, $"{index}.cab"));
        // Every distinct MSI file needs its own package code.
        database.SetSummary(new Dictionary<SummaryProperty, object?> { [SummaryProperty.PackageCode] = PackageProject.NewGuid(), [SummaryProperty.LastSaved] = DateTime.UtcNow });
        database.Commit();
        var copy = database.FilePath;
        database.Dispose();
        try
        {
            CopyExternalFiles(path);
            var temp = path + ".saving";
            new WorkProgress(WorkProgress.Part(progress, packed, 0.99), "Writing the MSI", new FileInfo(copy).Length).Copy(copy, temp, cancellationToken);
            File.Move(temp, path, true);
        }
        finally { database = MsiDatabase.Open(copy, MsiOpenMode.Transact); }
        database.Dispose();
        BasePath = FilePath = path;
        payloads = [];
        existing = null;
        Initialize([]);
        progress?.Report(new($"Saved {path}", 1));
    }

    /// <summary>When saving to another folder, brings along cabinets that are stored next to the MSI.</summary>
    private void CopyExternalFiles(string path)
    {
        var (from, to) = (Path.GetDirectoryName(BasePath)!, Path.GetDirectoryName(path)!);
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) return;
        using var source = MsiDatabase.Open(BasePath);
        foreach (var cabinet in source.ReadTable("Media").Select(r => r.Text("Cabinet")).Where(c => c.Length > 0 && c[0] != '#'))
            if (File.Exists(Path.Combine(from, cabinet))) File.Copy(Path.Combine(from, cabinet), Path.Combine(to, cabinet), true);
    }

    // ---- Extracting -----------------------------------------------------------------------------------------------------

    /// <summary>Extracts files from the package. <paramref name="target"/> returns the path for a file, or null to skip it.</summary>
    public void ExtractFiles(Func<FileItem, string?> target, CancellationToken cancellationToken = default, IProgress<BuildProgress>? progress = null)
    {
        var chosen = Model.Files.Select(f => (File: f, Path: target(f))).Where(f => f.Path is not null).ToList();
        var from = Path.GetDirectoryName(BasePath)!;
        // Files in a cabinet are counted by how much of the cabinet has been read. One inside the MSI is taken out first.
        var cabinets = chosen.Any(f => f.File.SourcePath.Length == 0) ? database.ReadTable("Media").Where(r => r.Int("DiskId") < existing!.NextDiskId).Select(r => r.Text("Cabinet")).Where(c => c.Length > 0).ToList() : [];
        var packed = cabinets.Where(c => c[0] != '#').Select(c => new FileInfo(Path.Combine(from, c))).Where(f => f.Exists).Sum(f => f.Length) + (cabinets.Any(c => c[0] == '#') ? 2 * new FileInfo(BasePath).Length : 0);
        var loose = chosen.Where(f => cabinets.Count == 0 && f.File.SourcePath.Length == 0).Sum(f => f.File.Size);
        var meter = new WorkProgress(progress, "Extracting files", packed + loose + chosen.Where(f => f.File.SourcePath.Length > 0).Sum(f => new FileInfo(Path.Combine(BaseFolder, f.File.SourcePath)) is { Exists: true } i ? i.Length : 0));
        meter.Add(0);
        var wanted = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (file, path) in chosen.Select(f => (f.File, f.Path!)))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (file.SourcePath.Length > 0) meter.Copy(Path.Combine(BaseFolder, file.SourcePath), path, cancellationToken);
            else wanted[file.Id] = path;
        }
        if (wanted.Count == 0) return;
        // A file belongs to the first cabinet whose LastSequence covers it. Older copies in other cabinets are ignored.
        var sequences = Model.Files.ToDictionary(f => f.Id, f => f.Sequence);
        var previous = 0;
        foreach (var media in database.ReadTable("Media").Where(r => r.Int("DiskId") < existing!.NextDiskId).OrderBy(r => r.Int("LastSequence")))
        {
            var (first, last) = (previous, media.Int("LastSequence"));
            previous = last;
            var name = media.Text("Cabinet");
            if (name.Length == 0) continue;
            var cabinet = name[0] == '#' ? Path.Combine(work, "extract.cab") : Path.Combine(from, name);
            if (name[0] == '#' && !database.ExtractNamedStream(name[1..], cabinet, meter)) continue;
            if (!File.Exists(cabinet)) throw new FileNotFoundException($"The cabinet '{name}' is missing. It must be next to the MSI.", cabinet);
            Cabinet.Extract(cabinet, id => sequences.TryGetValue(id, out var number) && number > first && number <= last && wanted.Remove(id, out var path) ? path : null, cancellationToken, meter);
        }
        // Whatever is left is stored uncompressed next to the MSI, in the package's folder structure.
        foreach (var (id, path) in wanted)
        {
            var file = Model.Files.First(f => f.Id == id);
            var source = Path.Combine([from, .. SourceFolders(file.DirectoryId), file.Name]);
            if (!File.Exists(source)) throw new FileNotFoundException($"'{file.Name}' is not in the package's cabinets or next to the MSI.", source);
            meter.Copy(source, path, cancellationToken);
        }
    }

    private IEnumerable<string> SourceFolders(string directoryId)
    {
        var rows = database.ReadTable("Directory").ToDictionary(r => r.Text("Directory"));
        var parts = new List<string>();
        for (var id = directoryId; rows.TryGetValue(id, out var row) && row.TextOrNull("Directory_Parent") is { } parent && parent != id; id = parent)
        {
            var name = row.Text("DefaultDir");
            name = MsiReader.LongName(name[(name.IndexOf(':') + 1)..]);
            if (name != ".") parts.Insert(0, name);
        }
        return parts;
    }

    // What the project model covers, and tables that only support it or are written again by the build.
    private static readonly HashSet<string> Carried = new(StringComparer.Ordinal)
    {
        "AppSearch", "Component", "CustomAction", "Directory", "Environment", "Feature", "FeatureComponents", "File", "Font", "LaunchCondition", "MsiLockPermissionsEx", "MsiServiceConfig", "Property", "RegLocator", "Registry", "ServiceControl",
        "ServiceInstall", "Shortcut", "Media", "MsiFileHash", "Upgrade", "Icon", "Binary", "CreateFolder", "RemoveFile", "Signature", "Error", "ActionText", "UIText", "TextStyle", "InstallExecuteSequence", "InstallUISequence", "AdminExecuteSequence",
        "AdminUISequence", "AdvtExecuteSequence", "MsiDigitalCertificate", "MsiDigitalSignature", "MsiPackageCertificate", "MsiPatchCertificate", "MsiPatchHeaders", "ModuleSignature", "ModuleComponents", "ModuleDependency", "ModuleExclusion"
    };
    private static readonly HashSet<string> Dialogs = new(StringComparer.Ordinal) { "Dialog", "Control", "ControlEvent", "ControlCondition", "EventMapping", "RadioButton", "ListBox", "ComboBox", "ListView", "CheckBox", "Billboard", "BBControl", "MsiEmbeddedUI" };

    /// <summary>
    /// Converts the package to a project: files are extracted to a folder and everything the editor understands becomes
    /// editable from scratch. The original's own dialogs and unusual tables are not carried over.
    /// </summary>
    /// <param name="notes">Receives a sentence for everything that was left out or changed.</param>
    public PackageProject ConvertToProject(string folder, CancellationToken cancellationToken = default, ICollection<string>? notes = null, IProgress<BuildProgress>? progress = null)
    {
        var project = ProjectSerializer.Clone(Model);
        var componentFlags = database.ReadTable("Component").ToDictionary(r => r.Text("Component"), r => r.Int("Attributes"));
        // Files that only stay during upgrades have a row that removes them, see MsiGenerator.
        var removed = database.HasTable("RemoveFile") ? database.ReadTable("RemoveFile").Select(r => r.Text("DirProperty")).ToHashSet() : [];
        foreach (var file in project.Files)
        {
            var flags = componentFlags.GetValueOrDefault(file.ComponentId ?? "");
            file.NeverOverwrite = (flags & 0x80) != 0;
            file.KeepOnUninstall = (flags & 0x10) != 0 && !removed.Contains(Names.MsiIdentifier(MsiGenerator.UninstallFolderPrefix + file.Id));
        }
        foreach (var value in project.Registry) value.KeepOnUninstall = (componentFlags.GetValueOrDefault(value.ComponentId ?? "") & 0x10) != 0;
        PlaceSetFolders(project);
        JoinSameFolders(project);
        MergeDuplicateFiles(project, notes);
        var paths = project.Files.ToDictionary(f => f.Id, f => Path.Combine("files", Path.Combine([.. project.GetDirectoryChain(f.DirectoryId).Where(d => d.Id != DirectoryExtensions.Root).Select(d => Names.FileSystemSafe(d.Label() is "" or "." ? d.Id : d.Label())), Names.FileSystemSafe(f.Name)])));
        ExtractFiles(f => paths.TryGetValue(f.Id, out var path) ? Path.Combine(folder, path) : null, cancellationToken, WorkProgress.Part(progress, 0, 0.97));
        progress?.Report(new("Creating the project", 0.97));
        foreach (var file in project.Files) (file.SourcePath, file.ExtraAttributes, file.Version) = (paths[file.Id], 0, null);
        if (ExtractIcon() is { } icon)
        {
            project.Product.IconPath = "icon" + Path.GetExtension(icon);
            File.Copy(icon, Path.Combine(folder, project.Product.IconPath), true);
        }
        ConvertImported(project, folder, notes);
        NoteOmissions(notes, ConvertPrerequisites(project, folder, notes));

        // Packages may use folders every computer has without listing them.
        foreach (var id in project.Shortcuts.Select(s => s.DirectoryId).Concat(project.Files.Select(f => f.DirectoryId)).Concat(project.Links.Select(l => l.DirectoryId)).Distinct().ToList())
            if (WellKnownFolders.Find(id) is not null && project.Directories.All(d => d.Id != id)) project.Directories.Add(new() { Id = id, ParentId = DirectoryExtensions.Root });

        // Find the main application folder and give it the standard key.
        if (project.Directories.All(d => d.Id != PackageProject.InstallDirId))
        {
            var candidate = database.QueryString("SELECT `Value` FROM `Property` WHERE `Property` = 'WIXUI_INSTALLDIR'")
                ?? project.Directories.FirstOrDefault(d => d.Id is "APPDIR" or "INSTALLFOLDER" or "INSTALLLOCATION" or "APPLICATIONFOLDER" or "TARGETDIR" && d.ParentId is not null)?.Id
                ?? project.Files.GroupBy(f => f.DirectoryId).OrderBy(g => project.GetDirectoryChain(g.Key).Count).ThenByDescending(g => g.Count()).FirstOrDefault(g => WellKnownFolders.Find(g.Key) is null)?.Key;
            if (candidate is not null) RenameDirectory(project, candidate, PackageProject.InstallDirId);
            else project.ResetInstallFolder();
        }
        if (project.Directories.FirstOrDefault(d => d.Id == DirectoryExtensions.Root) is { } root) project.Directories.Remove(root);

        // Windows ignores a start folder that does not exist. Use the program's own.
        foreach (var shortcut in project.Shortcuts.Where(x => x.WorkingDirectoryId.Length > 0 && project.Directories.All(d => d.Id != x.WorkingDirectoryId)))
            shortcut.WorkingDirectoryId = project.Files.FirstOrDefault(f => f.Id == shortcut.TargetFileId)?.DirectoryId ?? "";

        // Shortcut key paths are generated again by the build.
        var shortcutComponents = project.Shortcuts.Select(s => s.ComponentId).ToHashSet();
        foreach (var value in project.Registry.Where(r => r.Root == RegistryRoot.CurrentUser && shortcutComponents.Contains(r.ComponentId)).ToList()) project.Registry.Remove(value);

        foreach (var item in project.AllCollections().SelectMany(c => c.Cast<PackageItem>())) { item.IsImported = false; item.ComponentId = null; item.Imported = null; }
        foreach (var feature in project.Features) { feature.Level = null; feature.ConfigurableDirectory = null; feature.Display = null; feature.ExtraAttributes = 0; }
        foreach (var shortcut in project.Shortcuts) { shortcut.ImportedTarget = null; shortcut.ImportedIcon = null; }
        foreach (var service in project.Services) { service.ControlId = null; service.ExtraControlEvents = 0; }
        foreach (var condition in project.LaunchConditions.Where(c => c.Condition.Contains("WIX_DOWNGRADE") || c.Condition.Contains("NEWERPRODUCTFOUND")).ToList()) project.LaunchConditions.Remove(condition);

        string[] generated = ["ALLUSERS", "ProductLanguage", "ARPPRODUCTICON", "DefaultUIFont", "ErrorDialog", "WIXUI_INSTALLDIR"];
        foreach (var property in project.Properties.Where(p => generated.Contains(p.Name) || p.Name.StartsWith("WixUI", StringComparison.OrdinalIgnoreCase)).ToList()) project.Properties.Remove(property);
        // The wizard says by itself which version is installed.
        foreach (var search in project.Searches.Where(s => s.Property == NoticeNames.Version).ToList()) project.Searches.Remove(search);
        foreach (var action in project.CustomActions.Where(a => a.Name.StartsWith(NoticeNames.Prefix, StringComparison.Ordinal)).ToList()) project.CustomActions.Remove(action);
        // Our own page for everyone or one person comes with everything it needs.
        foreach (var property in project.Properties.Where(p => ScopeNames.Properties.Contains(p.Name)).ToList()) project.Properties.Remove(property);
        foreach (var search in project.Searches.Where(s => ScopeNames.Properties.Contains(s.Property)).ToList()) project.Searches.Remove(search);
        foreach (var value in project.Registry.Where(r => r.Id == ScopeNames.Memory).ToList()) project.Registry.Remove(value);
        foreach (var action in project.CustomActions.Where(a => a.Name.StartsWith(ScopeNames.Prefix, StringComparison.Ordinal)).ToList()) project.CustomActions.Remove(action);
        foreach (var own in project.Environment.Where(e => e.Id.EndsWith(ScopeNames.OwnVariable, StringComparison.Ordinal) && project.Environment.Any(x => x.Id == e.Id[..^ScopeNames.OwnVariable.Length] && x.IsSystem)).ToList())
        {
            project.Environment.Remove(own);
            foreach (var value in project.Registry.Where(r => r.Id == Names.MsiIdentifier("reg_" + own.Id)).ToList()) project.Registry.Remove(value);
        }
        project.Msi.ExtraSecureProperties = project.Msi.ExtraHiddenProperties = "";

        var known = new HashSet<string>(project.CustomActions.Select(a => a.Name)) { "SetArpInstallLocation" };
        foreach (var action in project.CustomActions.ToList())
        {
            // Script and other legacy types have no project equivalent, and unscheduled ones only served the old dialogs.
            if (action.Kind == CustomActionKind.Other || action.Sequence == CustomActionSequence.NotScheduled || action.Name == "SetArpInstallLocation" || action.Name.StartsWith(MsiGenerator.UninstallFolderPrefix, StringComparison.Ordinal))
            {
                project.CustomActions.Remove(action);
                if (action.Kind == CustomActionKind.Other) notes?.Add($"The custom action '{action.Name}' was left out, because it uses a script or another method that projects do not support.");
                continue;
            }
            if (action.ImportedBinary is { } binary)
            {
                var name = Names.FileSystemSafe(binary) + (action.Kind == CustomActionKind.CallEmbeddedDll ? ".dll" : ".exe");
                Directory.CreateDirectory(Path.Combine(folder, "binaries"));
                database.ExtractStream("SELECT `Data` FROM `Binary` WHERE `Name` = ?", Path.Combine(folder, "binaries", name), binary);
                action.Source = Path.Combine("binaries", name);
                action.ImportedBinary = null;
            }
            (action.RawType, action.ImportedScript) = (null, null);
            // A project has its own standard sequence, so walk back to an anchor that exists there.
            var sequence = MsiReader.ReadSequence(database, action.Sequence == CustomActionSequence.UserInterface ? "InstallUISequence" : "InstallExecuteSequence");
            for (var i = sequence.FindIndex(s => s.Action == action.Name) - 1; i >= 0; i--)
                if (MsiStandard.IsExecuteAction(sequence[i].Action)) { (action.Position, action.Anchor) = (ActionPosition.After, sequence[i].Action); break; }
            if (!MsiStandard.IsExecuteAction(action.Anchor)) action.Anchor = "CostFinalize";
            // Deferred actions belong between these two, whatever the original order around them was.
            if (action.Timing is not CustomActionTiming.Immediate && action.Sequence != CustomActionSequence.UserInterface)
            {
                if (action.Anchor == "InstallFinalize") action.Position = ActionPosition.Before;
                else if (MsiStandard.Preparation.Contains(action.Anchor) || action is { Anchor: "InstallInitialize", Position: ActionPosition.Before }) (action.Position, action.Anchor) = (ActionPosition.After, "InstallInitialize");
            }
        }

        if (project.Warning.LogoInPackage)
        {
            Directory.CreateDirectory(Path.Combine(folder, "binaries"));
            database.ExtractStream("SELECT `Data` FROM `Binary` WHERE `Name` = ?", Path.Combine(folder, "binaries", "Warning logo.png"), WarningFiles.Logo);
            (project.Warning.LogoPath, project.Warning.LogoInPackage) = (Path.Combine("binaries", "Warning logo.png"), false);
        }

        if (project.Warning.AppLogoInPackage)
        {
            Directory.CreateDirectory(Path.Combine(folder, "binaries"));
            database.ExtractStream("SELECT `Data` FROM `Binary` WHERE `Name` = ?", Path.Combine(folder, "binaries", "Warning app logo.png"), WarningFiles.Icon);
            (project.Warning.AppLogoPath, project.Warning.AppLogoInPackage) = (Path.Combine("binaries", "Warning app logo.png"), false);
        }

        project.Formats = PackageFormats.Both;
        (project.Product.Description, project.Product.Comments) = (project.Product.Comments, "");
        project.Msix.IdentityName = Names.MsixIdentity(project.Product.Manufacturer, project.Product.Name);
        project.Msix.Publisher = "CN=" + project.Product.Manufacturer.Replace(",", "").Replace("\"", "");
        foreach (var shortcut in project.Shortcuts.Where(s => s.TargetFileId.Length > 0).DistinctBy(s => s.TargetFileId))
            project.Applications.Add(new() { Id = Names.UniqueId("App", project.Applications.Select(a => a.Id)), DisplayName = shortcut.Name, FileId = shortcut.TargetFileId, Arguments = shortcut.Arguments });
        return project;
    }

    /// <summary>Some tools list a file twice in one folder, in different versions. Windows keeps the newest, and so does the project.</summary>
    private static void MergeDuplicateFiles(PackageProject project, ICollection<string>? notes)
    {
        foreach (var group in project.Files.GroupBy(f => (f.DirectoryId, f.Name.ToLowerInvariant())).Where(g => g.Count() > 1).ToList())
        {
            var kept = group.OrderByDescending(f => Version.TryParse(f.Version, out var v) ? v : new Version(0, 0)).ThenByDescending(f => f.Sequence).First();
            foreach (var file in group.Where(f => f != kept))
            {
                project.Files.Remove(file);
                foreach (var s in project.Shortcuts.Where(s => s.TargetFileId == file.Id)) s.TargetFileId = kept.Id;
                foreach (var s in project.Services.Where(s => s.FileId == file.Id)) s.FileId = kept.Id;
                foreach (var a in project.CustomActions.Where(a => a.Source == file.Id)) a.Source = kept.Id;
                foreach (var t in project.FileAssociations) { if (t.FileId == file.Id) t.FileId = kept.Id; if (t.IconFileId == file.Id) t.IconFileId = kept.Id; }
                foreach (var l in project.Protocols) { if (l.FileId == file.Id) l.FileId = kept.Id; if (l.IconFileId == file.Id) l.IconFileId = kept.Id; }
                foreach (var f in project.FirewallRules.Where(f => f.FileId == file.Id)) f.FileId = kept.Id;
                foreach (var p in project.Permissions.Where(p => p.Target == PermissionTarget.File && p.TargetId == file.Id).ToList()) p.TargetId = kept.Id;
                foreach (var r in project.Registry) r.Value = r.Value.Replace($"[#{file.Id}]", $"[#{kept.Id}]").Replace($"[!{file.Id}]", $"[!{kept.Id}]");
            }
            notes?.Add($"'{kept.Name}' was in the package {group.Count()} times for the same folder. The newest version was kept.");
        }
    }

    private void NoteOmissions(ICollection<string>? notes, HashSet<string> handled)
    {
        if (notes is null) return;
        var held = RelatedContent.Held(Model);
        var filled = database.GetTables().Where(t => t[0] != '_' && !handled.Contains(t) && database.ReadTable(t).Any(r => !held.Contains(RelatedContent.KeyOf(t, r)))).ToList();
        if (filled.Any(Dialogs.Contains)) notes.Add("The setup windows were left out. Design new ones on the Setup wizard page.");
        var conditional = database.ReadTable("Component").Count(r => r.TextOrNull("Condition") is not null);
        if (conditional > 0) notes.Add($"{conditional} component{(conditional == 1 ? " was" : "s were")} installed only under a condition. The project always installs what is in {(conditional == 1 ? "it" : "them")}.");
        var fonts = Fonts.Of(Model).Select(f => f.Id).ToHashSet();
        if (filled.Contains("Font") && database.ReadTable("Font").Count(r => !fonts.Contains(r.Text("File_"))) is > 0 and var others) notes.Add($"{others} font{(others == 1 ? " is" : "s are")} not in the Fonts folder of Windows, and {(others == 1 ? "is" : "are")} installed like any other file.");
        foreach (var rule in MsiReader.FirewallTables.Where(filled.Contains).SelectMany(t => database.ReadTable(t).Where(r => !held.Contains(RelatedContent.KeyOf(t, r))))) notes.Add($"The firewall rule '{rule.Text("Name")}' was left out, because projects cannot express it.");
        // Tables that authoring tools add for their own use mean nothing without their custom actions.
        var standard = filled.Where(t => !Carried.Contains(t) && !Dialogs.Contains(t) && MsiSchema.Tables.ContainsKey(t)).Order(StringComparer.Ordinal).ToList();
        if (standard.Count > 0) notes.Add($"These tables were left out: {string.Join(", ", standard)}.");
        var custom = filled.Where(t => !MsiSchema.Tables.ContainsKey(t)).Order(StringComparer.Ordinal).ToList();
        if (custom.Count > 0) notes.Add($"These tables of the original authoring tool were left out: {string.Join(", ", custom)}.");
    }

    /// <summary>Puts the folders whose place is decided by a custom action where they belong. The project then needs that action no more.</summary>
    private static void PlaceSetFolders(PackageProject project)
    {
        foreach (var (directory, path) in project.Directories.Select(d => (d, project.FindSetPath(d))).Where(p => p.Item2 is not null).ToList())
        {
            foreach (var action in project.CustomActions.Where(a => a.Kind is CustomActionKind.SetDirectory or CustomActionKind.SetProperty && (a.Source == directory.Id || a.Source == DirectoryExtensions.Root && a.Target == $"[{directory.Id}]")).ToList()) project.CustomActions.Remove(action);
            var at = path!.LastIndexOf('\\');
            var parent = project.GetOrAddDirectory(path[..at]);
            if (project.Directories.FirstOrDefault(d => d != directory && d.ParentId == parent.Id && d.Name.Equals(path[(at + 1)..], StringComparison.OrdinalIgnoreCase)) is { } same)
            {
                // Keep the one with the name that people use on the command line.
                foreach (var child in project.Directories.Where(d => d.ParentId == same.Id)) child.ParentId = directory.Id;
                project.Directories.Remove(same);
                RenameDirectory(project, same.Id, directory.Id);
            }
            (directory.ParentId, directory.Name) = (parent.Id, path[(at + 1)..]);
        }
    }

    /// <summary>A folder with the name "." is the same place as the one around it. The project needs only one of them.</summary>
    private static void JoinSameFolders(PackageProject project)
    {
        foreach (var directory in project.Directories.Where(d => d.Name == ".").ToList())
        {
            if (project.Directories.FirstOrDefault(d => d.Id == directory.ParentId) is not { } parent || project.GetSameFolder(directory) == directory || project.CustomActions.Any(a => a.Source == directory.Id || a.Source == parent.Id)) continue;
            var (kept, gone) = WellKnownFolders.Find(parent.Id) is null ? (directory, parent) : (parent, directory);
            if (gone.Id == PackageProject.InstallDirId) continue;
            if (kept == directory) (directory.Name, directory.ParentId) = (parent.Name, parent.ParentId);
            project.Directories.Remove(gone);
            RenameDirectory(project, gone.Id, kept.Id);
        }
    }

    private static void RenameDirectory(PackageProject project, string from, string to)
    {
        foreach (var d in project.Directories) { if (d.Id == from) d.Id = to; if (d.ParentId == from) d.ParentId = to; }
        foreach (var f in project.Files.Where(f => f.DirectoryId == from)) f.DirectoryId = to;
        foreach (var s in project.Shortcuts) { if (s.DirectoryId == from) s.DirectoryId = to; if (s.WorkingDirectoryId == from) s.WorkingDirectoryId = to; }
        foreach (var l in project.Links) { if (l.DirectoryId == from) l.DirectoryId = to; l.Target = l.Target.Replace($"[{from}]", $"[{to}]"); }
        foreach (var p in project.Permissions.Where(p => p.TargetId == from)) p.TargetId = to;
        foreach (var r in project.Registry) r.Value = r.Value.Replace($"[{from}]", $"[{to}]");
        foreach (var e in project.Environment) e.Value = e.Value.Replace($"[{from}]", $"[{to}]");
        foreach (var a in project.CustomActions) { a.Condition = System.Text.RegularExpressions.Regex.Replace(a.Condition, $@"(?<![\w.]){System.Text.RegularExpressions.Regex.Escape(from)}(?![\w.])", to); if (a.Source == from) a.Source = to; a.Target = a.Target.Replace($"[{from}]", $"[{to}]"); }
    }

    public override void Dispose()
    {
        // A page may still be bringing the tables up to date in the background.
        using var guard = gate.EnterScope();
        database?.Dispose();
        try { Directory.Delete(work, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        base.Dispose();
    }
}
