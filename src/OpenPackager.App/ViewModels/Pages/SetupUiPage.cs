using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Controls;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.App.ViewModels.Pages;

/// <summary>Designs the setup wizard: its pages, what they ask and how it looks.</summary>
public sealed partial class SetupUiPage : PageViewModel
{
    public SetupUiPage(WorkspaceViewModel workspace) : base(workspace)
    {
        RefreshSteps();
        SelectedStep = Steps.FirstOrDefault();
        Refresh();
    }

    public override string Key => "setup-ui";
    public override string Title => "Setup wizard";
    public override string Description => "The pages people see when they run the MSI, and the questions they answer.";
    public override string Icon => "Monitor";
    public override string Group => "Setup behavior";
    public override PackageFormats Formats => PackageFormats.Msi;

    public MsiSettings Msi => Model.Msi;
    public SetupDesign Design => Model.SetupDesign;
    public bool IsOn => Msi.Ui == InstallerUi.Wizard;
    [RelayCommand] private void TurnOn() => Msi.Ui = InstallerUi.Wizard;
    [RelayCommand] private void TurnOff() => Msi.Ui = InstallerUi.None;

    // ---- Pages ----

    /// <summary>An entry in the page list, with the reason when the wizard skips it.</summary>
    public sealed partial class Step(SetupPage page) : ObservableObject
    {
        public SetupPage Page { get; } = page;
        [ObservableProperty] public partial string Name { get; set; } = "";
        [ObservableProperty] public partial string Note { get; set; } = "";
        [ObservableProperty] public partial bool IsUsed { get; set; } = true;
    }

    public ObservableCollection<Step> Steps { get; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Page), nameof(IsPage), nameof(IsQuestionPage), nameof(CanHide), nameof(CanMove), nameof(IsLicense), nameof(IsFeatures), nameof(IsFinish), nameof(SkipCondition))]
    public partial Step? SelectedStep { get; set; }
    public SetupPage? Page => SelectedStep?.Page;

    partial void OnSelectedStepChanged(Step? value)
    {
        SelectedQuestion = null;
        if (value is not null) IsLook = false;
        Refresh();
        Notify();
    }

    public bool IsPage => !IsLook && Page is not null && SelectedQuestion is null;
    public bool IsQuestionPage => Page?.Kind == SetupPageKind.Questions;
    public bool CanHide => Page?.Kind is SetupPageKind.Welcome or SetupPageKind.Scope or SetupPageKind.License or SetupPageKind.Features or SetupPageKind.Folder or SetupPageKind.Ready or SetupPageKind.Questions;
    public bool CanMove => Page?.Kind is SetupPageKind.License or SetupPageKind.Features or SetupPageKind.Folder or SetupPageKind.Questions;
    public bool IsLicense => Page?.Kind == SetupPageKind.License;
    public bool IsFeatures => Page?.Kind == SetupPageKind.Features;
    public bool IsFinish => Page?.Kind == SetupPageKind.Finish;

    [RelayCommand]
    private void AddPage()
    {
        var page = new SetupPage { Id = Names.UniqueId("Questions", Model.SetupPages.Select(p => p.Id)), Title = "A few questions", Text = "Tell setup how to configure [ProductName]." };
        // After the selected page when that is one of the movable ones, otherwise just before the confirmation page.
        var after = CanMove ? Model.SetupPages.IndexOf(Page!) + 1 : Model.SetupPages.IndexOf(Model.SetupPages.Last(p => p.Kind < SetupPageKind.Ready)) + 1;
        Model.SetupPages.Insert(after, page);
        Model.SetupQuestions.Add(NewQuestion(page, SetupQuestionKind.TextBox));
        RefreshSteps();
        SelectedStep = Steps.First(s => s.Page == page);
    }

    [RelayCommand]
    private void RemovePage()
    {
        if (Page is not { Kind: SetupPageKind.Questions } page) return;
        var index = Steps.IndexOf(SelectedStep!);
        foreach (var q in SetupLayout.Questions(Model, page).ToList()) Model.SetupQuestions.Remove(q);
        Model.SetupPages.Remove(page);
        RefreshSteps();
        SelectedStep = Steps[Math.Max(0, index - 1)];
    }

    [RelayCommand] private void MovePageUp() => MovePage(-1);
    [RelayCommand] private void MovePageDown() => MovePage(1);
    private void MovePage(int by)
    {
        if (!CanMove) return;
        var page = Page!;
        var target = Steps.IndexOf(SelectedStep!) + by;
        if (target < 0 || target >= Steps.Count || Steps[target].Page.Kind is SetupPageKind.Welcome or SetupPageKind.Scope or SetupPageKind.Ready) return;
        Model.SetupPages.Move(Model.SetupPages.IndexOf(page), Model.SetupPages.IndexOf(Steps[target].Page));
        RefreshSteps();
        SelectedStep = Steps.First(s => s.Page == page);
    }

    private void RefreshSteps()
    {
        var wanted = SetupLayout.Order(Model);
        for (var i = Steps.Count - 1; i >= 0; i--) if (!wanted.Contains(Steps[i].Page)) Steps.RemoveAt(i);
        for (var i = 0; i < wanted.Count; i++)
        {
            var at = Steps.Index().FirstOrDefault(s => s.Item.Page == wanted[i], (-1, null!)).Item1;
            if (at < 0) Steps.Insert(i, new(wanted[i])); else if (at != i) Steps.Move(at, i);
        }
        var steps = SetupLayout.Steps(Model);
        foreach (var step in Steps)
        {
            var p = step.Page;
            step.Name = p.Kind switch { SetupPageKind.Welcome => "Welcome", SetupPageKind.Scope => "Who it is for", SetupPageKind.License => "Licence", SetupPageKind.Features => "Features", SetupPageKind.Folder => "Folder", SetupPageKind.Ready => "Ready", SetupPageKind.Progress => "Progress", SetupPageKind.Finish => "Finish", _ => p.Title.Length > 0 ? p.Title : "Questions" };
            step.IsUsed = SetupLayout.IsUsed(Model, p) || steps.Contains(p);
            step.Note = step.IsUsed ? p.Condition.Length > 0 ? "Sometimes shown" : "" : !p.IsShown ? "Hidden" : p.Kind switch { SetupPageKind.Scope => "Set it on the General page", SetupPageKind.License => "Needs a licence file", SetupPageKind.Features => "Needs two features", SetupPageKind.Questions => "No questions yet", _ => "" };
        }
    }

    // ---- When a question page is shown ----

    /// <summary>Ready-made conditions built from the features and the other questions.</summary>
    public IReadOnlyList<Choice> ConditionChoices
    {
        get
        {
            List<Choice> list = [new("", "Always")];
            if (Model.Features.Count > 1) list.AddRange(Model.Features.Select(f => new Choice($"&{f.Id}=3", $"If the feature '{(f.Title.Length > 0 ? f.Title : f.Id)}' is chosen")));
            foreach (var q in Model.SetupQuestions.Where(q => q.HasAnswer && q.PageId != Page?.Id && q.Property.Length > 0))
            {
                var label = q.Label.Length > 0 ? q.Label : q.Property;
                if (q.HasChoices) list.AddRange(q.ParseChoices().Select(c => new Choice($"{q.Property}=\"{c.Value}\"", $"If '{label}' is '{c.Text}'")));
                else list.Add(new(q.Property, q.Kind == SetupQuestionKind.CheckBox ? $"If '{label}' is ticked" : $"If '{label}' is filled in"));
            }
            if (Page is { Condition: { Length: > 0 } custom } && list.All(c => c.Id != custom)) list.Add(new(custom, "Custom condition"));
            return [.. list.DistinctBy(c => c.Id)];
        }
    }
    public string SkipCondition { get => Page?.Condition ?? ""; set { if (Page is { } page && page.Condition != value) page.Condition = value; } }

    // ---- Questions ----

    public ObservableCollection<SetupQuestion> Questions { get; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPage), nameof(IsQuestion))]
    public partial SetupQuestion? SelectedQuestion { get; set; }
    public bool IsQuestion => SelectedQuestion is not null;
    /// <summary>How the rest of the project refers to the answer.</summary>
    public string UseText => SelectedQuestion is { HasAnswer: true, Property.Length: > 0 } q ? $"Use the answer anywhere as [{q.Property}], for example in a registry value. For a silent install, add {q.Property}=\"value\" to the msiexec command." : "";

    partial void OnSelectedQuestionChanged(SetupQuestion? value) { if (value is not null) IsLook = false; Notify(); }

    private SetupQuestion NewQuestion(SetupPage page, SetupQuestionKind kind)
    {
        var used = Model.SetupQuestions.Select(q => q.Property).Concat(Model.Properties.Select(p => p.Name)).ToHashSet();
        var number = Enumerable.Range(1, 1000).First(i => !used.Contains($"SETTING{i}"));
        return new()
        {
            Id = "question_" + Guid.NewGuid().ToString("N")[..8], PageId = page.Id, Kind = kind, Property = kind == SetupQuestionKind.Text ? "" : $"SETTING{number}",
            Label = kind switch { SetupQuestionKind.TextBox => "Server name", SetupQuestionKind.Password => "Password", SetupQuestionKind.CheckBox => "Check for updates automatically", SetupQuestionKind.Text => "You can change these settings later.", _ => "Edition" },
            Choices = kind is SetupQuestionKind.RadioButtons or SetupQuestionKind.DropDown ? "Standard\nProfessional" : ""
        };
    }

    [RelayCommand]
    private void AddQuestion(SetupQuestionKind kind)
    {
        if (Page is not { Kind: SetupPageKind.Questions } page) return;
        var question = NewQuestion(page, kind);
        Model.SetupQuestions.Add(question);
        Refresh();
        SelectedQuestion = question;
    }

    [RelayCommand]
    private void RemoveQuestion()
    {
        if (SelectedQuestion is not { } question) return;
        SelectedQuestion = null;
        Model.SetupQuestions.Remove(question);
        Refresh();
    }

    [RelayCommand] private void MoveQuestionUp() => MoveQuestion(-1);
    [RelayCommand] private void MoveQuestionDown() => MoveQuestion(1);
    private void MoveQuestion(int by)
    {
        if (SelectedQuestion is not { } question) return;
        var target = Questions.IndexOf(question) + by;
        if (target < 0 || target >= Questions.Count) return;
        Model.SetupQuestions.Move(Model.SetupQuestions.IndexOf(question), Model.SetupQuestions.IndexOf(Questions[target]));
        Refresh();
        SelectedQuestion = question;
    }

    [RelayCommand] private void EditQuestion(SetupQuestion question) => SelectedQuestion = question;
    [RelayCommand] private void BackToPage() => SelectedQuestion = null;

    // ---- Look ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPage))]
    public partial bool IsLook { get; set; }
    [RelayCommand] private void ShowLook() { SelectedQuestion = null; IsLook = true; }
    [RelayCommand] private void HideLook() => IsLook = false;
    public Avalonia.Media.Color Accent
    {
        get => Avalonia.Media.Color.TryParse(Design.AccentColor, out var color) ? color : Avalonia.Media.Color.Parse(SetupDesign.DefaultAccent);
        set { var text = $"#{value.R:X2}{value.G:X2}{value.B:X2}"; if (text != Design.AccentColor) Design.AccentColor = text; }
    }
    public IReadOnlyList<Choice> RunChoices => [new("", "Nothing"), .. Workspace.ProgramChoices];
    [RelayCommand] private void OpenFeatures() => Workspace.NavigateTo("features");

    // ---- Preview ----

    [ObservableProperty] public partial SetupScreen? Screen { get; set; }
    [ObservableProperty] public partial string Caption { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLanguages))]
    public partial IReadOnlyList<LanguageChoice> PreviewLanguages { get; set; } = [];
    public bool HasLanguages => PreviewLanguages.Count > 1;
    [ObservableProperty] public partial LanguageChoice? PreviewLanguage { get; set; }
    partial void OnPreviewLanguageChanged(LanguageChoice? value) { if (value is not null) Refresh(); }
    /// <summary>What [Property] texts show in the preview.</summary>
    public string Expand(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\[(\w+)\]", m => m.Groups[1].Value switch
    {
        "ProductName" => Model.Product.Name, "ProductVersion" => Workspace.Paths.Expand(Model.Product.Version, Model), "Manufacturer" => Model.Product.Manufacturer,
        PackageProject.InstallDirId => FolderText, var name => Model.SetupQuestions.FirstOrDefault(q => q.Property == name)?.InitialValue ?? Model.Properties.FirstOrDefault(p => p.Name == name)?.Value ?? ""
    });
    public string FolderText => "C:\\" + Model.GetDisplayPath(PackageProject.InstallDirId) + "\\";
    public PackageProject Project => Model;
    public string? Resolve(string path) => path.Length > 0 && File.Exists(Workspace.Paths.Resolve(path)) ? Workspace.Paths.Resolve(path) : null;

    private void Refresh()
    {
        var wanted = Page is null ? [] : SetupLayout.Questions(Model, Page).ToList();
        for (var i = Questions.Count - 1; i >= 0; i--) if (!wanted.Contains(Questions[i])) Questions.RemoveAt(i);
        for (var i = 0; i < wanted.Count; i++) { var at = Questions.IndexOf(wanted[i]); if (at < 0) Questions.Insert(i, wanted[i]); else if (at != i) Questions.Move(at, i); }
        var codes = Model.SetupLanguages.Select(l => l.Code).Prepend(Model.Msi.Language).Distinct().ToList();
        if (!codes.SequenceEqual(PreviewLanguages.Select(l => l.Code)))
        {
            PreviewLanguages = [.. codes.Select(c => new LanguageChoice(c, SetupTexts.NameOf(c)))];
            PreviewLanguage = PreviewLanguages[0];
        }
        var shown = codes.Count == 1 && codes[0] == 1033 && Model.SetupTranslations.Count == 0 ? Model : SetupTexts.LocalizedWizard(Model, PreviewLanguage?.Code ?? codes[0]);
        Screen = Page is null ? null : SetupLayout.Build(shown, shown.SetupPages.First(p => p.Id == Page.Id)) with { Page = Page };
        Caption = shown.SetupDesign.WindowTitle;
    }

    private void Notify()
    {
        foreach (var name in (string[])[nameof(ConditionChoices), nameof(SkipCondition), nameof(UseText), nameof(IsOn), nameof(Accent), nameof(RunChoices)]) OnPropertyChanged(name);
    }

    public override void Activated() { RefreshSteps(); Refresh(); Notify(); }
    /// <summary>Keeps the preview in step with every key press.</summary>
    public override void Touched() { RefreshSteps(); Refresh(); OnPropertyChanged(nameof(IsOn)); OnPropertyChanged(nameof(UseText)); OnPropertyChanged(nameof(Accent)); }
    public override void ProjectChanged() { base.ProjectChanged(); RefreshSteps(); Refresh(); Notify(); }

    public override void Reveal(string itemId)
    {
        if (Model.SetupQuestions.FirstOrDefault(q => q.Id == itemId) is { } question)
        {
            SelectedStep = Steps.FirstOrDefault(s => s.Page.Id == question.PageId);
            SelectedQuestion = question;
        }
        else if (Steps.FirstOrDefault(s => s.Page.Id == itemId) is { } step) SelectedStep = step;
    }
}
