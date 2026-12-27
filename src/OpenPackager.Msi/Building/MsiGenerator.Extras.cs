using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Msi.Building;

// Fonts, browser extensions, and what stays closed during the installation.
public sealed partial class MsiGenerator
{
    // ---- Fonts -----------------------------------------------------------------------------------------------------------

    /// <summary>Without a row in this table a font only appears after a restart, if at all.</summary>
    private void WriteFonts()
    {
        var any = false;
        foreach (var f in Fonts.Of(project))
        {
            Rows.Set("Font", f.Id, f.SourcePath.Length > 0 ? Fonts.TitleFor(f.SourcePath) : null);
            any = true;
        }
        if (!any) return;
        EnsureStandardAction("RegisterFonts");
        EnsureStandardAction("UnregisterFonts");
    }

    // ---- Browser extensions ------------------------------------------------------------------------------------------------

    private void WriteBrowserExtensions()
    {
        foreach (var e in project.BrowserExtensions)
        {
            string[] keys = [.. new[] { (e.InChrome, BrowserExtensions.ChromePolicy), (e.InEdge, BrowserExtensions.EdgePolicy) }.Where(k => k.Item1).Select(k => k.Item2)];
            if (e.Source == ExtensionSource.File) { WriteExtensionFile(e, keys); continue; }
            var component = Names.MsiIdentifier("c_ext_" + e.Id);
            string? first = null;
            foreach (var key in keys)
            {
                var id = Names.MsiIdentifier($"ext_{(key == BrowserExtensions.ChromePolicy ? "chrome" : "edge")}_{e.Id}");
                Rows.Set("Registry", id, 2, key, e.ExtensionId, MsiText.Escape(BrowserExtensions.Policy(BrowserExtensions.StoreUpdates(e.Source), e.CanBeTurnedOff, null)), component);
                first ??= id;
            }
            Rows.Set("Component", component, Names.StableGuid(scope, "extension:" + e.ExtensionId), RegistryDirectory(), BitnessFlag | 4 | (e.RemoveOnUninstall ? 0 : 0x10), null, first);
            Rows.Set("FeatureComponents", e.FeatureId.Length > 0 ? e.FeatureId : DefaultFeature, component);
            EnsureStandardAction("WriteRegistryValues");
            EnsureStandardAction("RemoveRegistryValues");
        }
    }

    /// <summary>
    /// A browser does not install a file directly. It wants the address of a list of updates that names the file, both with a full path,
    /// which is only known on the computer itself. The file stays there, because the browser looks at it again and again.
    /// </summary>
    private void WriteExtensionFile(BrowserExtensionItem e, string[] keys)
    {
        const string list = "updates.xml";
        var extension = BrowserExtensions.Read(e.SourcePath);
        var id = Names.MsiIdentifier("ext_" + e.Id);
        var (file, component) = AddSupportFile(e, id, "Browser extensions\\" + extension.Id, e.SourcePath, e.RemoveOnUninstall ? 0 : 0x10);
        var directory = (string)Rows.Find("Component", component)![2]!;
        Rows.Set("RemoveFile", Names.MsiIdentifier("rm_" + id), component, list, directory, 2);
        EnsureStandardAction("RemoveFiles");

        // Quotes would end the command, so ~ stands for them.
        string[] arguments = [$"[#{file}]", extension.Id, string.Join('|', keys), MsiText.Escape(BrowserExtensions.Policy("UPDATES", e.CanBeTurnedOff, extension.Version).Replace('"', '~')),
            $"<gupdate xmlns=~http://www.google.com/update2/response~ protocol=~2.0~><app appid=~{extension.Id}~><updatecheck codebase=~FILE~ version=~{extension.Version}~ /></app></gupdate>"];
        var add = PowerShell("$ErrorActionPreference='Stop'; $q=[string][char]34; $l=Join-Path (Split-Path <0>) '" + list + "'; [IO.File]::WriteAllText($l, <4>.Replace('~',$q).Replace('FILE',([Uri]<0>).AbsoluteUri)); "
            + "$v=<3>.Replace('~',$q).Replace('UPDATES',([Uri]$l).AbsoluteUri); foreach ($k in <2>.Split('|')) { [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\' + $k, <1>, $v) }", arguments);
        var delete = PowerShell("Remove-Item (Join-Path (Split-Path <0>) '" + list + "') -ErrorAction Ignore; foreach ($k in <2>.Split('|')) { Remove-ItemProperty ('HKLM:\\' + $k) <1> -ErrorAction Ignore; "
            + "while ($k -match 'Policies\\\\.') { $i=Get-Item ('HKLM:\\' + $k) -ErrorAction Ignore; if ($i) { if ($i.ValueCount + $i.SubKeyCount) { break }; $i.Close(); Remove-Item ('HKLM:\\' + $k) }; $k=Split-Path $k } }", arguments);
        AddInstallCommand(id + "_undo", delete, $"${component}=3 AND NOT Installed", ignoreExitCode: true, extraType: 0x100);
        AddInstallCommand(id + "_add", add, $"${component}=3");
        if (e.RemoveOnUninstall) AddRemoveCommand(id + "_rm", delete, $"${component}=2", add);
    }

    // ---- COM libraries -----------------------------------------------------------------------------------------------------

    /// <summary>Keys without values that COM libraries make. See RemoveEmptyKeys.</summary>
    private readonly List<RegistryItem> comKeys = [];

    private void WriteComLibraries()
    {
        foreach (var c in project.ComLibraries)
        {
            if (Keep(c)) continue;
            var component = FileComponent(c.FileId, "A COM library");
            var file = files[c.FileId];
            if (c is { IsImported: true, Imported: null }) { WriteSelfRegistration(c); continue; }
            var content = file.SourcePath.Length > 0 ? ComLibraries.Inspect(file.SourcePath) : new(ComFileKind.Library, null);
            if (content.Kind == ComFileKind.Program)
            {
                var id = Names.MsiIdentifier("com_" + c.FileId);
                AddInstallCommand(id + "_undo", $"\"[#{c.FileId}]\" /unregserver", $"${component}=3 AND NOT Installed", ignoreExitCode: true, extraType: 0x100);
                AddInstallCommand(id + "_add", $"\"[#{c.FileId}]\" /regserver", $"${component}=3");
                AddRemoveCommand(id + "_rm", $"\"[#{c.FileId}]\" /unregserver", $"${component}=2", $"\"[#{c.FileId}]\" /regserver");
                continue;
            }
            if (c.Method == ComRegistration.SelfRegister) { WriteSelfRegistration(c); continue; }

            var architecture = content.Architecture ?? project.Product.Architecture;
            if (ComLibraries.FindProblem(c, file.Name, file.SourcePath, project.Product.Architecture) is { } problem) throw new BuildException(problem);
            var read = ComReader.Read(file.SourcePath, project.Product.Architecture);
            foreach (var note in read.Notes) Diagnostics.Add(new(Severity.Warning, $"{file.Name}: {note}", "com", c.Id, PackageFormats.Msi));
            foreach (var r in ComRows.Place(read, file.SourcePath, c.FileId, file.DirectoryId, project.Msi.Scope switch { InstallScope.PerUser => RegistryRoot.CurrentUser, InstallScope.Choice => RegistryRoot.MachineOrUser, _ => RegistryRoot.LocalMachine }, BitnessFlag != 0 && architecture == PackageArchitecture.X86))
            {
                Rows.Set("Registry", Names.MsiIdentifier($"com_{Names.Hash($"{c.FileId}|{r.Root}|{r.Key.ToLowerInvariant()}|{r.Name.ToLowerInvariant()}|{r.KeyAction}")}"), RootNumber(r.Root), r.Key, r.KeyAction ?? (r.Name.Length > 0 ? r.Name : null), r.KeyAction is null ? MsiEncoding.EncodeRegistry(r) : null, component);
                if (r.KeyAction == "+") comKeys.Add(r);
            }
            EnsureStandardAction("WriteRegistryValues");
            EnsureStandardAction("RemoveRegistryValues");
        }

        void WriteSelfRegistration(ComLibraryItem c)
        {
            Rows.Set("SelfReg", c.FileId, c.Cost);
            EnsureStandardAction("SelfRegModules");
            EnsureStandardAction("SelfUnregModules");
        }
    }

    // ---- Folder junctions and symbolic links. See Native/Links.c. ------------------------------------------------------------------

    internal const string LinksName = "OpenPackagerLinks", LinkTable = "OpenPackagerLink";
    private static readonly Lazy<string> linksLibrary = new(() => WarningFiles.Extract("Links.dll"));
    internal const int LinkKindMask = 3, LinkCreatesTarget = 0x10, LinkKeepsExisting = 0x20, LinkStays = 0x40;

    private void WriteLinks()
    {
        if (project.Links.Count == 0) return;
        // A link can be inside a folder that another link leads to, so the ones near the top come first.
        foreach (var (number, l) in project.Links.OrderBy(l => Links.Place(project, l).Count(c => c == '\\')).ThenBy(l => l.Id, StringComparer.Ordinal).Index())
        {
            if (!l.IsImported && Links.FindProblem(project, l) is { } problem) throw new BuildException(problem.Text);
            // The component stands for the folder. Windows Installer then remembers where that was when the link has to go.
            var component = Component(l, "c_link_", l.DirectoryId, null, 0, "link:" + Links.Place(project, l));
            if (WellKnownFolders.Find(l.DirectoryId) is null) Rows.Set("CreateFolder", l.DirectoryId, component);
            var attributes = (int)l.Kind | (l.CreateTarget && l.Kind != LinkKind.FileLink ? LinkCreatesTarget : 0) | (l.KeepExisting ? LinkKeepsExisting : 0) | (l.RemoveOnUninstall ? 0 : LinkStays);
            Rows.Set(LinkTable, l.Id, component, l.DirectoryId, l.Name.Trim(), l.Target.Trim(), attributes, number + 1);
        }
        foreach (var action in (string[])["RemoveFiles", "RemoveFolders", "CreateFolders", "InstallFiles"]) EnsureStandardAction(action);
        Rows.Set("Binary", LinksName, new StreamFile(linksLibrary.Value));
        // Files of the package can go through a link, so it is there before them, and goes after them.
        Rows.Set("CustomAction", LinksName + "Create", 1, LinksName, "CreateLinks");
        Rows.Set("CustomAction", LinksName + "Remove", 1, LinksName, "RemoveLinks");
        Rows.Set("CustomAction", LinksName + "Undo", 1 | 0x40 | 0x100 | 0x400 | 0x800, LinksName, "Run");
        Rows.Set("CustomAction", LinksName + "Run", 1 | 0x400 | 0x800, LinksName, "Run");
        if (!execute.Add(LinksName + "Create", null, "InstallFiles", before: true) || !execute.Add(LinksName + "Remove", null, "RemoveFiles")) throw new BuildException("This package has no place for links, because it lacks the actions that install and remove files.");
    }

    // ---- Programs and services that are out of the way during the installation. See Native/Closing.c. ----------------------------

    internal const string ClosingName = "OpenPackagerClosing";
    private static readonly Lazy<string> closingTool = new(() => WarningFiles.Extract("Closing.exe"));

    private void WriteClosing()
    {
        if (project.Closing.Count == 0) return;
        // For opening the package again.
        Rows.Set("Property", ClosingName, ProjectSerializer.SerializeClosing(project.Closing));
        Rows.Set("Binary", ClosingName, new StreamFile(closingTool.Value));

        const string always = "NOT UPGRADINGPRODUCTCODE", removing = "REMOVE=\"ALL\" AND NOT UPGRADINGPRODUCTCODE";
        const string initialize = "InstallInitialize", old = "RemoveExistingProducts";
        var order = execute.Actions.ToList();
        var (start, removal) = (order.IndexOf(initialize), order.IndexOf(old));
        if (start < 0) throw new BuildException("Programs cannot be closed by this package, because it has no InstallInitialize action.");
        // The old version goes while everything is closed. Windows Installer allows that only when what was planned until then has been carried out.
        var (anchor, before) = (initialize, false);
        if (removal > start)
        {
            (anchor, before) = (old, true);
            if (order.FindIndex(start, removal - start, a => a is "InstallExecute" or "InstallExecuteAgain") is var run and >= 0) anchor = order[run];
            else if (!order.Contains("InstallExecuteAgain")) execute.Add(anchor = order.Contains("InstallExecute") ? "InstallExecuteAgain" : "InstallExecute", null, old, before: true);
            else (anchor, before) = (initialize, false);
        }
        else if (removal >= 0) Diagnostics.Add(new(Severity.Warning, "This package removes the old version before it closes any programs, because it does so outside of its own installation.", "closing", null, PackageFormats.Msi));

        Add("_undo", "open", always, 0x100, anchor, before);
        Add("_close", Close(_ => true), "NOT REMOVE=\"ALL\"", 0, anchor, before);
        if (project.Closing.Any(c => c.WhenUninstalling)) Add("_closeRemove", Close(c => c.WhenUninstalling), removing, 0, anchor, before);
        Add("_open", "open", always, 0, "InstallFinalize", true);

        string Close(Func<ClosingItem, bool> which) => $"close \"[ProductName]\" \"{List(ClosingKind.Program, which)}\" \"{List(ClosingKind.Service, which)}\"";
        string List(ClosingKind kind, Func<ClosingItem, bool> which) => string.Join('|', project.Closing.Where(c => c.Kind == kind && which(c)).Select(c => (c.KeepClosed ? "+" : "-") + MsiText.Escape(kind == ClosingKind.Program ? ProgramName(c.Name) : c.Name.Trim())));
        void Add(string name, string arguments, string condition, int extraType, string at, bool first)
        {
            // Something that stays open is no reason to stop, because Windows can replace files after a restart.
            Rows.Set("CustomAction", ClosingName + name, 2 | 0x40 | 0x400 | 0x800 | extraType, ClosingName, arguments);
            forEveryone.Add(ClosingName + name);
            if (!execute.Add(ClosingName + name, condition, at, first)) throw new BuildException($"Programs cannot be closed by this package, because it has no {at} action.");
        }
    }

    internal static string ProgramName(string name) => name.Trim() is var trimmed && trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? trimmed : trimmed + ".exe";
}
