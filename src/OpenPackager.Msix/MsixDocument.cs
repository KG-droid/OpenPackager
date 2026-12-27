using System.Runtime.Versioning;
using System.Xml;
using System.Xml.Linq;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Msix;

/// <summary>An existing MSIX open for editing. The original's signature is dropped when saving, so sign the result again.</summary>
[SupportedOSPlatform("windows")]
public sealed class MsixDocument : PackageDocument
{
    private readonly string work = Directory.CreateTempSubdirectory("openpackager-").FullName;
    private List<MsixPayload> payloads = [];
    private XDocument manifest = null!;
    private PackageProject original = null!;
    /// <summary>The fixups the file has, and how they looked when it was opened.</summary>
    private OpenedSupport? support;
    private string supportBefore = "";
    private string? configText;

    public override DocumentKind Kind => DocumentKind.Msix;
    public override PackageFormats SupportedFormats => PackageFormats.Msix;

    /// <summary>Set when Registry.dat could not be read, in which case it is preserved unchanged.</summary>
    public string? RegistryProblem { get; private set; }

    /// <summary>What the fixups of the package have that cannot be edited here. They are then kept as they are.</summary>
    public string? SupportProblem { get; private set; }

    public static MsixDocument Open(string path, IProgress<BuildProgress>? progress = null)
    {
        var document = new MsixDocument();
        try { document.Load(Path.GetFullPath(path), progress); return document; }
        catch { document.Dispose(); throw; }
    }

    private void Load(string path, IProgress<BuildProgress>? progress = null)
    {
        FilePath = path;
        var folder = Path.Combine(work, Guid.NewGuid().ToString("N"));
        payloads = MsixArchive.Extract(path, folder, WorkProgress.Part(progress, 0, 0.95));
        manifest = XDocument.Load(Path.Combine(folder, MsixArchive.ManifestName));
        var config = payloads.FirstOrDefault(p => p.PackagePath.Equals(PackageSupport.ConfigName, StringComparison.OrdinalIgnoreCase));
        configText = config is null ? null : File.ReadAllText(config.SourcePath);
        string? problem = null;
        support = config is null ? null : PackageSupport.Read(config.SourcePath, manifest, out problem);
        SupportProblem = problem;
        // The model has the programs themselves. The launcher comes back when the manifest is written.
        if (support is not null) PackageSupport.Direct(manifest, support.Programs.GetValueOrDefault);
        ReadModel();
        // Its launcher reads the same config.json, and does not work with another launcher around it.
        if (config is not null && support is null && SupportProblem is null && Model.Applications.Any(HasLauncher)) SupportProblem = "Advanced Installer's launcher";
        supportBefore = SupportState();
    }

    private string SupportState() => System.Text.Json.JsonSerializer.Serialize(Model.Fixups) + string.Join('|', Model.Applications.Select(a => $"{a.Id}={PathOf(a.FileId) ?? a.ExecutablePath}"))
        + (Model.Fixups.Any(f => f.Kind == FixupKind.Libraries) ? string.Join('|', Model.Files.Select(f => PathOf(f.Id)).Where(f => f?.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) == true)) : "");
    private bool SupportChanged => SupportState() != supportBefore;

    private void ReadModel(IEnumerable<FileItem>? newFiles = null)
    {
        var project = new PackageProject { Formats = PackageFormats.Msix };
        project.Directories.Add(new() { Id = PackageProject.InstallDirId, ParentId = DirectoryExtensions.Root, Name = "Package", IsImported = true });
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var payload in payloads)
        {
            if (payload.PackagePath is MsixRegistry.MachineHive or MsixRegistry.UserHive && RegistryProblem is null) continue;
            var parts = payload.PackagePath.Split('\\');
            var directory = parts.Length == 1 ? PackageProject.InstallDirId : project.GetOrAddDirectory(PackageProject.InstallDirId + "\\" + string.Join('\\', parts[..^1])).Id;
            var id = "file_" + Names.Hash(payload.PackagePath.ToLowerInvariant());
            ids[payload.PackagePath] = id;
            project.Files.Add(new() { Id = id, IsImported = true, DirectoryId = directory, Name = parts[^1], Size = new FileInfo(payload.SourcePath).Length });
        }
        foreach (var file in newFiles ?? []) project.Files.Add(file);
        foreach (var fixup in support?.Fixups ?? []) project.Fixups.Add(fixup);
        ManifestEditor.Read(manifest, project, path => ids.GetValueOrDefault(path.Replace('/', '\\')));
        try
        {
            var hives = payloads.Where(p => p.PackagePath is MsixRegistry.MachineHive or MsixRegistry.UserHive).ToList();
            if (hives.Count > 0) foreach (var item in MsixRegistry.Read(Path.GetDirectoryName(hives[0].SourcePath)!)) project.Registry.Add(item);
        }
        catch (Exception ex) { RegistryProblem = ex.Message; }
        original = ProjectSerializer.Clone(project);
        Model = project;
    }

    public override string? GetContentHash(FileItem file) => payloads.FirstOrDefault(p => "file_" + Names.Hash(p.PackagePath.ToLowerInvariant()) == file.Id) is { } payload ? PackageComparer.HashFile(payload.SourcePath) : null;

    /// <summary>The manifest including the edits made so far.</summary>
    public string GetManifestText()
    {
        var result = GetManifest(true);
        return result.Declaration + Environment.NewLine + result;
    }

    /// <summary>A copy of the manifest with the edits of the other pages, and those of the manifest builder when asked for.</summary>
    public XDocument GetManifest(bool withEdits)
    {
        ApplyModel();
        var copy = new XDocument(manifest);
        AddSupport(copy, CurrentFiles(), null);
        if (withEdits) ManifestEdits.Apply(copy, Model.Msix.ManifestEdits);
        return copy;
    }

    /// <summary>Lets the applications start with their fixups, and returns the files to add for that.</summary>
    private IReadOnlyList<MsixPayload> AddSupport(XDocument to, IReadOnlyList<MsixPayload> files, string? folder)
    {
        if (SupportProblem is not null) return [];
        if (SupportChanged) return PackageSupport.Apply(to, Model, files, folder);
        if (support is not null) PackageSupport.UseLaunchers(to, support);
        return [];
    }

    /// <summary>The files of the package without the hives, and without fixups that are made anew.</summary>
    private List<MsixPayload> CurrentFiles()
    {
        var stored = payloads.ToDictionary(p => "file_" + Names.Hash(p.PackagePath.ToLowerInvariant()), p => p.SourcePath);
        var renew = support is not null && SupportChanged;
        return [.. Model.Files.Select(f => new MsixPayload(PathOf(f.Id) ?? "", f.SourcePath.Length > 0 ? Path.Combine(BaseFolder, f.SourcePath) : stored.GetValueOrDefault(f.Id) ?? "")).Where(f => !renew || !PackageSupport.IsSupportFile(f.PackagePath))];
    }

    /// <summary>Replaces the manifest with edited text and reads the model from it again.</summary>
    public void SetManifestText(string text)
    {
        XDocument parsed;
        try { parsed = XDocument.Parse(text); }
        catch (XmlException ex) { throw new BuildException($"The manifest is not valid XML. Line {ex.LineNumber}: {ex.Message}"); }
        if (SupportProblem is null) PackageSupport.Direct(parsed, id => Model.Applications.FirstOrDefault(a => a.Id == id) is { } app ? PathOf(app.FileId) ?? app.ExecutablePath : null);
        ManifestEditor.Read(parsed, new PackageProject(), _ => null); // Reports missing essentials before anything is replaced.
        var (registry, files, fixups) = (Model.Registry.ToList(), Model.Files.ToList(), Model.Fixups.ToList());
        manifest = parsed;
        ReadModel(files.Where(f => !f.IsImported));
        // Edits outside the manifest stay pending.
        foreach (var file in Model.Files.Where(f => f.IsImported && files.All(x => x.Id != f.Id)).ToList()) Model.Files.Remove(file);
        foreach (var file in files.Where(f => f.IsImported && f.SourcePath.Length > 0)) if (Model.Files.FirstOrDefault(f => f.Id == file.Id) is { } match) match.SourcePath = file.SourcePath;
        Model.Registry.Clear();
        foreach (var item in registry) Model.Registry.Add(item);
        Model.Fixups.Clear();
        foreach (var item in fixups) Model.Fixups.Add(item);
    }

    private void ApplyModel()
    {
        ManifestEditor.Update(manifest, original, Model, id => PathOf(id));
        // The manifest now matches the model. Files and registry entries are compared again when saving.
        var baseline = ProjectSerializer.Clone(Model);
        baseline.Files = original.Files;
        baseline.Registry = original.Registry;
        original = baseline;
    }

    /// <summary>Whether Advanced Installer's launcher starts a program in the package.</summary>
    public bool HasForeignLauncher => Model.Applications.Any(HasLauncher);
    public bool HasLauncher(MsixApplication application) => LauncherStub.IsStub(PathOf(application.FileId) ?? application.ExecutablePath);

    /// <summary>What the launcher of Advanced Installer does for an application. Empty when the program starts directly.</summary>
    public IReadOnlyList<StubSetting> GetLauncherSettings(MsixApplication application)
    {
        if ((PathOf(application.FileId) ?? application.ExecutablePath) is not { } program || !LauncherStub.IsStub(program)) return [];
        var paths = Model.Files.Select(f => PathOf(f.Id)).OfType<string>().ToList();
        return LauncherStub.Read(Model, application.Id, program, configText, p => paths.Any(f => f.Equals(p, StringComparison.OrdinalIgnoreCase) || f.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase)));
    }

    private string? PathOf(string fileId)
    {
        if (Model.Files.FirstOrDefault(f => f.Id == fileId) is not { } file || Model.GetMsixPath(file.DirectoryId) is not { } folder) return null;
        return folder.Length > 0 ? folder + "\\" + file.Name : file.Name;
    }

    public override void Save(string path, IProgress<BuildProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        path = Path.GetFullPath(path);
        ApplyModel();
        foreach (var file in Model.Files)
        {
            if (PathOf(file.Id) is null) throw new BuildException($"'{file.Name}' has no folder.");
            if (file.SourcePath.Length == 0 && !payloads.Any(p => "file_" + Names.Hash(p.PackagePath.ToLowerInvariant()) == file.Id)) throw new BuildException($"The content of '{file.Name}' is missing.");
        }
        var files = CurrentFiles();
        files.AddRange(AddSupport(new XDocument(manifest), files, Path.Combine(work, Guid.NewGuid().ToString("N"))));
        var hives = payloads.Where(p => p.PackagePath is MsixRegistry.MachineHive or MsixRegistry.UserHive).ToList();
        if (RegistryProblem is null) files.AddRange(UpdateRegistry(hives));
        var temp = path + ".saving";
        try { MsixArchive.Write(temp, files, GetManifest(true), WorkProgress.Part(progress, 0, 0.8), cancellationToken); File.Move(temp, path, true); }
        finally { File.Delete(temp); }
        Load(path, WorkProgress.Part(progress, 0.8, 1));
        progress?.Report(new($"Saved {path}", 1));
    }

    private IEnumerable<MsixPayload> UpdateRegistry(List<MsixPayload> hives)
    {
        static string Signature(RegistryItem r) => $"{r.Root}|{r.Key}|{r.Name}|{r.Type}|{r.Value}";
        var (before, after) = (original.Registry.ToDictionary(Signature), Model.Registry.DistinctBy(Signature).ToDictionary(Signature));
        var removed = before.Where(b => !after.ContainsKey(b.Key)).Select(b => b.Value).ToList();
        var added = after.Where(a => !before.ContainsKey(a.Key)).Select(a => a.Value).ToList();
        if (removed.Count + added.Count == 0) return hives;
        var folder = Directory.CreateDirectory(Path.Combine(work, "hives" + Guid.NewGuid().ToString("N"))).FullName;
        foreach (var hive in hives) File.Copy(hive.SourcePath, Path.Combine(folder, hive.PackagePath));
        MsixRegistry.Update(folder, removed, added);
        return Directory.EnumerateFiles(folder).Select(f => new MsixPayload(Path.GetFileName(f), f)).ToList();
    }

    /// <summary>The images the manifest names as logos, in every size the package has.</summary>
    public IReadOnlyList<(string Logo, FileItem File)> GetLogoFiles()
    {
        var current = GetManifest(true);
        var names = current.Descendants().Attributes().Where(a => a.Name.LocalName.EndsWith("Logo", StringComparison.Ordinal)).Select(a => a.Value)
            .Concat(current.Root!.Elements().Where(e => e.Name.LocalName == "Properties").Elements().Where(e => e.Name.LocalName == "Logo").Select(e => e.Value)).Select(v => v.Replace('/', '\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var files = Model.Files.Select(f => (Path: PathOf(f.Id) ?? "", File: f)).ToList();
        return [.. names.SelectMany(name =>
        {
            var (start, extension) = (Path.ChangeExtension(name, null), Path.GetExtension(name));
            return files.Where(f => f.Path.Equals(name, StringComparison.OrdinalIgnoreCase) || f.Path.StartsWith(start + ".", StringComparison.OrdinalIgnoreCase) && f.Path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                .Select(f => (Path.GetFileName(start), f.File));
        }).DistinctBy(f => f.File)];
    }

    /// <summary>Where the content of a file can be read, or null when it is missing.</summary>
    public string? ContentPath(FileItem file)
    {
        var path = file.SourcePath.Length > 0 ? Path.Combine(BaseFolder, file.SourcePath) : payloads.FirstOrDefault(p => "file_" + Names.Hash(p.PackagePath.ToLowerInvariant()) == file.Id)?.SourcePath;
        return File.Exists(path) ? path : null;
    }

    public void ExtractFiles(Func<FileItem, string?> target, CancellationToken cancellationToken = default, IProgress<BuildProgress>? progress = null)
    {
        var stored = payloads.ToDictionary(p => "file_" + Names.Hash(p.PackagePath.ToLowerInvariant()), p => p.SourcePath);
        var chosen = Model.Files.Select(f => (From: f.SourcePath.Length > 0 ? Path.Combine(BaseFolder, f.SourcePath) : stored[f.Id], To: target(f))).Where(f => f.To is not null).ToList();
        var meter = new WorkProgress(progress, "Extracting files", progress is null ? 0 : chosen.Sum(f => new FileInfo(f.From) is { Exists: true } i ? i.Length : 0));
        foreach (var (from, path) in chosen.Select(f => (f.From, f.To!)))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            meter.Copy(from, path, cancellationToken);
        }
    }

    public override void Dispose()
    {
        try { Directory.Delete(work, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        base.Dispose();
    }
}
