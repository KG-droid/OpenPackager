using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;

namespace OpenPackager.Tests;

/// <summary>Every build reads the company settings, so nothing else may run while a test puts them somewhere else.</summary>
[CollectionDefinition(nameof(CompanyLookTests), DisableParallelization = true)]
[Collection(nameof(CompanyLookTests))]
public class CompanyLookTests
{
    [Fact]
    public async Task The_administrator_decides_the_look()
    {
        using var sample = new Sample();
        var (folder, shared) = (CompanySettings.Folder, CompanySettings.SharedPath);
        (CompanySettings.Folder, CompanySettings.SharedPath) = (Path.Combine(sample.Folder, "me"), Path.Combine(sample.Folder, "app", "company.json"));
        try
        {
            new CompanySettings { Accent = "#007A5A" }.WithLogo(sample.Write("company.PNG", "company picture")).Save(CompanySettings.SharedPath);
            sample.Project.Warning = new() { Enabled = true, Accent = "wrong", LogoPath = "gone.png" };
            Assert.DoesNotContain(ProjectValidator.Validate(sample.Project, sample.Paths), d => d.Section == "warning");
            using (var document = MsiDocument.Open(await UserWarningTests.Build(sample)))
            {
                Assert.Equal(("#007A5A", true), (document.Model.Warning.Accent, document.Model.Warning.LogoInPackage));
                var logo = Path.Combine(sample.Folder, "out.png");
                document.Database.ExtractStream("SELECT `Data` FROM `Binary` WHERE `Name` = ?", logo, "OpenPackagerWarningLogo");
                Assert.Equal("company picture", File.ReadAllText(logo));
            }
            Assert.Equal(("wrong", "gone.png"), (sample.Project.Warning.Accent, sample.Project.Warning.LogoPath));

            // Only what the file has is fixed.
            File.WriteAllText(CompanySettings.SharedPath, """{ "accent": "#112233", "Logo": null }""");
            Assert.True(CompanySettings.Shared is { HasAccent: true, HasLogo: false });
            // A damaged file must not quietly give everyone their own way.
            foreach (var damaged in (string[])["{", """{ "Accent": "greenish" }""", """{ "Logo": "AAAA", "LogoType": "..\\x.exe" }"""])
            {
                File.WriteAllText(CompanySettings.SharedPath, damaged);
                Assert.Contains(ProjectValidator.Validate(sample.Project, sample.Paths), d => d is { Section: "warning", Severity: Severity.Error } && d.Message.Contains("company.json"));
            }
        }
        finally { (CompanySettings.Folder, CompanySettings.SharedPath) = (folder, shared); }
    }
}
