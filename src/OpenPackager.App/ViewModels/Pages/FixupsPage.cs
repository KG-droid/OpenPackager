using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Controls;
using OpenPackager.App.Services;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msix;

namespace OpenPackager.App.ViewModels.Pages;

public sealed partial class FixupsPage : PageViewModel
{
    public FixupsPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Editor = new(Model.Fixups, () => new(), f => $"{Text.Of(f.Kind)} {f.Files} {f.Key} {f.Name}")
        {
            AddLabel = "Add fixup", EmptyTitle = "No fixups",
            EmptyText = "Most programs work in an MSIX as they are. When one cannot save its files, does not find something or stops with an error, a fixup often helps."
        };
        Editor.SelectionChanged += Watch;
    }

    public override string Key => "fixups";
    public override string Title => "Fixups";
    public override string Description => "Help for programs that break the rules of MSIX, without changing the program.";
    public override string Icon => "Fixups";
    public override string Group => "MSIX";
    public override PackageFormats Formats => PackageFormats.Msix;
    public override int Count => Model.Fixups.Count;
    public ListEditor<AppFixup> Editor { get; }
    public override void Reveal(string itemId) => Editor.SelectById(itemId);
    public override void Activated() { OnPropertyChanged(nameof(Applications)); Watch(); }
    public override void ProjectChanged() { base.ProjectChanged(); OnPropertyChanged(nameof(Applications)); }

    public IReadOnlyList<Choice> Applications => [new("", "All applications"), .. Model.Applications.Select(a => new Choice(a.Id, a.DisplayName.Length > 0 ? a.DisplayName : a.Id))];
    public string? SupportProblem => (Workspace.Document as MsixDocument)?.SupportProblem;
    public string ProblemText => (Workspace.Document as MsixDocument)?.HasForeignLauncher == true
        ? "The fixups of this package work through Advanced Installer's launcher, so they cannot be edited here. The Applications page shows what they do, and they stay as they are when you save."
        : $"This package already has fixups with something that cannot be edited here: {SupportProblem}. They stay as they are when you save.";
    public bool HasProblem => SupportProblem is not null;
    public bool CanEdit => !HasProblem;

    private AppFixup? watched;
    private void Watch()
    {
        if (watched is not null) watched.PropertyChanged -= OnItem;
        watched = Editor.Selected;
        if (watched is not null) watched.PropertyChanged += OnItem;
        Describe();
    }

    private void OnItem(object? sender, PropertyChangedEventArgs e) { if (e.PropertyName is nameof(AppFixup.Kind) or nameof(AppFixup.RegistryFix)) Describe(); }

    private FixupKind? Kind => Editor.Selected?.Kind;
    public bool IsFiles => Kind == FixupKind.SaveFiles;
    public bool IsStart => Kind == FixupKind.StartFolder;
    public bool IsRegistry => Kind == FixupKind.Registry;
    public bool IsVariable => Kind == FixupKind.Variable;
    public bool HasFolder => IsFiles || IsStart;
    public string Explanation => Kind switch
    {
        FixupKind.SaveFiles => "The folder of an MSIX is read-only. The program gets a copy of these files for each user in AppData when it wants to change them, and does not notice.",
        FixupKind.StartFolder => "Windows starts programs in an MSIX in its System32 folder. With any fixup the program starts in its own folder. Here you can choose another one.",
        FixupKind.Libraries => "Windows does not look for libraries in other folders of the package. The program then gets the ones that are in the package, whichever folder they are in.",
        FixupKind.Registry => Editor.Selected!.RegistryFix switch
        {
            RegistryFix.ReadAndWrite => "Some programs ask for full control of a key, which Windows refuses in an MSIX. They then get permission to read and write.",
            RegistryFix.ReadOnly => "The program only gets permission to read, also when it asks to write. For keys of the computer that it does not need to change.",
            RegistryFix.AsMuchAsAllowed => "The program gets every permission that Windows allows, whatever it asks for.",
            RegistryFix.IgnoreDelete => "When Windows refuses to delete a key or value, the program is told that it worked.",
            _ => "The program cannot see the key, as if it did not exist."
        },
        FixupKind.Variable => "An MSIX cannot set environment variables. This one is only there for the program.",
        _ => ""
    };

    private void Describe()
    {
        foreach (var name in (string[])[nameof(IsFiles), nameof(IsStart), nameof(IsRegistry), nameof(IsVariable), nameof(HasFolder), nameof(Explanation)]) OnPropertyChanged(name);
    }

    [RelayCommand]
    private void Suggest()
    {
        IReadOnlyList<string> files;
        try { files = Workspace.Document is MsixDocument ? [.. Model.Files.Select(f => (f.Name, Folder: Model.GetMsixPath(f.DirectoryId))).Where(f => f.Folder is not null).Select(f => f.Folder!.Length > 0 ? f.Folder + "\\" + f.Name : f.Name)] : MsixBuilder.Preview(Model, Workspace.Paths).Files; }
        catch (Exception ex) when (ex is BuildException or IOException) { Shell.Notify(ex.Message); return; }
        // Files that a folder of the project brings in are not in the model itself.
        var resolved = Workspace.Document is MsixDocument ? Model : ProjectResolver.Resolve(Model, Workspace.Paths);
        var count = 0;
        foreach (var application in resolved.Applications)
            foreach (var fixup in PackageSupport.Suggest(resolved, application, files))
            {
                fixup.Id = Names.UniqueId("fixup", Model.Fixups.Select(f => f.Id));
                Model.Fixups.Add(fixup);
                if (resolved != Model) resolved.Fixups.Add(fixup);
                count++;
            }
        Editor.Selected ??= Model.Fixups.FirstOrDefault();
        Shell.Notify(count == 0 ? "Nothing in the package points to a fixup that is not there yet." : $"Added {count} fixup{(count == 1 ? "" : "s")}. Try the program with and without, and remove what it does not need.");
    }
}
