using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Controls;
using OpenPackager.App.Services;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;
using OpenPackager.Msix;

namespace OpenPackager.App.ViewModels.Pages;

public sealed partial class FeaturesPage : PageViewModel
{
    public FeaturesPage(WorkspaceViewModel workspace) : base(workspace) => Editor = new(Model.Features, () =>
    {
        var id = Names.UniqueId("Feature", Model.Features.Select(f => f.Id));
        return new() { Id = id, Title = "New feature", ParentId = null };
    }, f => $"{f.Title} {f.Description} {f.Id}")
    { AddLabel = "Add feature", EmptyTitle = "No features", EmptyText = "Every MSI needs at least one feature." };

    public override string Key => "features";
    public override string Title => "Features";
    public override string Description => "Parts of the product people can choose to install. One feature is enough for most packages.";
    public override string Icon => "Features";
    public override string Group => "Package";
    public override PackageFormats Formats => PackageFormats.Msi;
    public override int Count => Model.Features.Count;
    public ListEditor<FeatureItem> Editor { get; }
    public IReadOnlyList<Choice> ParentChoices => [new("", "None"), .. Model.Features.Select(f => new Choice(f.Id, f.Title.Length > 0 ? f.Title : f.Id))];
    public override void ProjectChanged() { base.ProjectChanged(); OnPropertyChanged(nameof(ParentChoices)); }
    public override void Reveal(string itemId) => Editor.SelectById(itemId);
}

public sealed partial class ShortcutsPage : PageViewModel
{
    public ShortcutsPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Editor = new(Model.Shortcuts, () => new() { Name = Model.Product.Name, DirectoryId = Model.GetOrAddDirectory("ProgramMenuFolder").Id, TargetFileId = Workspace.ProgramChoices.FirstOrDefault()?.Id ?? "" }, s => $"{s.Name} {s.Description}")
        { AddLabel = "Add shortcut", EmptyTitle = "No shortcuts", EmptyText = "Put your program in the Start menu, on the desktop or in any installed folder." };
        Editor.SelectionChanged += Notify;
    }

    public override string Key => "shortcuts";
    public override string Title => "Shortcuts";
    public override string Description => "Links to your program. In an MSIX, the Start menu entry comes from Applications instead.";
    public override string Icon => "Shortcuts";
    public override string Group => "Contents";
    public override PackageFormats Formats => PackageFormats.Msi;
    public override int Count => Model.Shortcuts.Count;
    public ListEditor<ShortcutItem> Editor { get; }
    public override void Reveal(string itemId) => Editor.SelectById(itemId);
    public override void ProjectChanged() { base.ProjectChanged(); OnPropertyChanged(nameof(Folders)); }

    /// <summary>The usual places first, then folders in the package.</summary>
    public IReadOnlyList<Choice> Folders
    {
        get
        {
            string[] usual = ["ProgramMenuFolder", "DesktopFolder", "StartupFolder"];
            var result = usual.Select(id => new Choice(id, WellKnownFolders.Find(id)!.DisplayName)).ToList();
            result.AddRange(Workspace.FolderChoices.Where(c => c.Id.Length > 0 && !usual.Contains(c.Id)));
            return result;
        }
    }

    public string? FolderId
    {
        get => Editor.Selected?.DirectoryId;
        set
        {
            if (Editor.Selected is not { } item || string.IsNullOrEmpty(value) || value == item.DirectoryId) return;
            item.DirectoryId = WellKnownFolders.Find(value) is null ? value : Model.GetOrAddDirectory(value).Id;
            Notify();
        }
    }

    /// <summary>Windows opens everything in the Startup folder when someone signs in.</summary>
    [RelayCommand]
    private void StartAtSignIn()
    {
        var item = Model.Shortcuts.FirstOrDefault(s => s.DirectoryId == "StartupFolder");
        if (item is null)
        {
            // The program that the Start menu opens is the one people know.
            var program = Model.Shortcuts.FirstOrDefault(s => s.TargetFileId.Length > 0)?.TargetFileId ?? Workspace.ProgramChoices.FirstOrDefault()?.Id ?? "";
            Model.Shortcuts.Add(item = new() { Id = Names.UniqueId("startup", Model.Shortcuts.Select(s => s.Id)), Name = Model.Product.Name, Description = "Starts when someone signs in", DirectoryId = Model.GetOrAddDirectory("StartupFolder").Id, TargetFileId = program });
        }
        Editor.Selected = item;
    }

    /// <summary>Moves the shortcut into a subfolder of the chosen place.</summary>
    [RelayCommand]
    private async Task NewSubfolder()
    {
        if (Editor.Selected is not { } item) return;
        if (await Shell.PromptAsync("New folder", $"Folder inside {Model.GetDisplayPath(item.DirectoryId)}", Model.Product.Manufacturer, "Create") is not { Length: > 0 } name) return;
        item.DirectoryId = Model.GetOrAddChild(item.DirectoryId, Names.FileSystemSafe(name)).Id;
        Workspace.RefreshChoices();
        OnPropertyChanged(nameof(Folders));
        Notify();
    }

    private void Notify() => OnPropertyChanged(nameof(FolderId));
}

public sealed partial class AssociationsPage : PageViewModel
{
    public AssociationsPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Types = new(Model.FileAssociations, () => new() { Extension = "", Description = $"{Model.Product.Name} document", FileId = Workspace.ProgramChoices.FirstOrDefault()?.Id ?? "" }, a => $"{a.Extension} {a.Description}")
        { AddLabel = "Add file type", EmptyTitle = "No file types", EmptyText = "Open documents with your program when someone double-clicks them." };
        Types.SelectionChanged += () => { OnPropertyChanged(nameof(TypeNote)); OnPropertyChanged(nameof(CanChooseIcon)); };
        Links = new(Model.Protocols, () => new() { Description = $"{Model.Product.Name} link", FileId = Workspace.ProgramChoices.FirstOrDefault()?.Id ?? "" }, p => $"{p.Scheme} {p.Description}")
        { AddLabel = "Add link type", EmptyTitle = "No link types", EmptyText = "Start your program from links such as contoso:open." };
    }

    public override string Key => "associations";
    public override string Title => "File types and links";
    public override string Description => "Documents and web links that open your program.";
    public override string Icon => "Associations";
    public override string Group => "Contents";
    public override int Count => Model.FileAssociations.Count + Model.Protocols.Count;
    public ListEditor<FileAssociationItem> Types { get; }
    public ListEditor<ProtocolItem> Links { get; }

    /// <summary>Windows Installer has a table for file types, with an icon that is in the package itself.</summary>
    private ImportedContent? InTable => Types.Selected?.Imported is { } from && from.Has("Extension") ? from : null;
    public bool CanChooseIcon => Workspace.ShowMsi && InTable is null;
    /// <summary>What an opened package has for this type and the fields do not show.</summary>
    public string TypeNote
    {
        get
        {
            if (InTable is not { } from) return "";
            var others = from.Rows.Where(r => r.Table == "Verb").OrderBy(r => int.TryParse(r["Sequence"], out var n) ? n : int.MaxValue).Skip(1).Select(v => (v["Command"] ?? v["Verb"] ?? "").Replace("&", "")).ToList();
            return string.Join(" ", new[]
            {
                others.Count > 0 ? $"The right-click menu also has: {string.Join(", ", others)}." : "",
                from.Rows.Any(r => r.Table == "ProgId" && r["ProgId"] == Types.Selected!.ProgId && r["Icon_"] is not null) ? "These files have an icon of their own in the package." : ""
            }.Where(t => t.Length > 0));
        }
    }
    [ObservableProperty] public partial int Tab { get; set; }
    public override void Reveal(string itemId) { Tab = Model.Protocols.Any(p => p.Id == itemId) ? 1 : 0; Types.SelectById(itemId); Links.SelectById(itemId); }
}

public sealed partial class ServicesPage : PageViewModel
{
    public ServicesPage(WorkspaceViewModel workspace) : base(workspace) => Editor = new(Model.Services, () => new() { Name = "MyService", DisplayName = "My Service", FileId = Workspace.ProgramChoices.FirstOrDefault()?.Id ?? "" }, s => $"{s.Name} {s.DisplayName}")
    { AddLabel = "Add service", EmptyTitle = "No Windows services", EmptyText = "Install a program that runs in the background, even when nobody is signed in." };

    public override string Key => "services";
    public override string Title => "Services";
    public override string Description => "Programs Windows runs in the background.";
    public override string Icon => "Services";
    public override string Group => "System";
    public override int Count => Model.Services.Count;
    public ListEditor<ServiceItem> Editor { get; }
    /// <summary>An MSIX takes the text as it is.</summary>
    public VariableUse TextVariables => Model.Formats.HasFlag(PackageFormats.Msi) ? VariableUse.Installed : VariableUse.None;
    public override void Reveal(string itemId) => Editor.SelectById(itemId);
}

public sealed partial class EnvironmentPage : PageViewModel
{
    public EnvironmentPage(WorkspaceViewModel workspace) : base(workspace) => Editor = new(Model.Environment, () => new() { Name = "MY_VARIABLE" }, e => $"{e.Name} {e.Value}")
    { AddLabel = "Add variable", EmptyTitle = "No environment variables", EmptyText = "Set a variable, or add your folder to PATH so commands work from any terminal." };

    public override string Key => "environment";
    public override string Title => "Environment variables";
    public override string Description => "Variables to set, extend or delete.";
    public override string Icon => "Environment";
    public override string Group => "System";
    public override PackageFormats Formats => PackageFormats.Msi;
    public override int Count => Model.Environment.Count;
    public ListEditor<EnvironmentItem> Editor { get; }
    public override void Reveal(string itemId) => Editor.SelectById(itemId);

    [RelayCommand]
    private void AddToPath()
    {
        var item = new EnvironmentItem { Id = Names.UniqueId("env_path", Model.Environment.Select(e => e.Id)), Name = "PATH", Value = $"[{PackageProject.InstallDirId}]", Action = EnvironmentAction.Append, IsSystem = Model.Msi.Scope == InstallScope.PerMachine };
        Model.Environment.Add(item);
        Editor.Selected = item;
    }
}

public sealed partial class TasksPage : PageViewModel
{
    public TasksPage(WorkspaceViewModel workspace) : base(workspace) => Editor = new(Model.ScheduledTasks, () => new() { Name = $"{Model.Product.Name} task", FileId = Workspace.ProgramChoices.FirstOrDefault()?.Id ?? "" }, t => $"{t.Name} {t.CustomCommand}")
    { AddLabel = "Add task", EmptyTitle = "No scheduled tasks", EmptyText = "Run a program on a schedule, at sign-in or when the computer starts." };

    public override string Key => "tasks";
    public override string Title => "Scheduled tasks";
    public override string Description => "Programs Task Scheduler runs at set times.";
    public override string Icon => "Tasks";
    public override string Group => "System";
    public override PackageFormats Formats => PackageFormats.Msi;
    public override int Count => Model.ScheduledTasks.Count;
    public ListEditor<ScheduledTaskItem> Editor { get; }
    public override void Reveal(string itemId) => Editor.SelectById(itemId);

    [RelayCommand]
    private async Task Import() => await ImportFilesAsync(await Shell.PickFilesAsync("Import tasks that Task Scheduler exported", true, FileKind.TaskXml));

    public async Task ImportFilesAsync(IReadOnlyList<string> paths)
    {
        foreach (var path in paths)
        {
            ImportedTask read;
            try { read = TaskXml.Load(path); }
            catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException) { await Shell.AskAsync($"{Path.GetFileName(path)} could not be imported", ex.Message, "OK"); continue; }
            var (task, notes) = (read.Task, read.Notes.ToList());
            // The program as it is in this package, wherever it was on the computer that the task comes from.
            var program = task.CustomCommand[(task.CustomCommand.LastIndexOf('\\') + 1)..];
            if (Workspace.FileChoices.FirstOrDefault(f => f.Name.Equals(program, StringComparison.OrdinalIgnoreCase)) is { } file) (task.FileId, task.CustomCommand) = (file.Id, "");
            else if (task.CustomCommand.Contains(@":\") && !task.CustomCommand.Contains(@":\Windows\", StringComparison.OrdinalIgnoreCase)) notes.Insert(0, $"{program} is not in this package. The task runs it from {task.CustomCommand}, so it must be there already.");
            task.Id = "scheduledtask_" + Guid.NewGuid().ToString("N")[..8];
            Model.ScheduledTasks.Add(task);
            Editor.SelectById(task.Id);
            if (notes.Count > 0) await Shell.AskAsync($"Imported {task.Name}", "The package cannot do these the same way, so check the task:\n\n" + string.Join('\n', notes.Select(n => "\u2022 " + n)), "OK");
            else Shell.Notify($"Imported {task.Name}.");
        }
    }
}

public sealed partial class CertificatesPage : PageViewModel
{
    public CertificatesPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Editor = new(Model.Certificates, async () => (await Shell.PickFilesAsync("Choose certificates", true, FileKind.Certificate)).Select(p => new CertificateItem { SourcePath = Workspace.Relative(p) }), c => c.SourcePath)
        { AddLabel = "Add certificate", EmptyTitle = "No certificates", EmptyText = "Install certificates the computer should trust, such as your organization's root certificate." };
        Editor.SelectionChanged += Describe;
    }

    public override string Key => "certificates";
    public override string Title => "Certificates";
    public override string Description => "Certificates to add to the computer's certificate stores.";
    public override string Icon => "Certificates";
    public override string Group => "System";
    public override PackageFormats Formats => PackageFormats.Msi;
    public override int Count => Model.Certificates.Count;
    public ListEditor<CertificateItem> Editor { get; }
    public override void Reveal(string itemId) => Editor.SelectById(itemId);
    public override void ProjectChanged() { base.ProjectChanged(); Describe(); }

    [ObservableProperty] public partial string Details { get; set; } = "";
    public bool NeedsPassword => Editor.Selected is { } c && Path.GetExtension(c.SourcePath).ToLowerInvariant() is ".pfx" or ".p12";

    private void Describe()
    {
        OnPropertyChanged(nameof(NeedsPassword));
        if (Editor.Selected is not { SourcePath.Length: > 0 } item) { Details = ""; return; }
        try
        {
            using var certificate = ProjectResolver.LoadCertificate(Workspace.Paths.Resolve(item.SourcePath), item.Password);
            Details = $"Issued to: {certificate.Subject}\nIssued by: {certificate.Issuer}\nValid until: {certificate.NotAfter:d}\nThumbprint: {certificate.Thumbprint}";
        }
        catch (Exception ex) when (ex is IOException or System.Security.Cryptography.CryptographicException or UnauthorizedAccessException)
        {
            Details = File.Exists(Workspace.Paths.Resolve(item.SourcePath)) ? "The certificate could not be read. If it is a .pfx file, check the password." : "The file was not found.";
        }
    }
}

public sealed partial class DriversPage : PageViewModel
{
    public DriversPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Editor = new(Model.Drivers, async () => (await Shell.PickFilesAsync("Choose driver .inf files", true, FileKind.Inf)).Select(p => new DriverItem { InfPath = Workspace.Relative(p) }), d => d.InfPath)
        { AddLabel = "Add driver", EmptyTitle = "No drivers", EmptyText = "Choose a driver's .inf file. The other files in its folder are packaged with it and pnputil installs the driver." };
        Editor.SelectionChanged += () => OnPropertyChanged(nameof(FolderFiles));
    }

    public override string Key => "drivers";
    public override string Title => "Drivers";
    public override string Description => "Device drivers to add to Windows. Windows only accepts signed drivers.";
    public override string Icon => "Drivers";
    public override string Group => "System";
    public override PackageFormats Formats => PackageFormats.Msi;
    public override int Count => Model.Drivers.Count;
    public ListEditor<DriverItem> Editor { get; }
    public override void Reveal(string itemId) => Editor.SelectById(itemId);
    public IReadOnlyList<string> FolderFiles => Editor.Selected is { InfPath.Length: > 0 } d && Path.GetDirectoryName(Workspace.Paths.Resolve(d.InfPath)) is { } folder && Directory.Exists(folder)
        ? [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Take(200).Select(f => Path.GetRelativePath(folder, f)).Order()] : [];
}

public sealed partial class FirewallPage : PageViewModel
{
    public FirewallPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Editor = new(Model.FirewallRules, () => new() { Name = Model.Product.Name, FileId = Workspace.ProgramChoices.FirstOrDefault()?.Id ?? "" }, r => $"{r.Name} {r.Ports}")
        { AddLabel = "Add rule", EmptyTitle = "No firewall rules", EmptyText = "Windows blocks incoming connections unless a rule allows them. Add one if your program listens on the network." };
        Editor.SelectionChanged += Watch;
    }

    private FirewallRuleItem? watched;
    private void Watch()
    {
        if (watched is not null) watched.PropertyChanged -= OnItem;
        watched = Editor.Selected;
        if (watched is not null) watched.PropertyChanged += OnItem;
        Notify();
        void OnItem(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Notify();
    }
    private void Notify() { foreach (var n in (string[])[nameof(Summary), nameof(PortsLabel), nameof(HasPorts)]) OnPropertyChanged(n); }

    public override string Key => "firewall";
    public override string Title => "Firewall rules";
    public override string Description => "Network connections Windows Firewall should allow or block.";
    public override string Icon => "Firewall";
    public override string Group => "System";
    public override int Count => Model.FirewallRules.Count;
    public ListEditor<FirewallRuleItem> Editor { get; }
    public override void Reveal(string itemId) => Editor.SelectById(itemId);

    [RelayCommand] private void AnyProgram() { if (Editor.Selected is { } rule) rule.FileId = ""; }
    public bool HasPorts => Editor.Selected?.Protocol != FirewallProtocol.Any;
    public string PortsLabel => Editor.Selected?.Direction == FirewallDirection.Outbound ? "Ports on the other computer" : "Ports on this computer";
    /// <summary>The rule in one sentence.</summary>
    public string Summary
    {
        get
        {
            if (Editor.Selected is not { } r) return "";
            var program = Workspace.FileChoices.FirstOrDefault(f => f.Id == r.FileId)?.Name;
            program = program is null ? "every program" : Path.GetFileName(program);
            var protocol = r.Protocol == FirewallProtocol.Any ? "" : $" {Text.Of(r.Protocol)}";
            var ports = r.Protocol == FirewallProtocol.Any || r.Ports.Trim().Length == 0 ? "" : $" on port {r.Ports.Trim()}";
            string[] networks = [.. new[] { (r.OnDomain, "work"), (r.OnPrivate, "private"), (r.OnPublic, "public") }.Where(n => n.Item1).Select(n => n.Item2)];
            var where = networks.Length switch { 0 => "on no network yet", 3 => "on every network", _ => $"on {string.Join(" and ", networks)} networks" };
            var other = r.RemoteAddresses.Trim() is { Length: > 0 } addresses ? $" {(r.Direction == FirewallDirection.Inbound ? "from" : "to")} {addresses}" : "";
            return $"{Text.Of(r.Action)}s {program} to {(r.Direction == FirewallDirection.Inbound ? "receive" : "make")}{protocol} connections{ports}{other}, {where}.".Replace("Blocks " + program + " to receive", "Stops " + program + " from receiving").Replace("Blocks " + program + " to make", "Stops " + program + " from making");
        }
    }
}

public sealed partial class AccountsPage : PageViewModel
{
    public AccountsPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Users = new(Model.Users, () => new() { Name = "NewUser", Password = "[USERPASSWORD]" }, u => $"{u.Name} {u.FullName}") { AddLabel = "Add user", EmptyTitle = "No users", EmptyText = "Create local user accounts, for example one for a service to run under." };
        Groups = new(Model.Groups, () => new() { Name = "NewGroup" }, g => $"{g.Name} {g.Description}") { AddLabel = "Add group", EmptyTitle = "No groups", EmptyText = "Create local groups and add accounts to them." };
    }

    public override string Key => "users";
    public override string Title => "Users and groups";
    public override string Description => "Local accounts to create on the computer.";
    public override string Icon => "Accounts";
    public override string Group => "System";
    public override PackageFormats Formats => PackageFormats.Msi;
    public override int Count => Model.Users.Count + Model.Groups.Count;
    public ListEditor<UserItem> Users { get; }
    public ListEditor<GroupItem> Groups { get; }
    [ObservableProperty] public partial int Tab { get; set; }
    public override void Reveal(string itemId) { Tab = Model.Groups.Any(p => p.Id == itemId) ? 1 : 0; Users.SelectById(itemId); Groups.SelectById(itemId); }
}

public sealed partial class RequirementsPage : PageViewModel
{
    public RequirementsPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Conditions = new(Model.LaunchConditions, () => new() { Condition = "", Message = "" }, c => $"{c.Condition} {c.Message}")
        { AddLabel = "Add requirement", EmptyTitle = "No requirements", EmptyText = "Stop setup with a clear message when something is missing, such as administrator rights or a newer Windows." };
        Searches = new(Model.Searches, () => new() { Property = "FOUNDVALUE", Key = @"SOFTWARE\" }, s => $"{s.Property} {s.Key} {s.Name}")
        { AddLabel = "Add search", EmptyTitle = "No registry searches", EmptyText = "Read a registry value into a property before setup starts, then use the property in requirements, conditions or paths." };
    }

    public override string Key => "requirements";
    public override string Title => "Requirements";
    public override string Description => "Check the computer before anything is installed.";
    public override string Icon => "Requirements";
    public override string Group => "Setup behavior";
    public override PackageFormats Formats => PackageFormats.Msi;
    public override int Count => Model.LaunchConditions.Count + Model.Searches.Count;
    public ListEditor<LaunchConditionItem> Conditions { get; }
    public ListEditor<RegistrySearchItem> Searches { get; }
    [ObservableProperty] public partial int Tab { get; set; }
    public override void Reveal(string itemId) { Tab = Model.Searches.Any(p => p.Id == itemId) ? 1 : 0; Conditions.SelectById(itemId); Searches.SelectById(itemId); }

    public sealed record Preset(string Name, string Condition, string Message);
    public IReadOnlyList<Preset> Presets { get; } =
    [
        new("Administrator rights", "Installed OR Privileged", "[ProductName] must be installed by an administrator."),
        new("64-bit Windows", "Installed OR VersionNT64", "[ProductName] needs a 64-bit version of Windows."),
        new("Windows 8.1, 10 or 11", "Installed OR VersionNT >= 603", "[ProductName] needs Windows 8.1 or later."),
        new("At least 4 GB of memory", "Installed OR PhysicalMemory >= 3800", "[ProductName] needs at least 4 GB of memory.")
    ];

    [RelayCommand]
    private void AddPreset(Preset preset)
    {
        var item = new LaunchConditionItem { Id = Names.UniqueId("condition", Model.LaunchConditions.Select(c => c.Id)), Condition = preset.Condition, Message = preset.Message };
        Model.LaunchConditions.Add(item);
        Conditions.Selected = item;
    }
}

public sealed partial class PrerequisitesPage : PageViewModel
{
    public PrerequisitesPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Editor = new(Model.Prerequisites, () => new() { Name = "New prerequisite" }, p => p.Name)
        { AddLabel = "Add your own", EmptyTitle = "Nothing is needed first", EmptyText = "Add what your program cannot do without, such as .NET. The setup .exe checks for it and installs it before the MSI." };
        Editor.SelectionChanged += Watch;
        Model.Prerequisites.CollectionChanged += (_, _) => { OnPropertyChanged(nameof(SetupExe)); OnPropertyChanged(nameof(CanSkipSetupExe)); };
    }

    private PrerequisiteItem? watched;
    private void Watch()
    {
        if (watched is not null) watched.PropertyChanged -= OnItem;
        watched = Editor.Selected;
        if (watched is not null) watched.PropertyChanged += OnItem;
        Notify();
        void OnItem(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Notify();
    }
    private void Notify() { foreach (var n in (string[])[nameof(IsRegistry), nameof(IsDownload), nameof(FileHint), nameof(LocationLabel)]) OnPropertyChanged(n); }

    public override string Key => "prerequisites";
    public override string Title => "Prerequisites";
    public override string Description => "What the computer needs before your program, installed by a setup .exe.";
    public override string Icon => "Prerequisites";
    public override string Group => "Setup behavior";
    public override PackageFormats Formats => PackageFormats.Msi;
    public override int Count => Model.Prerequisites.Count;
    public ListEditor<PrerequisiteItem> Editor { get; }
    public override void Reveal(string itemId) => Editor.SelectById(itemId);

    public bool SetupExe { get => Model.NeedsSetupExe; set => Model.Msi.SetupExe = value; }
    public bool CanSkipSetupExe => Model.Prerequisites.Count == 0;
    public bool IsRegistry => Editor.Selected?.Check == PrerequisiteCheck.Registry;
    public RegistryRoot[] Roots { get; } = [RegistryRoot.LocalMachine, RegistryRoot.CurrentUser];
    public bool IsDownload => Editor.Selected?.Source == PrerequisiteSource.Download;
    public string? FileHint => Editor.Selected?.Source == PrerequisiteSource.Beside ? "For large files. The build copies it to the setup .exe, and people need to keep them in one folder." : null;
    public string LocationLabel => Editor.Selected?.Check switch { PrerequisiteCheck.VersionFolder => "Folder above it", PrerequisiteCheck.File => "File", _ => "Key" };

    public IReadOnlyList<PrerequisiteItem> Presets => PrerequisitePresets.For(Model.Product.Architecture);
    [RelayCommand]
    private void AddPreset(PrerequisiteItem preset)
    {
        var item = ProjectSerializer.CloneItem(preset);
        item.Id = Names.UniqueId(preset.Id, Model.Prerequisites.Select(p => p.Id));
        Model.Prerequisites.Add(item);
        Editor.SearchText = "";
        Editor.Selected = item;
    }

    /// <summary>Downloads the file once to find out how setup can recognize it.</summary>
    [RelayCommand]
    private async Task ReadDownload()
    {
        if (Editor.Selected is not { } item) return;
        (string Hash, string? Signer) found = ("", null);
        if (!await Shell.RunAsync("Downloading", async (progress, cancel) => found = await PrerequisitePresets.InspectAsync(item.Url, progress, cancel))) return;
        (item.Signer, item.Sha256) = found.Signer is { } signer ? (signer, "") : ("", found.Hash);
        Shell.Notify(found.Signer is null ? "The file is not signed, so setup will accept exactly this file and no other version." : $"The file is signed by {found.Signer}. Setup will accept any version with that signature.");
    }
    [RelayCommand] private async Task ChooseFile() { if (await Workspace.PickFileAsync("Choose the installer", new FileKind("Installer", "*.exe", "*.msi")) is { } path && Editor.Selected is { } item) item.SourcePath = path; }
}

public sealed partial class PropertiesPage : PageViewModel
{
    public PropertiesPage(WorkspaceViewModel workspace) : base(workspace) => Editor = new(Model.Properties, () => new() { Name = Unique("MYPROPERTY") }, p => $"{p.Name} {p.Value}")
    { AddLabel = "Add property", EmptyTitle = "No properties yet", EmptyText = "Properties hold settings. Administrators can set public ones, written in capitals, on the command line: msiexec /i app.msi MYPROPERTY=value" };

    public override string Key => "properties";
    public override string Title => "Properties";
    public override string Description => "MSI settings and values. Name, version and other basics are on the General page.";
    public override string Icon => "Properties";
    public override string Group => "Setup behavior";
    public override PackageFormats Formats => PackageFormats.Msi;
    public override int Count => Model.Properties.Count;
    public ListEditor<PropertyItem> Editor { get; }
    public override void Reveal(string itemId) => Editor.SelectById(itemId);
    private string Unique(string name) { var n = name; for (var i = 2; Model.Properties.Any(p => p.Name == n); i++) n = name + i; return n; }

    public sealed record KnownProperty(string Name, string Value, string Description);
    public IReadOnlyList<KnownProperty> Known { get; } =
    [
        new("ALLUSERS", "1", "Install for everyone (1) or let setup decide (2)"), new("MSIRESTARTMANAGERCONTROL", "Disable", "Do not close running programs"),
        new("ARPCONTACT", "", "Contact in Installed apps"),
        new("ARPINSTALLLOCATION", "[INSTALLDIR]", "Record where the product was installed"), new("LIMITUI", "1", "Only allow the basic interface"), new("MSIFASTINSTALL", "1", "Skip the restore point")
    ];

    [RelayCommand]
    private void AddKnown(KnownProperty known)
    {
        var item = Model.Properties.FirstOrDefault(p => p.Name == known.Name);
        if (item is null) Model.Properties.Add(item = new() { Id = Names.UniqueId(known.Name, Model.Properties.Select(p => p.Id)), Name = known.Name, Value = known.Value });
        Editor.SearchText = "";
        Editor.Selected = item;
    }
}

public sealed partial class ActionsPage : PageViewModel
{
    public ActionsPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Editor = new(Model.CustomActions, () => new() { Name = Unique("RunCommand") }, a => $"{a.Name} {a.Source} {a.Target}")
        { AddLabel = "Add action", EmptyTitle = "No custom actions", EmptyText = "Run a command or script, set a property or stop setup. Use one only when no other page does what you need." };
        Editor.SelectionChanged += Watch;
    }

    private CustomActionItem? watched;
    private void Watch()
    {
        if (watched is not null) watched.PropertyChanged -= OnItem;
        watched = Editor.Selected;
        if (watched is not null) watched.PropertyChanged += OnItem;
        Notify();
        void OnItem(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName is nameof(CustomActionItem.Kind) or nameof(CustomActionItem.Timing) or nameof(CustomActionItem.Anchor) or nameof(CustomActionItem.Position)) Notify(); }
    }

    private void Notify() { foreach (var n in (string[])[nameof(TargetLabel), nameof(TargetHint), nameof(ShowTarget), nameof(IsScript), nameof(DetailWidth), nameof(HasTiming), nameof(RunsProgram), nameof(IsMultiline), nameof(TargetVariables)]) OnPropertyChanged(n); }

    public override string Key => "actions";
    public override string Title => "Custom actions";
    public override string Description => "Extra steps to run during setup.";
    public override string Icon => "Actions";
    public override string Group => "Setup behavior";
    public override PackageFormats Formats => PackageFormats.Msi;
    public override int Count => Model.CustomActions.Count;
    public ListEditor<CustomActionItem> Editor { get; }
    public override void Reveal(string itemId) => Editor.SelectById(itemId);
    public override void ProjectChanged() { base.ProjectChanged(); OnPropertyChanged(nameof(AnchorChoices)); OnPropertyChanged(nameof(ReadableProperties)); OnPropertyChanged(nameof(SettableProperties)); }
    private string Unique(string name) { var n = name; for (var i = 2; Model.CustomActions.Any(p => p.Name == n); i++) n = name + i; return n; }

    /// <summary>Adds a line to the script. Set by the view.</summary>
    public Action<string>? Insert { get; set; }
    public IReadOnlyList<string> SettableProperties => [.. Model.Properties.Select(p => p.Name).Concat(Model.SetupQuestions.Select(q => q.Property)).Append(PackageProject.InstallDirId).Where(n => n.Length > 0).Distinct().Order(StringComparer.OrdinalIgnoreCase), "Another property"];
    public IReadOnlyList<string> ReadableProperties => [.. SettableProperties.SkipLast(1).Concat(["ProductName", "ProductVersion", "Manufacturer", "ComputerName", "LogonUser"]).Distinct().Order(StringComparer.OrdinalIgnoreCase), "Another property"];

    private static string Named(string choice) => choice == "Another property" ? "MYPROPERTY" : choice;

    [RelayCommand]
    private void ReadProperty(string choice)
    {
        var name = Named(choice);
        var variable = char.ToLowerInvariant(name[0]) + (name == name.ToUpperInvariant() ? name[1..].ToLowerInvariant() : name[1..]);
        // Later stages have no access to properties, so setup fills the value in.
        Insert?.Invoke($"${variable} = " + (Editor.Selected?.Timing == CustomActionTiming.Immediate ? $"Get-MsiProperty '{name}'" : $"\"[{name}]\""));
    }

    [RelayCommand]
    private void SetProperty(string choice)
    {
        if (Editor.Selected is not { } action) return;
        if (action.Timing != CustomActionTiming.Immediate)
        {
            action.Timing = CustomActionTiming.Immediate;
            if (!MsiStandard.Preparation.Contains(action.Anchor)) (action.Position, action.Anchor) = (ActionPosition.After, "CostFinalize");
            Shell.Notify("This script now runs While preparing, because properties cannot change later.");
        }
        Insert?.Invoke($"Set-MsiProperty '{Named(choice)}' 'value'");
    }

    private CustomActionKind? Kind => Editor.Selected?.Kind;
    public string TargetLabel => Kind switch
    {
        CustomActionKind.RunCommand => "Command line", CustomActionKind.PowerShell => "Script", CustomActionKind.CallEmbeddedDll => "Function name", CustomActionKind.SetProperty or CustomActionKind.SetDirectory => "New value",
        CustomActionKind.ShowError => "Message", CustomActionKind.Other => "Target", _ => "Arguments"
    };
    public string TargetHint => Kind switch
    {
        CustomActionKind.RunCommand => "Use full paths and quotes, for example \"[INSTALLDIR]tool.exe\" /register", CustomActionKind.PowerShell => Editor.Selected?.Timing == CustomActionTiming.Immediate
                ? "Runs in Windows PowerShell before setup changes anything. Read properties with Get-MsiProperty and set them with Set-MsiProperty."
                : "Runs in Windows PowerShell. Text such as [INSTALLDIR] is replaced with the property's value. Only scripts that run While preparing can set properties.",
        CustomActionKind.ShowError => "Setup stops and shows this text.", CustomActionKind.SetProperty => "Can refer to other properties, for example [ProgramFilesFolder]Contoso", _ => ""
    };
    /// <summary>Folders and files have no place before CostFinalize. What a type without an editor does with its target depends on the type.</summary>
    public VariableUse TargetVariables => Kind switch
    {
        null or CustomActionKind.PowerShell or CustomActionKind.CallEmbeddedDll => VariableUse.None,
        CustomActionKind.Other when (Editor.Selected!.RawType & 0x3F) is not (2 or 18 or 34 or 35 or 50 or 51) => VariableUse.None,
        _ => Editor.Selected!.Anchor is "FindRelatedProducts" or "AppSearch" or "LaunchConditions" or "ValidateProductID" or "CostInitialize" or "FileCost" || Editor.Selected is { Anchor: "CostFinalize", Position: ActionPosition.Before } ? VariableUse.Early : VariableUse.Installed
    };
    public bool ShowTarget => Kind is not null and not CustomActionKind.PowerShell;
    public bool IsScript => Kind is CustomActionKind.PowerShell;
    /// <summary>Scripts need room for long lines.</summary>
    public double DetailWidth => IsScript ? 620 : 380;
    public bool IsMultiline => Kind is CustomActionKind.Other;
    public bool RunsProgram => Kind is CustomActionKind.RunCommand or CustomActionKind.RunEmbeddedExe or CustomActionKind.RunInstalledFile or CustomActionKind.CallEmbeddedDll or CustomActionKind.PowerShell or CustomActionKind.Other;
    public bool HasTiming => RunsProgram;

    public IReadOnlyList<Choice> AnchorChoices
    {
        get
        {
            var list = MsiStandard.Anchors.Select(a => new Choice(a.Action, a.Action, a.Description)).ToList();
            foreach (var name in Model.CustomActions.Select(a => a.Anchor).Concat(Model.CustomActions.Select(a => a.Name)).Where(n => n.Length > 0)) if (list.All(c => c.Id != name)) list.Add(new(name, name));
            return list;
        }
    }

    public IReadOnlyList<Choice> ConditionPresets { get; } =
    [
        new("NOT Installed", "First install and upgrades"), new("REMOVE=\"ALL\" AND NOT UPGRADINGPRODUCTCODE", "Uninstall only"), new("NOT REMOVE", "Install, repair and change"),
        new("OLDPRODUCTFOUND", "Upgrades only"), new("", "Always")
    ];
}

public sealed partial class ApplicationsPage : PageViewModel
{
    public ApplicationsPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Editor = new(Model.Applications, () => new() { Id = Names.UniqueId("App", Model.Applications.Select(a => a.Id)), DisplayName = Model.Product.Name, FileId = Workspace.ProgramChoices.FirstOrDefault()?.Id ?? "" }, a => a.DisplayName)
        { AddLabel = "Add application", EmptyTitle = "No applications", EmptyText = "An MSIX needs at least one application: the program that appears in the Start menu." };
        Editor.SelectionChanged += ReadLauncher;
    }

    public override string Key => "applications";
    public override string Title => "Applications";
    public override string Description => "Programs in the MSIX that people can start.";
    public override string Icon => "Applications";
    public override string Group => "MSIX";
    public override PackageFormats Formats => PackageFormats.Msix;
    public override int Count => Model.Applications.Count;
    public ListEditor<MsixApplication> Editor { get; }
    public MsixSettings Msix => Model.Msix;
    public override void Reveal(string itemId) => Editor.SelectById(itemId);
    public override void Activated() => ReadLauncher();

    /// <summary>What the launcher of Advanced Installer in an opened package does before the real program starts.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(LauncherHasNothing)), NotifyCanExecuteChangedFor(nameof(ChangeLauncherCommand))]
    public partial IReadOnlyList<StubSetting> Launcher { get; private set; } = [];
    [ObservableProperty] public partial bool HasLauncher { get; private set; }
    public bool LauncherHasNothing => Launcher.Count == 0;
    private void ReadLauncher()
    {
        var selected = Editor.Selected;
        HasLauncher = selected is not null && Workspace.Document is MsixDocument document && document.HasLauncher(selected);
        Launcher = HasLauncher ? ((MsixDocument)Workspace.Document).GetLauncherSettings(selected!) : [];
    }
    private bool CanChangeLauncher() => Launcher.Any(l => l.ItemId is not null);
    [RelayCommand(CanExecute = nameof(CanChangeLauncher))]
    private void ChangeLauncher() => Workspace.NavigateTo("registry", Launcher.First(l => l.ItemId is not null).ItemId);

    [RelayCommand]
    private void FromShortcuts()
    {
        var added = 0;
        foreach (var shortcut in Model.Shortcuts.Where(s => s.TargetFileId.Length > 0 && Model.Applications.All(a => a.FileId != s.TargetFileId)).ToList())
        {
            Model.Applications.Add(new() { Id = Names.UniqueId("App", Model.Applications.Select(a => a.Id)), DisplayName = shortcut.Name, Description = shortcut.Description, FileId = shortcut.TargetFileId, Arguments = shortcut.Arguments });
            added++;
        }
        Editor.Selected ??= Model.Applications.FirstOrDefault();
        Shell.Notify(added == 0 ? "No shortcuts to add. A shortcut must open a file in the package." : $"Added {added} application{(added == 1 ? "" : "s")} from shortcuts.");
    }
}

public sealed partial class CapabilityOption(CapabilitiesPage page, string name, string kind, string title, string description) : ObservableObject
{
    public string Name { get; } = name;
    public string Title { get; } = title;
    public string Description { get; } = description;
    public bool IsOn
    {
        get => page.Items.Any(c => c.Name == Name);
        set
        {
            if (value == IsOn) return;
            if (value) page.Items.Add(new() { Id = Name, Name = Name, Kind = kind });
            else foreach (var c in page.Items.Where(c => c.Name == Name).ToList()) page.Items.Remove(c);
            OnPropertyChanged();
        }
    }
}

public sealed partial class CapabilitiesPage : PageViewModel
{
    public CapabilitiesPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Options =
        [
            new(this, "internetClient", "", "Internet", "Make outgoing connections"), new(this, "internetClientServer", "", "Internet, incoming", "Accept connections from the internet"), new(this, "privateNetworkClientServer", "", "Home and work networks", "Connect to devices on the local network"),
            new(this, "webcam", "device", "Camera", "Take pictures and video"), new(this, "microphone", "device", "Microphone", "Record sound"), new(this, "location", "device", "Location", "Know where the device is"), new(this, "bluetooth", "device", "Bluetooth", "Talk to Bluetooth devices"),
            new(this, "allowElevation", "rescap", "Administrator rights", "Let the program ask to run as administrator"), new(this, "unvirtualizedResources", "rescap", "Shared registry and files", "Write to the real registry and AppData instead of a private copy")
        ];
        Refresh();
    }

    internal System.Collections.ObjectModel.ObservableCollection<MsixCapability> Items => Model.Capabilities;
    public override string Key => "capabilities";
    public override string Title => "Capabilities";
    public override string Description => "Extra access to declare in the manifest. Desktop programs already have full trust, so few need more.";
    public override string Icon => "Capabilities";
    public override string Group => "MSIX";
    public override PackageFormats Formats => PackageFormats.Msix;
    public override int Count => Model.Capabilities.Count;
    public IReadOnlyList<CapabilityOption> Options { get; }
    [ObservableProperty] public partial IReadOnlyList<MsixCapability> Others { get; set; } = [];
    public string[] Kinds { get; } = ["", "uap", "rescap", "device"];
    [ObservableProperty] public partial string NewName { get; set; } = "";
    [ObservableProperty] public partial string NewKind { get; set; } = "rescap";

    private void Refresh() => Others = [.. Model.Capabilities.Where(c => Options.All(o => o.Name != c.Name))];
    public override void ProjectChanged() { base.ProjectChanged(); Refresh(); }

    [RelayCommand]
    private void Add()
    {
        var name = NewName.Trim();
        if (name.Length == 0 || Model.Capabilities.Any(c => c.Name == name)) return;
        Model.Capabilities.Add(new() { Id = name, Name = name, Kind = NewKind });
        NewName = "";
        Refresh();
    }
    [RelayCommand] private void Remove(MsixCapability item) { Model.Capabilities.Remove(item); Refresh(); }
}
