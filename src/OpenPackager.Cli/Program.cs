using OpenPackager.Assistant;
using System.Runtime.Versioning;
using OpenPackager.Core.Capture;
using OpenPackager.Core.Distribution;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Core.Signing;
using OpenPackager.Core.Testing;
using OpenPackager.Msi;
using OpenPackager.Msix;

[assembly: SupportedOSPlatform("windows")]

const string help = """
    opkg - build and edit MSI and MSIX packages

    Projects
      opkg new <file.opkg> [--name N] [--manufacturer M] [--from <folder>] [--exe <relative path>]
               [--template desktop|service|tool|driver|<your own>] [--inf <relative path>]
      opkg build <file.opkg> [--msi] [--msix] [--out <folder>] [--version V] [--var NAME=VALUE]... [--no-sign]
      opkg validate <file.opkg>

    Capture an installer
      opkg assist <folder> <file.opkg> [--say "text"] [--model <name or .gguf>] [--download]
                                                  Describe the program in your own words
      opkg capture run <setup.exe> <folder> [--args "/quiet"] [--sandbox | --vm <name> [--checkpoint <name>] [--sign-in-myself] [--turn-off]]
                       [--whole-folder] [--skip <folder>]...
                                                  Compare before and after, and create a project from that.
                                                  Installs on this computer without --sandbox or --vm.
      opkg capture start                          The same in two steps: look, then install by hand,
      opkg capture finish <folder>                then compare

    Packages
      opkg info <package>
      opkg ask <package or project> [--say "text"] [--apply] [--out <file>] [--model <name or .gguf>] [--download]
                                                  Ask what is in it, or say what should be different
      opkg extract <package> <folder>
      opkg convert <file.msi> <folder>            Turn an MSI into an editable project
      opkg check <file.msi>                       Look for structural problems
      opkg compare <older> <newer>                List what changed between two packages or projects

    Testing
      opkg test <package> [--show] [--args "NAME=VALUE"] [--no-network] [--transform <file.mst>] [--prepare <folder>]
                          [--vm <name> [--checkpoint <name>] [--sign-in-myself] [--turn-off] [--keep]]
                                                  Install it in Windows Sandbox, or in a Hyper-V machine, and explain the result
      opkg log <install.log>                      Explain why an installation failed

    Distribution
      opkg intune <file.msi|setup.exe> [--args "NAME=VALUE"] [--out <file.intunewin>]
      opkg winget <package> --url <address> --license <license> [--id Contoso.Notes] [--description <text>] [--out <folder>]
      opkg appinstaller <file.msix> --location <web folder or share> [--out <file.appinstaller>]
                                                  Let Windows update the app from there

    MSI tables
      opkg tables <file.msi> [table]
      opkg query <file.msi> "<SQL>"
      opkg set <file.msi> NAME=VALUE... [--out <file>]
                                                  Change properties; with an .mst output, creates a transform
    Transforms
      opkg transform create <original.msi> <changed.msi> <out.mst>
      opkg transform apply <file.msi> <file.mst> <out.msi>
      opkg transform review <old.msi> <file.mst> <new.msi> [--out <new.mst>] [--keep-mine | --use-new]
                                                  Show what no longer fits a new version of the MSI, and make the
                                                  transform again for it. Exit code 1 while something is undecided
      opkg transform record <file.msi> <out.mst> [--with <file.mst>] [--passwords]
                                                  Go through the setup's windows without installing anything, and
                                                  put what you choose into a transform

    Signing
      opkg sign <package> (--pfx <file> | --thumbprint <hash> | --self-signed) [--timestamp <url>]
      opkg cert <subject> <out.pfx> --password <password>
      opkg trust <publisher> [--remove]          Let this computer install MSIX packages signed with --self-signed
      opkg tools install                          Download Microsoft's SignTool from nuget.org

    The .pfx password is read from the OPENPACKAGER_PFX_PASSWORD environment variable.
    Exit codes: 0 success, 1 failure, 2 wrong usage.
    """;

using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
var progress = new Reporter();
try { return await Run(args); }
catch (UsageException ex) { Console.Error.WriteLine($"{ex.Message}\n\n{help}"); return 2; }
catch (OperationCanceledException) { Console.Error.WriteLine("Cancelled."); return 1; }
catch (BuildException ex) { foreach (var d in ex.Diagnostics) Print(d); Console.Error.WriteLine("error: " + ex.Message); return 1; }
catch (Exception ex) when (ex is IOException or MsiException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException) { Console.Error.WriteLine("error: " + ex.Message); return 1; }

async Task<int> Run(string[] args)
{
    if (args is ["--help" or "-h", ..]) args = ["help"];
    var line = new Arguments(args);
    async Task<LocalModel> LoadModel()
    {
        var wanted = line.Option("model") ?? LanguageModels.All.FirstOrDefault(ModelStore.Has)?.Id ?? LanguageModels.All.FirstOrDefault(m => m.MemoryGigabytes <= ModelStore.Memory)?.Id ?? LanguageModels.All.LastOrDefault()?.Id ?? throw new BuildException("Give a model with --model.");
        var known = LanguageModels.All.FirstOrDefault(m => m.Id.Equals(wanted, StringComparison.OrdinalIgnoreCase));
        if (known is null && !File.Exists(wanted)) throw new BuildException($"There is no model named {wanted}. Give a .gguf file or one of: {string.Join(", ", LanguageModels.All.Select(m => m.Id))}.");
        if (known is not null && !ModelStore.Has(known))
        {
            if (!line.Flag("download")) throw new BuildException($"The model {known.Name} is not on this computer yet. Add --download to get it ({known.Size / 1e9:0.0} GB, {known.License} license).");
            await ModelStore.DownloadAsync(known, progress, cancel.Token);
        }
        return await LocalModel.LoadAsync(known is null ? Path.GetFullPath(wanted) : ModelStore.PathOf(known), known?.Prefix ?? "", null, cancel.Token);
    }

    switch (line.Command)
    {
        case "" or "help" or "--help" or "-h": Console.WriteLine(help); return 0;

        case "new":
        {
            var path = Path.GetFullPath(line.Next("project file"));
            if (File.Exists(path)) throw new BuildException($"{path} already exists.");
            var kind = line.Option("template") ?? ProjectTemplates.Desktop;
            var templates = ProjectTemplates.GetAll();
            var template = templates.FirstOrDefault(t => t.Id.Equals(kind, StringComparison.OrdinalIgnoreCase) || t.Name.Equals(kind, StringComparison.OrdinalIgnoreCase))
                ?? throw new BuildException($"There is no template named {kind}. Choose from: {string.Join(", ", templates.Select(t => t.IsOwn ? t.Name : t.Id))}.");
            var name = line.Option("name") ?? Path.GetFileNameWithoutExtension(path);
            var project = ProjectTemplates.Create(template, new(name, line.Option("manufacturer") ?? Environment.UserName) { Folder = line.Option("from") is { } from ? Path.GetFullPath(from) : "", MainFile = line.Option("exe") ?? line.Option("inf") });
            ProjectPaths.Map(project, p => PathResolver.Relativize(Path.GetDirectoryName(path), p));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            ProjectSerializer.Save(project, path);
            Console.WriteLine($"Created {path}");
            return 0;
        }

        case "build":
        {
            var (project, paths) = LoadProject(line);
            if (line.Option("version") is { } version) project.Product.Version = version;
            if (line.Option("out") is { } output) project.Output.Folder = Path.GetFullPath(output);
            var history = MirrorHistory.Load(line.ProjectPath);
            var mirrors = PrintMirrors(history, project, paths);
            var formats = (line.Flag("msi") ? PackageFormats.Msi : 0) | (line.Flag("msix") ? PackageFormats.Msix : 0);
            if (formats == 0) formats = project.Formats;
            var options = new BuildOptions { Sign = !line.Flag("no-sign") };
            foreach (var builder in new IPackageBuilder[] { new MsiBuilder(), new MsixBuilder() }.Where(b => formats.HasFlag(b.Format)))
            {
                var result = await builder.BuildAsync(project, paths, options, progress, cancel.Token);
                foreach (var d in result.Diagnostics) Print(d);
            }
            history.Accept(mirrors);
            return 0;
        }

        case "validate":
        {
            var (project, paths) = LoadProject(line);
            PrintMirrors(MirrorHistory.Load(line.ProjectPath), project, paths);
            var diagnostics = ProjectValidator.Validate(project, paths);
            foreach (var d in diagnostics) Print(d);
            var errors = diagnostics.Count(d => d.Severity == Severity.Error);
            Console.WriteLine($"{errors} error(s), {diagnostics.Count(d => d.Severity == Severity.Warning)} warning(s)");
            return errors > 0 ? 1 : 0;
        }

        case "info":
        {
            using var document = OpenPackage(line.Next("package"));
            var (m, p) = (document.Model, document.Model.Product);
            foreach (var (name, value) in new[]
            {
                ("Name", p.Name), ("Manufacturer", p.Manufacturer), ("Version", p.Version), ("Architecture", p.Architecture.ToString()), ("ProductCode", m.Msi.ProductCode), ("UpgradeCode", m.Msi.UpgradeCode),
                ("Identity", m.Msix.IdentityName), ("Publisher", document is MsixDocument ? m.Msix.Publisher : ""), ("Files", m.Files.Count.ToString()), ("Registry values", m.Registry.Count.ToString()), ("Shortcuts", m.Shortcuts.Count.ToString()),
                ("Services", string.Join(", ", m.Services.Select(s => s.Name))), ("Custom actions", m.CustomActions.Count.ToString()), ("Applications", string.Join(", ", m.Applications.Select(a => a.DisplayName)))
            }) if (value is not ("" or "0")) Console.WriteLine($"{name + ":",-18}{value}");
            if (document is MsixDocument opened)
                foreach (var application in m.Applications.Where(opened.HasLauncher))
                {
                    Console.WriteLine($"\n{application.DisplayName} starts through Advanced Installer's launcher:");
                    foreach (var setting in opened.GetLauncherSettings(application)) Console.WriteLine($"  {setting.Label + ":",-26}{setting.Value.Replace("\n", "\n" + new string(' ', 28))}");
                }
            return 0;
        }

        case "extract":
        {
            using var document = OpenPackage(line.Next("package"));
            var folder = Path.GetFullPath(line.Next("folder"));
            string Target(FileItem f) => Path.Combine([folder, .. document.Model.GetFolderNames(f.DirectoryId).Skip(document is MsixDocument && document.Model.GetDirectoryChain(f.DirectoryId).Any(d => d.Id == PackageProject.InstallDirId) ? 1 : 0).Select(Names.FileSystemSafe), Names.FileSystemSafe(f.Name)]);
            if (document is MsiDocument msi) msi.ExtractFiles(Target, cancel.Token); else ((MsixDocument)document).ExtractFiles(Target);
            Console.WriteLine($"Extracted {document.Model.Files.Count} files to {folder}");
            return 0;
        }

        case "convert":
        {
            using var document = MsiDocument.Open(line.Next("MSI file"));
            var folder = Directory.CreateDirectory(Path.GetFullPath(line.Next("folder"))).FullName;
            var notes = new List<string>();
            var project = document.ConvertToProject(folder, cancel.Token, notes);
            var path = Path.Combine(folder, Names.FileSystemSafe(project.Product.Name) + ProjectSerializer.Extension);
            ProjectSerializer.Save(project, path);
            foreach (var note in notes) Console.WriteLine("note: " + note);
            Console.WriteLine($"Created {path}");
            return 0;
        }

        case "check":
        {
            var file = line.Next("MSI file");
            if (!Path.GetExtension(file).Equals(".msi", StringComparison.OrdinalIgnoreCase)) throw new BuildException("This command reads MSI files. An MSIX is checked while it is built.");
            using var database = MsiDatabase.Open(file);
            var problems = MsiChecker.Check(database);
            foreach (var d in problems) Print(d);
            Console.WriteLine(problems.Count == 0 ? "No problems found." : $"{problems.Count} problem(s) found.");
            return problems.Any(p => p.Severity == Severity.Error) ? 1 : 0;
        }

        case "test":
        {
            var options = new SandboxOptions { ShowSetup = line.Flag("show"), Network = !line.Flag("no-network"), Arguments = line.Option("args") ?? "", TransformPath = line.Option("transform") is { } mst ? Path.GetFullPath(mst) : "" };
            SandboxTest.CleanUp();
            var (vm, keep) = (line.Option("vm"), line.Flag("keep"));
            var test = SandboxTest.Prepare(line.Next("package"), options, line.Option("prepare"));
            if (line.Option("prepare") is not null) { Console.WriteLine($"Open {test.ConfigPath} to run the test."); return 0; }
            if (vm is not null)
            {
                var machine = MachineTest.Start(test, new MachineUse(vm, line.Option("checkpoint") ?? "", line.Flag("sign-in-myself"), line.Flag("turn-off")), options, options.ShowSetup);
                machine.AskToSignIn = AskToSignIn;
                try
                {
                    var found = await machine.WaitAsync(new Progress<BuildProgress>(p => Console.WriteLine(p.Message)), cancel.Token);
                    var code = PrintLog(File.Exists(found.LogPath) ? InstallLog.Load(found.LogPath, found.ExitCode) : InstallLog.Parse("", found.ExitCode), found.LogPath);
                    Console.WriteLine(keep ? $"The package stays installed in {vm}." : $"Putting {vm} back");
                    Console.WriteLine(await machine.EndAsync(keep, cancel.Token));
                    return code;
                }
                catch (OperationCanceledException) { machine.Stop(); throw; }
            }
            test.Start();
            Console.WriteLine("Windows Sandbox is starting.");
            if (await test.WaitAsync(cancel.Token) is not { } result) throw new BuildException("The sandbox was closed before the installation finished.");
            return PrintLog(File.Exists(result.LogPath) ? InstallLog.Load(result.LogPath, result.ExitCode) : InstallLog.Parse("", result.ExitCode), result.LogPath);
        }

        case "assist":
        {
            var facts = FolderFacts.Read(Path.GetFullPath(line.Next("folder")));
            var path = Path.GetFullPath(line.Next("project file"));
            if (File.Exists(path)) throw new BuildException($"{path} already exists.");
            using var model = await LoadModel();
            var session = new AssistantSession(model, facts);
            if (line.Option("say") is { } said) Console.WriteLine(await session.SayAsync(said, null, cancel.Token));
            else
            {
                Console.WriteLine(session.Begin());
                Console.WriteLine("An empty line creates the project.");
                for (;;)
                {
                    Console.Write("> ");
                    if (Console.ReadLine() is not { } text) break;
                    if (text.Trim().Length > 0) Console.WriteLine(await session.SayAsync(text, null, cancel.Token));
                    else if (session.IsReady) break;
                    else Console.WriteLine("The package needs a name and a publisher first.");
                }
            }
            Console.WriteLine();
            foreach (var (what, value) in session.Plan.Describe()) Console.WriteLine($"{what + ":",-14}{(value.Length > 0 ? value : "not known")}");
            if (!session.IsReady) throw new BuildException("The package needs a name and a publisher. Nothing was created.");
            var project = session.Plan.ToProject(facts);
            ProjectPaths.Map(project, p => PathResolver.Relativize(Path.GetDirectoryName(path), p));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            ProjectSerializer.Save(project, path);
            Console.WriteLine($"Created {path}");
            return 0;
        }

        case "ask":
        {
            var path = Path.GetFullPath(line.Next("package or project"));
            using var document = OpenDocument(path);
            var output = line.Option("out") is { } o ? Path.GetFullPath(o) : path;
            using var model = await LoadModel();
            var assistant = new PackageAssistant(model);
            var changed = false;
            async Task Say(string text)
            {
                var answer = await assistant.AskAsync(text, new PackageFacts(document.Model, document.Kind, PackageFacts.ProgramsOf(document.Model, new PathResolver(document.BaseFolder))), cancel.Token);
                // Not every console can show these.
                Console.WriteLine(answer.Text.Replace('\u2022', '-').Replace("\u2192", "->"));
                if (answer.Edit is not { } edit) return;
                if (!line.Flag("apply"))
                {
                    if (line.Option("say") is not null) { Console.WriteLine("Nothing was changed. Add --apply to change it."); return; }
                    Console.Write("Change it? (y/n) ");
                    if (Console.ReadLine()?.Trim().StartsWith('y') != true) return;
                }
                edit.Apply(document.Model);
                changed = true;
            }
            if (line.Option("say") is { } said) await Say(said);
            else
            {
                Console.WriteLine($"Ask about {document.Model.Product.Name}, or say what should be different. An empty line ends it.");
                for (;;)
                {
                    Console.Write("> ");
                    if (Console.ReadLine() is not { Length: > 0 } text) break;
                    await Say(text);
                }
            }
            if (!changed) return 0;
            document.Save(output, progress, cancel.Token);
            Console.WriteLine($"Saved {output}");
            return 0;
        }

        case "capture":
        {
            var step = line.Next("step (run, start or finish)");
            var skipped = line.Options("skip").Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f))).ToList();
            var scope = CaptureScope.Default();
            scope = scope with { SkippedFolders = [.. scope.SkippedFolders, .. skipped] };
            if (step == "guest") return CaptureGuest.Run(line.Next("folder"), scope);
            if (step is not ("run" or "start" or "finish")) throw new UsageException("Use capture run, start or finish.");
            var setup = step == "run" ? Path.GetFullPath(line.Next("setup program")) : "";
            var folder = step == "start" ? "" : Path.GetFullPath(line.Next("folder"));
            if (step == "run" && (line.Flag("sandbox") || line.Option("vm") is not null))
            {
                var arguments = line.Option("args") ?? "";
                var machine = CaptureMachine.Prepare(setup, arguments, line.Flag("whole-folder"), "capture guest");
                machine.AskToSignIn = AskToSignIn;
                try
                {
                    if (line.Option("vm") is { } vm) machine.StartHyperV(new MachineUse(vm, line.Option("checkpoint") ?? "", line.Flag("sign-in-myself"), line.Flag("turn-off")), arguments.Length > 0); else machine.StartSandbox();
                    var says = new Progress<BuildProgress>(p => Console.WriteLine(p.Message));
                    await machine.WaitAsync(s => s.Step >= CaptureStep.Installing, says, cancel.Token);
                    if (arguments.Length == 0) { Console.WriteLine("Finish the installation, then press Enter here."); Console.ReadLine(); }
                    else if ((await machine.WaitAsync(s => s.SetupCode is not null, says, cancel.Token)).SetupCode is var code and not (0 or 3010 or 1641)) throw new BuildException($"The setup program ended with code {code}.");
                    machine.Finish();
                    var found = await machine.WaitAsync(s => s.Step >= CaptureStep.Review, says, cancel.Token);
                    if (found.Groups.Count == 0) throw new BuildException("Nothing changed.");
                    foreach (var g in found.Groups) Console.WriteLine($"{(g.Include ? "+" : "-")} {g.Name} ({g.Items.Count})");
                    machine.Choose(found.Groups);
                    var done = await machine.WaitAsync(s => s.Step == CaptureStep.Done, says, cancel.Token);
                    foreach (var note in done.Notes) Console.WriteLine("note: " + note);
                    Console.WriteLine($"Created {machine.Extract(done, folder)}");
                    return 0;
                }
                finally
                {
                    if (line.Option("vm") is { } used) Console.WriteLine($"Putting {used} back");
                    try { if (await machine.EndAsync(default) is { Length: > 0 } left) Console.WriteLine(left); } catch (BuildException ex) { Console.Error.WriteLine(ex.Message); }
                }
            }
            var before = step == "finish" ? ComputerSnapshot.Load(ComputerSnapshot.DefaultPath) : ComputerSnapshot.Take(scope, null, cancel.Token);
            Console.WriteLine($"Looked at {before.FileCount:N0} files ({before.FilesTook.TotalSeconds:0} s) and {before.KeyCount:N0} registry keys ({before.KeysTook.TotalSeconds:0} s).");
            if (step == "start") { before.Save(ComputerSnapshot.DefaultPath); Console.WriteLine("Install the program now, then run: opkg capture finish <folder>"); return 0; }
            if (step == "run")
            {
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(setup, line.Option("args") ?? "") { UseShellExecute = true }) ?? throw new BuildException("The setup program did not start.");
                await process.WaitForExitAsync(cancel.Token);
                if (process.ExitCode is not (0 or 3010 or 1641)) throw new BuildException($"The setup program ended with code {process.ExitCode}.");
            }
            var changes = CapturedChanges.Find(before, ComputerSnapshot.Take(scope, null, cancel.Token));
            if (changes.Groups.Count == 0) throw new BuildException("Nothing changed.");
            foreach (var g in changes.Groups) Console.WriteLine($"{(g.Include ? "+" : "-")} {g.Name} ({g.Items.Count})");
            var notes = new List<string>();
            var made = CaptureProject.Save(changes, folder, notes, null, cancel.Token);
            foreach (var note in notes) Console.WriteLine("note: " + note);
            if (step == "finish") File.Delete(ComputerSnapshot.DefaultPath);
            Console.WriteLine($"Created {made}");
            return 0;
        }

        case "intune":
        {
            var path = line.Next("package");
            using var document = OpenPackage(ReleasePackage.ContentsOf(path));
            Console.WriteLine(IntunePackage.Create(new(path, document), Path.GetFullPath(line.Option("out") ?? Path.ChangeExtension(path, ".intunewin")), line.Option("args") ?? "", progress, cancel.Token).ToText());
            return 0;
        }

        case "winget":
        {
            var path = line.Next("package");
            using var document = OpenPackage(ReleasePackage.ContentsOf(path));
            var settings = new DistributionSettings { WingetId = line.Option("id") ?? "", DownloadUrl = line.Option("url") ?? "", License = line.Option("license") ?? "", ShortDescription = line.Option("description") ?? "" };
            Console.WriteLine($"Created {WingetManifest.Create(new(path, document), settings, Path.GetFullPath(line.Option("out") ?? "winget"))}");
            return 0;
        }

        case "appinstaller":
        {
            var path = line.Next("package");
            using var document = OpenPackage(path);
            var package = new ReleasePackage(path, document);
            var output = Path.GetFullPath(line.Option("out") ?? Path.Combine(Path.GetDirectoryName(package.Path)!, AppInstallerFile.GetFileName(document.Model)));
            AppInstallerFile.Create(package, new() { UpdateLocation = line.Option("location") ?? "" }).Save(output);
            Console.WriteLine($"Created {output}");
            return 0;
        }

        case "log":
        {
            var path = Path.GetFullPath(line.Next("log file"));
            return PrintLog(InstallLog.Load(path), path);
        }

        case "compare":
        {
            var (older, newer) = (Path.GetFullPath(line.Next("older version")), Path.GetFullPath(line.Next("newer version")));
            using var a = OpenDocument(older);
            using var b = OpenDocument(newer);
            Console.Write(PackageComparer.ToText(PackageComparer.Compare(a, b), older, newer));
            return 0;
        }

        case "tables":
        {
            using var database = MsiDatabase.Open(line.Next("MSI file"));
            if (line.NextOrNull() is not { } table) { foreach (var name in database.GetTables()) Console.WriteLine($"{name,-32}{database.ReadTable(name).Count}"); return 0; }
            if (!database.HasTable(table)) throw new BuildException($"There is no table named '{table}'.");
            Console.WriteLine(string.Join('\t', database.GetColumns(table).Select(c => c.Name)));
            foreach (var row in database.ReadTable(table)) Console.WriteLine(string.Join('\t', row.Values));
            return 0;
        }

        case "query":
        {
            using var database = MsiDatabase.Open(line.Next("MSI file"));
            foreach (var row in database.Query(line.Next("SQL"))) Console.WriteLine(string.Join('\t', row));
            return 0;
        }

        case "set":
        {
            var path = line.Next("MSI file");
            var output = line.Option("out") ?? path;
            var changes = new List<string[]>();
            while (line.NextOrNull() is { } pair) changes.Add(pair.Split('=', 2) is { Length: 2 } parts ? parts : throw new UsageException($"'{pair}' is not NAME=VALUE."));
            if (changes.Count == 0) throw new UsageException("Give at least one NAME=VALUE.");
            using var document = output.EndsWith(".mst", StringComparison.OrdinalIgnoreCase) ? MsiDocument.OpenTransform(path) : MsiDocument.Open(path);
            document.Synchronize();
            TableEdits.Apply(document.Database, changes.Select(c => new TableEdit { Table = "Property", Action = c[1].Length == 0 ? TableEditAction.Delete : TableEditAction.Set, Keys = new() { ["Property"] = c[0] }, Values = new() { ["Value"] = c[1] } }));
            document.Reload();
            document.Save(output, progress, cancel.Token);
            return 0;
        }

        case "transform":
        {
            switch (line.Next("create or apply"))
            {
                case "create":
                {
                    using var original = MsiDatabase.Open(line.Next("original MSI"));
                    using var changed = MsiDatabase.Open(line.Next("changed MSI"));
                    var output = Path.GetFullPath(line.Next("output .mst"));
                    if (!changed.GenerateTransform(original, output)) throw new BuildException("The two packages are identical, so there is no transform to create.");
                    Console.WriteLine($"Created {output}");
                    return 0;
                }
                case "apply":
                {
                    using var document = MsiDocument.Open(line.Next("MSI file"), line.Next("transform"));
                    document.Save(line.Next("output MSI"), progress, cancel.Token);
                    return 0;
                }
                case "review":
                {
                    var (older, mst, newer, output) = (line.Next("MSI that the transform was made for"), line.Next("transform"), line.Next("new version of the MSI"), line.Option("out"));
                    var (mine, theirs) = (line.Flag("keep-mine"), line.Flag("use-new"));
                    if (mine && theirs) throw new UsageException("Use --keep-mine or --use-new, not both.");
                    using var review = TransformReview.Open(older, mst, newer);
                    Console.WriteLine($"{review.OldVersion} to {review.NewVersion}");
                    if (review.IsOtherProduct) Console.WriteLine("These look like two different products.");
                    foreach (var item in review.Items.Where(i => !i.IsDetail && i.Status is not (ReviewStatus.Fits or ReviewStatus.AlreadyThere)))
                    {
                        Console.WriteLine($"\n{(item.Status == ReviewStatus.Gone ? "left out" : "check")}: {item.Section}: {item.Title}\n  {item.Reason}");
                        foreach (var (name, value) in new[] { ("before", item.Old), ("mine", item.Kind == ChangeKind.Removed ? "removed" : item.Mine), ("new version", item.New) }) if (value is not null) Console.WriteLine($"  {name + ":",-14}{value}");
                    }
                    foreach (var news in review.News) Console.WriteLine($"\nnew: {news.Section}: {news.Title}");
                    var open = review.Items.Where(i => i.NeedsDecision).ToList();
                    Console.WriteLine($"\n{review.Items.Count(i => !i.IsDetail && i.Status is ReviewStatus.Fits or ReviewStatus.AlreadyThere && !i.IsDetail)} changes fit, {open.Count} need a decision.");
                    if (mine || theirs) foreach (var item in open) item.Keep = mine;
                    else if (open.Count > 0) { if (output is not null) Console.WriteLine("Nothing was saved. Add --keep-mine or --use-new, or decide one by one in the app."); return 1; }
                    if (output is null) return 0;
                    foreach (var note in review.Save(output, progress).Notes) Console.WriteLine(note);
                    return 0;
                }
                case "record":
                {
                    var (package, output, with) = (line.Next("MSI file"), line.Next("output .mst"), line.Option("with"));
                    var passwords = line.Flag("passwords");
                    using var recorder = new TransformRecorder(package, with);
                    var recording = await recorder.RunAsync(progress, cancel.Token);
                    if (!recording.Finished) { Console.WriteLine("The setup was cancelled, so nothing was recorded."); return 1; }
                    var chosen = recording.Changes.Where(c => c.IsOwn && (passwords || !c.IsSecret)).ToList();
                    foreach (var change in recording.Changes)
                    {
                        string Show(string? value) => string.IsNullOrEmpty(value) ? "nothing" : change.IsSecret ? "(hidden)" : value;
                        Console.WriteLine($"{(chosen.Contains(change) ? "" : "left out: ")}{change.Name}: {Show(change.Before)} -> {Show(change.After)}");
                    }
                    if (chosen.Count == 0) { Console.WriteLine("Every default was kept, so there is no transform to create."); return 0; }
                    using var document = MsiDocument.OpenTransform(package, with);
                    TransformRecorder.Apply(document.Model, chosen);
                    document.Save(output, progress, cancel.Token);
                    return 0;
                }
                default: throw new UsageException("Use 'transform create', 'apply', 'review' or 'record'.");
            }
        }

        case "sign":
        {
            var path = Path.GetFullPath(line.Next("package"));
            var settings = new SigningSettings { TimestampUrl = line.Option("timestamp") ?? "http://timestamp.digicert.com" };
            if (line.Option("pfx") is { } pfx) (settings.Source, settings.PfxPath) = (SigningSource.PfxFile, Path.GetFullPath(pfx));
            else if (line.Flag("self-signed")) settings.Source = SigningSource.SelfSigned;
            else (settings.Source, settings.Thumbprint) = (SigningSource.CertificateStore, line.Option("thumbprint") ?? throw new UsageException("Give --pfx, --thumbprint or --self-signed."));
            await PackageSigner.SignAsync(path, settings, Path.GetFileNameWithoutExtension(path), new PathResolver(Environment.CurrentDirectory), progress, cancel.Token);
            Console.WriteLine($"Signed {path}");
            return 0;
        }

        case "cert":
        {
            var (pfx, cer) = PackageSigner.CreateTestCertificate(line.Next("subject"), line.Option("password") ?? throw new UsageException("Give --password."), Path.GetFullPath(line.Next("output .pfx")));
            Console.WriteLine($"Created {pfx} and {cer}");
            return 0;
        }

        case "trust":
        {
            var publisher = line.Next("publisher, for example CN=Contoso");
            await PackageSigner.SetSelfSignedTrustAsync(publisher, !line.Flag("remove"), cancel.Token);
            Console.WriteLine(line.Flag("remove") ? $"The test certificate for {publisher} is no longer trusted." : $"This computer trusts the test certificate for {publisher}.");
            return 0;
        }

        case "tools":
            if (line.Next("install") != "install") throw new UsageException("Use 'tools install'.");
            Console.WriteLine($"Installed {await PackageSigner.DownloadSignToolAsync(progress, cancel.Token)}");
            return 0;

        default: throw new UsageException($"Unknown command '{line.Command}'.");
    }
}

/// <summary>Says what changed in mirrored directories since the last build.</summary>
static IReadOnlyList<MirrorReport> PrintMirrors(MirrorHistory history, PackageProject project, PathResolver paths)
{
    var reports = history.Check(project.FolderSources, paths);
    foreach (var report in reports)
    {
        Console.WriteLine(report.Summary);
        foreach (var change in report.Changes.Take(50)) Console.WriteLine("  " + change);
        if (report.Changes.Count > 50) Console.WriteLine($"  and {report.Changes.Count - 50} more");
    }
    return reports;
}
static (PackageProject, PathResolver) LoadProject(Arguments line)
{
    var path = line.ProjectPath = Path.GetFullPath(line.Next("project file"));
    var variables = line.Options("var").Select(v => v.Split('=', 2)).ToDictionary(v => v[0], v => v.Length > 1 ? v[1] : throw new UsageException($"--var needs NAME=VALUE, not '{v[0]}'."));
    return (ProjectSerializer.Load(path), new PathResolver(Path.GetDirectoryName(path)!, variables));
}

static OpenPackager.Core.PackageDocument OpenPackage(string path) => path.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) ? MsiDocument.Open(path) : MsixDocument.Open(path);

static OpenPackager.Core.PackageDocument OpenDocument(string path) => path.EndsWith(ProjectSerializer.Extension, StringComparison.OrdinalIgnoreCase) ? OpenPackager.Core.ProjectDocument.Open(path) : OpenPackage(path);

// The machine did not accept the password.
static Task<MachineAnswer> AskToSignIn(string problem)
{
    if (Console.IsInputRedirected) throw new BuildException(problem);
    Console.WriteLine($"{problem} Windows normally refuses an account without a password here.");
    while (true)
    {
        Console.Write("[T]ry again, sign in at the machine's screen [m]yself, or [c]ancel? ");
        switch (Console.ReadLine()?.Trim().ToLowerInvariant())
        {
            case "t": return Task.FromResult(MachineAnswer.TryAgain);
            case "m": return Task.FromResult(MachineAnswer.SignInMyself);
            case "c" or null: return Task.FromResult(MachineAnswer.Cancel);
        }
    }
}

static int PrintLog(InstallLog log, string path)
{
    Console.WriteLine(log.Summary);
    if (log.Message.Length > 0) Console.WriteLine(log.Message);
    foreach (var e in log.Explanations) Console.WriteLine($"\n{e.Code}: {e.Meaning}\n  {e.Advice}");
    if (log.KeyLine > 0) Console.WriteLine($"\n{path}, line {log.KeyLine}");
    return log.Outcome == InstallOutcome.Failed ? 1 : 0;
}

static void Print(Diagnostic diagnostic) => (diagnostic.Severity == Severity.Error ? Console.Error : Console.Out).WriteLine(diagnostic);

/// <summary>Prints progress in order; the built-in Progress class would reorder messages in a console app.</summary>
sealed class Reporter : IProgress<BuildProgress>
{
    private int tenth = -1;
    private string subject = "";
    public void Report(BuildProgress value)
    {
        lock (this)
        {
            // Long work reports many times a second, as "Compressing files (12.0 of 80.0 MB)". One line for each tenth is enough.
            var at = value.Message.LastIndexOf(value.Message.StartsWith("Downloading", StringComparison.Ordinal) ? ": " : " (", StringComparison.Ordinal);
            var (now, about) = (value.Fraction is { } f ? (int)(f * 10) : -1, at > 0 ? value.Message[..at] : value.Message);
            if (about == subject && (now == tenth || at < 0)) return;
            Console.WriteLine(value.Message);
            (tenth, subject) = (now, about);
        }
    }
}

sealed class UsageException(string message) : Exception(message);

sealed class Arguments
{
    private static readonly HashSet<string> Flags = ["msi", "msix", "no-sign", "self-signed", "remove", "show", "no-network", "sandbox", "whole-folder", "download", "keep", "sign-in-myself", "turn-off", "apply", "keep-mine", "use-new", "passwords"];
    private static readonly HashSet<string> Known = [.. Flags, "name", "manufacturer", "from", "exe", "template", "inf", "out", "version", "var", "args", "vm", "checkpoint", "say", "skip", "model", "transform", "prepare", "url", "license", "id", "description", "location", "timestamp", "pfx", "thumbprint", "password", "with"];
    private readonly Queue<string> positional = new();
    private readonly List<(string Name, string Value)> options = [];

    public Arguments(string[] args)
    {
        Command = args.FirstOrDefault() ?? "";
        for (var i = 1; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) { positional.Enqueue(args[i]); continue; }
            var name = args[i][2..];
            if (!Known.Contains(name)) throw new UsageException($"Unknown option --{name}.");
            options.Add((name, Flags.Contains(name) ? "" : ++i < args.Length ? args[i] : throw new UsageException($"--{name} needs a value.")));
        }
    }

    public string Command { get; }
    public string ProjectPath { get; set; } = "";
    public string Next(string what) => positional.TryDequeue(out var value) ? value : throw new UsageException($"Missing {what}.");
    public string? NextOrNull() => positional.TryDequeue(out var value) ? value : null;
    public string? Option(string name) => options.LastOrDefault(o => o.Name == name).Value;
    public IEnumerable<string> Options(string name) => options.Where(o => o.Name == name).Select(o => o.Value);
    public bool Flag(string name) => options.Any(o => o.Name == name);
}
