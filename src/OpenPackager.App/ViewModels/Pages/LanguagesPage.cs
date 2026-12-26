using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Services;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.App.ViewModels.Pages;

/// <summary>A language to choose from.</summary>
public sealed record LanguageChoice(int Code, string Name) { public override string ToString() => Name; }

/// <summary>The languages of the setup and the translations of the project's own texts.</summary>
public sealed partial class LanguagesPage : PageViewModel
{
    public sealed partial class Language(int code, SetupLanguage? item) : ObservableObject
    {
        public int Code => code;
        public SetupLanguage? Item => item;
        public string Name { get; } = SetupTexts.NameOf(code);
        [ObservableProperty] public partial string Note { get; set; } = "";
    }

    /// <summary>One text with its translation. An empty translation uses the one that comes with OpenPackager.</summary>
    public sealed class Row(LanguagesPage page, int code, string source) : ObservableObject
    {
        public string Source => source;
        public string Placeholder => SetupTexts.FindBuiltIn(code, source) ?? (code == page.Model.Msi.Language ? source : "Not translated");
        public string Text
        {
            get => Find()?.Text ?? "";
            set
            {
                var found = Find();
                if (value.Length == 0) { if (found is not null) page.Model.SetupTranslations.Remove(found); }
                else if (found is not null) found.Text = value;
                else page.Model.SetupTranslations.Add(new() { Id = "text_" + Guid.NewGuid().ToString("N")[..8], Language = code, Source = source, Text = value });
                page.RefreshNotes();
                OnPropertyChanged();
            }
        }
        private SetupTranslation? Find() => page.Model.SetupTranslations.FirstOrDefault(t => t.Language == code && t.Source == source);
    }

    public LanguagesPage(WorkspaceViewModel workspace) : base(workspace) => Refresh();

    public override string Key => "languages";
    public override string Title => "Languages";
    public override string Description => "One MSI that speaks several languages. Windows picks the one the user has.";
    public override string Icon => "Languages";
    public override string Group => "Setup behavior";
    public override PackageFormats Formats => PackageFormats.Msi;
    public override int Count => Model.SetupLanguages.Count;

    private static readonly IReadOnlyList<LanguageChoice> All = [.. SetupTexts.All.Select(l => new LanguageChoice(l.Code, l.Name))];
    public IReadOnlyList<LanguageChoice> Choices => All;
    /// <summary>What can still be added, the ones that are translated already first.</summary>
    public IReadOnlyList<LanguageChoice> Additions => [.. All.Where(l => SetupTexts.BuiltIn.Contains(l.Code) && Languages.All(x => x.Code != l.Code)), .. All.Where(l => !SetupTexts.BuiltIn.Contains(l.Code) && Languages.All(x => x.Code != l.Code))];

    public LanguageChoice? Main
    {
        get => All.FirstOrDefault(l => l.Code == Model.Msi.Language);
        set
        {
            if (value is null || value.Code == Model.Msi.Language) return;
            if (Model.SetupLanguages.FirstOrDefault(l => l.Code == value.Code) is { } same) Model.SetupLanguages.Remove(same);
            Model.Msi.Language = value.Code;
            Refresh();
            Selected = Languages[0];
        }
    }

    public ObservableCollection<Language> Languages { get; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExtra), nameof(Hint))]
    public partial Language? Selected { get; set; }
    public bool IsExtra => Selected?.Item is not null;
    public string Hint => Selected is not { } s ? "" : SetupTexts.BuiltInFor(s.Code) is null ? "OpenPackager has no texts in this language, so all of them need a translation." : s.Item is null ? "Your texts are already in this language. Write something here only to replace it." : "The standard texts are translated already. Fill in the ones you wrote yourself.";
    partial void OnSelectedChanged(Language? value) => RefreshRows();

    [ObservableProperty] public partial bool ShowAll { get; set; }
    partial void OnShowAllChanged(bool value) => RefreshRows();
    [ObservableProperty] public partial IReadOnlyList<Row> Rows { get; set; } = [];

    /// <summary>The list of languages to add. Choosing one adds it.</summary>
    public LanguageChoice? Adding
    {
        get => null;
        set
        {
            if (value is null) return;
            Model.SetupLanguages.Add(new() { Id = "language_" + value.Code, Code = value.Code });
            Refresh();
            Selected = Languages.First(l => l.Code == value.Code);
        }
    }

    [RelayCommand]
    private void Remove()
    {
        if (Selected?.Item is not { } item) return;
        foreach (var text in Model.SetupTranslations.Where(t => t.Language == item.Code).ToList()) Model.SetupTranslations.Remove(text);
        Model.SetupLanguages.Remove(item);
        Refresh();
    }

    [RelayCommand] private async Task ChooseLicense() { if (await Workspace.PickFileAsync("Choose the licence", new FileKind("Licence", "*.rtf", "*.txt")) is { } path && Selected?.Item is { } item) item.LicensePath = path; }

    private void Refresh()
    {
        var code = Selected?.Code;
        var wanted = Model.SetupLanguages.Select(l => (l.Code, (SetupLanguage?)l)).Prepend((Model.Msi.Language, null)).ToList();
        if (!Languages.Select(l => (l.Code, l.Item)).SequenceEqual(wanted))
        {
            Languages.Clear();
            foreach (var (c, item) in wanted) Languages.Add(new(c, item));
            Selected = Languages.FirstOrDefault(l => l.Code == code) ?? Languages[0];
            foreach (var name in (string[])[nameof(Additions), nameof(Adding), nameof(Main)]) OnPropertyChanged(name);
        }
        RefreshNotes();
        RefreshRows();
    }

    private void RefreshNotes()
    {
        foreach (var l in Languages) l.Note = l.Item is null ? "Main language" : SetupTexts.Missing(Model, l.Code).Count switch { 0 => "Complete", 1 => "1 text to translate", var n => $"{n} texts to translate" };
    }

    private void RefreshRows()
    {
        if (Selected is not { } selected) { Rows = []; return; }
        var missing = SetupTexts.Missing(Model, selected.Code);
        IEnumerable<string> texts = SetupTexts.OwnTexts(Model);
        texts = ShowAll ? texts.Concat(SetupTexts.Standard) : texts.Where(t => selected.Item is null || SetupTexts.FindBuiltIn(selected.Code, t) is null || Model.SetupTranslations.Any(x => x.Language == selected.Code && x.Source == t)).Concat(missing);
        var wanted = texts.Distinct().ToList();
        // Keeps the text boxes while typing in one of them.
        if (Rows.Count > 0 && shown == selected.Code && Rows.Select(r => r.Source).SequenceEqual(wanted)) return;
        shown = selected.Code;
        Rows = [.. wanted.Select(t => new Row(this, selected.Code, t))];
    }
    private int shown;

    public override void Activated() => Refresh();
    public override void ProjectChanged() { base.ProjectChanged(); shown = 0; Refresh(); }
    public override void Reveal(string itemId) => Selected = Languages.FirstOrDefault(l => l.Item?.Id == itemId) ?? Selected;
}
