using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;
using Xunit;

namespace OpenPackager.Tests;

/// <summary>
/// Opens, edits and imports MSI files made by other tools. Set OPENPACKAGER_SAMPLE_MSIS to a folder with some; they are not
/// part of the repository because they belong to other people.
/// </summary>
public sealed class RealPackageTests
{
    public static readonly string? Folder = Environment.GetEnvironmentVariable("OPENPACKAGER_SAMPLE_MSIS");

    [Fact]
    public async Task Packages_from_other_tools_survive_editing_and_importing()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(Folder), "Set OPENPACKAGER_SAMPLE_MSIS to a folder with MSI files.");
        var problems = new List<string>();
        var report = new List<string>();
        foreach (var path in Directory.EnumerateFiles(Folder!, "*.msi").Order())
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var work = Directory.CreateTempSubdirectory("openpackager-test-").FullName;
            var step = "open";
            var notes = new List<string>();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var before = MsiTests.Dump(path);
                using var document = MsiDocument.Open(path);
                var m = document.Model;
                var opened = watch.ElapsedMilliseconds;

                step = "edit";
                m.Product.Manufacturer += " Edited";
                var edited = Path.Combine(work, "edited.msi");
                document.Save(edited, CabCompression.MsZip, cancellationToken: TestContext.Current.CancellationToken);
                var changed = MsiTests.Dump(edited).Except(before).Concat(before.Except(MsiTests.Dump(edited))).Where(r => !r.StartsWith("Property\tManufacturer", StringComparison.Ordinal)).ToList();
                if (changed.Count > 0) problems.Add($"{name}: saving changed {changed.Count} other rows, such as {changed[0]}");

                step = "import";
                var related = RelatedContent.Find(document.Database, m);
                var project = document.ConvertToProject(work, TestContext.Current.CancellationToken, notes);
                // Files listed twice for one folder are merged.
                var files = m.Files.DistinctBy(f => (f.DirectoryId, f.Name.ToLowerInvariant())).Count();
                project.Msi.Compression = CabCompression.MsZip;
                step = "validate";
                foreach (var d in ProjectValidator.Validate(project, new PathResolver(work), PackageFormats.Msi).Where(d => d.Severity == Severity.Error).Take(3)) problems.Add($"{name}: {d.Section}: {d.Message}");
                step = "build";
                var result = await new MsiBuilder().BuildAsync(project, new PathResolver(work), new BuildOptions { OutputPath = Path.Combine(work, "rebuilt.msi"), Sign = false }, null, TestContext.Current.CancellationToken);
                step = "check";
                using var again = MsiDocument.Open(result.Path);
                if (again.Model.Files.Count != files || again.Model.Services.Count != m.Services.Count || again.Model.Shortcuts.Count != m.Shortcuts.Count)
                    problems.Add($"{name}: the rebuilt package has {again.Model.Files.Count}/{files} files, {again.Model.Services.Count}/{m.Services.Count} services, {again.Model.Shortcuts.Count}/{m.Shortcuts.Count} shortcuts");
                foreach (var d in MsiChecker.Check(again.Database).Where(d => d.Severity == Severity.Error).Take(3)) problems.Add($"{name}: rebuilt: {d.Message}");
                report.Add($"{name}: opened in {opened} ms, {m.Files.Count} files, {m.CustomActions.Count} actions. {string.Join(" ", notes)} Related: {string.Join("; ", related.Select(r => $"[{r.Section}] {r.Text}"))}");
            }
            catch (Exception ex) { problems.Add($"{name}: {step}: {ex.GetType().Name}: {ex.Message.ReplaceLineEndings(" ")}" + (ex is BuildException { Diagnostics: { Count: > 0 } list } ? " " + string.Join(" / ", list.Where(d => d.Severity == Severity.Error).Take(3).Select(d => d.Message)) : "") + " @ " + ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("OpenPackager"))?.Trim()); }
            finally { try { Directory.Delete(work, true); } catch (IOException) { } }
        }
        if (Environment.GetEnvironmentVariable("OPENPACKAGER_TEST_OUTPUT") is { Length: > 0 } output) File.WriteAllLines(output, [.. report, "", .. problems], System.Text.Encoding.UTF8);
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }
}
