using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;

namespace OpenPackager.Tests;

/// <summary>Things that packages do in another way than ours, and that are still items on the same pages.</summary>
public class ImportedWaysTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<string> Build(Sample sample, params string[] statements)
    {
        var path = Path.Combine(sample.Folder, "package.msi");
        await new MsiBuilder().BuildAsync(sample.Project, new PathResolver(sample.Folder), new BuildOptions { OutputPath = path }, cancellationToken: Token);
        using var db = MsiDatabase.Open(path, MsiOpenMode.Transact);
        foreach (var table in (string[])["Extension", "ProgId", "Verb", "MIME", "Class", "AppId", "TypeLib", "Icon"]) if (!db.HasTable(table)) db.CreateTable(table, MsiSchema.Tables[table]);
        foreach (var statement in statements) db.Execute(statement);
        db.Commit();
        return path;
    }

    private static Dictionary<string, string> Dump(string path)
    {
        using var db = MsiDatabase.Open(path);
        return db.GetTables().Where(t => t[0] != '_').ToDictionary(t => t, t => string.Join("\n", db.ReadTable(t).Select(r => string.Join("|", r.Values)).Order(StringComparer.Ordinal)));
    }

    private static string Save(MsiDocument document, Sample sample, string name)
    {
        var path = Path.Combine(sample.Folder, name);
        document.Save(path, cancellationToken: Token);
        return path;
    }

    private static string Component(Sample sample) { using var db = MsiDatabase.Open(Path.Combine(sample.Folder, "package.msi")); return db.ReadTable("File").Single(r => r.Text("File") == "NotesExe").Text("Component_"); }

    private static async Task<string> WithTypes(Sample sample)
    {
        sample.Project.FileAssociations.Clear();
        await Build(sample);
        var (component, feature) = (Component(sample), sample.Project.Features[0].Id);
        return await Build(sample,
            $"INSERT INTO `Extension` (`Extension`, `Component_`, `ProgId_`, `MIME_`, `Feature_`) VALUES ('scp', '{component}', 'Suite.Project', 'application/x-suite', '{feature}')",
            $"INSERT INTO `Extension` (`Extension`, `Component_`, `ProgId_`, `Feature_`) VALUES ('scq', '{component}', 'Suite.Project', '{feature}')",
            "INSERT INTO `ProgId` (`ProgId`, `Description`) VALUES ('Suite.Project', 'Suite project')",
            "INSERT INTO `ProgId` (`ProgId`, `ProgId_Parent`) VALUES ('Suite', 'Suite.Project')",
            "INSERT INTO `MIME` (`ContentType`, `Extension_`) VALUES ('application/x-suite', 'scp')",
            "INSERT INTO `Verb` (`Extension_`, `Verb`, `Sequence`, `Command`, `Argument`) VALUES ('scp', 'print', 2, '&Print', '/p \"%1\"')",
            "INSERT INTO `Verb` (`Extension_`, `Verb`, `Sequence`, `Command`, `Argument`) VALUES ('scp', 'open', 1, '&Open', '\"%1\"')",
            "INSERT INTO `Verb` (`Extension_`, `Verb`, `Sequence`, `Argument`) VALUES ('scq', 'open', 1, '\"%1\"')");
    }

    [Fact]
    public async Task File_types_in_tables_of_their_own_are_edited_there()
    {
        using var sample = new Sample(true);
        var path = await WithTypes(sample);
        var before = Dump(path);
        using (var document = MsiDocument.Open(path))
        {
            Assert.Equal(["scp", "scq"], document.Model.FileAssociations.Select(a => a.Extension).Order());
            var type = document.Model.FileAssociations.Single(a => a.Extension == "scp");
            Assert.Equal(("Suite.Project", "Suite project", "application/x-suite", "NotesExe", "\"%1\""), (type.ProgId, type.Description, type.ContentType, type.FileId, type.Arguments));
            Assert.DoesNotContain(RelatedContent.Find(document.Database, document.Model), r => r.Section == "associations");
            Assert.DoesNotContain(ProjectValidator.Validate(document.Model, new(sample.Folder)), d => d.Section == "associations" && d.Severity == Severity.Error);
            Assert.Equal(before, Dump(Save(document, sample, "same.msi")));

            // Saving reads the package again.
            type = document.Model.FileAssociations.Single(a => a.Extension == "scp");
            (type.Extension, type.Description, type.Arguments) = ("sct", "Suite file", "--open \"%1\"");
            var after = Dump(Save(document, sample, "edited.msi"));
            Assert.Equal(["Extension", "MIME", "ProgId", "Verb"], after.Keys.Where(t => after[t] != before[t]));
            Assert.Contains("sct|", after["Extension"]);
            Assert.DoesNotContain("scp|", after["Extension"] + after["Verb"]);
            Assert.Contains("Suite.Project|||Suite file", after["ProgId"]);
            Assert.Contains("sct|open|1|&Open|--open \"%1\"", after["Verb"]);
            Assert.Contains("sct|print|2|&Print|/p \"%1\"", after["Verb"]);
            Assert.Equal("application/x-suite|sct|", after["MIME"]);
        }
        using (var document = MsiDocument.Open(path))
        {
            document.Model.FileAssociations.Remove(document.Model.FileAssociations.Single(a => a.Extension == "scp"));
            var after = Dump(Save(document, sample, "less.msi"));
            Assert.Equal("", after["MIME"]);
            Assert.DoesNotContain("scp", after["Extension"] + after["Verb"]);
            // The other type still has it.
            Assert.Equal(before["ProgId"], after["ProgId"]);
            document.Model.FileAssociations.Single().ProgId = "Suite.New";
            after = Dump(Save(document, sample, "renamed.msi"));
            Assert.Contains("Suite.New|||Suite project", after["ProgId"]);
            Assert.DoesNotContain("Suite.Project", after["ProgId"] + after["Extension"]);
            if (Sample.IsWine) return; // It writes a damaged file when several tables become empty at once.
            document.Model.FileAssociations.Clear();
            after = Dump(Save(document, sample, "none.msi"));
            Assert.Equal("", after["Extension"] + after["ProgId"] + after["Verb"] + after["MIME"]);
        }
    }

    [Fact]
    public async Task File_types_in_tables_become_ordinary_ones_in_a_project()
    {
        using var sample = new Sample(true);
        using var document = MsiDocument.Open(await WithTypes(sample));
        var notes = new List<string>();
        var folder = Path.Combine(sample.Folder, "imported");
        var project = document.ConvertToProject(folder, Token, notes);
        Assert.Equal(2, project.FileAssociations.Count);
        Assert.All(project.FileAssociations, a => Assert.Null(a.Imported));
        Assert.Contains(project.Registry, r => r is { Key: "Suite.Project\\shell\\print\\command", Value: "\"[#NotesExe]\" /p \"%1\"" });
        Assert.DoesNotContain(notes, n => n.Contains("tables were left out") && (n.Contains("Extension") || n.Contains("Verb")));
        await new MsiBuilder().BuildAsync(project, new PathResolver(folder), new BuildOptions { OutputPath = Path.Combine(sample.Folder, "again.msi") }, cancellationToken: Token);
    }

    [Fact]
    public async Task File_and_link_types_of_our_own_packages_come_back()
    {
        using var sample = new Sample(true);
        var p = sample.Project;
        p.FileAssociations.Clear();
        p.Protocols.Clear();
        p.FileAssociations.Add(new() { Id = "Doc", Extension = "note", ProgId = "Contoso.Note", Description = "Note", ContentType = "text/x-note", FileId = "NotesExe", Arguments = "/o \"%1\"", IconIndex = 2 });
        p.FileAssociations.Add(new() { Id = "Old", Extension = "nott", ProgId = "Contoso.Note", Description = "Note", FileId = "NotesExe", Arguments = "/o \"%1\"", IconIndex = 2 });
        p.Protocols.Add(new() { Id = "Link", Scheme = "contoso", Description = "Notes", FileId = "NotesExe" });
        var path = await Build(sample);
        using var document = MsiDocument.Open(path);
        var m = document.Model;
        var type = m.FileAssociations.Single(a => a.Id == "Doc");
        Assert.Equal(("note", "Contoso.Note", "Note", "text/x-note", "NotesExe", "/o \"%1\"", "", 2), (type.Extension, type.ProgId, type.Description, type.ContentType, type.FileId, type.Arguments, type.IconFileId, type.IconIndex));
        var link = Assert.Single(m.Protocols);
        Assert.Equal(("Link", "contoso", "Notes", "NotesExe", "\"%1\""), (link.Id, link.Scheme, link.Description, link.FileId, link.Arguments));
        Assert.DoesNotContain(m.Registry, r => r.Key.Contains("contoso", StringComparison.OrdinalIgnoreCase) && r.Key.Contains("shell"));
        var before = Dump(path);
        Assert.Equal(before, Dump(Save(document, sample, "same.msi")));

        (m, link, type) = (document.Model, document.Model.Protocols.Single(), document.Model.FileAssociations.Single(a => a.Id == "Doc"));
        link.Description = "My notes";
        type.Description = "A note";
        var after = Dump(Save(document, sample, "edited.msi"));
        Assert.Equal(["Registry"], after.Keys.Where(t => after[t] != before[t]));
        Assert.Contains("URL:My notes", after["Registry"]);
        // The values stay in their rows. Ones that were there twice are there once.
        static string[] Ids(string rows) => [.. rows.Split('\n').Select(r => r.Split('|')[0])];
        Assert.Subset(Ids(before["Registry"]).ToHashSet(), Ids(after["Registry"]).ToHashSet());
        document.Model.FileAssociations.Clear();
        document.Model.Protocols.Clear();
        Assert.DoesNotContain("Software\\Classes\\", Dump(Save(document, sample, "none.msi"))["Registry"]);
    }

    [Fact]
    public async Task Classes_firewall_rules_and_web_shortcuts_are_items()
    {
        using var sample = new Sample(true);
        var p = sample.Project;
        p.FirewallRules.Clear();
        await Build(sample);
        var (component, feature, menu) = (Component(sample), p.Features[0].Id, p.Shortcuts[0].DirectoryId);
        const string id = "{11111111-2222-3333-4444-555555555555}";
        var path = await Build(sample,
            $"INSERT INTO `Class` (`CLSID`, `Context`, `Component_`, `ProgId_Default`, `Description`, `Feature_`) VALUES ('{id}', 'InprocServer32', '{component}', 'Contoso.Thing.1', 'Thing', '{feature}')",
            $"INSERT INTO `ProgId` (`ProgId`, `Class_`, `Description`) VALUES ('Contoso.Thing.1', '{id}', 'Thing')", "INSERT INTO `ProgId` (`ProgId`, `ProgId_Parent`) VALUES ('Contoso.Thing', 'Contoso.Thing.1')",
            "CREATE TABLE `WixFirewallException` (`WixFirewallException` CHAR(72) NOT NULL, `Name` CHAR(255), `RemoteAddresses` CHAR(0), `Port` CHAR(0), `Protocol` SHORT, `Program` CHAR(255), `Attributes` LONG, `Profile` LONG NOT NULL, `Component_` CHAR(72) NOT NULL PRIMARY KEY `WixFirewallException`)",
            $"INSERT INTO `WixFirewallException` (`WixFirewallException`, `Name`, `RemoteAddresses`, `Port`, `Protocol`, `Program`, `Attributes`, `Profile`, `Component_`) VALUES ('a', 'Notes', '*', '22', 6, '[#NotesExe]', 0, 2, '{component}')",
            $"INSERT INTO `WixFirewallException` (`WixFirewallException`, `Name`, `RemoteAddresses`, `Port`, `Protocol`, `Program`, `Attributes`, `Profile`, `Component_`) VALUES ('b', 'Other', '*', '23', 6, '[SystemFolder]other.exe', 0, 2, '{component}')",
            "CREATE TABLE `WixInternetShortcut` (`WixInternetShortcut` CHAR(72) NOT NULL, `Component_` CHAR(72) NOT NULL, `Directory_` CHAR(72) NOT NULL, `Name` CHAR(255), `Target` CHAR(0), `Attributes` LONG PRIMARY KEY `WixInternetShortcut`)",
            $"INSERT INTO `WixInternetShortcut` (`WixInternetShortcut`, `Component_`, `Directory_`, `Name`, `Target`, `Attributes`) VALUES ('w', '{component}', '{menu}', 'Help.url', 'https://contoso.example/help', 1)");
        var before = Dump(path);
        using var document = MsiDocument.Open(path);
        var m = document.Model;
        // The rule for a program that is not in the package stays a note.
        Assert.Equal(["1 firewall rule in the table WixFirewallException"], RelatedContent.Find(document.Database, m).Where(r => r.Section is "firewall" or "com" or "shortcuts" or "associations").Select(r => r.Text));
        Assert.Equal(("NotesExe", ComRegistration.Package), (Assert.Single(m.ComLibraries).FileId, m.ComLibraries[0].Method));
        var rule = Assert.Single(m.FirewallRules);
        var web = m.Shortcuts.Single(s => s.CustomTarget == "https://contoso.example/help");
        Assert.Equal("Help", web.Name);
        Assert.Equal(before, Dump(Save(document, sample, "same.msi")));

        // Something changed is done our way.
        (rule, web) = (document.Model.FirewallRules.Single(), document.Model.Shortcuts.Single(s => s.CustomTarget == web.CustomTarget));
        (rule.Ports, web.Name) = ("22,80", "Online help");
        var after = Dump(Save(document, sample, "edited.msi"));
        Assert.DoesNotContain("a|Notes", after["WixFirewallException"]);
        Assert.Contains("Other", after["WixFirewallException"]);
        Assert.Contains("localport=22,80", after["CustomAction"]);
        Assert.Equal("", after["WixInternetShortcut"]);
        Assert.Contains("Online help", after["Shortcut"]);
        if (!Sample.IsWine)
        {
            document.Model.ComLibraries.Clear();
            after = Dump(Save(document, sample, "without.msi"));
            Assert.Equal("", after["Class"] + after["ProgId"]);
        }

        using var again = MsiDocument.Open(path);
        var notes = new List<string>();
        var project = again.ConvertToProject(Path.Combine(sample.Folder, "imported"), Token, notes);
        Assert.Contains(project.Registry, r => r.Key == $"CLSID\\{id}\\InprocServer32" && r.Value == "[#NotesExe]");
        Assert.Contains(project.Registry, r => r.Key == "Contoso.Thing\\CurVer" && r.Value == "Contoso.Thing.1");
        Assert.Contains(notes, n => n.Contains("'Other' was left out"));
        Assert.Contains(notes, n => n.Contains("Registry page"));
    }

    [Fact]
    public async Task Rules_and_tasks_added_by_commands_are_items()
    {
        using var sample = new Sample(true);
        var p = sample.Project;
        p.FirewallRules.Clear();
        p.ScheduledTasks.Clear();
        p.FirewallRules.Add(new() { Id = "Web", Name = "Notes [web]", FileId = "NotesExe", Ports = "80,8080-8090", RemoteAddresses = "LocalSubnet" });
        p.FirewallRules.Add(new() { Id = "Out", Name = "Block", Direction = FirewallDirection.Outbound, Action = FirewallAction.Block, Protocol = FirewallProtocol.Udp, Ports = "53", OnPublic = true, RemoveOnUninstall = false });
        p.ScheduledTasks.Add(new() { Id = "Sync", Name = "Contoso\\Sync", FileId = "NotesExe", Arguments = "/sync \"a b\"", Trigger = TaskTrigger.Weekly, Interval = 2, Days = "MON,FRI", StartTime = "07:30" });
        p.ScheduledTasks.Add(new() { Id = "Logon", Name = "Logon", CustomCommand = "[WindowsFolder]notepad.exe", Trigger = TaskTrigger.AtLogon, Account = TaskAccount.InteractiveUser, HighestPrivileges = false, RemoveOnUninstall = false });
        p.ScheduledTasks.Add(new() { Id = "User", Name = "User", FileId = "NotesExe", Trigger = TaskTrigger.Daily, Account = TaskAccount.Custom, UserName = "CONTOSO\\svc", Password = "secret" });
        // From another author: one that is clear, one with a condition of its own, and one with something unknown.
        const string netsh = "netsh advfirewall firewall add rule name=";
        void Command(string name, string target, string condition) => p.CustomActions.Add(new() { Id = name, Name = name, Kind = CustomActionKind.RunCommand, Target = target, Timing = CustomActionTiming.Deferred, Condition = condition, Position = ActionPosition.After, Anchor = "InstallFiles" });
        Command("Plain", netsh + "Theirs dir=in action=allow protocol=TCP localport=443", "NOT Installed");
        Command("Sometimes", netsh + "Sometimes dir=in action=allow", "OPENPORT=1");
        Command("Unknown", netsh + "Unknown dir=in action=allow service=any", "NOT Installed");
        var expected = p.FirewallRules.Cast<PackageItem>().Concat(p.ScheduledTasks).ToDictionary(i => i.Id, ImportedContent.StateOf);
        var path = await Build(sample);
        using var document = MsiDocument.Open(path);
        var m = document.Model;
        var actual = m.FirewallRules.Cast<PackageItem>().Concat(m.ScheduledTasks).ToDictionary(i => i.Id, ImportedContent.StateOf);
        foreach (var (id, state) in expected) Assert.Equal(state, actual[id]);
        Assert.Equal(["Plain", .. expected.Keys.Order()], actual.Keys.Order(StringComparer.Ordinal).OrderBy(k => k != "Plain"));
        Assert.Contains(m.CustomActions, a => a.Name == "Sometimes");
        Assert.Contains(m.CustomActions, a => a.Name == "Unknown");
        Assert.DoesNotContain(m.CustomActions, a => a.Name.StartsWith("fw_") || a.Name.StartsWith("task_"));
        var before = Dump(path);
        Assert.Equal(before, Dump(Save(document, sample, "same.msi")));

        m = document.Model;
        m.FirewallRules.Single(r => r.Id == "Web").Ports = "81";
        m.ScheduledTasks.Remove(m.ScheduledTasks.Single(t => t.Id == "Sync"));
        var after = Dump(Save(document, sample, "edited.msi"));
        Assert.Equal(["CustomAction", "InstallExecuteSequence"], after.Keys.Where(t => after[t] != before[t]));
        Assert.Contains("localport=81", after["CustomAction"]);
        Assert.DoesNotContain("localport=80,", after["CustomAction"]);
        Assert.DoesNotContain("task_Sync", after["CustomAction"] + after["InstallExecuteSequence"]);
        Assert.Equal(5, after["InstallExecuteSequence"].Split('\n').Count(l => l.StartsWith("fw_Web")));
        Assert.Contains("task_Logon", after["InstallExecuteSequence"]);
        Assert.Equal("81", document.Model.FirewallRules.Single(r => r.Id == "Web").Ports);
    }

    [Fact]
    public async Task Prerequisites_of_Advanced_Installer_become_our_own()
    {
        using var sample = new Sample(true);
        sample.Project.CustomActions.Add(new() { Id = "AI_InstallPrerequisite", Name = "AI_InstallPrerequisite", Kind = CustomActionKind.CallEmbeddedDll, Source = sample.Write("Prereq.dll", "x"), Target = "InstallPrereq", Anchor = "CostFinalize" });
        sample.Project.Registry.Add(new() { Id = "Mark", Key = "Software\\Caphyon\\Advanced Installer\\Prereqs\\[ProductCode]", Name = "NET", Value = "1" });
        var path = await Build(sample);
        var runtime = sample.Write("runtime.exe", "the runtime");
        using (var db = MsiDatabase.Open(path, MsiOpenMode.Transact))
        {
            // The name that Advanced Installer gives its library.
            db.Execute("UPDATE `CustomAction` SET `Source` = 'Prereq.dll' WHERE `Action` = 'AI_InstallPrerequisite'");
            db.Execute("INSERT INTO `Binary` (`Name`, `Data`) VALUES ('Prereq.dll', ?)", new StreamFile(runtime));
            db.Execute("CREATE TABLE `AI_PreRequisite` (`PrereqKey` CHAR(72) NOT NULL, `DisplayName` CHAR(0), `SetupFileUrl` CHAR(0), `ComLine` CHAR(0), `BasicUiComLine` CHAR(0), `NoUiComLine` CHAR(0), `Sequence` SHORT, `MissingCondition` CHAR(0) PRIMARY KEY `PrereqKey`)");
            db.Execute("CREATE TABLE `AI_ChainedPackageFile` (`FileId` CHAR(72) NOT NULL, `ChainedPackage` CHAR(72), `TargetPath` CHAR(255), `Content` OBJECT PRIMARY KEY `FileId`)");
            db.Execute("CREATE TABLE `AI_AppSearchEx` (`Property` CHAR(72) NOT NULL, `Type` LONG, `SearchString` CHAR(0), `VerMin` CHAR(0), `PrereqSearch` CHAR(0) PRIMARY KEY `Property`)");
            const string insert = "INSERT INTO `AI_PreRequisite` (`PrereqKey`, `DisplayName`, `SetupFileUrl`, `NoUiComLine`, `Sequence`, `MissingCondition`) VALUES ";
            db.Execute(insert + "('NET', '.NET Desktop Runtime 10.0.9 x64', '.NET 10.0\\runtime.exe', '/q /norestart', 0, '(1 AND (NOT PreReqSearch_NET))')");
            db.Execute(insert + "('OLD', '.NET 5', 'https://download.visualstudio.microsoft.com/download/net5.exe', '/q', 1, '(1)')");
            db.Execute(insert + "('GONE', 'Tool', 'tool.exe', '/S', 2, '(1)')");
            db.Execute("INSERT INTO `AI_ChainedPackageFile` (`FileId`, `ChainedPackage`, `TargetPath`, `Content`) VALUES ('runtime', 'NET', '.NET 10.0\\runtime.exe', ?)", new StreamFile(runtime));
            db.Execute("INSERT INTO `AI_AppSearchEx` (`Property`, `Type`, `SearchString`, `VerMin`, `PrereqSearch`) VALUES ('PreReqSearch_NET', 14, '[ProgramFiles64Folder]dotnet\\shared\\Microsoft.WindowsDesktop.App', '10.0.9', 'NET')");
            db.Commit();
        }
        using var document = MsiDocument.Open(path);
        var folder = Path.Combine(sample.Folder, "imported");
        var notes = new List<string>();
        var project = document.ConvertToProject(folder, Token, notes);
        Assert.Equal([".NET Desktop Runtime 10.0.9 x64", ".NET 5", "Tool"], project.Prerequisites.Select(p => p.Name));
        var net = project.Prerequisites[0];
        Assert.Equal((PrerequisiteCheck.VersionFolder, "%ProgramW6432%\\dotnet\\shared\\Microsoft.WindowsDesktop.App", "10.0.9", PrerequisiteSource.Include, "/q /norestart"), (net.Check, net.Location, net.MinVersion, net.Source, net.Arguments));
        Assert.Equal("the runtime", File.ReadAllText(Path.Combine(folder, net.SourcePath)));
        Assert.Equal((PrerequisiteSource.Download, "Microsoft Corporation"), (project.Prerequisites[1].Source, project.Prerequisites[1].Signer));
        Assert.DoesNotContain(project.CustomActions, a => a.Name == "AI_InstallPrerequisite");
        Assert.DoesNotContain(project.Registry, r => r.Key.Contains("Prereqs"));
        Assert.DoesNotContain(notes, n => n.Contains("AI_"));
        Assert.DoesNotContain("Before you build", notes.Single(n => n.Contains("Desktop Runtime")));
        Assert.Contains("say how to tell", notes.Single(n => n.Contains("'.NET 5'")));
        Assert.Contains("choose its installer", notes.Single(n => n.Contains("'Tool'")));
        // Only the open points stand in the way of a build.
        var errors = ProjectValidator.Validate(project, new(folder)).Where(d => d.Section == "prerequisites" && d.Severity == Severity.Error).Select(d => d.ItemId).ToHashSet();
        Assert.Equal([project.Prerequisites[1].Id, project.Prerequisites[2].Id], errors.Order());
    }
}
