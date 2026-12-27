using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Controls;
using OpenPackager.App.Services;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Core.Signing;
using OpenPackager.Msi;
using OpenPackager.Msix;

namespace OpenPackager.App.ViewModels.Pages;

public sealed partial class GeneralPage : PageViewModel
{
    public GeneralPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Msi.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MsiSettings.FileReplacement)) OnPropertyChanged(nameof(CanCompare)); };
        if (!workspace.IsProject) return;
        Product.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ProductInfo.Architecture)) MoveInstallFolder(); };
        Msi.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MsiSettings.Scope)) MoveInstallFolder(); };
    }

    public bool CanCompare => Workspace.IsProject && Msi.FileReplacement != FileReplacement.Always;
    public override string Key => "general";
    public override string Title => "General";
    public override string Description => "What the package is called, who makes it and how it installs.";
    public override string Icon => "General";
    public override string Group => "Package";

    public ProductInfo Product => Model.Product;
    public MsiSettings Msi => Model.Msi;
    public MsixSettings Msix => Model.Msix;

    /// <summary>Program Files, Program Files (x86) or the user's profile, unless the user moved the folder elsewhere.</summary>
    private void MoveInstallFolder()
    {
        var parent = Model.Directories.FirstOrDefault(d => d.Id == PackageProject.InstallDirId)?.ParentId;
        var item = Model.Directories.FirstOrDefault(d => d.Id == parent);
        if (parent is "ProgramFilesFolder" or "ProgramFiles64Folder" || item is { ParentId: "LocalAppDataFolder", Name: "Programs" }) Model.ResetInstallFolder();
    }

    [RelayCommand] private void DesignWizard() => Workspace.NavigateTo("setup-ui");
    [RelayCommand] private void NewUpgradeCode() => Msi.UpgradeCode = PackageProject.NewGuid();
    [RelayCommand] private void NewProductCode() => Msi.ProductCode = PackageProject.NewGuid();
    [RelayCommand] private void ClearProductCode() => Msi.ProductCode = "";
    [RelayCommand] private void SuggestIdentity() => (Msix.IdentityName, Msix.Publisher) = (Names.MsixIdentity(Product.Manufacturer, Product.Name), "CN=" + Product.Manufacturer.Replace(",", "").Replace("\"", ""));
}

public sealed partial class SigningPage : PageViewModel
{
    public SigningPage(WorkspaceViewModel workspace) : base(workspace) => Signing.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SigningSettings.Source)) CheckTrust(); };

    private string Publisher => Model.Msix.Publisher;
    [ObservableProperty] public partial bool IsTrusted { get; set; }
    public string TrustText => IsTrusted ? "This computer trusts your test certificate, so it will install the MSIX."
        : "This computer does not trust your test certificate yet, so it will refuse the MSIX. Trusting it needs administrator rights.";
    partial void OnIsTrustedChanged(bool value) => OnPropertyChanged(nameof(TrustText));

    public bool HasRealCertificate => Signing.Source is SigningSource.PfxFile or SigningSource.CertificateStore;

    private void CheckTrust()
    {
        OnPropertyChanged(nameof(HasRealCertificate));
        try { IsTrusted = Signing.Source == SigningSource.SelfSigned && PackageSigner.IsSelfSignedTrusted(Publisher); }
        catch (System.Security.Cryptography.CryptographicException) { IsTrusted = false; }
    }

    [RelayCommand]
    private async Task ChangeTrust()
    {
        var trust = !IsTrusted;
        if (await Shell.RunAsync(trust ? "Trusting the test certificate" : "Removing the test certificate", (_, c) => PackageSigner.SetSelfSignedTrustAsync(Publisher, trust, c)))
            Shell.Notify(trust ? "This computer now installs packages signed with your test certificate." : "This computer no longer trusts your test certificate.");
        CheckTrust();
    }

    public override string Key => "signing";
    public override string Title => "Signing";
    public override string Description => "Windows installs an MSIX only when it is signed by a certificate the computer trusts. Signing an MSI is recommended.";
    public override string Icon => "Signing";
    public override string Group => "Finish";
    public SigningSettings Signing => Model.Signing;

    [ObservableProperty] public partial IReadOnlyList<Choice> StoreCertificates { get; set; } = [];
    [ObservableProperty] public partial bool HasSignTool { get; set; }
    [ObservableProperty] public partial string SignToolText { get; set; } = "";

    public override void Activated()
    {
        var tool = PackageSigner.FindSignTool();
        HasSignTool = tool is not null;
        SignToolText = tool is null ? "Signing uses Microsoft's SignTool, which was not found on this computer." : $"Using {tool}";
        try { StoreCertificates = [.. PackageSigner.GetStoreCertificates().Select(c => new Choice(c.Thumbprint, c.Subject, $"Expires {c.Expires:d}" + (c.IsComputer ? ", computer store" : "")))]; }
        catch (System.Security.Cryptography.CryptographicException) { StoreCertificates = []; }
        CheckTrust();
    }

    [RelayCommand]
    private async Task DownloadSignTool()
    {
        if (await Shell.RunAsync("Downloading SignTool from nuget.org", (p, c) => PackageSigner.DownloadSignToolAsync(p, c))) Shell.Notify("SignTool is ready to use.");
        Activated();
    }

    [RelayCommand]
    private async Task CreateTestCertificate()
    {
        var password = await Shell.PromptAsync("Create a test certificate", "Choose a password that protects the certificate file", "", "Continue");
        if (string.IsNullOrEmpty(password)) return;
        if (await Shell.PickSaveAsync("Save the certificate", "TestCertificate", FileKind.Pfx) is not { } path) return;
        var publisher = Model.Msix.Publisher;
        (string Pfx, string Cer) created = default;
        if (!await Shell.RunAsync("Creating certificate", (_, _) => Task.Run(() => created = PackageSigner.CreateTestCertificate(publisher, password, path)))) return;
        (Signing.Source, Signing.PfxPath, Signing.PfxPassword) = (SigningSource.PfxFile, Workspace.Relative(path), password);
        OnPropertyChanged(nameof(Signing));
        await Shell.AskAsync("Certificate created", $"Packages will be signed as {publisher}.\n\nComputers only accept a test certificate after you install {Path.GetFileName(created.Cer)} into Trusted People on the local machine. Use it for testing, not for software you give to others.", "OK");
    }

    /// <summary>MSIX requires the publisher to equal the certificate's subject, character for character.</summary>
    [RelayCommand]
    private async Task MatchPublisher()
    {
        try
        {
            var subject = Signing.Source == SigningSource.CertificateStore ? StoreCertificates.FirstOrDefault(c => c.Id.Equals(Signing.Thumbprint, StringComparison.OrdinalIgnoreCase))?.Name
                : Signing.PfxPath.Length > 0 ? ReadSubject() : null;
            if (subject is null) { Shell.Notify("Choose a certificate first."); return; }
            Model.Msix.Publisher = subject;
            Shell.Notify($"The MSIX publisher is now {subject}");
        }
        catch (Exception ex) when (ex is IOException or System.Security.Cryptography.CryptographicException) { await Shell.AskAsync("The certificate could not be read", ex.Message + "\n\nCheck the password and try again.", "OK"); }
    }

    private string ReadSubject()
    {
        using var certificate = ProjectResolver.LoadCertificate(Workspace.Paths.Resolve(Signing.PfxPath), Signing.PfxPassword);
        return certificate.Subject;
    }

    [RelayCommand]
    private async Task SignFile()
    {
        if (Signing.Source == SigningSource.None) { Shell.Notify("Choose a certificate first."); return; }
        if ((await Shell.PickFilesAsync("Choose a package to sign", false, new FileKind("Packages", "*.msi", "*.msix", "*.appx"))).FirstOrDefault() is not { } path) return;
        if (await Shell.RunAsync($"Signing {Path.GetFileName(path)}", (p, c) => PackageSigner.SignAsync(path, Signing, Model.Product.Name, Workspace.Paths, p, c, Publisher))) Shell.Notify($"Signed {Path.GetFileName(path)}");
    }
}

public sealed partial class BuildPage : PageViewModel
{
    public BuildPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Workspace.PropertyChanged += OnWorkspace;
        Workspace.Model.PropertyChanged += (_, _) => { OnPropertyChanged(nameof(BuildMsi)); OnPropertyChanged(nameof(BuildMsix)); };
        void OnWorkspace(object? sender, PropertyChangedEventArgs e)
        {
            // The page lives as long as its model; detach once undo or reload replaced it.
            if (Workspace.Model != Model) { Workspace.PropertyChanged -= OnWorkspace; return; }
            if (e.PropertyName == nameof(WorkspaceViewModel.StatusText)) OnPropertyChanged(nameof(NoProblems));
        }
    }

    public override string Key => "build";
    public override string Title => Workspace.IsProject ? "Build" : "Check and save";
    public override string Description => Workspace.IsProject ? "Check the project and create the packages." : "Review problems, then save the package or take it apart.";
    public override string Icon => "Build";
    public override string Group => "Finish";
    public OutputSettings Output => Model.Output;
    public bool NoProblems => Workspace.Problems.Count == 0;
    public bool IsMsi => Workspace.Document.Kind == DocumentKind.Msi;
    public bool IsPackage => !Workspace.IsProject;

    public bool BuildMsi { get => Model.Formats.HasFlag(PackageFormats.Msi); set => Model.Formats = value ? Model.Formats | PackageFormats.Msi : Model.Formats & ~PackageFormats.Msi; }
    public bool BuildMsix { get => Model.Formats.HasFlag(PackageFormats.Msix); set => Model.Formats = value ? Model.Formats | PackageFormats.Msix : Model.Formats & ~PackageFormats.Msix; }

    public ObservableCollection<BuildOutput> Results { get; } = [];
    public bool HasResults => Results.Count > 0;

    [RelayCommand]
    private async Task Build()
    {
        Workspace.Settle();
        if (Model.Formats == PackageFormats.None) { Shell.Notify("Choose MSI, MSIX or both."); return; }
        if (Model.Signing.Source == SigningSource.PfxFile && string.IsNullOrEmpty(Model.Signing.PfxPassword) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable(PackageSigner.PasswordVariable)))
        {
            Workspace.NavigateTo("signing");
            Shell.Notify("Enter the certificate password, then build again. It is never saved.");
            return;
        }
        var (checking, where) = (ProjectSerializer.Clone(Model), Workspace.Paths);
        if ((await Task.Run(() => ProjectValidator.Validate(checking, where))).Where(d => d.Severity == Severity.Error).ToList() is { Count: > 0 } wrong)
        {
            Workspace.OpenProblem(wrong[0]);
            Shell.Notify($"Fix this before you build: {wrong[0].Message}{(wrong.Count > 1 ? $" There {(wrong.Count == 2 ? "is 1 more problem" : $"are {wrong.Count - 1} more problems")} on the Build page." : "")}");
            return;
        }
        Results.Clear();
        PickedUp = [];
        OnPropertyChanged(nameof(HasResults));
        var (project, paths) = (Model, Workspace.Paths);
        var copy = ProjectSerializer.Clone(project);
        copy.Signing.PfxPassword = project.Signing.PfxPassword;
        var done = new List<BuildResult>();
        await Workspace.CheckMirrorsAsync();
        var mirrored = Workspace.MirrorChanges;
        var ok = await Shell.RunAsync("Building", (progress, cancel) => Task.Run(async () =>
        {
            var builders = new IPackageBuilder[] { new MsiBuilder(), new MsixBuilder() }.Where(b => copy.Formats.HasFlag(b.Format)).ToList();
            foreach (var (i, builder) in builders.Index())
                done.Add(await builder.BuildAsync(copy, paths, new BuildOptions(), WorkProgress.Part(progress, (double)i / builders.Count, (i + 1.0) / builders.Count), cancel));
        }, cancel));
        foreach (var result in done) foreach (var path in (string[])[result.Path, .. result.AlsoCreated]) Results.Add(new(path, result.Format, new FileInfo(path).Length, result.Duration));
        OnPropertyChanged(nameof(HasResults));
        PickedUp = ok ? mirrored : [];
        if (ok) Workspace.AcceptMirrors();
        if (ok) Shell.Notify(Results.Count == 1 ? "The package is ready." : $"{Results.Count} packages are ready.");
    }

    /// <summary>What the last build found new or changed in mirrored directories.</summary>
    [ObservableProperty] public partial IReadOnlyList<MirrorReport> PickedUp { get; set; } = [];

    [RelayCommand] private void ShowOutput(BuildOutput output) => Shell.OpenInExplorer(output.Path);
    [RelayCommand] private async Task ChooseFolder() { if (await Shell.PickFolderAsync("Output folder") is { } folder) Output.Folder = Workspace.Relative(folder); }

    [RelayCommand] private void Test(BuildOutput output) => Workspace.RequestTest(output.Path);
    [RelayCommand]
    private async Task TestPackage()
    {
        // The sandbox installs the file on disk, so that has to be what is on screen.
        if ((Workspace.IsDirty || Workspace.Document.FilePath is null) && !await Workspace.SaveCoreAsync(false)) return;
        var path = Workspace.Document.FilePath!;
        if (Workspace.Document is MsiDocument { Kind: DocumentKind.Transform } transform) Workspace.RequestTest(transform.BasePath, path); else Workspace.RequestTest(path);
    }
    [RelayCommand] private void Compare() => Workspace.RequestCompare();

    [RelayCommand]
    private async Task ExtractAll()
    {
        if (await Shell.PickFolderAsync("Extract all files to") is not { } folder) return;
        if (await Workspace.Page<FilesPage>()!.ExtractAsync(Model.Files, folder, true)) Shell.OpenInExplorer(folder);
    }

    [RelayCommand]
    private async Task Convert()
    {
        if (Workspace.Document is not MsiDocument msi) return;
        if (await MsiImport.RunAsync(Shell, _ => msi, false) is { } path) Workspace.RequestOpen(path);
    }

    [RelayCommand]
    private async Task CheckPackage()
    {
        if (Workspace.Document is not MsiDocument msi) return;
        IReadOnlyList<Diagnostic> found = [];
        if (!await Shell.RunAsync("Checking the package", (_, _) => Task.Run(() => { msi.Synchronize(); found = MsiChecker.Check(msi.Database); }))) return;
        CheckResults = found;
        CheckText = found.Count == 0 ? "The tables are consistent." : $"{found.Count} finding{(found.Count == 1 ? "" : "s")} in the tables:";
    }
    [ObservableProperty] public partial IReadOnlyList<Diagnostic> CheckResults { get; set; } = [];
    [ObservableProperty] public partial string CheckText { get; set; } = "";
}

public sealed record BuildOutput(string Path, PackageFormats Format, long Size, TimeSpan Duration)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public bool CanTest => System.IO.Path.GetExtension(Path).ToLowerInvariant() is ".msi" or ".msix" or ".exe";
}

public sealed partial class ManifestPage(WorkspaceViewModel workspace) : PageViewModel(workspace)
{
    public override string Key => "manifest";
    public override string Title => "Manifest";
    public override string Description => CanEdit ? "AppxManifest.xml as it will be saved. Edit anything the other pages do not cover." : "The AppxManifest.xml that the build will create.";
    public override string Icon => "Manifest";
    public override string Group => "MSIX";
    public override PackageFormats Formats => PackageFormats.Msix;
    public bool CanEdit => Workspace.Document is MsixDocument;
    public bool IsReadOnly => !CanEdit;

    private string original = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChanged))]
    public partial string Xml { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string Problem { get; set; } = "";
    public bool HasProblem => Problem.Length > 0;
    public bool IsChanged => CanEdit && Xml != original;

    public override void Activated() => Load();
    public override void ProjectChanged() { base.ProjectChanged(); if (IsCurrent && !IsChanged) Load(); }

    private void Load()
    {
        try
        {
            original = Workspace.Document is MsixDocument document ? document.GetManifestText() : MsixBuilder.PreviewManifest(Model, Workspace.Paths).ToString();
            (Xml, Problem) = (original, "");
        }
        catch (Exception ex) when (ex is BuildException or IOException or ArgumentException or InvalidOperationException) { Problem = ex.Message; }
        OnPropertyChanged(nameof(IsChanged));
    }

    [RelayCommand] private void Revert() => Load();

    [RelayCommand]
    private void Apply()
    {
        try
        {
            var before = ProjectSerializer.Serialize(Model);
            ((MsixDocument)Workspace.Document).SetManifestText(Xml);
            Workspace.RecordDirectEdit(new(before, Manifest: Xml));
            Workspace.ModelReplaced();
            Workspace.MarkDirty();
            Shell.Notify("The manifest was updated.");
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or BuildException or FormatException) { Problem = ex.Message; }
    }
}
