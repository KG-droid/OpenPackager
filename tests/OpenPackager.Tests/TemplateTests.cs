using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using Xunit;

namespace OpenPackager.Tests;

public sealed class TemplateTests
{
    [Fact]
    public void Built_in_templates_make_projects_that_can_be_built()
    {
        using var sample = new Sample();
        sample.Write("bin/tool.exe", "x");
        sample.Write("bin/device.inf", "x");
        var folder = Path.Combine(sample.Folder, "bin");
        foreach (var template in ProjectTemplates.BuiltIn)
        {
            var project = ProjectTemplates.Create(template, new("My Tool", "Contoso", "2.0.0") { Folder = folder, MainFile = template.IsDriver ? "device.inf" : "tool.exe" });
            Assert.DoesNotContain(ProjectValidator.Validate(project, sample.Paths), d => d.Severity == Severity.Error);
            Assert.Equal((template.Id == ProjectTemplates.Service ? 1 : 0, template.IsDriver ? 1 : 0, template.Id == ProjectTemplates.Desktop ? 1 : 0, template.Id == ProjectTemplates.Tool ? 1 : 0), (project.Services.Count, project.Drivers.Count, project.Shortcuts.Count, project.Environment.Count));
        }
    }

    [Fact]
    public void Own_template_gets_a_new_name_identity_and_program()
    {
        using var sample = new Sample();
        ProjectTemplates.Folder = Path.Combine(sample.Folder, "templates");
        sample.Write("one/one.exe", "x");
        sample.Write("two/two.exe", "x");
        var first = ProjectTemplates.Create(ProjectTemplates.BuiltIn[1], new("First", "Contoso") { Folder = "one", MainFile = "one.exe" });
        first.Msi.ProductCode = PackageProject.NewGuid();
        first.Properties.Add(new() { Id = "KEEP", Name = "KEEP", Value = "First" });
        first.Msi.Ui = InstallerUi.Wizard;
        ProjectTemplates.Save(first, sample.Folder, "My: house style");
        Assert.Equal("one", first.FolderSources[0].SourceFolder);

        var template = Assert.Single(ProjectTemplates.GetAll(), t => t.IsOwn);
        var second = ProjectTemplates.Create(template, new("Second", "Fabrikam", "3.1.0") { Folder = Path.Combine(sample.Folder, "two"), MainFile = "two.exe" });
        Assert.Equal(("Second", "Fabrikam", "3.1.0", "", InstallerUi.Wizard, "First"), (second.Product.Name, second.Product.Manufacturer, second.Product.Version, second.Msi.ProductCode, second.Msi.Ui, second.Properties[0].Value));
        Assert.NotEqual(first.Msi.UpgradeCode, second.Msi.UpgradeCode);
        Assert.Equal("Second", second.Services[0].DisplayName);
        Assert.DoesNotContain(second.Directories, d => d.Name is "First" or "Contoso");
        var resolved = ProjectResolver.Resolve(second, sample.Paths);
        Assert.Equal("two.exe", resolved.Files.Single(f => f.Id == second.Services[0].FileId).Name);
        // Without a program folder, it keeps the files it had.
        Assert.Equal(Path.Combine(sample.Folder, "one"), ProjectTemplates.Create(template, new("Third", "Contoso")).FolderSources[0].SourceFolder);
    }
}
