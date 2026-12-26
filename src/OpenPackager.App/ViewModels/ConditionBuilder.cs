using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Controls;
using OpenPackager.App.Services;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.App.ViewModels;

/// <summary>What a condition decides. This changes the wording and which checks make sense.</summary>
public enum ConditionUse { Action, Requirement, Page, Permission }

/// <summary>Builds a condition from checks in plain language, and shows what it does in each situation.</summary>
public sealed partial class ConditionBuilder : ObservableObject, IDialogContent
{
    private readonly PackageProject project;
    private readonly ConditionRules rules;
    private bool updating;
    public ConditionUse Use { get; }

    public ConditionBuilder(PackageProject project, string upgradeProperty, ConditionUse use, string text)
    {
        (this.project, Use) = (project, use);
        rules = new(project, upgradeProperty);
        Starters = [.. (use == ConditionUse.Requirement
            ? new[] { ConditionRuleKind.Administrator, ConditionRuleKind.Windows64Bit, ConditionRuleKind.Windows81, ConditionRuleKind.Memory }
            : [ConditionRuleKind.Install, ConditionRuleKind.FirstInstall, ConditionRuleKind.Upgrade, ConditionRuleKind.Uninstall]).Select(k => new Choice(k.ToString(), SubjectName(k)))];
        Text = text;
        Load();
        if (use == ConditionUse.Requirement && text.Length == 0) AllowInstalled = true;
        Evaluate();
    }

    public string Intro => Use switch
    {
        ConditionUse.Requirement => "Say what the computer needs. Setup checks this first, and stops with your message when it is not true.",
        ConditionUse.Page => "Say when to show this page. Setup checks this when the page before it is finished.",
        ConditionUse.Permission => "Say when to set these permissions. Without any checks, they are always set.",
        _ => "Say when this action should run. Without any checks it runs every time, also while repairing and uninstalling."
    };
    public string OutcomeTitle => Use switch { ConditionUse.Requirement => "Does setup continue?", ConditionUse.Page => "Is the page shown?", ConditionUse.Permission => "Are the permissions set?", _ => "Does it run?" };

    // ---- Checks ----

    public ObservableCollection<RuleRow> Rows { get; } = [];
    public IReadOnlyList<Choice> Starters { get; }
    public bool IsEmpty => Rows.Count == 0 && !IsHandWritten;
    public bool HasSeveral => Rows.Count > 1;
    public bool CanAllowInstalled => Use == ConditionUse.Requirement && !IsHandWritten;
    [ObservableProperty] public partial bool Any { get; set; }
    [ObservableProperty] public partial bool AllowInstalled { get; set; }
    /// <summary>The text does more than a list of checks can show.</summary>
    [ObservableProperty] public partial bool IsHandWritten { get; set; }
    public bool All { get => !Any; set => Any = !value; }
    partial void OnAnyChanged(bool value) { OnPropertyChanged(nameof(All)); Compose(); }
    partial void OnAllowInstalledChanged(bool value) => Compose();

    [RelayCommand] private void Add() => Insert(new(ConditionRuleKind.Install));
    [RelayCommand] private void Start(Choice starter) => Insert(new(Enum.Parse<ConditionRuleKind>(starter.Id), Value: "4000"));
    [RelayCommand] private void Remove(RuleRow row) { Rows.Remove(row); Compose(); }
    [RelayCommand] private void StartOver() { IsHandWritten = false; Rows.Clear(); Compose(); }

    private void Insert(ConditionRule rule) { Rows.Add(new(this, rule)); Compose(); }

    // ---- Text ----

    [ObservableProperty] public partial string Text { get; set; } = "";
    [ObservableProperty] public partial string Description { get; set; } = "";
    [ObservableProperty] public partial string Problem { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<ConditionOutcome> Outcomes { get; set; } = [];
    public bool CanConfirm => Problem.Length == 0;
    partial void OnTextChanged(string value) { if (!updating) { Load(); Evaluate(); } }

    /// <summary>Shows the checks behind the text.</summary>
    private void Load()
    {
        updating = true;
        try
        {
            var plan = rules.Read(Text ?? "");
            IsHandWritten = plan is null && MsiCondition.Check(Text ?? "") is null;
            // While the text is incomplete, the last checks stay on screen.
            if (plan is null && !IsHandWritten) return;
            Rows.Clear();
            foreach (var rule in plan?.Rules ?? []) Rows.Add(new(this, rule));
            (Any, AllowInstalled) = (plan?.Any ?? false, plan?.AllowInstalled ?? false);
        }
        finally { updating = false; }
    }

    /// <summary>Writes the text for the checks.</summary>
    internal void Compose()
    {
        if (updating) return;
        updating = true;
        try
        {
            Text = rules.Write(new([.. Rows.Select(r => r.Rule)], Any, AllowInstalled));
            Evaluate();
        }
        catch (FormatException ex) { Problem = ex.Message; }
        finally { updating = false; }
        Refresh();
    }

    private void Evaluate()
    {
        var text = Text ?? "";
        Problem = MsiCondition.Check(text) ?? "";
        if (Problem.Length == 0) (Description, Outcomes) = (rules.Describe(text), rules.Try(text));
        Refresh();
    }

    private void Refresh() { foreach (var name in (string[])[nameof(IsEmpty), nameof(HasSeveral), nameof(CanAllowInstalled), nameof(CanConfirm)]) OnPropertyChanged(name); }

    // ---- Wording ----

    private const string Property = "Property", Feature = "Feature";
    private static bool IsProperty(ConditionRuleKind kind) => kind is >= ConditionRuleKind.PropertySet and <= ConditionRuleKind.PropertyLessThan;
    private static bool IsFeature(ConditionRuleKind kind) => kind is >= ConditionRuleKind.FeatureInstalling and <= ConditionRuleKind.FeatureInstalled;

    private static string SubjectName(ConditionRuleKind kind) => kind switch
    {
        ConditionRuleKind.Install => "Installing or upgrading", ConditionRuleKind.FirstInstall => "First install", ConditionRuleKind.Upgrade => "Upgrading an older version", ConditionRuleKind.Uninstall => "Uninstalling",
        ConditionRuleKind.Remove => "Uninstalling, or replaced by an upgrade", ConditionRuleKind.Repair => "Repairing", ConditionRuleKind.NotRemoving => "Anything except removing",
        ConditionRuleKind.Windows64Bit => "64-bit Windows", ConditionRuleKind.Windows81 => "Windows 8.1, 10, 11 or newer", ConditionRuleKind.WindowsServer => "Windows Server", ConditionRuleKind.Administrator => "Administrator rights",
        ConditionRuleKind.Silent => "Silent install", _ => "Enough memory"
    };

    private static string Explain(ConditionRuleKind kind) => kind switch
    {
        ConditionRuleKind.Install => "The product is not on the computer yet, or a new version replaces an old one.",
        ConditionRuleKind.FirstInstall => "No version of the product is on the computer.",
        ConditionRuleKind.Upgrade => "Setup found an older version, which it replaces.",
        ConditionRuleKind.Uninstall => "Someone removes the product for good. A later upgrade also removes this version first, and that does not count.",
        ConditionRuleKind.Remove => "The product is removed for any reason. A later upgrade removes this version too.",
        ConditionRuleKind.Repair => "Someone repairs the product, which puts back missing files.",
        ConditionRuleKind.NotRemoving => "Installing, upgrading, repairing or adding features.",
        ConditionRuleKind.PropertySet => "Settings are properties of the MSI. People fill them in on wizard pages, and administrators on the command line.",
        ConditionRuleKind.PropertyEquals or ConditionRuleKind.PropertyContains or ConditionRuleKind.PropertyStartsWith or ConditionRuleKind.PropertyEndsWith => "Capitals matter: yes and YES are different.",
        ConditionRuleKind.PropertyAtLeast or ConditionRuleKind.PropertyLessThan => "Compares whole numbers.",
        ConditionRuleKind.FeatureInstalling => "The feature is chosen, and setup is installing or repairing it.",
        ConditionRuleKind.FeatureRemoving => "The feature is on the computer and setup is taking it away.",
        ConditionRuleKind.FeatureInstalled => "The feature was there before setup started.",
        ConditionRuleKind.Windows81 => "Windows Installer cannot tell Windows 8.1, 10 and 11 apart.",
        ConditionRuleKind.Administrator => "Setup can change files and settings for everyone.",
        ConditionRuleKind.Silent => "Nobody sees the full wizard, for example when software is rolled out by a management tool.",
        ConditionRuleKind.Memory => "In megabytes. A 4 GB computer often reports a little less than 4096, so leave some room.",
        _ => ""
    };

    /// <summary>One check as the editor shows it.</summary>
    public sealed partial class RuleRow : ObservableObject
    {
        private const string Other = "?";
        private readonly ConditionBuilder owner;
        private bool isOther;
        public ConditionRule Rule { get; private set; }

        public RuleRow(ConditionBuilder owner, ConditionRule rule)
        {
            (this.owner, Rule) = (owner, rule);
            Subjects =
            [
                .. new[] { ConditionRuleKind.Install, ConditionRuleKind.FirstInstall, ConditionRuleKind.Upgrade, ConditionRuleKind.Repair, ConditionRuleKind.Uninstall, ConditionRuleKind.Remove, ConditionRuleKind.NotRemoving }.Select(Of),
                new(Property, "A setting or an answer"),
                // Features have no state yet when requirements are checked.
                .. owner.Use != ConditionUse.Requirement || IsFeature(rule.Kind) ? [new Choice(Feature, "A feature")] : Array.Empty<Choice>(),
                .. new[] { ConditionRuleKind.Windows64Bit, ConditionRuleKind.Windows81, ConditionRuleKind.WindowsServer, ConditionRuleKind.Administrator, ConditionRuleKind.Memory, ConditionRuleKind.Silent }.Select(Of)
            ];
            Properties = [.. owner.project.SetupQuestions.Where(q => q.HasAnswer && q.Property.Length > 0).Select(q => new Choice(q.Property, q.Label.Length > 0 ? q.Label : q.Property, q.Property))
                .Concat(owner.project.Searches.Where(s => s.Property.Length > 0).Select(s => new Choice(s.Property, s.Property, "Found in the registry")))
                .Concat(owner.project.Properties.Where(p => p.Name.Length > 0).OrderBy(p => p.Name != p.Name.ToUpperInvariant()).ThenBy(p => p.Name).Select(p => new Choice(p.Name, p.Name))).DistinctBy(c => c.Id), new(Other, "Another property...")];
            Features = [.. owner.project.Features.Select(f => new Choice(f.Id, f.Title.Length > 0 ? f.Title : f.Id))];
            isOther = IsPropertyRule && Properties.All(p => p.Id != rule.Name);
            static Choice Of(ConditionRuleKind kind) => new(kind.ToString(), SubjectName(kind));
        }

        public IReadOnlyList<Choice> Subjects { get; }
        public IReadOnlyList<Choice> Properties { get; }
        public IReadOnlyList<Choice> Features { get; }
        public IReadOnlyList<Choice> Answers { get; } = [new("Yes", "Yes"), new("No", "No")];
        public bool IsPropertyRule => IsProperty(Rule.Kind);
        public bool IsFeatureRule => IsFeature(Rule.Kind);
        public bool IsMemory => Rule.Kind == ConditionRuleKind.Memory;
        public string Explanation => Explain(Rule.Kind);

        private void Set(ConditionRule rule)
        {
            if (Rule == rule) return;
            Rule = rule;
            foreach (var name in (string[])[nameof(Subject), nameof(Answer), nameof(IsPropertyRule), nameof(IsFeatureRule), nameof(IsMemory), nameof(Explanation), nameof(Name), nameof(IsOther), nameof(Tests), nameof(Test), nameof(ValueChoices), nameof(HasValueChoices), nameof(NeedsText), nameof(Value)]) OnPropertyChanged(name);
            owner.Compose();
        }

        public string Subject
        {
            get => IsPropertyRule ? Property : IsFeatureRule ? Feature : Rule.Kind.ToString();
            set
            {
                if (value is null or "" || value == Subject) return;
                isOther = value == Property && Properties.Count == 1;
                Set(value switch
                {
                    Property => new(ConditionRuleKind.PropertySet, Name: isOther ? "" : Properties[0].Id),
                    Feature => new(ConditionRuleKind.FeatureInstalling, Name: Features.FirstOrDefault()?.Id ?? ""),
                    _ => new(Enum.Parse<ConditionRuleKind>(value), Value: value == nameof(ConditionRuleKind.Memory) ? "4000" : "")
                });
            }
        }

        public string Answer { get => Rule.Negated ? "No" : "Yes"; set { if (value is "Yes" or "No") Set(Rule with { Negated = value == "No" }); } }

        public string Name
        {
            get => isOther ? Other : Rule.Name;
            set
            {
                if (value is null or "" || value == Name) return;
                isOther = value == Other;
                Set(Rule with { Name = isOther ? "" : value });
            }
        }
        public bool IsOther => IsPropertyRule && isOther;
        public string CustomName { get => Rule.Name; set { if (isOther && value is not null) Set(Rule with { Name = value.Trim() }); } }

        /// <summary>The comparisons for a property or the states of a feature, with an exclamation mark for the opposite.</summary>
        public IReadOnlyList<Choice> Tests => IsFeatureRule ?
        [
            new("FeatureInstalling", "is being installed"), new("!FeatureInstalling", "is not being installed"), new("FeatureRemoving", "is being removed"), new("!FeatureRemoving", "is not being removed"),
            new("FeatureInstalled", "is there already"), new("!FeatureInstalled", "is not there yet")
        ] :
        [
            new("PropertySet", "has a value"), new("!PropertySet", "is empty"), new("PropertyEquals", "is"), new("!PropertyEquals", "is not"), new("PropertyContains", "contains"), new("!PropertyContains", "does not contain"),
            new("PropertyStartsWith", "starts with"), new("!PropertyStartsWith", "does not start with"), new("PropertyEndsWith", "ends with"), new("!PropertyEndsWith", "does not end with"),
            new("PropertyAtLeast", "is at least"), new("!PropertyAtLeast", "is not at least"), new("PropertyLessThan", "is less than"), new("!PropertyLessThan", "is not less than")
        ];
        public string Test { get => (Rule.Negated ? "!" : "") + Rule.Kind; set { if (value is { Length: > 0 } && (IsPropertyRule || IsFeatureRule)) Set(Rule with { Kind = Enum.Parse<ConditionRuleKind>(value.TrimStart('!')), Negated = value[0] == '!' }); } }

        private bool NeedsValue => IsPropertyRule && Rule.Kind != ConditionRuleKind.PropertySet;
        /// <summary>The answers of a question with fixed choices.</summary>
        public IReadOnlyList<Choice> ValueChoices
        {
            get
            {
                if (owner.project.SetupQuestions.FirstOrDefault(q => q.HasChoices && q.Property == Rule.Name) is not { } question) return [];
                var list = question.ParseChoices().Select(c => new Choice(c.Value, c.Text)).ToList();
                if (list.All(c => c.Id != Rule.Value)) list.Insert(0, new(Rule.Value, Rule.Value.Length > 0 ? Rule.Value : "Choose"));
                return list;
            }
        }
        public bool HasValueChoices => NeedsValue && Rule.Kind == ConditionRuleKind.PropertyEquals && ValueChoices.Count > 0;
        public bool NeedsText => NeedsValue && !HasValueChoices;
        public string Value { get => Rule.Value; set { if (value is not null) Set(Rule with { Value = value }); } }
    }
}
