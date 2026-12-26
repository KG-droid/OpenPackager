using System.Text.RegularExpressions;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;
using Xunit;

namespace OpenPackager.Tests;

public sealed class LanguageTests
{
    [Fact]
    public void Included_translations_are_complete()
    {
        static string Marks(string text) => string.Join(' ', Regex.Matches(text, @"\[\w+\]|\{\d\}|\|\|").Select(m => m.Value).Distinct().Order());
        Assert.True(SetupTexts.BuiltIn.Count >= 11);
        foreach (var code in SetupTexts.BuiltIn)
            foreach (var text in SetupTexts.Standard)
            {
                var translated = SetupTexts.FindBuiltIn(code, text)!;
                Assert.Equal((Marks(text), text.Contains('&')), (Marks(translated), translated.Contains('&')));
            }
        // Everything a new project and the setup program say is in the list.
        var project = PackageProject.CreateNew("Contoso", "Contoso");
        project.Msi.Ui = InstallerUi.Wizard;
        Assert.Empty(SetupTexts.Missing(project, 1031));
        Assert.Empty(SetupBuilder.Texts.Except(SetupTexts.Standard));
        Assert.Equal((1031, 1036, null, 2052), (SetupTexts.BuiltInFor(3079), SetupTexts.BuiltInFor(3084), SetupTexts.BuiltInFor(1028), SetupTexts.BuiltInFor(4100)));
    }

    [Fact]
    public async Task One_msi_holds_every_language()
    {
        using var sample = new Sample();
        var p = sample.Project;
        p.Msi.Ui = InstallerUi.Wizard;
        p.SetupPages.Insert(1, new() { Id = "Ask", Title = "Your server", Text = "Where is it?" });
        p.SetupQuestions.Add(new() { Id = "q", PageId = "Ask", Kind = SetupQuestionKind.RadioButtons, Label = "Edition", Property = "EDITION", Choices = "Standard|std\nBig one" });
        p.SetupLanguages.Add(new() { Id = "de", Code = 1031 });
        p.SetupLanguages.Add(new() { Id = "fi", Code = 1035 });
        p.SetupTranslations.Add(new() { Id = "t1", Language = 1031, Source = "Your server", Text = "Ihr Server" });
        p.SetupTranslations.Add(new() { Id = "t2", Language = 1031, Source = "Big one", Text = "Große" });
        p.SetupTranslations.Add(new() { Id = "t3", Language = 1035, Source = "Next", Text = "Seuraava" });
        Assert.Equal(["Where is it?", "Edition", "Standard"], SetupTexts.Missing(p, 1031).Except(p.Features.SelectMany(f => new[] { f.Title, f.Description })).Except(p.LaunchConditions.Select(c => c.Message)));
        Assert.Contains(ProjectValidator.Validate(p, sample.Paths, PackageFormats.Msi), d => d.Severity == Severity.Warning && d.Message.Contains("German"));

        Assert.SkipWhen(Sample.IsWine, "Wine does not implement MsiDatabaseGenerateTransform.");
        var path = (await new MsiBuilder().BuildAsync(p, sample.Paths, new BuildOptions { Validate = false }, cancellationToken: TestContext.Current.CancellationToken)).Path;
        using var msi = MsiDatabase.Open(path);
        Assert.Equal("x64;1033,1031,1035", msi.GetSummary(SummaryProperty.Template));
        Assert.Equal(["1031", "1035"], msi.Query("SELECT `Name` FROM `_Storages`").Select(r => (string)r[0]!).Order());
        string Text(string dialog, string control) => msi.Query("SELECT `Text` FROM `Control` WHERE `Dialog_` = ? AND `Control` = ?", dialog, control).Single()[0] as string ?? "";
        Assert.Equal("Next", Text("WelcomeDlg", "Next"));
        msi.ApplyTransform(":1031");
        Assert.Equal(("Weiter", "{\\Heading}Ihr Server", "Nach &oben"), (Text("WelcomeDlg", "Next"), Text("Page2Dlg", "Heading"), Text("BrowseDlg", "Up")));
        Assert.Equal(["Standard/std", "Große/Big one"], msi.ReadTable("RadioButton").OrderBy(r => r.Int("Order")).Select(r => $"{r.Text("Text")}/{r.Text("Value")}"));
        Assert.Equal("1031", msi.ReadTable("Property").Single(r => r.Text("Property") == "ProductLanguage").Text("Value"));
    }

    [Fact]
    public void The_main_language_is_translated_too()
    {
        var project = PackageProject.CreateNew("Contoso", "Contoso");
        SetupTexts.Localize(project, 1036);
        Assert.Equal(("Suivant", "Installer dans :"), (project.SetupDesign.NextText, SetupLayout.Build(project, project.SetupPages.Single(p => p.Kind == SetupPageKind.Folder)).Elements.Single(e => e.Name == "FolderLabel").Text));
    }
}
