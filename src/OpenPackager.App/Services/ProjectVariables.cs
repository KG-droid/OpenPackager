using OpenPackager.App.Controls;
using OpenPackager.App.ViewModels;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.App.Services;

/// <summary>What a box is for, which decides the variables that work in it.</summary>
public enum VariableUse
{
    None,
    /// <summary>The name and folder of the package that is built.</summary>
    Output,
    /// <summary>The address people download the package from.</summary>
    Download,
    /// <summary>Text Windows Installer fills in once it knows every folder.</summary>
    Installed,
    /// <summary>The same, but before folders and files have their place.</summary>
    Early,
    /// <summary>Messages of the checks at the very start, before anyone has answered a question.</summary>
    Start,
    /// <summary>The setup wizard.</summary>
    Wizard,
    /// <summary>A password, account or number that is given when installing.</summary>
    Given,
    /// <summary>The message people see before a silent installation.</summary>
    Message,
    /// <summary>All that an MSIX knows.</summary>
    InstallFolder
}

/// <summary>The variables of a project.</summary>
public static class ProjectVariables
{
    public static VariableSet For(WorkspaceViewModel workspace, VariableUse use) => use switch
    {
        VariableUse.None => VariableSet.None,
        VariableUse.Output or VariableUse.Download => new(VariableSyntax.Reference, () => [.. Building(workspace, use)], token =>
            // The value may be a secret of the build server.
            Environment.GetEnvironmentVariable(token[2..^1]) is { Length: > 0 } ? new(token, token[2..^1], "Environment variable while building") : null),
        _ => new(VariableSyntax.Property, () => [.. Installing(workspace, use).DistinctBy(v => v.Token)], token =>
            use is not (VariableUse.InstallFolder or VariableUse.Wizard or VariableUse.Message) && token.Length > 3 && token[1] == '%' ? new(token, $"%{token[2..^1]}%", "Environment variable while installing") : null)
    };

    private static IEnumerable<Variable> Building(WorkspaceViewModel workspace, VariableUse use)
    {
        var model = workspace.Model;
        if (use == VariableUse.Download) yield return new("${File}", "File", "Name of the package file");
        yield return new("${Name}", "ProductName", "Name on the General page", model.Product.Name);
        yield return new("${Version}", "Version", "Product version on the General page", workspace.Paths.Expand(model.Product.Version, model));
        yield return new("${Architecture}", "Architecture", "Processor the package is for", model.Product.Architecture.ToString().ToLowerInvariant());
        yield return new("${Manufacturer}", "Manufacturer", "Manufacturer on the General page", model.Product.Manufacturer);
    }

    private static IEnumerable<Variable> Installing(WorkspaceViewModel workspace, VariableUse use)
    {
        var model = workspace.Model;
        var folder = new Variable(Property(PackageProject.InstallDirId), PackageProject.InstallDirId, "Install folder, with \\ at the end", Folder(PackageProject.InstallDirId));
        if (use == VariableUse.InstallFolder) { yield return folder; yield break; }
        if (use != VariableUse.Given)
        {
            yield return new("[ProductName]", "ProductName", "Name on the General page", model.Product.Name);
            yield return new("[ProductVersion]", "ProductVersion", "Version on the General page", workspace.Paths.Expand(model.Product.Version, model));
            if (use == VariableUse.Message) yield break;
            yield return new("[Manufacturer]", "Manufacturer", "Manufacturer on the General page", model.Product.Manufacturer);
        }
        if (use is VariableUse.Installed or VariableUse.Wizard) yield return folder;
        // The checks at the start run before the wizard.
        if (use != VariableUse.Start && workspace.IsProject && model.Msi.Ui == InstallerUi.Wizard)
            foreach (var q in SetupLayout.Answers(model)) yield return new(Property(q.Property), q.Property, $"Answer to \"{q.Label.TrimEnd(':')}\"", q.Kind == SetupQuestionKind.Password ? "" : q.InitialValue);
        foreach (var s in model.Searches.Where(s => s.Property.Length > 0)) yield return new(Property(s.Property), s.Property, "Found in the registry before setup starts");
        foreach (var p in model.Properties.Where(p => p.Name.Length > 0)) yield return new(Property(p.Name), p.Name, "Property of this package", p.Hidden ? "" : p.Value);
        if (use is VariableUse.Given or VariableUse.Wizard) yield break;
        yield return new("[ComputerName]", "ComputerName", "Name of the computer");
        yield return new("[LogonUser]", "LogonUser", "Who is installing");
        yield return new("[ProductCode]", "ProductCode", "Identifies this version of the product", model.Msi.ProductCode);
        if (use == VariableUse.Start) yield break;
        foreach (var f in WellKnownFolders.All) yield return new(Property(f.Id), f.Id, $"{f.DisplayName} folder of Windows, with \\ at the end".Replace("Windows folder of Windows", "Windows folder").Replace("drive folder of Windows", "drive"));
        if (use != VariableUse.Installed) yield break;
        foreach (var d in model.Directories.Where(d => d.Id != DirectoryExtensions.Root && WellKnownFolders.Find(d.Id) is null && d.Id != PackageProject.InstallDirId))
            yield return new(Property(d.Id), d.Name.Length > 1 ? d.Name : d.Id, "Folder in this package, with \\ at the end", Folder(d.Id));
        foreach (var f in workspace.FileChoices) yield return new($"[#{f.Id}]", f.Name, "Full path of this file", f.Detail);

        string Folder(string id) => model.Directories.Any(d => d.Id == id) ? model.GetDisplayPath(id) + "\\" : "";
    }

    private static string Property(string name) => $"[{name}]";
}
