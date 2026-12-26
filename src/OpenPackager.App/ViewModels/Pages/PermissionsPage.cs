using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Controls;
using OpenPackager.App.Services;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.App.ViewModels.Pages;

public sealed partial class PermissionsPage : PageViewModel
{
    public PermissionsPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Editor = new(Model.Permissions, () => Create(PermissionTarget.Folder, PackageProject.InstallDirId), p => NameOf(p))
        { AddLabel = "Add permission", EmptyTitle = "Windows' usual permissions apply", EmptyText = "Let people change files in a folder, protect a registry key, or allow them to start and stop a service." };
        Editor.SelectionChanged += Rebuild;
        Editor.Removed += item => { foreach (var e in EntriesOf(item).ToList()) Model.PermissionEntries.Remove(e); };
        Editor.Duplicated += (from, to) => { foreach (var e in EntriesOf(from).ToList()) Model.PermissionEntries.Add(NewEntry(to, e.Account, e.Level, e.Deny)); };
        RefreshRows();
    }

    public override string Key => "permissions";
    public override string Title => "Permissions";
    public override string Description => "Who can open, change or run what you install.";
    public override string Icon => "Permissions";
    public override string Group => "System";
    public override PackageFormats Formats => PackageFormats.Msi;
    public override int Count => Model.Permissions.Count;
    public ListEditor<PermissionItem> Editor { get; }
    public override void Reveal(string itemId) => Editor.SelectById(itemId);

    private IEnumerable<PermissionEntry> EntriesOf(PermissionItem item) => Model.PermissionEntries.Where(e => e.PermissionId == item.Id);
    private static PermissionEntry NewEntry(PermissionItem item, string account, PermissionLevel level, bool deny = false) => new() { Id = "entry_" + Guid.NewGuid().ToString("N")[..8], PermissionId = item.Id, Account = account, Level = level, Deny = deny };

    private PermissionItem Create(PermissionTarget target, string id)
    {
        var item = new PermissionItem { Id = "permission_" + Guid.NewGuid().ToString("N")[..8], Target = target, TargetId = id };
        Model.PermissionEntries.Add(NewEntry(item, "BU", target == PermissionTarget.Service ? PermissionLevel.ReadAndRun : PermissionLevel.Modify));
        return item;
    }

    public PermissionItem? Find(PermissionTarget target, string id) => Model.Permissions.FirstOrDefault(p => p.Target == target && p.TargetId == id);

    /// <summary>Selects the permissions of a file or folder, creating them when there are none yet.</summary>
    public void EditFor(PermissionTarget target, string id)
    {
        var item = Find(target, id);
        if (item is null) Model.Permissions.Add(item = Create(target, id));
        Editor.SelectById(item.Id);
    }

    /// <summary>For files and folders that leave the package.</summary>
    public void RemoveFor(PermissionTarget target, IReadOnlySet<string> ids)
    {
        foreach (var item in Model.Permissions.Where(p => p.Target == target && ids.Contains(p.TargetId)).ToList())
        {
            foreach (var e in EntriesOf(item).ToList()) Model.PermissionEntries.Remove(e);
            Model.Permissions.Remove(item);
        }
    }

    // ---- What it applies to ----

    public string NameOf(PermissionItem item) => item.Target switch
    {
        PermissionTarget.Folder => Model.GetDisplayPath(item.TargetId),
        PermissionTarget.File => Workspace.FileChoices.FirstOrDefault(f => f.Id == item.TargetId) is { } f ? f.Detail + "\\" + f.Name : item.TargetId,
        PermissionTarget.RegistryKey => Model.Registry.FirstOrDefault(r => r.Id == item.TargetId) is { } r ? KeyPath(r) : item.TargetId,
        _ => Model.Services.FirstOrDefault(s => s.Id == item.TargetId) is { } s ? s.DisplayName.Length > 0 ? s.DisplayName : s.Name : item.TargetId
    };
    private static string KeyPath(RegistryItem r) => $"{Text.Of(r.Root)}\\{r.Key}";

    /// <summary>A line in the list. Kept apart from the item because the name comes from elsewhere in the project.</summary>
    public sealed record Row(PermissionItem Item, string Name, string Detail);
    [ObservableProperty] public partial IReadOnlyList<Row> Rows { get; set; } = [];
    [ObservableProperty] public partial Row? SelectedRow { get; set; }
    partial void OnSelectedRowChanged(Row? value) { if (value is not null) Editor.Selected = value.Item; }

    private void RefreshRows()
    {
        var rows = Editor.Visible.Select(p => new Row(p, NameOf(p), p.CustomSddl.Length > 0 ? "Custom" : string.Join(", ", EntriesOf(p).Select(e => $"{(e.Deny ? "Not " : "")}{Sddl.AccountName(e.Account)}: {LevelName(p.Target, e.Level)}")))).ToList();
        if (!rows.SequenceEqual(Rows)) Rows = rows;
        SelectedRow = Rows.FirstOrDefault(r => r.Item == Editor.Selected);
    }

    public PermissionTarget Target
    {
        get => Editor.Selected?.Target ?? PermissionTarget.Folder;
        set
        {
            if (Editor.Selected is not { } item || item.Target == value) return;
            item.Target = value;
            item.TargetId = TargetChoices.FirstOrDefault()?.Id ?? "";
            var levels = Sddl.Levels(value);
            foreach (var e in EntriesOf(item)) if (!levels.Contains(e.Level)) e.Level = PermissionLevel.Read;
            Rebuild();
        }
    }

    public IReadOnlyList<Choice> TargetChoices => Target switch
    {
        PermissionTarget.Folder => [.. Workspace.FolderChoices.Where(c => c.Id.Length > 0 && WellKnownFolders.Find(c.Id) is null).OrderBy(c => c.Id != PackageProject.InstallDirId)],
        PermissionTarget.File => Workspace.FileChoices,
        PermissionTarget.RegistryKey => [.. Model.Registry.GroupBy(KeyPath).Select(g => new Choice(g.FirstOrDefault(r => r.Id == Editor.Selected?.TargetId)?.Id ?? g.First().Id, g.Key))],
        _ => [.. Model.Services.Select(s => new Choice(s.Id, s.DisplayName.Length > 0 ? s.DisplayName : s.Name))]
    };
    public string TargetId { get => Editor.Selected?.TargetId ?? ""; set { if (Editor.Selected is { } item && value is { Length: > 0 } && item.TargetId != value) item.TargetId = value; } }
    public string TargetHint => (Target, TargetChoices.Count) switch
    {
        (PermissionTarget.RegistryKey, 0) => "Add a value to the key on the Registry page first.", (PermissionTarget.Service, 0) => "Add a service on the Services page first.", (PermissionTarget.File, 0) => "Add files on the Files page first.",
        (PermissionTarget.Folder, _) => "Covers everything inside the folder too.", (PermissionTarget.RegistryKey, _) => "Covers the keys below it too.", _ => ""
    };
    public bool CanInherit => Target != PermissionTarget.Service && !IsCustom;
    public string InheritHint => Editor.Selected?.KeepInherited == false ? "Only the accounts above get access. Administrators and SYSTEM are always included." : "The accounts above are added to what Windows already allows.";

    // ---- Who ----

    public static string LevelName(PermissionTarget target, PermissionLevel level) => (target, level) switch
    {
        (PermissionTarget.Service, PermissionLevel.Modify) => "Change settings, start and stop", (PermissionTarget.Service, PermissionLevel.ReadAndRun) => "Start and stop", (PermissionTarget.Service, PermissionLevel.Read) => "See its status",
        (_, PermissionLevel.FullControl) => "Full control", (_, PermissionLevel.Modify) => "Read and change", (_, PermissionLevel.ReadAndRun) => "Read and run", (_, PermissionLevel.Read) => "Read only", _ => "Write only"
    };

    /// <summary>One account and its access, in the terms the editor uses.</summary>
    public sealed partial class EntryRow : ObservableObject
    {
        private const string Other = "?";
        private readonly PermissionEntry entry;
        public PermissionEntry Entry => entry;
        public IReadOnlyList<Choice> Accounts { get; }
        public IReadOnlyList<Choice> Levels { get; }
        public IReadOnlyList<Choice> Kinds { get; } = [new("Allow", "Allow"), new("Deny", "Deny")];
        private bool isOther;

        public EntryRow(PermissionEntry entry, PermissionTarget target, IEnumerable<string> own)
        {
            this.entry = entry;
            Accounts = [.. Sddl.WellKnown.Select(w => new Choice(w.Alias, w.Name)), .. own.Select(name => new Choice($"[ComputerName]\\{name}", name, "Created by this package")), new(Other, "Another user or group...")];
            Levels = [.. Sddl.Levels(target).Select(l => new Choice(l.ToString(), LevelName(target, l)))];
            isOther = Accounts.All(a => a.Id != entry.Account);
        }

        public string Account
        {
            get => isOther ? Other : entry.Account;
            set
            {
                if (value is null or "" || value == Account) return;
                isOther = value == Other;
                entry.Account = isOther ? "" : value;
                OnPropertyChanged(nameof(IsOther));
                OnPropertyChanged(nameof(CustomName));
            }
        }
        public bool IsOther => isOther;
        public string CustomName { get => entry.Account; set { if (isOther && value is not null) entry.Account = value.Trim(); } }
        public string Level { get => entry.Level.ToString(); set { if (Enum.TryParse<PermissionLevel>(value, out var level)) entry.Level = level; } }
        public string Kind { get => entry.Deny ? "Deny" : "Allow"; set { if (value is { Length: > 0 }) entry.Deny = value == "Deny"; } }
    }

    public ObservableCollection<EntryRow> Entries { get; } = [];

    [RelayCommand]
    private void AddEntry()
    {
        if (Editor.Selected is not { } item) return;
        var used = EntriesOf(item).Select(e => e.Account).ToHashSet();
        Model.PermissionEntries.Add(NewEntry(item, Sddl.WellKnown.First(w => !used.Contains(w.Alias)).Alias, PermissionLevel.Read));
        Rebuild();
    }

    [RelayCommand]
    private void RemoveEntry(EntryRow row) { Model.PermissionEntries.Remove(row.Entry); Rebuild(); }

    public bool IsCustom
    {
        get => Editor.Selected?.CustomSddl.Length > 0;
        set
        {
            if (Editor.Selected is not { } item || value == IsCustom) return;
            // Starts from what the entries produce, so nothing is lost by switching.
            item.CustomSddl = value ? Sddl.Build(item, EntriesOf(item)) : "";
            if (!value && !EntriesOf(item).Any()) Model.PermissionEntries.Add(NewEntry(item, "BU", PermissionLevel.Read));
            Rebuild();
        }
    }

    private void Rebuild()
    {
        var item = Editor.Selected;
        var own = Model.Groups.Select(g => g.Name).Concat(Model.Users.Select(u => u.Name)).Where(n => n.Length > 0).ToList();
        Entries.Clear();
        if (item is not null) foreach (var entry in EntriesOf(item)) Entries.Add(new(entry, item.Target, own));
        RefreshRows();
        foreach (var name in (string[])[nameof(Target), nameof(TargetChoices), nameof(TargetId), nameof(TargetHint), nameof(CanInherit), nameof(InheritHint), nameof(IsCustom)]) OnPropertyChanged(name);
    }

    public override void Activated() => Rebuild();
    public override void Touched() { RefreshRows(); OnPropertyChanged(nameof(InheritHint)); }
    public override void ProjectChanged()
    {
        base.ProjectChanged();
        RefreshRows();
        foreach (var name in (string[])[nameof(TargetChoices), nameof(TargetId), nameof(TargetHint)]) OnPropertyChanged(name);
    }
}
