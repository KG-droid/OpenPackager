using System.Globalization;
using System.Text.RegularExpressions;
using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

/// <summary>What setup says in each language: the project's own translations first, then the ones that come with OpenPackager.</summary>
public static partial class SetupTexts
{
    private const int English = 1033;

    private static readonly Lazy<Dictionary<int, IReadOnlyList<string>>> Catalog = new(() =>
    {
        using var reader = new StreamReader(typeof(SetupTexts).Assembly.GetManifestResourceStream("setup.txt")!);
        var languages = new Dictionary<int, IReadOnlyList<string>>();
        List<string> lines = [];
        while (reader.ReadLine() is { } line)
            if (line.Length == 0 || line[0] == '#') continue;
            else if (Header().Match(line) is { Success: true } m) languages[int.Parse(m.Groups[1].Value)] = lines = [];
            else lines.Add(line);
        return languages;
    });
    private static readonly Lazy<Dictionary<string, int>> Positions = new(() => Catalog.Value[English].Index().ToDictionary(t => t.Item, t => t.Index));

    [GeneratedRegex(@"^\[(\d{4,5})\]$")] private static partial Regex Header();
    [GeneratedRegex(@"\[\w+\]|\{\d\}")] private static partial Regex Placeholder();

    /// <summary>Languages whose standard texts come with OpenPackager.</summary>
    public static IReadOnlyCollection<int> BuiltIn => Catalog.Value.Keys;
    /// <summary>Everything setup says by itself, in English.</summary>
    public static IReadOnlyList<string> Standard => Catalog.Value[English];

    /// <summary>The languages Windows knows, by their code.</summary>
    public static IReadOnlyList<(int Code, string Name)> All { get; } = [.. CultureInfo.GetCultures(CultureTypes.SpecificCultures).Where(c => c.LCID is > 0 and not (0x1000 or 0xC00 or 0x1400 or 0x800) && c.LCID <= 0xFFFF).DistinctBy(c => c.LCID).Select(c => (c.LCID, c.EnglishName)).OrderBy(c => c.EnglishName, StringComparer.Ordinal)];

    public static string NameOf(int code) => All.FirstOrDefault(l => l.Code == code).Name ?? $"Language {code}";

    /// <summary>The included language that serves another one, such as German for Austria. Null when there is none.</summary>
    public static int? BuiltInFor(int code)
    {
        if (Catalog.Value.ContainsKey(code)) return code;
        // The two ways of writing Chinese are not interchangeable.
        if ((code & 0x3FF) == 4) return code == 4100 ? 2052 : null;
        return Catalog.Value.Keys.Where(c => (c & 0x3FF) == (code & 0x3FF)).Select(c => (int?)c).FirstOrDefault();
    }

    /// <summary>The translation that comes with OpenPackager, or null.</summary>
    public static string? FindBuiltIn(int code, string text) => Positions.Value.TryGetValue(text, out var at) && BuiltInFor(code) is { } language ? Catalog.Value[language][at] : null;

    public static string Get(PackageProject project, int code, string text) =>
        project.SetupTranslations.FirstOrDefault(t => t.Language == code && t.Source == text && t.Text.Length > 0)?.Text ?? FindBuiltIn(code, text) ?? text;

    /// <summary>The texts the user can write that setup shows.</summary>
    public static IReadOnlyList<string> OwnTexts(PackageProject project)
    {
        var texts = new List<string>();
        var design = project.SetupDesign;
        if (project.Msi.Ui == InstallerUi.Wizard)
        {
            var steps = SetupLayout.Steps(project);
            foreach (var page in SetupLayout.Order(project).Where(p => steps.Contains(p) || SetupLayout.IsUsed(project, p)))
            {
                texts.AddRange([page.Title, page.Text]);
                if (page.Kind == SetupPageKind.Questions) foreach (var q in SetupLayout.Questions(project, page)) { texts.Add(q.Label); if (q.HasChoices) texts.AddRange(q.ParseChoices().Select(c => c.Text)); }
            }
            texts.AddRange([design.WindowTitle, design.NextText, design.BackText, design.CancelText, design.InstallText, design.FinishText]);
            if (design.RunFileId.Length > 0) texts.Add(design.RunText);
            if (project.Features.Count > 1) foreach (var f in project.Features) texts.AddRange([f.Title, f.Description]);
        }
        texts.AddRange(project.LaunchConditions.Select(c => c.Message));
        if (project.Msi.Upgrade == UpgradeBehavior.MajorUpgrade && !project.Msi.AllowDowngrade) texts.Add(project.Msi.DowngradeMessage);
        return [.. texts.Where(HasWords).Distinct()];
    }

    /// <summary>Texts that would be shown untranslated.</summary>
    public static IReadOnlyList<string> Missing(PackageProject project, int code)
    {
        IEnumerable<string> texts = code == project.Msi.Language ? [] : OwnTexts(project);
        if (BuiltInFor(code) is null && project.Msi.Ui == InstallerUi.Wizard) texts = texts.Concat(Standard);
        return [.. texts.Distinct().Where(t => FindBuiltIn(code, t) is null && !project.SetupTranslations.Any(x => x.Language == code && x.Source == t && x.Text.Length > 0))];
    }

    private static bool HasWords(string text) => Placeholder().Replace(text, "").Any(char.IsLetter);

    /// <summary>Puts the project's texts into another language. The project should be a copy made for a build.</summary>
    public static void Localize(PackageProject project, int code)
    {
        string T(string text) => text.Length == 0 ? text : Get(project, code, text);
        var design = project.SetupDesign;
        (design.WindowTitle, design.NextText, design.BackText, design.CancelText, design.InstallText, design.FinishText, design.RunText) = (T(design.WindowTitle), T(design.NextText), T(design.BackText), T(design.CancelText), T(design.InstallText), T(design.FinishText), T(design.RunText));
        foreach (var page in project.SetupPages) (page.Title, page.Text) = (T(page.Title), T(page.Text));
        foreach (var q in project.SetupQuestions)
        {
            q.Label = T(q.Label);
            if (q.HasChoices) q.Choices = string.Join('\n', q.ParseChoices().Select(c => $"{T(c.Text)}|{c.Value}"));
        }
        foreach (var f in project.Features) (f.Title, f.Description) = (T(f.Title), T(f.Description));
        foreach (var c in project.LaunchConditions) c.Message = T(c.Message);
        project.Msi.DowngradeMessage = T(project.Msi.DowngradeMessage);
        if (project.SetupLanguages.FirstOrDefault(l => l.Code == code) is { LicensePath.Length: > 0 } language) project.Msi.LicensePath = language.LicensePath;
        project.Msi.Language = code;
    }

    /// <summary>A copy with only what the wizard shows, in another language.</summary>
    public static PackageProject LocalizedWizard(PackageProject project, int code)
    {
        var copy = ProjectSerializer.Clone(new() { Product = project.Product, Msi = project.Msi, SetupDesign = project.SetupDesign, SetupPages = project.SetupPages, SetupQuestions = project.SetupQuestions, Features = project.Features, SetupLanguages = project.SetupLanguages, SetupTranslations = project.SetupTranslations });
        Localize(copy, code);
        return copy;
    }
}
