using System.Xml.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msix;

namespace OpenPackager.App.ViewModels.Pages;

/// <summary>
/// Builds AppxManifest.xml from parts with names people know, and shows it as text. Changes are kept in the project on top of
/// what the other pages make, so they stay when those change.
/// </summary>
public sealed partial class ManifestPage(WorkspaceViewModel workspace) : PageViewModel(workspace)
{
    public override string Key => "manifest";
    public override string Title => "Manifest";
    public override string Description => "What Windows knows about the MSIX. Most of it comes from the other pages. Here you can add and change the rest.";
    public override string Icon => "Manifest";
    public override string Group => "MSIX";
    public override PackageFormats Formats => PackageFormats.Msix;

    /// <summary>The manifest without and with the changes made here.</summary>
    private XDocument? basis, manifest;
    private IReadOnlyList<string> files = [];
    public IReadOnlyList<string> Files => files;

    public string[] Views { get; } = ["Builder", "XML"];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBuilder), nameof(IsXml))]
    public partial string View { get; set; } = "Builder";
    public bool IsBuilder => View == "Builder";
    public bool IsXml => !IsBuilder;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string Problem { get; set; } = "";
    public bool HasProblem => Problem.Length > 0;
    public bool HasChanges => Model.Msix.ManifestEdits.Count > 0;
    public string ChangesText => Model.Msix.ManifestEdits.Count == 1 ? "1 change made here" : $"{Model.Msix.ManifestEdits.Count} changes made here";

    partial void OnViewChanged(string value) { if (IsXml && !IsChanged) ShowXml(); }
    public override void Activated() { if (!IsChanged) Load(); }
    public override void ProjectChanged() { base.ProjectChanged(); if (IsCurrent && !IsChanged) Load(); }

    private void Load()
    {
        try
        {
            if (Workspace.Document is MsixDocument document)
                (basis, files) = (document.GetManifest(false), [.. Model.Files.Select(f => (f.Name, Folder: Model.GetMsixPath(f.DirectoryId))).Where(f => f.Folder is not null).Select(f => f.Folder!.Length > 0 ? f.Folder + "\\" + f.Name : f.Name)]);
            else (basis, files) = MsixBuilder.Preview(Model, Workspace.Paths);
            var next = new XDocument(basis);
            ManifestEdits.Apply(next, Model.Msix.ManifestEdits);
            Problem = "";
            OnPropertyChanged(nameof(Files));
            // What was typed here is there already. Building the tree again would take the cursor away.
            if (manifest is null || ManifestEdits.Find(manifest, next).Count > 0) { manifest = next; Build(); }
            else Refresh();
        }
        catch (Exception ex) when (ex is BuildException or IOException or ArgumentException or InvalidOperationException) { Problem = ex.Message; }
        ShowXml();
    }

    // ---- Builder -------------------------------------------------------------------------------------------------------

    [ObservableProperty] public partial IReadOnlyList<ManifestNode> Nodes { get; private set; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial ManifestNode? Selected { get; set; }
    public bool HasSelection => Selected is not null;
    partial void OnSelectedChanged(ManifestNode? value) { for (var n = value?.Parent; n is not null; n = n.Parent) n.IsExpanded = true; }

    /// <param name="select">The element to select, or null for the one that was.</param>
    private void Build(XElement? select = null)
    {
        var path = Selected?.Path;
        Nodes = [new ManifestNode(this, manifest!.Root!, [], null)];
        var all = Nodes[0].All().ToList();
        Selected = (select is null ? all.FirstOrDefault(n => path is not null && n.Path.SequenceEqual(path)) : all.FirstOrDefault(n => n.Element == select || n.Inner == select)) ?? Nodes[0];
        Refresh();
    }

    private void Refresh()
    {
        var problems = ManifestSchema.Check(manifest!, files);
        // The parts inside come first, because the ones around them show their mistakes too.
        foreach (var node in Nodes.SelectMany(n => n.All()).Reverse()) node.Refresh(problems);
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(ChangesText));
    }

    /// <summary>Whether the other pages make this element, so that it is theirs to change.</summary>
    internal bool ComesFromPages(IReadOnlyList<string> path)
    {
        var at = basis?.Root;
        foreach (var key in path) at = at is null ? null : ManifestEdits.Keyed(at).GetValueOrDefault(key);
        return at is not null;
    }

    internal bool IsEdited(IReadOnlyList<string> path) => Model.Msix.ManifestEdits.Any(e => e.Path.Take(path.Count).SequenceEqual(path)) || !ComesFromPages(path);

    /// <summary>Keeps what changed in <see cref="manifest"/>.</summary>
    internal void Keep()
    {
        Model.Msix.ManifestEdits = ManifestEdits.Find(basis!, manifest!);
        Refresh();
        ShowXml();
    }

    internal void Add(ManifestNode node, ManifestAddition addition)
    {
        if (addition.Page.Length > 0) { Workspace.NavigateTo(addition.Page); return; }
        var child = ManifestSchema.Add(node.Inner, ManifestSchema.Make(addition, node.Inner));
        Keep();
        Build(child);
    }

    [RelayCommand]
    private void Remove(ManifestNode node)
    {
        if (!node.CanRemove) return;
        var list = node.Element.Parent;
        node.Element.Remove();
        if (list is { Name.LocalName: "Extensions", HasElements: false }) list.Remove();
        Keep();
        Selected = node.Parent;
        Build();
    }

    [RelayCommand] private void OpenPage(string page) => Workspace.NavigateTo(page);

    [RelayCommand]
    private void Reset()
    {
        Model.Msix.ManifestEdits = [];
        Load();
        Shell.Notify("The changes made here were removed. Undo brings them back.");
    }

    [ObservableProperty] public partial string Pasted { get; set; } = "";
    /// <summary>Adds an element from an example on the web, for what the builder does not know.</summary>
    [RelayCommand]
    private void Paste()
    {
        if (Selected is null || Pasted.Trim().Length == 0) return;
        try
        {
            var child = ManifestSchema.Add(Selected.Inner, ManifestEdits.Parse(Pasted));
            (Pasted, Problem) = ("", "");
            Keep();
            Build(child);
        }
        catch (BuildException ex) { Problem = ex.Message; }
    }

    // ---- XML -----------------------------------------------------------------------------------------------------------

    private string original = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChanged))]
    public partial string Xml { get; set; } = "";
    /// <summary>Whether the text was changed and not applied yet.</summary>
    public bool IsChanged => Xml != original;

    private void ShowXml()
    {
        if (manifest is null) return;
        var copy = new XDocument(manifest);
        ManifestSchema.DeclareNamespaces(copy);
        original = copy.Declaration + Environment.NewLine + copy;
        Xml = original;
        OnPropertyChanged(nameof(IsChanged));
    }

    [RelayCommand] private void Revert() { Xml = original; Load(); }

    [RelayCommand]
    private void Apply()
    {
        try
        {
            if (Workspace.Document is MsixDocument document)
            {
                var before = ProjectSerializer.Serialize(Model);
                document.SetManifestText(Xml);
                Workspace.RecordDirectEdit(new(before, Manifest: Xml));
                original = Xml;
                Workspace.ModelReplaced();
                Workspace.MarkDirty();
            }
            else
            {
                XDocument parsed;
                try { parsed = XDocument.Parse(Xml); }
                catch (System.Xml.XmlException ex) { throw new BuildException($"The manifest is not valid XML. Line {ex.LineNumber}: {ex.Message}"); }
                ManifestEditor.Read(parsed, new PackageProject(), _ => null);
                var edits = ManifestEdits.Find(basis!, parsed);
                // Values that a page has would stop following that page.
                foreach (var edit in edits.Where(e => e.Kind == ManifestEditKind.Set))
                    if (Locate(basis!.Root!, edit.Path) is { } element && ManifestSchema.Find(element)?.Fields?.FirstOrDefault(f => f.Page.Length > 0 && (f.Name.Length == 0 ? "" : ManifestSchema.AttributeName(f.Name).ToString()) == edit.Name) is { } field)
                        throw new BuildException($"{ManifestSchema.Find(element)!.Title}, {field.Label}: change this on the {Workspace.TitleOf(field.Page)} page.");
                Model.Msix.ManifestEdits = edits;
                original = Xml;
                Load();
            }
            Problem = "";
            Shell.Notify("The manifest was updated.");
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or BuildException or FormatException) { Problem = ex.Message; }
    }

    private static XElement? Locate(XElement root, IReadOnlyList<string> path)
    {
        XElement? at = root;
        foreach (var key in path) at = at is null ? null : ManifestEdits.Keyed(at).GetValueOrDefault(key);
        return at;
    }
}

/// <summary>An element in the tree. An extension and the one element in it are shown as one.</summary>
public sealed partial class ManifestNode : ObservableObject
{
    private static readonly HashSet<string> Needed = ["Package", "Identity", "Properties", "DisplayName", "PublisherDisplayName", "Logo", "Dependencies", "Resources", "Applications", "Application", "VisualElements", "Capabilities", "Content", "Path"];
    private readonly ManifestPage page;
    private readonly ManifestElement? about, inside;

    public ManifestNode(ManifestPage page, XElement element, IReadOnlyList<string> path, ManifestNode? parent)
    {
        (this.page, Element, Path, Parent, about) = (page, element, path, parent, ManifestSchema.Find(element));
        Inner = element.Name.LocalName == "Extension" && element.Elements().Count() == 1 ? element.Elements().Single() : element;
        inside = Inner == element ? about : ManifestSchema.Find(Inner);
        var innerPath = Inner == element ? path : [.. path, ManifestEdits.Keyed(element).Keys.Single()];
        PageKey = page.ComesFromPages(path) ? about?.Page ?? "" : "";
        Children = [.. ChildrenOf(Inner, innerPath)];
        List<ManifestFieldView> fields = [];
        if (Inner != element) fields.AddRange(FieldsOf(element, about, false, path));
        fields.AddRange(FieldsOf(Inner, inside, true, innerPath));
        Fields = fields;
        Additions = [.. ManifestSchema.AdditionsFor(Inner).Select(a => new ManifestAdditionView(a, new RelayCommand(() => page.Add(this, a)), a.Page.Length > 0 ? $"On the {page.Workspace.TitleOf(a.Page)} page" : a.Description))];
        IsExpanded = path.Count < 2 || parent?.Element.Name.LocalName == "Applications";
        Refresh([]);

        // The list of extensions is only there for the XML. Its entries are shown with the application they belong to.
        IEnumerable<ManifestNode> ChildrenOf(XElement of, IReadOnlyList<string> at)
        {
            foreach (var (key, child) in ManifestEdits.Keyed(of))
                if (child.Name.LocalName == "Extensions") foreach (var node in ChildrenOf(child, [.. at, key])) yield return node;
                else yield return new(page, child, [.. at, key], this);
        }
    }

    private IEnumerable<ManifestFieldView> FieldsOf(XElement element, ManifestElement? known, bool inner, IReadOnlyList<string> path)
    {
        var fields = known?.Fields ?? [];
        var fromPages = page.ComesFromPages(path);
        foreach (var field in fields) yield return new(page, element, fromPages ? field : field with { Page = "" });
        // What the builder has no words for.
        foreach (var attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.LocalName is not ("IgnorableNamespaces" or "Category") && !fields.Any(f => f.Name.Length > 0 && ManifestSchema.AttributeName(f.Name) == a.Name)))
            yield return new(page, element, new(attribute.Name.ToString(), ManifestSchema.Show(attribute.Name), Page: fromPages && !inner ? about?.Page ?? "" : ""), attribute.Name);
        if (known is null && !element.HasElements && element.Value.Trim().Length > 0) yield return new(page, element, new("", "Text"));
    }

    public XElement Element { get; }
    /// <summary>The element that has the settings.</summary>
    public XElement Inner { get; }
    public IReadOnlyList<string> Path { get; }
    public ManifestNode? Parent { get; }
    public IReadOnlyList<ManifestNode> Children { get; }
    public IReadOnlyList<ManifestFieldView> Fields { get; }
    public IReadOnlyList<ManifestAdditionView> Additions { get; }
    public bool HasAdditions => Additions.Count > 0;
    /// <summary>The page that makes this element.</summary>
    public string PageKey { get; }
    public bool HasPage => PageKey.Length > 0;
    public string PageText => HasPage ? $"This comes from the {page.Workspace.TitleOf(PageKey)} page." : "";
    public string PageButton => HasPage ? $"Open {page.Workspace.TitleOf(PageKey)}" : "";
    public bool CanRemove => !HasPage && Parent is not null && !Needed.Contains(Element.Name.LocalName) && !(Element.Name.LocalName is "TargetDeviceFamily" or "Resource" && Element.Parent!.Elements(Element.Name).Count() == 1);
    public string Description => about?.Description is { Length: > 0 } text ? text : inside?.Description ?? "";
    public bool HasDescription => Description.Length > 0;
    public string ElementName => Inner == Element ? ManifestSchema.Show(Element.Name) : (string?)Element.Attribute("Category") ?? "";
    public bool IsEmpty => Fields.Count == 0 && Children.Count == 0 && !HasPage;

    [ObservableProperty] public partial bool IsExpanded { get; set; }
    [ObservableProperty] public partial string Title { get; private set; } = "";
    [ObservableProperty] public partial string Detail { get; private set; } = "";
    /// <summary>Whether something in it was changed on this page.</summary>
    [ObservableProperty] public partial bool IsEdited { get; private set; }
    [ObservableProperty] public partial bool HasMistake { get; private set; }

    public IEnumerable<ManifestNode> All() => Children.SelectMany(c => c.All()).Prepend(this);

    internal void Refresh(IReadOnlyList<ManifestSchema.Problem> problems)
    {
        Title = about?.Title ?? inside?.Title ?? (Element.Name.LocalName == "Extension" ? (string?)Element.Attribute("Category") : null) ?? Element.Name.LocalName;
        string? Value(XElement e, params string[] names) => names.Select(n => (string?)e.Attribute(n)).FirstOrDefault(v => v is { Length: > 0 });
        Detail = Element.Name.LocalName switch
        {
            "Package" or "Identity" or "VisualElements" => "",
            "Application" => (string?)Element.Elements().FirstOrDefault(e => e.Name.LocalName == "VisualElements")?.Attribute("DisplayName") ?? Value(Element, "Id"),
            _ => Value(Inner, "Name", "DisplayName", "Alias", "TaskId", "Type", "Id", "FolderPath", "ActivatableClassId", "Language", "File", "Tile", "Enforcement") ?? (string?)Inner.Attribute(ManifestSchema.AttributeName("uap:Scale")) ?? (Inner.HasElements ? "" : Inner.Value.Trim())
        } ?? "";
        IsEdited = Path.Count > 0 && page.IsEdited(Path);
        foreach (var field in Fields) field.Refresh(problems);
        HasMistake = All().SelectMany(n => n.Fields).Any(f => f.HasProblem);
    }
}

public sealed record ManifestAdditionView(ManifestAddition Addition, System.Windows.Input.ICommand Command, string Description)
{
    public string Title => Addition.Title;
    public bool HasDescription => Description.Length > 0;
}

/// <summary>One value of an element.</summary>
public sealed partial class ManifestFieldView(ManifestPage page, XElement element, ManifestField about, XName? name = null) : ObservableObject
{
    private readonly XName? attribute = about.Name.Length == 0 ? null : name ?? ManifestSchema.AttributeName(about.Name);

    public string Label => about.Label;
    public string Hint => IsLocked ? $"From the {page.Workspace.TitleOf(about.Page)} page." : about.Hint;
    public bool IsLocked => about.Page.Length > 0;
    public string PageKey => about.Page;
    public bool IsText => !IsLocked && about.Kind is ManifestFieldKind.Text or ManifestFieldKind.Version or ManifestFieldKind.Colour or ManifestFieldKind.Guid;
    public bool IsGuid => !IsLocked && about.Kind == ManifestFieldKind.Guid;
    public bool IsFile => !IsLocked && about.Kind == ManifestFieldKind.File;
    public bool IsChoice => !IsLocked && about.Kind is ManifestFieldKind.Choice or ManifestFieldKind.YesNo;
    public IReadOnlyList<string> Files => page.Files;

    private const string NotSet = "Not set";
    /// <summary>Also has a value that Windows may know and this list does not.</summary>
    public IReadOnlyList<string> Choices => about.Kind == ManifestFieldKind.YesNo ? [NotSet, "Yes", "No"] : [.. (about.Required || attribute is null ? [] : new[] { NotSet }).Concat(about.Choices ?? []).Append(Value).Where(v => v.Length > 0).Distinct()];
    public string Choice
    {
        get => about.Kind == ManifestFieldKind.YesNo ? Value.ToLowerInvariant() switch { "true" or "1" => "Yes", "false" or "0" => "No", _ => NotSet } : Value.Length > 0 ? Value : NotSet;
        set { if (value is not null) Value = value switch { NotSet => "", "Yes" when about.Kind == ManifestFieldKind.YesNo => "true", "No" when about.Kind == ManifestFieldKind.YesNo => "false", _ => value }; }
    }

    public string Value
    {
        get => (attribute is null ? element.Value.Trim() : (string?)element.Attribute(attribute)) ?? "";
        set
        {
            if (IsLocked || value is null || value == Value) return;
            if (attribute is null) element.Value = value;
            else element.SetAttributeValue(attribute, value.Length > 0 || about.Required ? value : null);
            OnPropertyChanged();
            OnPropertyChanged(nameof(Choice));
            page.Keep();
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string Problem { get; private set; } = "";
    public bool HasProblem => Problem.Length > 0;
    internal void Refresh(IReadOnlyList<ManifestSchema.Problem> problems) => Problem = problems.FirstOrDefault(p => p.Element == element && p.Field == about.Name)?.Text is { } text ? text[(text.IndexOf(": ", StringComparison.Ordinal) + 2)..] : "";

    [RelayCommand] private void NewGuid() => Value = Guid.NewGuid().ToString();
}
