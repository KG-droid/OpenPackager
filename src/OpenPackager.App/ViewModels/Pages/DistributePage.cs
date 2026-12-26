using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Controls;
using OpenPackager.App.Services;
using OpenPackager.Core;
using OpenPackager.Core.Distribution;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.App.ViewModels.Pages;

/// <summary>Turns a finished package into what Intune, winget or automatic updates need.</summary>
public sealed partial class DistributePage : PageViewModel
{
    // An opened package has no place to keep these.
    public DistributePage(WorkspaceViewModel workspace) : base(workspace) => Settings = workspace.IsProject ? Model.Distribution : new();

    public override string Key => "distribute";
    public override string Title => "Distribute";
    public override string Description => "Get the finished package to people with Intune, winget or automatic updates.";
    public override string Icon => "Distribute";
    public override string Group => "Finish";

    public DistributionSettings Settings { get; }

    [ObservableProperty] public partial IReadOnlyList<Choice> Packages { get; set; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPackage), nameof(IsIntune), nameof(IsMsix))]
    public partial string Selected { get; set; } = "";
    public bool HasPackage => Selected.Length > 0;
    public bool IsMsix => Path.GetExtension(Selected).ToLowerInvariant() is ".msix" or ".appx";
    public bool IsIntune => HasPackage && !IsMsix;
    public string SuggestedId => ReleasePackage.SuggestIdentifier(Model);
    partial void OnSelectedChanged(string value) => (Intune, WingetFolder) = (null, "");

    [ObservableProperty] public partial IntuneInstructions? Intune { get; set; }
    [ObservableProperty] public partial string WingetFolder { get; set; } = "";

    public override void Activated()
    {
        string[] paths;
        if (Workspace.IsProject)
        {
            var (msi, msix) = (OutputPaths.For(Model, Workspace.Paths, PackageFormats.Msi), OutputPaths.For(Model, Workspace.Paths, PackageFormats.Msix));
            paths = [Path.ChangeExtension(msi, ".exe"), msi, msix];
        }
        else paths = [Workspace.Document.Kind == DocumentKind.Transform ? "" : Workspace.Document.FilePath ?? ""];
        Packages = [.. paths.Where(File.Exists).Select(p => new Choice(p, Path.GetFileName(p)))];
        if (Packages.All(p => p.Id != Selected)) Selected = Packages.Count > 0 ? Packages[0].Id : "";
        OnPropertyChanged(nameof(SuggestedId));
    }

    [RelayCommand] private void GoToBuild() => Workspace.NavigateTo("build");

    private async Task<bool> Run(string title, Action<ReleasePackage, IProgress<BuildProgress>, CancellationToken> work)
    {
        if (!Workspace.IsProject && Workspace.IsDirty) { Shell.Notify("Save the package first. The file on disk is what gets distributed."); return false; }
        var path = Selected;
        return await Shell.RunAsync(title, (progress, cancel) => Task.Run(() =>
        {
            // The file itself is read, because the project may have changed since it was built.
            using var document = PackageFile.Open(ReleasePackage.ContentsOf(path));
            work(new(path, document), progress, cancel);
        }, cancel));
    }

    [RelayCommand]
    private async Task CreateIntune()
    {
        IntuneInstructions? made = null;
        var output = Path.ChangeExtension(Selected, ".intunewin");
        if (await Run("Creating the Intune file", (package, progress, cancel) => made = IntunePackage.Create(package, output, Settings.IntuneArguments, progress, cancel))) Intune = made;
    }
    [RelayCommand] private void ShowIntune() => Shell.OpenInExplorer(Intune!.Path);

    [RelayCommand]
    private async Task CreateWinget()
    {
        var folder = "";
        if (await Run("Creating the winget manifest", (package, _, _) =>
            folder = WingetManifest.Create(package, Settings, Path.Combine(Path.GetDirectoryName(package.Path)!, "winget", Names.FileSystemSafe(package.Model.Product.Name + " " + package.Model.Product.Version))))) WingetFolder = folder;
    }
    [RelayCommand] private void ShowWinget() => Shell.OpenInExplorer(Directory.EnumerateFiles(WingetFolder).First());

    [RelayCommand]
    private async Task CreateUpdates()
    {
        var output = "";
        if (!await Run("Creating the update file", (package, _, _) =>
        {
            var file = AppInstallerFile.Create(package, Settings);
            file.Save(output = Path.Combine(Path.GetDirectoryName(package.Path)!, AppInstallerFile.GetFileName(package.Model)));
        })) return;
        Shell.Notify($"Created {Path.GetFileName(output)}. Put it in the update location together with the MSIX.");
        Shell.OpenInExplorer(output);
    }
}
