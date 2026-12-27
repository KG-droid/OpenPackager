using System.Text.RegularExpressions;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Msi;

public sealed partial class MsiDocument
{
    private static readonly string[] PrerequisiteTables = ["AI_PreRequisite", "AI_ChainedPackageFile", "AI_AppSearchEx"];
    private const string Company = "Microsoft Corporation";

    [GeneratedRegex(@"^\[(ProgramFiles64Folder|ProgramFilesFolder|CommonFiles64Folder|CommonFilesFolder|WindowsFolder)\]\\?", RegexOptions.IgnoreCase)] private static partial Regex KnownFolder();
    [GeneratedRegex(@"^(visualstudio|download\.visualstudio|download|go|builds\.dotnet|aka)\.(microsoft\.com|ms)$", RegexOptions.IgnoreCase)] private static partial Regex CompanyAddress();

    /// <summary>
    /// Advanced Installer has a list of programs to install first, which its own library works through. A project gets them as
    /// prerequisites of its setup .exe, without that library.
    /// </summary>
    /// <returns>The tables that need no further mention.</returns>
    private HashSet<string> ConvertPrerequisites(PackageProject project, string folder, ICollection<string>? notes)
    {
        if (!database.HasTable("AI_PreRequisite") || database.ReadTable("AI_PreRequisite") is not { Count: > 0 } needs) return [];
        var (files, searches) = (database.ReadTable("AI_ChainedPackageFile"), database.ReadTable("AI_AppSearchEx"));
        foreach (var need in needs.OrderBy(n => n.Int("Sequence")))
        {
            var (key, name, address) = (need.Text("PrereqKey"), need.Text("DisplayName"), need.Text("SetupFileUrl"));
            var item = new PrerequisiteItem { Id = Names.UniqueId("Need_" + name, project.Prerequisites.Select(p => p.Id)), Name = name.Length > 0 ? name : key, SuccessCodes = "0,1638" };
            item.Arguments = need.TextOrNull("NoUiComLine") ?? need.TextOrNull("BasicUiComLine") ?? need.Text("ComLine");
            var open = new List<string>();
            FindInstaller();
            FindCheck();
            if (item.Arguments.Contains('[')) open.Add("replace the properties in its arguments, which the setup .exe does not know");
            project.Prerequisites.Add(item);
            notes?.Add($"'{item.Name}' is now on the Prerequisites page. The setup .exe installs it before the MSI." + (open.Count > 0 ? $" Before you build: {string.Join("; ", open)}." : ""));

            void FindInstaller()
            {
                if (address.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    (item.Source, item.Url) = (PrerequisiteSource.Download, address.StartsWith("http:", StringComparison.OrdinalIgnoreCase) ? "https:" + address[5..] : address);
                    if (Uri.TryCreate(item.Url, UriKind.Absolute, out var url) && CompanyAddress().IsMatch(url.Host)) item.Signer = Company; else open.Add("enter who signed the download");
                    return;
                }
                item.Source = PrerequisiteSource.Include;
                var file = Names.FileSystemSafe(address.Split('\\', '/')[^1]);
                if (file.Length > 0)
                {
                    var path = Path.Combine("prerequisites", file);
                    Directory.CreateDirectory(Path.Combine(folder, "prerequisites"));
                    var row = files.FirstOrDefault(f => f.Text("ChainedPackage") == key && f.Text("TargetPath").Equals(address, StringComparison.OrdinalIgnoreCase));
                    var beside = Path.Combine([Path.GetDirectoryName(BasePath)!, .. address.Split('\\', '/').Where(p => p is not (".." or ""))]);
                    if (row is not null && database.ExtractStream("SELECT `Content` FROM `AI_ChainedPackageFile` WHERE `FileId` = ?", Path.Combine(folder, path), row.Text("FileId"))) item.SourcePath = path;
                    else if (File.Exists(beside)) { File.Copy(beside, Path.Combine(folder, path), true); item.SourcePath = path; }
                }
                if (item.SourcePath.Length == 0) open.Add("choose its installer, which is not in the MSI");
                else if (files.Count(f => f.Text("ChainedPackage") == key) > 1) open.Add("check that it works, because only the first of its files was taken over");
            }

            void FindCheck()
            {
                var condition = need.Text("MissingCondition");
                // 14 looks for a folder that is named after a version.
                if (searches.FirstOrDefault(s => s.Text("PrereqSearch") == key && s.Int("Type") == 14 && s.Text("VerMin").Length > 0) is { } search && KnownFolder().Match(search.Text("SearchString")) is { Success: true } match)
                {
                    var root = match.Groups[1].Value.ToLowerInvariant() switch
                    {
                        // The setup .exe is a 32-bit program, for which %ProgramFiles% is the 32-bit folder.
                        "programfiles64folder" => "%ProgramW6432%", "programfilesfolder" => "%ProgramFiles%", "commonfiles64folder" => "%CommonProgramW6432%", "commonfilesfolder" => "%CommonProgramFiles%", _ => "%SystemRoot%"
                    };
                    (item.Check, item.Location, item.MinVersion) = (PrerequisiteCheck.VersionFolder, root + "\\" + search.Text("SearchString")[match.Length..].TrimEnd('\\'), search.Text("VerMin"));
                }
                else if (project.Searches.FirstOrDefault(s => s.Property.Length > 0 && Regex.IsMatch(condition, $@"(?<![\w.]){Regex.Escape(s.Property)}(?![\w.])") && s.Root is RegistryRoot.LocalMachine or RegistryRoot.CurrentUser) is { } registry)
                    (item.Check, item.Root, item.Location, item.ValueName) = (PrerequisiteCheck.Registry, registry.Root, registry.Key, registry.Name);
                else open.Add("say how to tell that it is installed");
            }
        }

        // What Advanced Installer had for this does nothing without its tables.
        var keys = needs.Select(n => n.Text("PrereqKey")).ToHashSet();
        foreach (var value in project.Registry.Where(r => r.Key.Contains("\\Advanced Installer\\Prereqs\\", StringComparison.OrdinalIgnoreCase)).ToList()) project.Registry.Remove(value);
        foreach (var property in project.Properties.Where(p => keys.Contains(p.Name) || p.Name is "AI_PREREQS_DIR" or "AiPrerequisitesColums").ToList()) project.Properties.Remove(property);
        foreach (var action in project.CustomActions.Where(a => a.ImportedBinary == "Prereq.dll").ToList()) project.CustomActions.Remove(action);
        var used = project.AllCollections().SelectMany(c => c.Cast<PackageItem>()).Select(i => i.FeatureId).Concat(project.Features.Select(f => f.ParentId ?? "")).ToHashSet();
        foreach (var feature in project.Features.Where(f => keys.Contains(f.Id) && !used.Contains(f.Id)).ToList()) project.Features.Remove(feature);
        return [.. PrerequisiteTables, .. database.ReadTable("Condition").All(c => keys.Contains(c.Text("Feature_"))) ? (string[])["Condition"] : []];
    }
}
