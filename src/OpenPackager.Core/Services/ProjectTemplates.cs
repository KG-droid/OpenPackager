using System.Text.Json.Nodes;
using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

/// <summary>A starting point for a new project: one that comes with the program, or a project that was saved as a template.</summary>
/// <param name="Path">The file of a template the user saved. Null for the ones that come with the program.</param>
public sealed record ProjectTemplate(string Id, string Name, string Description, string? Path = null)
{
    public bool IsOwn => Path is not null;
    /// <summary>What the main file is: programs to start or a driver's .inf.</summary>
    public bool IsDriver => Id == ProjectTemplates.Driver;
}

/// <summary>What is different about each project made from a template.</summary>
public sealed record NewProject(string Name, string Manufacturer, string Version = "1.0.0", PackageFormats Formats = PackageFormats.Both)
{
    /// <summary>The folder the program runs from. Everything in it is packaged.</summary>
    public string Folder { get; init; } = "";
    /// <summary>The main program, or the .inf of a driver, relative to the folder.</summary>
    public string? MainFile { get; init; }
}

public static class ProjectTemplates
{
    public const string Desktop = "desktop", Service = "service", Tool = "tool", Driver = "driver";

    public static string Folder { get; set; } = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenPackager", "Templates");

    public static IReadOnlyList<ProjectTemplate> BuiltIn { get; } =
    [
        new(Desktop, "Desktop app", "A program with a Start menu entry"),
        new(Service, "Windows service", "Runs in the background and starts with Windows"),
        new(Tool, "Command-line tool", "Can be run by name from any folder"),
        new(Driver, "Driver", "Installs a driver package from its .inf file")
    ];

    /// <summary>All templates, the user's own ones last.</summary>
    public static IReadOnlyList<ProjectTemplate> GetAll()
    {
        if (!Directory.Exists(Folder)) return BuiltIn;
        return [.. BuiltIn, .. Directory.EnumerateFiles(Folder, "*" + ProjectSerializer.Extension).Order(StringComparer.CurrentCultureIgnoreCase).Select(p => new ProjectTemplate(p, System.IO.Path.GetFileNameWithoutExtension(p), "Your template", p))];
    }

    /// <summary>Keeps a copy of a project to start others from. Its files stay where they are.</summary>
    public static ProjectTemplate Save(PackageProject project, string baseFolder, string name)
    {
        var copy = ProjectSerializer.Clone(project);
        ProjectPaths.Map(copy, p => System.IO.Path.GetFullPath(System.IO.Path.Combine(baseFolder, p)));
        Directory.CreateDirectory(Folder);
        var path = System.IO.Path.Combine(Folder, Names.FileSystemSafe(name) + ProjectSerializer.Extension);
        ProjectSerializer.Save(copy, path);
        return new(path, System.IO.Path.GetFileNameWithoutExtension(path), "Your template", path);
    }

    public static PackageProject Create(ProjectTemplate template, NewProject wanted) => template.Path is { } path ? FromProject(ProjectSerializer.Load(path), wanted) : FromBuiltIn(template.Id, wanted);

    private static PackageProject FromBuiltIn(string id, NewProject wanted)
    {
        var project = PackageProject.CreateNew(wanted.Name, wanted.Manufacturer, id == Driver ? PackageFormats.Msi : wanted.Formats);
        project.Product.Version = wanted.Version;
        project.Msix.PublisherDisplayName = wanted.Manufacturer;
        if (id == Driver)
        {
            // The driver goes to Windows' own store, so there is nothing to put into a program folder.
            if (wanted.MainFile is { } inf) project.Drivers.Add(new() { Id = "Driver", InfPath = System.IO.Path.Combine(wanted.Folder, inf) });
            return project;
        }
        if (id == Tool) project.Environment.Add(new() { Id = "Path", Name = "Path", Value = "[INSTALLDIR]", Action = EnvironmentAction.Append });
        if (wanted.Folder.Length == 0) return project;
        var source = new FolderSource { Id = "AppFiles", SourceFolder = wanted.Folder, DirectoryId = PackageProject.InstallDirId };
        project.FolderSources.Add(source);
        if (wanted.MainFile is not { } program) return project;
        var file = ProjectResolver.FolderFileId(source, program);
        project.Applications.Add(new() { Id = "App", DisplayName = wanted.Name, FileId = file });
        if (id == Desktop) project.Shortcuts.Add(new() { Id = "StartMenu", Name = wanted.Name, DirectoryId = project.GetOrAddDirectory("ProgramMenuFolder").Id, TargetFileId = file });
        if (id == Service)
        {
            var name = new string([.. wanted.Name.Where(c => char.IsAsciiLetterOrDigit(c))]);
            project.Services.Add(new() { Id = "Service", Name = name.Length > 0 ? name : "Service", DisplayName = wanted.Name, FileId = file, RestartOnFailure = true });
        }
        return project;
    }

    private static PackageProject FromProject(PackageProject old, NewProject wanted)
    {
        var (name, maker) = (old.Product.Name, old.Product.Manufacturer);
        var source = old.FolderSources.FirstOrDefault(s => s.DirectoryId == PackageProject.InstallDirId) ?? old.FolderSources.FirstOrDefault();
        var main = old.Applications.FirstOrDefault()?.FileId ?? old.Services.FirstOrDefault()?.FileId ?? old.Shortcuts.FirstOrDefault(s => s.TargetFileId.Length > 0)?.TargetFileId;
        var program = source is not null && wanted is { Folder.Length: > 0, MainFile: not null } ? ProjectResolver.FolderFileId(source, wanted.MainFile) : null;

        // The old name is in titles, shortcuts and folders too, and everything that points at the main program has to point at the new one.
        var json = JsonNode.Parse(ProjectSerializer.Serialize(old))!;
        Replace(json);
        var project = ProjectSerializer.Deserialize(json.ToJsonString());
        void Replace(JsonNode node)
        {
            if (node is JsonArray array) { foreach (var child in array) if (child is not null) Replace(child); return; }
            if (node is not JsonObject properties) return;
            foreach (var (key, child) in properties.ToList())
            {
                if (child is JsonObject or JsonArray) { Replace(child); continue; }
                if (child is not JsonValue value || !value.TryGetValue<string>(out var text)) continue;
                if (key is "Name" or "Title" or "DisplayName" or "PublisherDisplayName" or "Manufacturer")
                {
                    if (text == name) properties[key] = wanted.Name;
                    else if (text == maker) properties[key] = wanted.Manufacturer;
                }
                else if (program is not null && main is not null && text == main && key != "Id") properties[key] = program;
            }
        }

        project.Product.Name = wanted.Name;
        project.Product.Manufacturer = wanted.Manufacturer;
        project.Product.Version = wanted.Version;
        project.Formats = wanted.Formats;
        // Its own identity, or Windows would take it for an update of the old one.
        project.Msi.UpgradeCode = PackageProject.NewGuid();
        (project.Msi.ProductCode, project.Msi.PreviousPackage, project.Distribution.WingetId) = ("", "", "");
        project.Msix.IdentityName = Names.MsixIdentity(wanted.Manufacturer, wanted.Name);
        if (wanted.Folder.Length > 0)
        {
            if (project.FolderSources.FirstOrDefault(s => s.Id == source?.Id) is { } folder) folder.SourceFolder = wanted.Folder;
            else project.FolderSources.Add(new() { Id = "AppFiles", SourceFolder = wanted.Folder, DirectoryId = PackageProject.InstallDirId });
        }
        return project;
    }
}

/// <summary>The paths in a project that point at files on this computer.</summary>
public static class ProjectPaths
{
    /// <summary>Changes every path. Empty ones and ones with variables are left alone.</summary>
    public static void Map(PackageProject project, Func<string, string> change)
    {
        string Move(string path) => path.Length == 0 || path.Contains("${") ? path : change(path);
        foreach (var f in project.Files) f.SourcePath = Move(f.SourcePath);
        foreach (var f in project.FolderSources) f.SourceFolder = Move(f.SourceFolder);
        foreach (var s in project.Shortcuts) s.IconPath = Move(s.IconPath);
        foreach (var c in project.Certificates) c.SourcePath = Move(c.SourcePath);
        foreach (var e in project.BrowserExtensions) e.SourcePath = Move(e.SourcePath);
        foreach (var d in project.Drivers) d.InfPath = Move(d.InfPath);
        foreach (var a in project.CustomActions.Where(a => a.Kind is CustomActionKind.CallEmbeddedDll or CustomActionKind.RunEmbeddedExe)) a.Source = Move(a.Source);
        foreach (var i in project.Prerequisites) i.SourcePath = Move(i.SourcePath);
        foreach (var i in project.LogoImages) i.SourcePath = Move(i.SourcePath);
        project.Msi.PreviousPackage = Move(project.Msi.PreviousPackage);
        project.Product.IconPath = Move(project.Product.IconPath);
        project.Msi.LicensePath = Move(project.Msi.LicensePath);
        foreach (var item in project.SetupLanguages) item.LicensePath = Move(item.LicensePath);
        project.SetupDesign.SideImagePath = Move(project.SetupDesign.SideImagePath);
        project.SetupDesign.LogoPath = Move(project.SetupDesign.LogoPath);
        project.Warning.LogoPath = Move(project.Warning.LogoPath);
        project.Warning.AppLogoPath = Move(project.Warning.AppLogoPath);
        project.Msix.LogoPath = Move(project.Msix.LogoPath);
        project.Signing.PfxPath = Move(project.Signing.PfxPath);
    }
}
