using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi.Building;

namespace OpenPackager.Tests;

public class CoreTests
{
    [Fact]
    public void Project_round_trips_through_json()
    {
        using var sample = new Sample(true);
        var json = ProjectSerializer.Serialize(sample.Project);
        Assert.Equal(json, ProjectSerializer.Serialize(ProjectSerializer.Deserialize(json)));
        Assert.Equal(Enumerable.Count(sample.Project.Registry), ProjectSerializer.Deserialize(json).Registry.Count);
    }

    [Fact]
    public void Signing_password_is_never_saved()
    {
        var project = PackageProject.CreateNew();
        project.Signing.PfxPassword = "top-secret-value";
        Assert.DoesNotContain("top-secret-value", ProjectSerializer.Serialize(project));
        Assert.Equal("top-secret-value", ProjectSerializer.Clone(project).Signing.PfxPassword);
    }

    [Fact]
    public void Sample_project_has_no_validation_errors()
    {
        using var sample = new Sample(true);
        Assert.Empty(ProjectValidator.Validate(sample.Project, sample.Paths).Where(d => d.Severity == Severity.Error).Select(d => d.Message));
    }

    [Fact]
    public void Validation_reports_missing_files_and_dangerous_path_changes()
    {
        using var sample = new Sample();
        sample.Project.Files[0].SourcePath = "gone.exe";
        sample.Project.Environment.Add(new() { Id = "e", Name = "PATH", Value = "x" });
        var messages = ProjectValidator.Validate(sample.Project, sample.Paths).Where(d => d.Severity == Severity.Error).Select(d => d.Message).ToList();
        Assert.Contains(messages, m => m.Contains("gone.exe"));
        Assert.Contains(messages, m => m.Contains("erase the existing value"));
    }

    [Fact]
    public void Folder_sources_collect_files_and_respect_exclusions()
    {
        using var sample = new Sample(true);
        var resolved = ProjectResolver.Resolve(sample.Project, sample.Paths);
        Assert.Equal(32, resolved.Files.Count);
        Assert.DoesNotContain(resolved.Files, f => f.Name.EndsWith(".pdb"));
        Assert.Equal(resolved.Files.Select(f => f.Id), ProjectResolver.Resolve(sample.Project, sample.Paths).Files.Select(f => f.Id));
        Assert.Equal(2, sample.Project.Files.Count);
    }

    [Fact]
    public void Stable_guid_depends_only_on_its_input()
    {
        Assert.Equal(Names.StableGuid("{A}", "c:\\x"), Names.StableGuid("{a}", "C:\\X"));
        Assert.NotEqual(Names.StableGuid("{A}", "x"), Names.StableGuid("{A}", "y"));
    }

    [Theory]
    [InlineData("readme.txt", "readme.txt")]
    [InlineData("a long name.html", "ALONGN~1.HTM|a long name.html")]
    [InlineData("überraschung.txt", "BERRAS~1.TXT|überraschung.txt")]
    public void Short_names_follow_the_8_3_rules(string name, string expected) => Assert.Equal(expected, new ShortNames().Format("d", name));

    [Fact]
    public void Short_names_are_unique_within_a_folder()
    {
        var names = new ShortNames();
        Assert.Equal("LONGFI~1.TXT|long file one.txt", names.Format("d", "long file one.txt"));
        Assert.Equal("LONGFI~2.TXT|long file two.txt", names.Format("d", "long file two.txt"));
    }

    [Fact]
    public void Sequence_keeps_order_and_only_renumbers_when_full()
    {
        var sequence = new SequenceBuilder();
        sequence.AddFixed("A", null, 100); sequence.AddFixed("B", null, 102); sequence.AddFixed("C", null, 500);
        sequence.Add("X", null, "A"); sequence.Add("Y", null, "A"); sequence.Add("Z", null, "C", before: true);
        var rows = sequence.Build().ToList();
        Assert.Equal(["A", "X", "Y", "B", "Z", "C"], rows.Select(r => r.Action));
        Assert.Equal(rows.Select(r => r.Number).Order(), rows.Select(r => r.Number));
        Assert.Equal(rows.Count, rows.Select(r => r.Number).Distinct().Count());
        Assert.Equal(500, rows[^1].Number);
    }

    [Fact]
    public void Reg_file_import_reads_every_supported_type()
    {
        const string text = """
            Windows Registry Editor Version 5.00

            [HKEY_LOCAL_MACHINE\SOFTWARE\Contoso]
            @="default"
            "Path"="C:\\Program Files\\Contoso"
            "Quote"="say \"hi\" [now]"
            "Number"=dword:0000001f
            "Expand"=hex(2):25,00,54,00,\
              45,00,4d,00,50,00,25,00,00,00
            "Multi"=hex(7):61,00,00,00,62,00,00,00,00,00
            "Big"=hex(b):01,00,00,00,00,00,00,00
            [-HKEY_CURRENT_USER\Software\Old]
            """;
        var items = RegFile.Parse(text, out var skipped);
        Assert.Equal(6, items.Count);
        Assert.Equal(@"C:\Program Files\Contoso", items[1].Value);
        Assert.Equal("say \"hi\" [\\[]now[\\]]", items[2].Value);
        Assert.Equal("31", items[3].Value);
        Assert.Equal("%TEMP%", items[4].Value);
        Assert.Equal("a\nb", items[5].Value);
        Assert.Equal(2, skipped.Count);
    }

    [Fact]
    public void Known_folders_map_to_msix_paths()
    {
        using var sample = new Sample(true);
        Assert.Equal("docs", sample.Project.GetMsixPath(sample.Project.Files[1].DirectoryId));
        Assert.Equal(@"VFS\Common AppData\Contoso", sample.Project.GetMsixPath(sample.Project.GetOrAddDirectory("CommonAppDataFolder\\Contoso").Id));
        Assert.Null(sample.Project.GetMsixPath(sample.Project.Shortcuts[0].DirectoryId));
    }

    [Theory]
    [InlineData("", "Always.")]
    [InlineData("NOT Installed", "When the product is being installed or upgraded.")]
    [InlineData("not Installed and not OLDPRODUCTFOUND", "When the product is installed for the first time.")]
    [InlineData("REMOVE=\"ALL\" AND NOT UPGRADINGPRODUCTCODE", "When someone uninstalls the product.")]
    [InlineData("Installed OR Privileged", "Always when repairing or removing, otherwise when setup has administrator rights.")]
    [InlineData("SERVER = \"a b\" OR SERVER << \"x\"", "When SERVER is \"a b\", or SERVER starts with \"x\".")]
    [InlineData("&Main=3 AND NOT !Main=3", "When the feature Main is being installed, and the feature Main is not on the computer already.")]
    [InlineData("A AND (B OR C ~= \"x\")", "When (A has a value and (B has a value or C is \"x\", in capitals or not)).")]
    public void Conditions_are_explained(string text, string words)
    {
        var project = new PackageProject();
        project.Features.Clear();
        Assert.Equal(words, new ConditionRules(project).Describe(text));
    }

    [Theory]
    [InlineData("NOT Installed AND SERVER")]
    [InlineData("Installed OR VersionNT >= 603 OR PhysicalMemory >= 4000")]
    [InlineData("Installed OR (Privileged AND VersionNT64)")]
    [InlineData("NOT (REMOVE = \"ALL\" AND NOT UPGRADINGPRODUCTCODE) OR NOT SIZE < 4")]
    [InlineData("REINSTALL AND REMOVE = \"ALL\" AND NOT UPGRADINGPRODUCTCODE AND NOT A >< \"q\"")]
    public void Conditions_become_checks_and_back(string text)
    {
        var rules = new ConditionRules(new());
        var plan = rules.Read(text);
        Assert.NotNull(plan);
        Assert.Equal(text, rules.Write(plan));
    }

    [Theory]
    [InlineData("A AND")] [InlineData("(A OR B")] [InlineData("A = \"x")] [InlineData("[A] = 1")] [InlineData("A B")] [InlineData("A = 1.2")] [InlineData("AND A")] [InlineData("A == 1")] [InlineData("A)")] [InlineData("NOT")] [InlineData("A = 'x'")]
    public void Broken_conditions_are_reported(string text) => Assert.NotNull(MsiCondition.Check(text));

    [Fact]
    public void Conditions_are_tried_in_every_situation()
    {
        var rules = new ConditionRules(new());
        string Run(string text) => string.Concat(rules.Try(text).Select(o => o.IsTrue ? '1' : '0'));
        Assert.Equal("11000", Run("NOT Installed"));
        Assert.Equal("10000", Run("NOT Installed AND NOT OLDPRODUCTFOUND"));
        Assert.Equal("00010", Run("REMOVE=\"ALL\" AND NOT UPGRADINGPRODUCTCODE"));
        Assert.Equal("11111", Run(""));
    }
}
