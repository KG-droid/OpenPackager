using Avalonia.LogicalTree;
using Avalonia.Input;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenPackager.App.Controls;
using OpenPackager.App.Services;
using OpenPackager.App.ViewModels;
using OpenPackager.App.ViewModels.Pages;
using OpenPackager.App.Views;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Core.Signing;
using OpenPackager.App.Views.Pages;
using OpenPackager.Msi;
using OpenPackager.Msix;
using OpenPackager.Popup.Ui;
using Xunit;

[assembly: SupportedOSPlatform("windows")]

namespace OpenPackager.App.Tests;

public sealed class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new() { UseHeadlessDrawing = false });
    public static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
    /// <summary>Set to a folder to keep a picture of every page.</summary>
    public static readonly string? Shots = Environment.GetEnvironmentVariable("OPENPACKAGER_SCREENSHOTS");
}

public sealed partial class UiTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("opui-").FullName;
    public UiTests() => (AppSettings.FilePath, MirrorHistory.Folder, CompanySettings.Folder, CompanySettings.SharedPath) = (Path.Combine(folder, "settings.json"), Path.Combine(folder, "mirrors"), Path.Combine(folder, "me"), Path.Combine(folder, "app", "company.json"));
    public void Dispose() => Directory.Delete(folder, true);

    private readonly List<(MainWindow Window, MainWindowViewModel Main)> opened = [];
    private Task Run(Func<Task> test) => HeadlessApp.Session.Dispatch(async () =>
    {
        try { await test(); }
        finally
        {
            // Open windows keep rendering, which can outlast the time the test session allows for cleaning up.
            foreach (var (window, main) in opened) { main.Workspace?.Dispose(); window.DataContext = null; window.Close(); }
        }
        return 0;
    }, CancellationToken.None);

    private (MainWindow Window, MainWindowViewModel Main) Open()
    {
        var window = new MainWindow { Width = 1360, Height = 860 };
        var main = new MainWindowViewModel(window.Shell, new AppSettings());
        window.DataContext = main;
        opened.Add((window, main));
        window.Show();
        return (window, main);
    }

    private static async Task Shoot(MainWindow window, string name)
    {
        await Task.Delay(30);
        Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (HeadlessApp.Shots is { } shots) { Directory.CreateDirectory(shots); frame.Save(Path.Combine(shots, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions()); }
        // The text of a button is in line with its icon.
        foreach (var row in window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).SelectMany(b => b.GetVisualDescendants().OfType<StackPanel>()).Where(p => p.Orientation == Avalonia.Layout.Orientation.Horizontal))
            if (row.Children is [PathIcon icon, TextBlock text])
                Assert.True(Math.Abs(icon.Bounds.Center.Y - text.Bounds.Center.Y) <= 1, $"{name}: '{text.Text}' is not in line with its icon ({icon.Bounds.Center.Y} and {text.Bounds.Center.Y}).");
    }

    [Fact]
    public Task Long_work_shows_how_far_it_is() => Run(async () =>
    {
        var (window, main) = Open();
        var (reported, go) = (new TaskCompletionSource(), new TaskCompletionSource());
        var work = main.Shell.RunAsync("Building", async (progress, _) =>
        {
            progress.Report(new("Collecting files"));
            await reported.Task;
            progress.Report(new("Compressing files (31.0 of 50.0 MB)", 0.62));
            await go.Task;
        });
        var bar = window.GetVisualDescendants().OfType<ShimmerProgress>().First(b => b.DataContext is Dialog);
        await Shoot(window, "progress-unknown");
        Assert.True(bar.IsEffectivelyVisible && bar.IsIndeterminate);
        reported.SetResult();
        for (var i = 0; i < 40 && bar.IsIndeterminate; i++) await Task.Delay(25);
        Assert.Equal((false, 62), (bar.IsIndeterminate, Math.Round(bar.Value)));
        // Halfway through its glide, and then there.
        for (var i = 0; i < 12; i++) { await Task.Delay(100); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
        await Shoot(window, "progress");
        window.RequestedThemeVariant = window.RequestedThemeVariant == ThemeVariant.Dark ? ThemeVariant.Default : ThemeVariant.Dark;
        await Shoot(window, "progress-other-theme");
        window.RequestedThemeVariant = window.RequestedThemeVariant == ThemeVariant.Dark ? ThemeVariant.Default : ThemeVariant.Dark;
        go.SetResult();
        Assert.True(await work);
        Assert.False(window.Shell.HasDialog);
    });

    [Fact]
    public Task An_unexpected_error_leaves_the_window_open() => Run(async () =>
    {
        var (window, main) = Open();
        var places = 0;
        var guard = new ErrorGuard(window.Shell, () => window.IsVisible, () => { if (++places == 1) throw new InvalidOperationException("still broken"); window.UpdateLayout(); });
        Assert.True(guard.Handle(new InvalidOperationException("The list has no row 7.")));
        for (var i = 0; i < 20 && places < 2; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        // The window is put right even when that fails the first time.
        Assert.Equal(2, places);
        await Shoot(window, "error-guard");
        Assert.Equal("Something went wrong", window.Shell.Current!.Title);
        Assert.StartsWith("The list has no row 7.", window.Shell.Current.Text);
        // One message at a time, and somebody who cancels needs none.
        Assert.True(guard.Handle(new InvalidOperationException("Another one")));
        Assert.StartsWith("The list has no row 7.", window.Shell.Current.Text);
        window.Shell.Current.Buttons[0].Command.Execute(null);
        await Task.Delay(50);
        Assert.False(window.Shell.HasDialog);
        Assert.True(guard.Handle(new OperationCanceledException()));
        Assert.False(window.Shell.HasDialog);
        var log = File.ReadAllText(Errors.LogPath);
        Assert.Contains("The list has no row 7.", log);
        Assert.Contains("still broken", log);

        // A window that fails all the time is no use to anybody.
        var stays = true;
        for (var i = 0; i < 250 && stays; i++) stays = guard.Handle(new InvalidOperationException("again"));
        Assert.False(stays);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Errors.LogPath), "InvalidOperationException: again").Count);
        Assert.False(new ErrorGuard(window.Shell, () => false, () => { }).Handle(new InvalidOperationException("no window")));
        window.Shell.Current?.Dismiss();
        await Task.Delay(50);
    });

    [Fact]
    public Task The_tour_makes_a_package() => Run(async () =>
    {
        var (window, main) = Open();
        await Shoot(window, "tour-offer");
        Assert.True(main.Home.OffersTour);
        main.StartTourCommand.Execute(null);
        Assert.False(main.Home.OffersTour);
        var layer = window.GetVisualDescendants().OfType<TourLayer>().Single();
        for (var last = 0; main.Tour is { } tour;)
        {
            Assert.True(tour.Number > last, $"The tour stays at \"{tour.Title}\".");
            last = tour.Number;
            await Shoot(window, $"tour-{tour.Number:00}");
            layer.Follow();
            await Shoot(window, $"tour-{tour.Number:00}");
            // The app looks again all the time, which a slow computer needs.
            for (var i = 0; i < 40 && layer.Hole.Width <= 20; i++) { await Task.Delay(50); Dispatcher.UIThread.RunJobs(); layer.Follow(); }
            // Scrolling away does not lose the button.
            if (tour.Target == "page:setup-ui")
            {
                var list = window.GetVisualDescendants().OfType<Control>().First(c => TourLayer.GetId(c) == tour.Target).FindAncestorOfType<ScrollViewer>()!;
                list.Offset = default;
                Dispatcher.UIThread.RunJobs();
                for (var i = 0; i < 40 && list.Offset.Y == 0; i++) { layer.Follow(); await Task.Delay(50); Dispatcher.UIThread.RunJobs(); }
                Assert.True(list.Offset.Y > 0);
                layer.Follow();
            }
            Assert.True(layer.Hole is { Width: > 20, Height: > 10 }, $"Nothing to point to at \"{tour.Title}\".");
            // The control stays usable, the rest does not.
            Assert.False(layer.HitTest(layer.Hole.Center));
            if (!tour.IsAction) { tour.NextCommand.Execute(null); continue; }
            tour.DoItCommand.Execute(null);
            // Building takes a moment.
            for (var i = 0; i < 300 && main.Tour?.Number == last; i++) { await Task.Delay(50); layer.Follow(); }
        }
        var packages = Directory.GetFiles(Path.Combine(folder, "Practice", "Packages")).Select(Path.GetExtension);
        Assert.Superset(new HashSet<string?> { ".msi", ".msix" }, packages.ToHashSet());
        var model = main.Workspace!.Model;
        Assert.Equal("Practice App", model.Product.Name);
        Assert.Equal(2, model.Shortcuts.Count);

        // Going back to the start page ends it.
        main.Workspace.IsDirty = false;
        await main.GoHomeCommand.ExecuteAsync(null);
        main.StartTourCommand.Execute(null);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.Null(main.Tour);
    });

    [Fact]
    public Task Programs_can_start_at_sign_in() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        var page = main.Workspace!.Page<ShortcutsPage>()!;
        main.Workspace.NavigateTo("shortcuts");
        var before = main.Workspace.Model.Shortcuts.Count;
        page.StartAtSignInCommand.Execute(null);
        page.StartAtSignInCommand.Execute(null);
        Assert.Equal(before + 1, main.Workspace.Model.Shortcuts.Count);
        Assert.Equal("StartupFolder", page.FolderId);
        Assert.NotEmpty(page.Editor.Selected!.TargetFileId);
        await Shoot(window, "startup-item");
    });

    [Fact]
    public Task Problems_lead_to_the_box_that_fixes_them() => Run(async () =>
    {
        var (window, main) = Open();
        var project = Sample();
        project.Services[0].Name = "";
        main.Show(new ProjectDocument(project));
        var workspace = main.Workspace!;
        async Task<string?> Focused(Func<Task> act)
        {
            await act();
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
            return (window.FocusManager!.GetFocusedElement() as Visual)?.FindAncestorOfType<Field>()?.Label;
        }
        Task Go(Diagnostic problem) { workspace.OpenProblem(problem); return Task.CompletedTask; }

        // Trying to build goes to the first problem.
        project.Product.Manufacturer = "";
        workspace.NavigateTo("build");
        Assert.Equal("Manufacturer", await Focused(() => workspace.Page<BuildPage>()!.BuildCommand.ExecuteAsync(null)));
        Assert.Equal("general", workspace.CurrentPage!.Key);
        Assert.Contains("manufacturer", window.Shell.Message);
        await Shoot(window, "problem-field");

        var problems = ProjectValidator.Validate(project, workspace.Paths);
        Assert.Equal("Service name", await Focused(() => Go(problems.Single(p => p.Section == "services" && p.Severity == Severity.Error))));
        // Boxes that the filter or a closed section hides are shown first.
        workspace.Filter = PackageFormats.Msi;
        Assert.Equal("Package identity", await Focused(() => Go(new(Severity.Error, "", "general", null, PackageFormats.Msix, "Package identity"))));
        Assert.Equal("Compression", await Focused(() => Go(new(Severity.Error, "", "general", null, PackageFormats.Msi, "Compression"))));
    });

    [Fact]
    public void Every_problem_names_a_box_that_exists()
    {
        var root = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Here())))!;
        // Wine sees the computer's own files on another drive.
        if (!Directory.Exists(root)) root = "Z:" + root;
        var views = string.Concat(Directory.GetFiles(Path.Combine(root, "src", "OpenPackager.App", "Views", "Pages"), "*.axaml").Select(File.ReadAllText));
        var fields = System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Path.Combine(root, "src", "OpenPackager.Core", "Services", "ProjectValidator.cs")), "field: \"([^\"]+)\"").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.True(fields.Count > 20);
        Assert.All(fields.Where(f => f != "Ports"), f => Assert.Contains($"Label=\"{f}\"", views));
        static string Here([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
    }

    [Fact]
    public Task New_versions_are_announced() => Run(async () =>
    {
        var find = UpdateViewModel.Find;
        try
        {
            var asked = 0;
            AppRelease? latest = new(new(99, 1, 0), $"https://github.com/{UpdateCheck.Repository}/releases/tag/v99.1.0");
            UpdateViewModel.Find = () => { asked++; return Task.FromResult<AppRelease?>(latest); };
            var (window, main) = Open();
            var updates = main.Home.Updates;
            Assert.False(updates.IsAvailable);
            await updates.CheckDailyAsync();
            Assert.Contains("99.1.0", updates.Title);
            await Shoot(window, "update");
            // Once a day is enough, and the notice is still there after a restart.
            await updates.CheckDailyAsync();
            Assert.Equal(1, asked);
            Assert.True(new UpdateViewModel(window.Shell, AppSettings.Load()).IsAvailable);

            updates.SkipCommand.Execute(null);
            Assert.False(updates.IsAvailable);
            await updates.CheckCommand.ExecuteAsync(null);
            Assert.True(updates.IsAvailable);

            latest = new(UpdateCheck.Current, latest.Url);
            await updates.CheckCommand.ExecuteAsync(null);
            Assert.False(updates.IsAvailable);
            Assert.Equal("You have the latest version.", window.Shell.Message);

            // Without a connection only someone who asked hears about it.
            UpdateViewModel.Find = () => { asked++; throw new HttpRequestException(); };
            main.Settings.LastUpdateCheck = default;
            await updates.CheckDailyAsync();
            Assert.Equal("You have the latest version.", window.Shell.Message);
            await updates.CheckCommand.ExecuteAsync(null);
            Assert.Contains("could not be reached", window.Shell.Message);

            (asked, updates.Automatic) = (0, false);
            await updates.CheckDailyAsync();
            Assert.Equal(0, asked);
        }
        finally { UpdateViewModel.Find = find; }
    });

    [Fact]
    public Task The_guide_covers_every_page() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        var workspace = main.Workspace!;
        Assert.All(workspace.Groups.SelectMany(g => g.Pages), page => Assert.NotNull(Guide.Find(page.Key)));
        Assert.Equal(Guide.Topics.Count, Guide.Topics.Select(t => t.Key).Distinct().Count());
        Assert.All((ToolViewModel[])[new AssistantViewModel(main), new CaptureViewModel(main), new CompareViewModel(main), new ReviewViewModel(main), new RecordViewModel(main), new CompanyViewModel(main), new LogViewModel(main)], tool => Assert.NotNull(Guide.Find(tool.GuideKey)));

        workspace.ToggleGuideCommand.Execute(null);
        workspace.NavigateTo("services");
        await Shoot(window, "guide-panel");
        Assert.Equal("Services", workspace.GuideTopic!.Title);
        Assert.True(main.Settings.ShowGuide);

        workspace.OpenGuideCommand.Execute(null);
        var guide = Assert.IsType<GuideViewModel>(((ToolHost)main.Current).Tool);
        Assert.Equal("services", guide.Topic.Key);
        guide.SearchText = "transform";
        Assert.Equal("transform", guide.Topic.Key);
        await Shoot(window, "guide");
        guide.SearchText = "xyzzy";
        Assert.True(guide.NothingFound);
    });

    [Fact]
    public Task An_application_folder_is_shown_where_it_is_installed() => Run(async () =>
    {
        // Advanced Installer writes packages like this one.
        File.WriteAllText(Path.Combine(folder, "readme.txt"), "text");
        var project = PackageProject.CreateNew("Contoso Desk", "Contoso");
        var install = project.Directories.Single(d => d.Id == PackageProject.InstallDirId);
        (install.Id, install.ParentId, install.Name) = ("APPDIR", DirectoryExtensions.Root, "APPDIR");
        foreach (var d in project.Directories.Where(d => d.Id == "ProgramFiles64Folder").ToList()) project.Directories.Remove(d);
        var assets = project.GetOrAddChild("APPDIR", "Assets");
        foreach (var (id, directory) in new[] { ("readme.txt", "APPDIR"), ("logo.txt", assets.Id) }) project.Files.Add(new() { Id = id, Name = id, DirectoryId = directory, SourcePath = Path.Combine(folder, "readme.txt") });
        project.CustomActions.Add(new() { Id = "SET_APPDIR", Name = "SET_APPDIR", Kind = CustomActionKind.SetProperty, Source = "APPDIR", Target = @"[ProgramFilesFolder][Manufacturer]\[ProductName]", Condition = "APPDIR=\"\"", Timing = CustomActionTiming.Immediate, Sequence = CustomActionSequence.Both, Position = ActionPosition.Before, Anchor = "CostFinalize" });
        project.Formats = PackageFormats.Msi;
        var path = Path.Combine(folder, "appdir.msi");
        await new MsiBuilder().BuildAsync(project, new PathResolver(folder), new BuildOptions { OutputPath = path, Validate = false });

        var (window, main) = Open();
        main.Show(MsiDocument.Open(path));
        main.Workspace!.NavigateTo("files");
        await Shoot(window, "files-appdir");
        var page = Assert.IsType<FilesPage>(main.Workspace.CurrentPage);
        var root = Assert.Single(page.Roots);
        Assert.Equal(("Program Files (x86)", "Contoso", "Contoso Desk", "Assets"), (root.Name, root.Children[0].Name, root.Children[0].Children[0].Name, root.Children[0].Children[0].Children[0].Name));
        Assert.Equal("APPDIR", page.SelectedFolder!.Id);
        Assert.Equal(@"Program Files (x86)\Contoso\Contoso Desk", page.FolderPath);
        Assert.False(page.RenameFolderCommand.CanExecute(null));

        // The folders above are not in the package. One that gets a file joins it, and the rest stays in place.
        page.SelectedFolder = root.Children[0];
        Assert.Equal(@"Program Files (x86)\Contoso", page.FolderPath);
        Assert.False(page.RemoveFolderCommand.CanExecute(null));
        page.AddPaths([Path.Combine(folder, "readme.txt")]);
        await Shoot(window, "files-appdir-added");
        var company = Assert.Single(Assert.Single(page.Roots).Children);
        Assert.NotNull(company.Item);
        Assert.Equal("APPDIR", Assert.Single(company.Children).Id);
        Assert.Equal(1, company.FileCount);
        main.Workspace.IsDirty = false;
    });

    [Fact]
    public Task Two_folders_for_one_place_are_shown_as_one() => Run(async () =>
    {
        // InstallShield puts INSTALLDIR inside the program's folder, with the name ".".
        File.WriteAllText(Path.Combine(folder, "readme.txt"), "text");
        var project = PackageProject.CreateNew("Contoso Desk", "Contoso");
        var install = project.Directories.Single(d => d.Id == PackageProject.InstallDirId);
        var assets = project.GetOrAddChild(install.Id, "Assets");
        project.Directories.Add(new() { Id = "DESK", ParentId = install.ParentId, Name = "Desk" });
        (install.ParentId, install.Name) = ("DESK", ".");
        foreach (var (id, directory) in new[] { ("one.txt", install.Id), ("two.txt", "DESK"), ("logo.txt", assets.Id) }) project.Files.Add(new() { Id = id, Name = id, DirectoryId = directory, SourcePath = Path.Combine(folder, "readme.txt") });
        project.Formats = PackageFormats.Msi;
        var path = Path.Combine(folder, "same.msi");
        await new MsiBuilder().BuildAsync(project, new PathResolver(folder), new BuildOptions { OutputPath = path, Validate = false });

        var (window, main) = Open();
        main.Show(MsiDocument.Open(path));
        main.Workspace!.NavigateTo("files");
        await Shoot(window, "files-same");
        var page = Assert.IsType<FilesPage>(main.Workspace.CurrentPage);
        var desk = page.SelectedFolder!;
        Assert.Equal(("Desk", 2, PackageProject.InstallDirId), (desk.Name, desk.FileCount, desk.Id));
        Assert.Equal("Assets", Assert.Single(desk.Children).Name);
        Assert.Equal(["one.txt", "two.txt"], page.Rows.Select(r => r.Name));
        Assert.Same(desk, FilesPage.Find(page.Roots, "DESK"));
        main.Workspace.IsDirty = false;
    });

    [Fact]
    public Task A_link_leads_to_another_folder() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        var workspace = main.Workspace!;
        workspace.NavigateTo("links", "n1");
        var page = Assert.IsType<LinksPage>(workspace.CurrentPage);
        Assert.Contains("ProgramData", page.Summary);
        await Shoot(window, "links");
        page.Editor.AddCommand.Execute(null);
        var link = page.Editor.Selected!;
        (link.Kind, link.Name, link.Target) = (LinkKind.FileLink, "current.xml", @"..\settings.xml");
        page.FolderId = "WindowsVolume";
        Assert.Contains(workspace.Model.Directories, d => d.Id == "WindowsVolume");
        Assert.False(page.IsFolder);
        await Shoot(window, "links-file");
        link.Name = "";
        await Task.Delay(900, TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(workspace.Problems, d => d.Section == "links");
    });

    /// <summary>A font with a name and nothing else.</summary>
    private static byte[] Font(string name) =>
    [
        0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, .. "name"u8, 0, 0, 0, 0, 0, 0, 0, 28, 0, 0, 0, 0,
        0, 0, 0, 1, 0, 18, 0, 3, 0, 1, 4, 9, 0, 4, 0, (byte)(name.Length * 2), 0, 0, .. System.Text.Encoding.BigEndianUnicode.GetBytes(name)
    ];

    [Fact]
    public Task Fonts_extensions_and_closing_help_with_their_forms() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        var workspace = main.Workspace!;
        T Page<T>(string key) where T : PageViewModel { workspace.NavigateTo(key); return Assert.IsType<T>(workspace.CurrentPage); }

        var fonts = Page<FontsPage>("fonts");
        Assert.Equal(1, fonts.Count);
        fonts.Reveal("font");
        Assert.Equal("Programs show it as Contoso Sans.", fonts.Details);
        fonts.Editor.RemoveCommand.Execute(null);
        Assert.True(fonts.Editor.IsEmpty);
        Assert.NotEmpty(workspace.Model.Files);
        await Shoot(window, "fonts-none");

        var extensions = Page<BrowserExtensionsPage>("extensions");
        extensions.Reveal("x1");
        var item = extensions.Editor.Selected!;
        item.ExtensionId = "https://microsoftedge.microsoft.com/addons/detail/contoso-tools/" + new string('a', 32);
        Assert.Equal((new string('a', 32), "Contoso tools", ExtensionSource.EdgeAddons, false, true), (item.ExtensionId, item.Name, item.Source, item.InChrome, item.InEdge));
        item.Source = ExtensionSource.File;
        await Shoot(window, "extensions-file");
        Assert.True(extensions.IsFile);

        var closing = Page<ClosingPage>("closing");
        Assert.True(closing.AsksNobody && !closing.AsksFirst);
        closing.Reveal("k2");
        Assert.False(closing.IsProgram);
        await Shoot(window, "closing-service");
        closing.OpenWarningCommand.Execute(null);
        var warning = Assert.IsType<UserWarningPage>(workspace.CurrentPage);
        Assert.Contains("winword.exe", warning.ClosingText);
        workspace.Model.Warning.Enabled = true;
        await Shoot(window, "warning-with-closing");
        warning.OpenClosingCommand.Execute(null);
        Assert.True(closing.AsksFirst && !closing.AsksNobody);
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        await Shoot(window, "closing-dark");
        Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
    });

    /// <summary>Right-clicks the middle of a row and presses an entry of the menu that opens.</summary>
    private static void ChooseFromRowMenu(MainWindow window, Control row, string entry)
    {
        var point = row.TranslatePoint(new Point(Math.Min(60, row.Bounds.Width / 2), row.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        var menu = row.GetSelfAndVisualAncestors().OfType<Control>().Select(c => c.ContextMenu).First(m => m is not null)!;
        Assert.True(menu.IsOpen);
        var item = menu.Items.OfType<MenuItem>().Single(i => (string?)i.Header == entry);
        Assert.True(item is { IsVisible: true, IsEnabled: true });
        item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public Task Rows_can_be_removed_with_a_right_click() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        var workspace = main.Workspace!;
        async Task Remove<T>(string page, Func<PackageProject, int> count, Func<T, bool> which, string entry = "Remove") where T : Control
        {
            workspace.NavigateTo(page);
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(30);
            Dispatcher.UIThread.RunJobs();
            var before = count(workspace.Model);
            ChooseFromRowMenu(window, window.GetVisualDescendants().OfType<T>().First(r => r.IsEffectivelyVisible && which(r)), entry);
            Assert.True(before - 1 == count(workspace.Model), page);
        }
        await Remove<ListBoxItem>("extensions", m => m.BrowserExtensions.Count, r => r.DataContext is BrowserExtensionItem);
        await Remove<ListBoxItem>("certificates", m => m.Certificates.Count, r => r.DataContext is CertificateItem);
        await Remove<ListBoxItem>("services", m => m.Services.Count, r => r.DataContext is ServiceItem);
        // The row under the mouse goes, not the one that was selected.
        workspace.NavigateTo("shortcuts");
        workspace.CurrentPage!.Reveal("s1");
        await Remove<ListBoxItem>("shortcuts", m => m.Shortcuts.Count, r => r.DataContext is ShortcutItem { Id: "s2" });
        Assert.Equal("s1", workspace.Model.Shortcuts.Single().Id);
        await Remove<LongTreeItem>("registry", m => m.Registry.Count(r => r.Id == "r3"), r => r.DataContext is TreeRow { Node.Name: "Servers" });
        workspace.NavigateTo("registry");
        workspace.CurrentPage!.Reveal("r1");
        await Remove<DataGridRow>("registry", m => m.Registry.Count, r => r.DataContext is RegistryItem { Id: "r2" });
        Assert.Equal("r1", workspace.Model.Registry.Single().Id);

        // Beside the rows there is nothing to remove.
        workspace.NavigateTo("shortcuts");
        Dispatcher.UIThread.RunJobs();
        var list = window.GetVisualDescendants().OfType<ListBox>().First(l => l.IsEffectivelyVisible && l.ContextMenu is not null);
        var empty = list.TranslatePoint(new Point(60, list.Bounds.Height - 12), window)!.Value;
        window.MouseDown(empty, MouseButton.Right);
        window.MouseUp(empty, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        Assert.False(list.ContextMenu!.IsOpen);
    });

    [Fact]
    public Task The_folder_pane_can_be_made_wider() => Run(async () =>
    {
        var (window, main) = Open();
        var project = Sample();
        var deep = project.GetOrAddDirectory(@"INSTALLDIR\Resources and templates of the program\Another folder with quite a long name");
        for (var i = 0; i < 3; i++) project.Files.Add(new() { Id = "deep" + i, Name = $"deep{i}.txt", DirectoryId = deep.Id, SourcePath = Path.Combine(folder, "readme.txt") });
        main.Show(new ProjectDocument(project));
        main.Workspace!.NavigateTo("files");
        await Shoot(window, "files-narrow-pane");
        var view = window.GetVisualDescendants().OfType<OpenPackager.App.Views.Pages.FilesView>().Single();
        var tree = view.GetVisualDescendants().OfType<LongTree>().First();
        // Nothing sticks out: the count of files at the end of every row is inside the pane.
        foreach (var row in tree.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible))
            Assert.True(row.TranslatePoint(new Point(row.Bounds.Width, 0), tree)!.Value.X <= tree.Bounds.Width + 0.5, row.Text);
        var splitter = view.GetVisualDescendants().OfType<GridSplitter>().First();
        var before = tree.Bounds.Width;
        var from = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, 200), window)!.Value;
        window.MouseDown(from, MouseButton.Left);
        for (var x = 10; x <= 120; x += 10) window.MouseMove(from + new Point(x, 0));
        window.MouseUp(from + new Point(120, 0), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.InRange(tree.Bounds.Width - before, 100, 125);
        await Shoot(window, "files-wide-pane");
        // It stays like that on the next visit.
        var wide = tree.Bounds.Width;
        main.Workspace.NavigateTo("general");
        Dispatcher.UIThread.RunJobs();
        main.Workspace.NavigateTo("files");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(wide, window.GetVisualDescendants().OfType<OpenPackager.App.Views.Pages.FilesView>().Single().GetVisualDescendants().OfType<LongTree>().First().Bounds.Width, 1.0);
        Assert.Single(main.Settings.PaneWidths);
    });

    [Fact]
    public Task A_COM_library_says_what_it_registers() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        main.Workspace!.NavigateTo("com");
        var page = Assert.IsType<ComLibrariesPage>(main.Workspace.CurrentPage);
        page.Reveal("m1");
        Assert.Contains(page.Files, f => f.Name == "Contoso.dll");
        Assert.DoesNotContain(page.Files, f => f.Name == "readme.txt");
        await page.LookCommand.ExecuteAsync(null);
        Assert.Contains("Scripting.FileSystemObject", page.Found);
        await Shoot(window, "com");
        page.Editor.Selected!.Method = ComRegistration.SelfRegister;
        Assert.Equal((false, ""), (page.CanLook, page.Found));
        page.Editor.Selected.FileId = main.Workspace.ProgramChoices[0].Id;
        Assert.True(page.IsProgram);
        await Shoot(window, "com-program");
    });

    [Fact]
    public Task An_extension_comes_from_the_address_that_was_copied_in_the_store() => Run(async () =>
    {
        var (window, _) = Open();
        // The real one would open a browser.
        var main = new MainWindowViewModel(new PickingShell(folder, _ => 0), new AppSettings());
        window.DataContext = main;
        opened.Add((window, main));
        main.Show(new ProjectDocument(Sample()));
        main.Workspace!.NavigateTo("extensions");
        await Shoot(window, "extensions-list");
        var page = Assert.IsType<BrowserExtensionsPage>(main.Workspace.CurrentPage);
        var clipboard = "https://chromewebstore.google.com/detail/old-one/" + new string('b', 32);
        page.ReadClipboard = () => Task.FromResult<string?>(clipboard);
        // An address that was already there says nothing.
        await page.ReturnedAsync();
        Assert.Single(main.Workspace.Model.BrowserExtensions);
        var button = window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "Open" && b.IsEffectivelyVisible);
        button.Flyout!.ShowAt(button);
        await Shoot(window, "extensions-find");
        button.Flyout.Hide();
        await page.BrowseCommand.ExecuteAsync(ExtensionSource.EdgeAddons);
        await page.ReturnedAsync();
        Assert.Single(main.Workspace.Model.BrowserExtensions);
        clipboard = "https://microsoftedge.microsoft.com/addons/detail/contoso-tools/" + new string('a', 32);
        await page.ReturnedAsync();
        var added = main.Workspace.Model.BrowserExtensions[^1];
        Assert.Equal((new string('a', 32), "Contoso tools", ExtensionSource.EdgeAddons, false, true), (added.ExtensionId, added.Name, added.Source, added.InChrome, added.InEdge));
        Assert.Same(added, page.Editor.Selected);
        await page.ReturnedAsync();
        Assert.Equal(2, main.Workspace.Model.BrowserExtensions.Count);
        Assert.Equal("https://chromewebstore.google.com/search/ad%20blocker?itemTypes=EXTENSION", BrowserExtensions.SearchPage(ExtensionSource.ChromeWebStore, " ad blocker "));
    });

    [Fact]
    public Task General_explains_the_product_code() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        var page = Assert.IsType<GeneralPage>(main.Workspace!.CurrentPage);
        page.Msi.ProductCode = "";
        Assert.Contains("a new version replace", page.ProductCodeHint);
        Dispatcher.UIThread.RunJobs();
        window.GetVisualDescendants().OfType<Expander>().First(e => (string?)e.Header == "More MSI settings").IsExpanded = true;
        await Shoot(window, "general-more");
        page.NewProductCodeCommand.Execute(null);
        Assert.True(page.HasFixedProductCode);
        page.ClearProductCodeCommand.Execute(null);
        Assert.False(page.HasFixedProductCode);
    });

    private PackageProject Sample()
    {
        var app = Directory.CreateDirectory(Path.Combine(folder, "publish")).FullName;
        foreach (var (name, size) in new[] { ("Contoso.exe", 151_000), ("Contoso.dll", 420_000), ("Contoso.Core.dll", 1_310_000), ("ContosoSync.exe", 98_000), ("appsettings.json", 640), ("de/Contoso.resources.dll", 18_000) })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(app, name))!);
            File.WriteAllBytes(Path.Combine(app, name), new byte[size]);
        }
        File.WriteAllText(Path.Combine(folder, "readme.txt"), "Hello");
        var p = PackageProject.CreateNew("Contoso Desk", "Contoso");
        p.Product.Version = "2.4.0";
        var source = new FolderSource { Id = "AppFiles", SourceFolder = app, DirectoryId = "INSTALLDIR" };
        p.FolderSources.Add(source);
        var (exe, sync) = (ProjectResolver.FolderFileId(source, "Contoso.exe"), ProjectResolver.FolderFileId(source, "ContosoSync.exe"));
        p.Files.Add(new() { Id = "readme.txt", Name = "readme.txt", DirectoryId = "INSTALLDIR", SourcePath = Path.Combine(folder, "readme.txt") });
        p.GetOrAddDirectory(@"CommonAppDataFolder\Contoso\Logs");
        p.Features.Add(new() { Id = "Sync", Title = "Background sync", Description = "Keeps documents up to date." });
        p.Registry.Add(new() { Id = "r1", Key = @"SOFTWARE\Contoso\Desk", Name = "InstallPath", Value = "[INSTALLDIR]" });
        p.Registry.Add(new() { Id = "r2", Key = @"SOFTWARE\Contoso\Desk", Name = "Telemetry", Type = RegistryValueType.DWord, Value = "0" });
        p.Registry.Add(new() { Id = "r3", Key = @"SOFTWARE\Contoso\Desk\Servers", Name = "Hosts", Type = RegistryValueType.MultiString, Value = "one.contoso.com\ntwo.contoso.com" });
        p.Shortcuts.Add(new() { Id = "s1", Name = "Contoso Desk", DirectoryId = p.GetOrAddDirectory("ProgramMenuFolder").Id, TargetFileId = exe, Description = "Open your documents" });
        p.Shortcuts.Add(new() { Id = "s2", Name = "Contoso Help", DirectoryId = p.GetOrAddDirectory(@"ProgramMenuFolder\Contoso").Id, CustomTarget = "https://contoso.com/help" });
        p.Services.Add(new() { Id = "ContosoSync", Name = "ContosoSync", DisplayName = "Contoso Sync", FileId = sync, Description = "Keeps documents up to date." });
        p.Environment.Add(new() { Id = "e1", Name = "PATH", Value = "[INSTALLDIR]", Action = EnvironmentAction.Append });
        p.ScheduledTasks.Add(new() { Id = "t1", Name = "Contoso cleanup", FileId = exe, Arguments = "/cleanup", Trigger = TaskTrigger.Weekly });
        p.FirewallRules.Add(new() { Id = "f1", Name = "Contoso Sync", FileId = sync, Ports = "8443", OnPublic = false });
        File.WriteAllBytes(Path.Combine(folder, "ContosoSans.ttf"), Font("Contoso Sans"));
        p.Files.Add(new() { Id = "font", Name = "ContosoSans.ttf", DirectoryId = p.GetOrAddDirectory("FontsFolder").Id, SourcePath = Path.Combine(folder, "ContosoSans.ttf") });
        p.BrowserExtensions.Add(new() { Id = "x1", Name = "Contoso Clipper", ExtensionId = "ddkjiahejlhfcafbddmgiahcphecmpfh" });
        File.Copy(Path.Combine(Environment.SystemDirectory, "scrrun.dll"), Path.Combine(folder, "scrrun.dll"), true);
        p.Files.Add(new() { Id = "comdll", Name = "scrrun.dll", DirectoryId = "INSTALLDIR", SourcePath = Path.Combine(folder, "scrrun.dll") });
        p.ComLibraries.Add(new() { Id = "m1", FileId = "comdll" });
        p.Links.Add(new() { Id = "n1", DirectoryId = "INSTALLDIR", Name = "Data", Target = @"[CommonAppDataFolder]Contoso\Desk" });
        p.Closing.Add(new() { Id = "k1", Name = "winword.exe" });
        p.Closing.Add(new() { Id = "k2", Kind = ClosingKind.Service, Name = "Spooler" });
        p.Prerequisites.Add(PrerequisitePresets.For(PackageArchitecture.X64)[1]);
        p.Users.Add(new() { Id = "u1", Name = "svc_contoso", FullName = "Contoso service", Password = "[USERPASSWORD]", Groups = "Users" });
        p.LaunchConditions.Add(new() { Id = "l1", Condition = "Installed OR VersionNT64", Message = "[ProductName] needs a 64-bit version of Windows." });
        p.Properties.Add(new() { Id = "REBOOT", Name = "REBOOT", Value = "ReallySuppress" });
        p.CustomActions.Add(new() { Id = "Warmup", Name = "Warmup", Kind = CustomActionKind.PowerShell, Target = "& \"[INSTALLDIR]Contoso.exe\" /warmup" });
        p.FileAssociations.Add(new() { Id = "a1", Extension = "contoso", Description = "Contoso document", FileId = exe });
        p.Applications.Add(new() { Id = "App", DisplayName = "Contoso Desk", FileId = exe });
        p.Certificates.Add(new() { Id = "c1", SourcePath = "contoso-root.cer" });
        return p;
    }

    [Fact]
    public Task Two_packages_can_be_compared() => Run(async () =>
    {
        var (window, main) = Open();
        var project = Sample();
        project.Certificates.Clear();
        project.Msi.Compression = CabCompression.MsZip;
        var (old, now) = (Path.Combine(folder, "Contoso-2.4.0.msi"), Path.Combine(folder, "Contoso-2.5.0.msi"));
        await new MsiBuilder().BuildAsync(project, new PathResolver(folder), new BuildOptions { OutputPath = old, Sign = false });
        project.Product.Version = "2.5.0";
        project.Services[0].Start = ServiceStart.Manual;
        project.Registry.RemoveAt(1);
        project.Shortcuts[0].Name = "Contoso";
        project.Msi.ProductCode = "";
        File.WriteAllText(Path.Combine(folder, "publish", "appsettings.json"), "{ \"telemetry\": false }");
        File.WriteAllText(Path.Combine(folder, "publish", "Contoso.Export.dll"), "new");
        await new MsiBuilder().BuildAsync(project, new PathResolver(folder), new BuildOptions { OutputPath = now, Sign = false });
        await main.OpenAsync(now);
        var workspace = main.Workspace!;
        workspace.Page<BuildPage>()!.CompareCommand.Execute(null);
        var tool = Assert.IsType<CompareViewModel>(Assert.IsType<ToolHost>(main.Current).Tool);
        Assert.Equal(now, tool.After);
        tool.Before = old;
        await tool.CompareAsync();
        await Shoot(window, "60-compare");
        Assert.True(tool.HasChanges);
        Assert.Contains(tool.Rows, r => r.Change?.Name.EndsWith("Contoso.Export.dll", StringComparison.Ordinal) == true);
        tool.Search = "telemetry";
        Assert.Equal(2, tool.Rows.Count);
        // The package stays open behind the tool.
        Assert.Same(workspace, main.Workspace);
        main.CloseTool();
        Assert.Same(workspace, main.Current);
    });

    [Fact]
    public Task A_transform_is_reviewed_against_a_new_version() => Run(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows Installer.");
        var (window, main) = Open();
        var project = Sample();
        project.Certificates.Clear();
        project.ComLibraries.Clear();
        project.Msi.Compression = CabCompression.MsZip;
        project.Properties.Add(new() { Id = "SERVER", Name = "SERVER", Value = "old.contoso.com" });
        project.Registry.Add(new() { Id = "upd", Key = "Software\\Contoso\\Desk", Name = "AutoUpdate", Value = "1" });
        var (old, mine, now) = (Path.Combine(folder, "desk-1.msi"), Path.Combine(folder, "customized.msi"), Path.Combine(folder, "desk-2.msi"));
        await new MsiBuilder().BuildAsync(project, new PathResolver(folder), new BuildOptions { OutputPath = old, Sign = false });
        using (var document = MsiDocument.Open(old))
        {
            document.Model.Properties.Single(p => p.Name == "SERVER").Value = "ours.example.com";
            document.Model.Properties.Add(new() { Id = "LICENSEKEY", Name = "LICENSEKEY", Value = "ABC-123" });
            document.Model.Registry.Single(r => r.Name == "AutoUpdate").Value = "0";
            document.Save(mine);
        }
        project.Product.Version = "2.5.0";
        project.Msi.ProductCode = "";
        project.Properties.Single(p => p.Name == "SERVER").Value = "cloud.contoso.com";
        project.Properties.Add(new() { Id = "CHANNEL", Name = "CHANNEL", Value = "stable" });
        project.Registry.Remove(project.Registry.Single(r => r.Name == "AutoUpdate"));
        await new MsiBuilder().BuildAsync(project, new PathResolver(folder), new BuildOptions { OutputPath = now, Sign = false });

        main.ReviewCommand.Execute(null);
        var tool = Assert.IsType<ReviewViewModel>(Assert.IsType<ToolHost>(main.Current).Tool);
        await Shoot(window, "61-review-empty");
        Assert.False(tool.SaveCommand.CanExecute(null));
        (tool.OldMsi, tool.Transform, tool.NewMsi) = (old, Path.Combine(folder, "desk.mst"), now);
        tool.Show(TransformReview.Compare(old, mine, now));
        await Shoot(window, "62-review");
        Assert.Equal((2, "To check"), (tool.Open, tool.View));
        Assert.False(tool.SaveCommand.CanExecute(null));
        var server = tool.Lines.Select(l => l.Row).OfType<ReviewRow>().Single(r => r.Title == "SERVER");
        Assert.Equal(("old.contoso.com", "ours.example.com", "cloud.contoso.com"), (server.Old, server.MineText, server.New));
        // The choice is made by pressing it.
        var choices = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.IsEffectivelyVisible && l.DataContext == server);
        choices.SelectedItem = server.KeepText;
        await Shoot(window, "63-review-edit");
        Assert.True(server.CanEditValue);
        window.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsEffectivelyVisible && t.DataContext == server).Text = "ours2.example.com";
        Assert.Equal("ours2.example.com", server.Item.Edited);
        tool.KeepAllCommand.Execute(null);
        Assert.True(tool.SaveCommand.CanExecute(null));
        tool.View = "All changes";
        await Shoot(window, "64-review-all");
        Assert.Contains(tool.Lines, l => l.Row?.Title == "LICENSEKEY");
        tool.View = "New in this version";
        await Shoot(window, "65-review-new");
        Assert.Contains(tool.Lines, l => l.News?.Title == "CHANNEL");
        main.CloseTool();
    });

    [Fact]
    public Task Recorded_choices_become_a_transform() => Run(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows Installer.");
        var (window, main) = Open();
        var project = Sample();
        project.Certificates.Clear();
        project.ComLibraries.Clear();
        project.Msi.Compression = CabCompression.MsZip;
        project.Properties.Add(new() { Id = "SENDREPORTS", Name = "SENDREPORTS", Value = "1" });
        var msi = Path.Combine(folder, "desk.msi");
        await new MsiBuilder().BuildAsync(project, new PathResolver(folder), new BuildOptions { OutputPath = msi, Sign = false });
        main.RecordCommand.Execute(null);
        var tool = Assert.IsType<RecordViewModel>(Assert.IsType<ToolHost>(main.Current).Tool);
        Assert.False(tool.StartCommand.CanExecute(null));
        tool.Package = msi;
        Assert.True(tool.StartCommand.CanExecute(null));
        await Shoot(window, "66-record");
        tool.Show(new Recording(true,
        [
            new(false, "INSTALLDIR", "C:\\Program Files\\Contoso Desk\\", "D:\\Apps\\Desk\\", false, true, "Install to"),
            new(false, "SENDREPORTS", "1", null, false, true, "Send reports"),
            new(false, "DBPASSWORD", null, "hush", true, true, "Database password"),
            new(false, "FOUNDSERVER", null, "PC-17", false, false, "")
        ]));
        await Shoot(window, "67-recorded");
        Assert.Equal([true, true, false, false], tool.Rows.Select(r => r.IsIncluded));
        Assert.DoesNotContain("hush", tool.Rows[2].After);
        await tool.CreateCommand.ExecuteAsync(null);
        await Shoot(window, "68-recorded-transform");
        var model = main.Workspace!.Model;
        Assert.Equal(DocumentKind.Transform, main.Workspace.Document.Kind);
        Assert.Equal("D:\\Apps\\Desk\\", model.Properties.Single(p => p.Name == "INSTALLDIR").Value);
        Assert.DoesNotContain(model.Properties, p => p.Name is "SENDREPORTS" or "DBPASSWORD");
        Assert.True(main.Workspace.IsDirty);
    });

    [Fact]
    public Task A_log_shows_why_setup_failed() => Run(async () =>
    {
        var (window, main) = Open();
        var path = Path.Combine(folder, "install.log");
        var filler = string.Join("\n", Enumerable.Range(0, 200).Select(i => $"MSI (s) (A4:B8) [10:21:30:{i:000}]: Executing op: FileCopy(SourceName=file{i}.dll,DestName=file{i}.dll,Attributes=512)"));
        File.WriteAllText(path, $"""
            Property(S): ProductName = Contoso Desk
            Property(S): ProductVersion = 2.4.0
            Action start 10:21:28: INSTALL.
            Action start 10:21:28: LaunchConditions.
            Action ended 10:21:28: LaunchConditions. Return value 1.
            Action start 10:21:29: InstallFiles.
            {filler}
            Action ended 10:21:41: InstallFiles. Return value 1.
            Action start 10:21:41: StartServices.
            MSI (s) (A4:B8) [10:22:11:200]: Product: Contoso Desk -- Error 1920. Service 'Contoso Sync' (ContosoSync) failed to start.  Verify that you have sufficient privileges to start system services.
            {filler}
            Action ended 10:22:11: StartServices. Return value 3.
            Action ended 10:22:12: INSTALL. Return value 3.
            MSI (s) (A4:B8) [10:22:12:100]: MainEngineThread is returning 1603
            """, System.Text.Encoding.Unicode);
        await main.ShowLogAsync(path);
        var tool = Assert.IsType<LogViewModel>(Assert.IsType<ToolHost>(main.Current).Tool);
        Assert.True(tool.Failed);
        Assert.Equal("1920", tool.Log!.Explanations.Single().Code);
        await Shoot(window, "61-log");
        var editor = window.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().Single();
        Assert.Contains("Error 1920", editor.SelectedText);
        tool.SelectedStep = tool.Steps.Single(s => s.Step.Name == "InstallFiles");
        await Shoot(window, "62-log-step");
        Assert.StartsWith("Action start 10:21:29", editor.SelectedText);
    });

    [Fact]
    public Task Capture_shows_what_was_added() => Run(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs the registry.");
        var (window, main) = Open();
        var programs = Directory.CreateDirectory(Path.Combine(folder, "programs")).FullName;
        var tool = main.ShowTool(new CaptureViewModel(main, new([programs], [], [], []), Path.Combine(folder, "before.bin")));
        await Shoot(window, "70-capture");
        tool.Picker.Machines = [new("Windows 11 test", "Off", ["Clean", "With Office"])];
        tool.Picker.Machine = tool.Picker.Machines[0];
        tool.IsHyperV = true;
        await Shoot(window, "75-capture-hyperv");
        tool.Picker.Machines = [new("Windows 11 test", "Off", ["Clean", "With Office"]), new("Other", "Off", ["Fresh"])];
        tool.Picker.Machine = tool.Picker.Machines[1];
        await Shoot(window, "75-capture-hyperv");
        Assert.Equal("Fresh", tool.Picker.Checkpoint);
        tool.IsComputer = true;
        await tool.StartCommand.ExecuteAsync(null);
        Assert.True(tool.IsInstalling);
        await Shoot(window, "71-capture-wait");
        Directory.CreateDirectory(Path.Combine(programs, "Contoso"));
        File.WriteAllText(Path.Combine(programs, "Contoso", "app.exe"), "x");
        await tool.FinishCommand.ExecuteAsync(null);
        var row = Assert.Single(tool.Rows);
        Assert.Equal("1 file", row.Detail);
        row.IsOpen = true;
        await Shoot(window, "72-capture-review");
        tool.RestartCommand.Execute(null);
        Assert.True(tool.IsStarting);
    });

    [Fact]
    public Task A_test_can_run_in_a_virtual_machine() => Run(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Looks for Hyper-V.");
        var (window, main) = Open();
        var setup = new TestSetup(main.Shell, main.Settings, @"C:\Packages\Contoso Notes-1.0.0-x64.msi", sandbox: true, hyperV: true);
        var answer = main.Shell.ShowAsync("Test Contoso Notes-1.0.0-x64.msi", setup, "Test");
        await Shoot(window, "76-test");
        Assert.True(setup.CanConfirm);
        setup.IsHyperV = true;
        Assert.False(setup.CanConfirm);
        setup.Picker.NeedsRights = true;
        await Shoot(window, "77-test-rights");
        setup.Picker.NeedsRights = false;
        setup.Picker.Machines = [new("Windows 10", "Off", []), new("Windows 11 test", "Off", ["With Office", "Clean"])];
        setup.Picker.Machine = setup.Picker.Machines[1];
        setup.Picker.Checkpoint = "Clean";
        await Shoot(window, "78-test-hyperv");
        Assert.True(setup.CanConfirm);
        window.GetVisualDescendants().OfType<Button>().Single(b => b.Content is "Test" && b.IsDefault).Command!.Execute(null);
        Assert.True(await answer);

        // A machine that does not accept the password.
        var signIn = setup.Picker.AskToSignIn("The virtual machine did not accept the user name or password.");
        await Shoot(window, "78b-sign-in");
        window.GetVisualDescendants().OfType<Button>().Single(b => b.Content is "Sign in myself" && b.IsEffectivelyVisible).Command!.Execute(null);
        Assert.Equal(OpenPackager.Core.Capture.MachineAnswer.SignInMyself, await signIn);
        Assert.Equal(new OpenPackager.Core.Capture.MachineUse("Windows 11 test", "Clean", true, true), setup.Picker.Use);

        // The next test starts with the same choice.
        setup.Picker.Remember();
        var next = new MachinePicker(main.Shell, main.Settings) { Machines = setup.Picker.Machines };
        next.Machine = next.Machines[1];
        Assert.Equal("Clean", next.CheckpointName);
        next.Checkpoint = MachinePicker.AsItIs;
        Assert.Equal(("", ""), (next.CheckpointName, next.Warning));

        // Afterwards the program stays there until the user is done.
        main.Show(new ProjectDocument(Sample()));
        main.Workspace!.NavigateTo("build");
        var kept = new List<bool>();
        OpenMachineTest Finished(bool failed) => new(main, "Contoso Notes-1.0.0-x64.msi", "Windows 11 test", "Clean", failed, (keep, _) => { kept.Add(keep); return Task.FromResult("Windows 11 test is back to how it was, and it is not running."); });
        main.MachineTest = Finished(false);
        await Shoot(window, "79-test-open");
        Button Find(string text) => window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == text && b.IsEffectivelyVisible);
        Find("Put the machine back").Command!.Execute(null);
        await Task.Delay(50);
        Assert.False(main.HasMachineTest);
        main.MachineTest = Finished(true);
        await Shoot(window, "80-test-failed");
        Find("Keep it").Command!.Execute(null);
        await Task.Delay(50);
        Assert.Equal([false, true], kept);
    });

    /// <summary>Answers with what the test prepared.</summary>
    private sealed class StandInModel(string answer) : OpenPackager.Assistant.ITextModel
    {
        public TaskCompletionSource Gate { get; } = new();
        public async IAsyncEnumerable<string> WriteAsync(string system, string user, string grammar, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken) { await Gate.Task.WaitAsync(cancellationToken); yield return answer; }
    }

    [Fact]
    public Task Assistant_turns_words_into_a_plan() => Run(async () =>
    {
        var (window, main) = Open();
        Sample();
        var model = new StandInModel("""{"topic":"change","changes":{"name":"Contoso Desk","publisher":"Contoso","version":"2.4.0","format":"both","installFor":"everyone","mainProgram":"Contoso.exe","addShortcuts":[{"program":"Contoso.exe","name":"Contoso Desk","place":"startmenu"},{"program":"Contoso.exe","name":"Contoso Desk","place":"desktop"}],"addServices":[{"program":"ContosoSync.exe","name":"Contoso Sync","start":"automatic"}],"addFileTypes":[{"extension":"cdoc","program":"Contoso.exe"}],"addToPath":false,"wizard":true,"license":"","addNeeds":["WebView2"]},"unclear":""}""");
        var tool = main.ShowTool(new AssistantViewModel(main) { Runner = new(main.Settings, main.Shell) { Models = [new("test", "Test model 4B", "Good answers on most computers.", "https://example.com/x", 2_500_000_000, new string('a', 64), 8, "Apache 2.0")] } });
        tool.Runner.Choice = tool.Runner.Models[0];
        await Shoot(window, "76-assistant");
        tool = main.ShowTool(new AssistantViewModel(main, model) { Folder = Path.Combine(folder, "publish") });
        await tool.StartCommand.ExecuteAsync(null);
        Assert.True(tool.IsTalking);
        Assert.False(tool.CreateProjectCommand.CanExecute(null));
        tool.Input = "It's Contoso Desk by Contoso. Contoso.exe is the app, the sync one runs in the background. Also on the desktop please, and it opens .cdoc files.";
        var answer = tool.SendCommand.ExecuteAsync(null);
        await Shoot(window, "77-assistant-thinking");
        model.Gate.SetResult();
        await answer;
        await Shoot(window, "78-assistant-plan");
        Assert.Contains(tool.Plan, l => l.Value == ".cdoc opens with Contoso.exe");
        Assert.True(tool.CreateProjectCommand.CanExecute(null));
        tool.UndoCommand.Execute(null);
        Assert.DoesNotContain(tool.Plan, l => l.What == "Service");
    });

    [Fact]
    public Task The_assistant_remembers_the_model() => Run(async () =>
    {
        var (_, main) = Open();
        main.Settings.AssistantChoice = main.Settings.AssistantModel = "";
        ModelRunner Another() => new(AppSettings.Load(), main.Shell);
        var runner = new ModelRunner(main.Settings, main.Shell);
        // A suggestion is not a choice, so it can change with a new version or a download.
        Assert.Equal("", main.Settings.AssistantChoice);
        foreach (var model in runner.Models.Concat(runner.Models.Take(1)))
        {
            runner.Choice = model;
            Assert.Equal((model.Id, false), (Another().Choice!.Id, Another().UseOwnModel));
        }
        // The list of a page that is closed loses its selection.
        runner.Choice = null;
        Assert.Equal(runner.Models[0].Id, Another().Choice!.Id);

        var own = Path.Combine(folder, "own.gguf");
        File.WriteAllText(own, "x");
        (runner.OwnModel, runner.UseOwnModel) = (own, true);
        Assert.Equal((own, true), (Another().OwnModel, Another().UseOwnModel));

        // The assistant next to an open package goes along with what was chosen elsewhere.
        main.Show(new ProjectDocument(Sample()));
        var beside = main.Workspace!.Assistant!.Runner;
        Assert.True(beside.UseOwnModel);
        runner.Choice = runner.Models[^1];
        runner.UseOwnModel = false;
        main.Workspace.ToggleAssistantCommand.Execute(null);
        Assert.Equal((runner.Models[^1].Id, false, own), (beside.Choice!.Id, beside.UseOwnModel, beside.OwnModel));

        // That one is not on this computer, so there is still something to decide.
        Assert.True(beside.ShowsModels);
        Assert.False(main.Workspace.Assistant.IsTalking);

        runner.UseOwnModel = true;
        File.Delete(own);
        Assert.False(Another().UseOwnModel);
        // What the version before this one wrote.
        File.WriteAllText(own, "x");
        (main.Settings.AssistantChoice, main.Settings.AssistantModel) = ("", own);
        main.Settings.Save();
        Assert.True(Another().UseOwnModel);
        await Task.CompletedTask;
    });

    [Fact]
    public Task A_known_model_starts_without_a_question() => Run(async () =>
    {
        var (window, main) = Open();
        var own = Path.Combine(folder, "My model.gguf");
        File.WriteAllText(own, "x");
        (main.Settings.AssistantChoice, main.Settings.AssistantModel) = (AppSettings.OwnAssistantModel, own);
        // Every new project goes straight to the conversation.
        for (var project = 0; project < 2; project++)
        {
            main.Show(new ProjectDocument(Sample()));
            var workspace = main.Workspace!;
            workspace.Assistant = new(workspace, new(main.Settings, main.Shell, new StandInModel("{}")));
            workspace.ToggleAssistantCommand.Execute(null);
            for (var i = 0; i < 50 && !workspace.Assistant.IsTalking; i++) await Task.Delay(20);
            Assert.True(workspace.Assistant.IsTalking);
        }
        await Shoot(window, "100-assistant-known-model");
        var assistant = main.Workspace!.Assistant!;
        await assistant.ChangeModelCommand.ExecuteAsync(null);
        Assert.True(assistant.IsStarting && assistant.Runner.ShowsModels);
        await Shoot(window, "101-assistant-change-model");
        // The one that makes new projects only names the model.
        var tool = main.ShowTool(new AssistantViewModel(main));
        Assert.Equal(("My model", false), (tool.Runner.ModelName, tool.Runner.ShowsModels));
        await Shoot(window, "102-assistant-model-name");
    });

    [Fact]
    public Task Assistant_beside_the_pages_changes_the_package_after_a_yes() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        var workspace = main.Workspace!;
        var model = new StandInModel("""{"topic":"change","changes":{"disableUninstall":true,"warnUsers":true,"done":true}}""");
        var assistant = workspace.Assistant = new(workspace, new(main.Settings, main.Shell) { Models = [new("test", "Test model 4B", "Good answers on most computers.", "https://example.com/x", 2_500_000_000, new string('a', 64), 8, "Apache 2.0")] });
        assistant.Runner.Choice = assistant.Runner.Models[0];
        workspace.ToggleGuideCommand.Execute(null);
        workspace.ToggleAssistantCommand.Execute(null);
        Assert.False(workspace.ShowsGuide);
        Assert.Equal($"Download {2.5:0.0} GB and start", assistant.Runner.StartText);
        await Shoot(window, "96-package-assistant");
        assistant = workspace.Assistant = new(workspace, new(main.Settings, main.Shell, model));
        await assistant.StartCommand.ExecuteAsync(null);
        await Shoot(window, "97-package-assistant-examples");
        assistant.Input = "Nobody should uninstall it, and warn people first";
        var asking = assistant.SendCommand.ExecuteAsync(null);
        model.Gate.SetResult();
        await asking;
        var answer = assistant.Messages[^1];
        Assert.True(answer.IsOpen);
        // Nothing changes before the user agrees.
        Assert.False(workspace.Model.Msi.DisableRemove);
        await Shoot(window, "98-package-assistant-change");
        assistant.ApplyCommand.Execute(answer);
        Assert.True(workspace.Model.Msi.DisableRemove);
        Assert.True(workspace.IsDirty);
        await Shoot(window, "99-package-assistant-done");
        workspace.Model.Product.Name = "Other";
        workspace.Settle();
        assistant.TakeBackCommand.Execute(answer);
        Assert.True(workspace.Model.Msi.DisableRemove);
        workspace.UndoCommand.Execute(null);
        assistant.TakeBackCommand.Execute(answer);
        Assert.False(workspace.Model.Msi.DisableRemove);
        Assert.False(workspace.Model.Warning.Enabled);
        // Closing the package frees the model.
        workspace.Dispose();
        Assert.True(assistant.Runner.IsClosed);
    });

    [Fact]
    public Task Mirrored_directory_shows_its_folders_and_changes() => Run(async () =>
    {
        var (window, main) = Open();
        var source = Path.Combine(folder, "testpackage");
        foreach (var file in new[] { "Tool.exe", "help/en/start.html", "help/de/start.html", "plugins/one.dll" }) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(source, file))!); File.WriteAllText(Path.Combine(source, file), file); }
        Directory.CreateDirectory(Path.Combine(source, "data", "empty"));
        var project = PackageProject.CreateNew("Mirror", "Contoso");
        project.FolderSources.Add(new() { Id = "m", SourceFolder = source, DirectoryId = PackageProject.InstallDirId });
        var path = Path.Combine(folder, "mirror.opkg");
        ProjectSerializer.Save(project, path);
        main.Show(ProjectDocument.Open(path));
        var workspace = main.Workspace!;
        workspace.NavigateTo("files");
        var files = workspace.Page<FilesPage>()!;
        await workspace.CheckMirrorsAsync();
        Assert.Empty(workspace.MirrorChanges);
        var install = files.SelectedFolder!;
        Assert.True(install.IsInstallFolder);
        Assert.Equal(["data", "help", "plugins"], install.Children.Select(c => c.Name));
        Assert.Equal(["empty"], install.Children[0].Children.Select(c => c.Name));
        Assert.Equal(["Tool.exe"], files.Rows.Select(r => r.Name));
        files.SelectedFolder = install.Children[1].Children.Single(c => c.Name == "de");
        install.Children[1].IsExpanded = true;
        Assert.Equal(["start.html"], files.Rows.Select(r => r.Name));
        Assert.False(files.RenameFolderCommand.CanExecute(null));
        Assert.False(files.RemoveFolderCommand.CanExecute(null));
        Assert.EndsWith(@"\help\de", files.FolderPath);

        // Something of one's own next to the mirrored files.
        await files.DropAsync([Path.Combine(source, "Tool.exe")]);
        Assert.Equal(["start.html", "Tool.exe"], files.Rows.Select(r => r.Name));
        Assert.EndsWith(@"\help\de", workspace.Model.GetDisplayPath(workspace.Model.Files.Single().DirectoryId));
        Assert.Same(files.SelectedFolder, install.Children[1].Children.Single(c => c.Name == "de"));
        Assert.True(await workspace.SaveCoreAsync(false));

        File.WriteAllText(Path.Combine(source, "Tool.exe"), "a new version");
        File.WriteAllText(Path.Combine(source, "plugins", "two.dll"), "2");
        File.Delete(Path.Combine(source, "plugins", "one.dll"));
        main.Show(ProjectDocument.Open(path));
        workspace = main.Workspace!;
        workspace.NavigateTo("files");
        files = workspace.Page<FilesPage>()!;
        await workspace.CheckMirrorsAsync();
        Assert.Equal("testpackage: 1 new, 1 changed, 1 removed since last time", workspace.MirrorChanges.Single().Summary);
        FilesPage.Find(files.Roots, PackageProject.InstallDirId)!.Children[1].IsExpanded = true;
        await Shoot(window, "80-mirror");
        var show = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Show files" && b.IsEffectivelyVisible);
        show.Flyout!.ShowAt(show);
        await Shoot(window, "81-mirror-list");
        show.Flyout.Hide();
        workspace.NavigateTo("build");
        var build = workspace.Page<BuildPage>()!;
        build.PickedUp = workspace.MirrorChanges;
        await Shoot(window, "82-mirror-build");
        workspace.AcceptMirrorsCommand.Execute(null);
        await workspace.CheckMirrorsAsync();
        Assert.Empty(workspace.MirrorChanges);
    });

    [Fact]
    public Task Languages_are_added_and_translated() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        var workspace = main.Workspace!;
        workspace.Model.Msi.Ui = InstallerUi.Wizard;
        workspace.NavigateTo("languages");
        var page = (LanguagesPage)workspace.CurrentPage!;
        page.Adding = page.Additions.First(l => l.Code == 1031);
        Assert.Equal(1031, page.Selected!.Code);
        var before = page.Selected.Note;
        var row = page.Rows[0];
        row.Text = "Übersetzt";
        Assert.NotEqual(before, page.Selected.Note);
        Assert.Contains(workspace.Model.SetupTranslations, t => t.Source == row.Source && t.Text == "Übersetzt");
        await Shoot(window, "73-languages");
        workspace.NavigateTo("setup-ui");
        var wizard = (SetupUiPage)workspace.CurrentPage!;
        wizard.PreviewLanguage = wizard.PreviewLanguages[1];
        Assert.Contains(wizard.Screen!.Elements, e => e.Text == "Weiter");
        await Shoot(window, "74-wizard-german");
        workspace.NavigateTo("languages");
        page.RemoveCommand.Execute(null);
        Assert.Empty(workspace.Model.SetupTranslations);
    });

    [Fact]
    public Task Every_page_opens_and_shows_its_items() => Run(async () =>
    {
        var (window, main) = Open();
        await Shoot(window, "00-home");
        main.Home.StartNewCommand.Execute(null);
        await Shoot(window, "01-new");
        var bin = Directory.CreateDirectory(Path.Combine(folder, "service")).FullName;
        File.WriteAllText(Path.Combine(bin, "sync.exe"), "x");
        main.Home.Template = main.Home.Templates.Single(t => t.Id == ProjectTemplates.Service);
        (main.Home.Folder, main.Home.Name) = (bin, "Sync");
        await Shoot(window, "01-new-service");
        main.Home.CreateCommand.Execute(null);
        Assert.Equal("Sync", Assert.Single(main.Workspace!.Model.Services).Name);
        main.Workspace.IsDirty = false;
        main.Show(new ProjectDocument(Sample()));
        var workspace = main.Workspace!;
        var before = ProjectSerializer.Serialize(workspace.Model);
        var p10 = workspace.Model.Prerequisites[0].Id;
        foreach (var (i, page) in workspace.AllPages.Index())
        {
            workspace.CurrentPage = page;
            if (page is TablesPage) await Task.Delay(300);
            var id = page.Key switch { "features" => "Main", "files" => "readme.txt", "registry" => "r2", "shortcuts" => "s1", "associations" => "a1", "services" => "ContosoSync", "environment" => "e1", "tasks" => "t1", "firewall" => "f1", "prerequisites" => p10, "certificates" => "c1", "fonts" => "font", "extensions" => "x1", "closing" => "k1", "com" => "m1", "links" => "n1", "users" => "u1", "requirements" => "l1", "properties" => "REBOOT", "actions" => "Warmup", "applications" => "App", _ => null };
            if (id is not null) page.Reveal(id);
            await Shoot(window, $"{i + 10}-{page.Key}");
            Assert.Equal(before, ProjectSerializer.Serialize(workspace.Model));
            // Every list page shows its items, and the selected one fills the form.
            foreach (var list in window.GetVisualDescendants().OfType<ListDetail>().Where(l => l.IsEffectivelyVisible && l.Editor is { IsEmpty: false }))
            {
                Assert.NotEmpty(list.GetVisualDescendants().OfType<ListBoxItem>());
                // A COM library only has choices.
                if (page is not ComLibrariesPage) Assert.Contains(list.GetVisualDescendants().OfType<TextBox>(), t => t.IsEffectivelyVisible && t.PlaceholderText != "Filter this list" && !string.IsNullOrEmpty(t.Text));
            }
        }
        Assert.False(workspace.IsDirty, "Showing pages must not change the project.");
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        workspace.NavigateTo("services", "ContosoSync");
        await Shoot(window, "40-dark");
        workspace.NavigateTo("files", "readme.txt");
        await Shoot(window, "41-dark-files");
        Application.Current.RequestedThemeVariant = ThemeVariant.Light;
        workspace.Filter = PackageFormats.Msix;
        Assert.DoesNotContain(workspace.Groups.SelectMany(g => g.Pages), p => p.Formats == PackageFormats.Msi);
        await Shoot(window, "42-msix-only");
        _ = window.Shell.AskAsync("Save changes to Contoso Desk?", "Your changes are lost if you do not save them.", "Save", "Don't save", "Cancel");
        await Shoot(window, "43-dialog");
        window.Shell.Current!.Dismiss();
    });

    [Fact]
    public Task Pages_remember_the_open_folder_and_key() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        var workspace = main.Workspace!;
        async Task Settle() { await Task.Delay(30); Dispatcher.UIThread.RunJobs(); await Task.Delay(30); Dispatcher.UIThread.RunJobs(); }
        for (var i = 0; i < 4; i++)
        {
            foreach (var key in new[] { "files", "registry" })
            {
                workspace.NavigateTo(key);
                await Settle();
                var tree = window.GetVisualDescendants().OfType<LongTree>().Single(t => t.IsEffectivelyVisible);
                var open = key == "files" ? (object?)workspace.Page<FilesPage>()!.SelectedFolder : workspace.Page<RegistryPage>()!.SelectedKey;
                Assert.True(open is not null, $"{key} forgot what was open on visit {i + 1}.");
                Assert.True(tree.SelectedNode == open && (tree.SelectedItem as TreeRow)?.Node == open, $"{key} does not show what is open on visit {i + 1}.");
            }
            if (i % 2 == 0) { workspace.NavigateTo("general"); await Settle(); }
        }
    });

    [Fact]
    public Task Something_new_can_be_named_at_once() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        var workspace = main.Workspace!;
        async Task Type(string text) { await Task.Delay(50); Dispatcher.UIThread.RunJobs(); window.KeyTextInput(text); Dispatcher.UIThread.RunJobs(); }
        workspace.NavigateTo("registry", "r2");
        await Type("");
        await workspace.Page<RegistryPage>()!.NewValueCommand.ExecuteAsync(RegistryValueType.String);
        await Type("Colour");
        Assert.Equal("Colour", workspace.Page<RegistryPage>()!.Selected!.Name);
        workspace.NavigateTo("environment");
        await Type("");
        workspace.Page<EnvironmentPage>()!.Editor.AddCommand.Execute(null);
        await Type("CONTOSO_HOME");
        Assert.Equal("CONTOSO_HOME", workspace.Page<EnvironmentPage>()!.Editor.Selected!.Name);
    });

    [Fact]
    public Task General_uses_the_width_of_a_big_screen() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        main.Workspace!.NavigateTo("general");
        async Task<double[]> Lefts(double width, double height, string picture)
        {
            (window.Width, window.Height) = (width, height);
            await Shoot(window, picture);
            var cards = window.GetVisualDescendants().OfType<CardPanel>().Single().Children.Where(c => c.IsVisible).ToList();
            // No card covers another one.
            foreach (var a in cards) foreach (var b in cards) Assert.True(a == b || !a.Bounds.Intersects(b.Bounds));
            return [.. cards.Select(c => c.Bounds.X).Distinct()];
        }
        Assert.Single(await Lefts(1000, 700, "81-general-narrow"));
        Assert.Equal(2, (await Lefts(1500, 900, "82-general-two")).Length);
        Assert.Equal(4, (await Lefts(2330, 1200, "83-general-wide")).Length);
        main.Workspace.Filter = PackageFormats.Msi;
        Assert.Equal(3, (await Lefts(2330, 1200, "84-general-msi")).Length);
    });

    [Fact]
    public Task The_window_fits_a_small_screen() => Run(() =>
    {
        var window = new MainWindow();
        window.FitTo(new(1092, 574));
        Assert.True(window is { Width: <= 1092, Height: <= 574, MinHeight: <= 574 });
        window = new MainWindow();
        window.FitTo(new(1920, 1040));
        Assert.Equal((1280, 820), (window.Width, window.Height));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Everything_has_a_name_for_screen_readers() => Run(async () =>
    {
        var (window, main) = Open();
        var found = new SortedSet<string>();
        async Task Look(string place)
        {
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
            foreach (var control in window.GetVisualDescendants().OfType<Control>().Where(c => c is Button or ListBoxItem or TextBox or ComboBox or CheckBox && c.IsEffectivelyVisible && c.TemplatedParent is not (Avalonia.Controls.Primitives.ScrollBar or TextBox or ComboBox or TreeViewItem or Expander or ButtonSpinner or Slider)))
            {
                var name = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(control).GetName();
                if (string.IsNullOrWhiteSpace(name) || name.Contains("{ ") || name.StartsWith("OpenPackager.") || name.StartsWith("Avalonia.")) found.Add($"{place}: {control.GetType().Name} is called \"{name}\" in {control.FindAncestorOfType<UserControl>()?.GetType().Name} {(control.DataContext)?.GetType().Name}");
            }
        }
        await Look("home");
        main.Home.StartNewCommand.Execute(null);
        await Look("new");
        main.Show(new ProjectDocument(Sample()));
        foreach (var page in main.Workspace!.Groups.SelectMany(g => g.Pages).ToList())
        {
            main.Workspace.NavigateTo(page.Key);
            await Look(page.Key);
            if (page.GetType().GetProperty("Editor")?.GetValue(page) is { } editor && editor.GetType().GetProperty("Visible")!.GetValue(editor) is System.Collections.IList { Count: > 0 } items) { editor.GetType().GetProperty("Selected")!.SetValue(editor, items[0]); await Look(page.Key); }
        }
        Assert.True(found.Count == 0, string.Join("\n", found));
    });

    [Fact]
    public Task Nothing_covers_anything_else() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        var workspace = main.Workspace!;
        var found = new List<string>();
        foreach (var width in new[] { window.MinWidth, 1280 })
        {
            window.Width = width;
            foreach (var page in workspace.Groups.SelectMany(g => g.Pages).ToList())
            {
                workspace.NavigateTo(page.Key);
                await Task.Delay(20);
                Dispatcher.UIThread.RunJobs();
                if (page is RegistryPage registry) registry.Reveal("r2");
                if (page is FilesPage files) files.Reveal("readme.txt");
                if (page.GetType().GetProperty("Editor")?.GetValue(page) is { } editor && editor.GetType().GetProperty("Visible")!.GetValue(editor) is System.Collections.IList { Count: > 0 } items) editor.GetType().GetProperty("Selected")!.SetValue(editor, items[0]);
                await Shoot(window, $"narrow-{width}-{page.Key}");
                // The part of each control that is really on the screen.
                var controls = window.GetVisualDescendants().OfType<Control>().Where(c => c is Button or TextBox or ComboBox or CheckBox && c.IsEffectivelyVisible && c.TemplatedParent is not (TextBox or ComboBox or Avalonia.Controls.Primitives.ScrollBar)).ToList();
                var seen = controls.Select(c => (Control: c, Area: Area(c, window))).Where(c => c.Area is { Width: > 0, Height: > 0 }).ToList();
                foreach (var (i, a) in seen.Index())
                    foreach (var b in seen.Skip(i + 1))
                        if (a.Area.Intersect(b.Area) is { Width: > 2, Height: > 2 } && !a.Control.IsVisualAncestorOf(b.Control) && !b.Control.IsVisualAncestorOf(a.Control))
                            found.Add($"{width} {page.Key}: {Name(a.Control)} and {Name(b.Control)}");
            }
        }
        Assert.True(found.Count == 0, string.Join("\n", found));

        static string Name(Control c) => $"{c.GetType().Name} \"{(c as TextBox)?.PlaceholderText ?? (c as ContentControl)?.Content as string ?? Avalonia.Automation.AutomationProperties.GetName(c) ?? c.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault()?.Text}\"";
        static Rect Area(Visual visual, Visual root)
        {
            var area = new Rect(visual.TranslatePoint(default, root) ?? default, visual.Bounds.Size);
            for (var parent = visual.GetVisualParent(); parent is not null && parent != root; parent = parent.GetVisualParent())
                if (parent.ClipToBounds) area = area.Intersect(new(parent.TranslatePoint(default, root) ?? default, parent.Bounds.Size));
            return area;
        }
    });

    [Fact]
    public Task Undo_and_redo_restore_the_project() => Run(async () =>
    {
        var (_, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        var workspace = main.Workspace!;
        workspace.Model.Product.Name = "Changed";
        workspace.Settle();
        workspace.Model.Services.Clear();
        workspace.Settle();
        Assert.True(workspace.IsDirty);
        workspace.UndoCommand.Execute(null);
        Assert.Single(workspace.Model.Services);
        Assert.Equal("Changed", workspace.Model.Product.Name);
        workspace.UndoCommand.Execute(null);
        Assert.Equal("Contoso Desk", workspace.Model.Product.Name);
        workspace.RedoCommand.Execute(null);
        workspace.RedoCommand.Execute(null);
        Assert.Empty(workspace.Model.Services);
        await Task.CompletedTask;
    });

    [Fact]
    public Task A_new_project_from_a_folder_is_ready_to_build() => Run(async () =>
    {
        Sample();
        var (_, main) = Open();
        main.Home.StartNewCommand.Execute(null);
        main.Home.Folder = Path.Combine(folder, "publish");
        Assert.Equal("Contoso.exe", main.Home.Program);
        main.Home.Name = "Contoso Desk";
        main.Home.CreateCommand.Execute(null);
        var workspace = main.Workspace!;
        Assert.Single(workspace.Model.Shortcuts);
        Assert.DoesNotContain(ProjectValidator.Validate(workspace.Model, workspace.Paths), d => d.Severity == Severity.Error && d.Section != "signing");
        await workspace.Page<FilesPage>()!.DropAsync([Path.Combine(folder, "readme.txt")]);
        Assert.Single(workspace.Model.Files);
        workspace.Page<EnvironmentPage>()!.AddToPathCommand.Execute(null);
        Assert.Equal("PATH", Assert.Single(workspace.Model.Environment).Name);
    });

    [Fact]
    public Task Conditions_are_built_from_checks() => Run(async () =>
    {
        var (window, main) = Open();
        var project = Sample();
        project.SetupQuestions.Add(new() { Id = "q", PageId = "x", Kind = SetupQuestionKind.RadioButtons, Label = "Edition", Property = "EDITION", Choices = "Standard | std\nProfessional | pro" });
        main.Show(new ProjectDocument(project));
        var workspace = main.Workspace!;
        workspace.NavigateTo("actions");
        var page = (ActionsPage)workspace.CurrentPage!;
        page.Editor.Selected = workspace.Model.CustomActions[0];
        page.Editor.Selected.Condition = "";
        var shown = workspace.Shell.ShowAsync("Build a condition", new ConditionBuilder(workspace.Model, workspace.UpgradeProperty, ConditionUse.Action, ""), "Use this condition");
        var builder = Assert.IsType<ConditionBuilder>(((WindowShell)workspace.Shell).Current!.Content);
        await Shoot(window, "90-condition-empty");
        builder.StartCommand.Execute(builder.Starters[0]);
        builder.AddCommand.Execute(null);
        var row = builder.Rows[1];
        row.Subject = "Property";
        Assert.Equal("EDITION", row.Name);
        row.Test = "PropertyEquals";
        row.Value = "pro";
        await Shoot(window, "91-condition-checks");
        Assert.Equal("NOT Installed AND EDITION = \"pro\"", builder.Text);
        Assert.Equal("When the product is being installed or upgraded, and EDITION is \"pro\".", builder.Description);
        Assert.True(row.HasValueChoices);
        builder.Any = true;
        Assert.Equal("NOT Installed OR EDITION = \"pro\"", builder.Text);
        builder.Text = "A AND (B OR C)";
        Assert.True(builder.IsHandWritten);
        await Shoot(window, "92-condition-text");
        builder.Text = "A AND (";
        Assert.False(builder.CanConfirm);
        builder.Text = "REMOVE=\"ALL\" AND NOT UPGRADINGPRODUCTCODE";
        Assert.Equal("Uninstall", Assert.Single(builder.Rows).Subject);
        ((WindowShell)workspace.Shell).Current!.Buttons[0].Command.Execute(null);
        Assert.True(await shown);

        var needs = new ConditionBuilder(workspace.Model, "OLD", ConditionUse.Requirement, "");
        needs.StartCommand.Execute(needs.Starters[1]);
        Assert.Equal("Installed OR VersionNT64", needs.Text);
        workspace.NavigateTo("requirements");
        await Shoot(window, "93-requirements");
    });

    [Fact]
    public Task Scripts_are_edited_with_highlighting() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        var workspace = main.Workspace!;
        workspace.NavigateTo("actions");
        var page = Assert.IsType<ActionsPage>(workspace.CurrentPage);
        var action = workspace.Model.CustomActions.First(a => a.Kind == CustomActionKind.PowerShell);
        action.Target = """
            <# Sets up the data folder #>
            param([string]$Name = 'Contoso')
            $path = '[INSTALLDIR]data\'
            if (-not (Test-Path "C:\Temp\")) {
                New-Item -ItemType Directory $path   # created once
            }
            foreach ($i in 1..3) { Write-Output "Step $i of 3`"" }
            return
            """;
        page.Editor.Selected = action;
        await Shoot(window, "80-script-light");
        var editor = Assert.Single(window.GetVisualDescendants().OfType<CodeBox>(), e => e.IsEffectivelyVisible);
        Assert.Equal(action.Target, editor.Text);
        // A path ending in a backslash must not turn the rest of the script into a string.
        var highlighter = new AvaloniaEdit.Highlighting.DocumentHighlighter(editor.Document, editor.SyntaxHighlighting);
        Assert.Contains(highlighter.HighlightLine(4).Sections, x => x.Color.Name == "Punctuation" && editor.Document.GetText(x.Offset, x.Length).Contains('{'));
        Assert.Contains(highlighter.HighlightLine(4).Sections, x => x.Color.Name == "Operators" && editor.Document.GetText(x.Offset, x.Length) == "-not");
        Assert.True(editor.Bounds.Height > 300);
        Assert.Contains(highlighter.HighlightLine(5).Sections, x => x.Color.Name == "Command");

        editor.Document.Insert(0, "# note\n");
        Assert.StartsWith("# note", action.Target);
        Assert.True(workspace.IsDirty);
        var before = editor.SyntaxHighlighting;
        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        await Shoot(window, "81-script-dark");
        Assert.NotSame(before, editor.SyntaxHighlighting);
        Application.Current.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
    });

    [Fact]
    public Task Permissions_are_edited_from_the_files_page() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        var workspace = main.Workspace!;
        workspace.NavigateTo("files");
        var files = workspace.Page<FilesPage>()!;
        Assert.Empty(workspace.Model.Permissions);
        files.FolderPermissionsCommand.Execute(null);
        Assert.True(files.IsFolderShown && !files.HasPermissions);
        files.ChangePermissionsCommand.Execute(null);
        Assert.True(files.HasPermissions && files.SelectedFolder!.HasPermissions);
        await Shoot(window, "85-files-folder-permissions");

        // A file has its own, and typing an account is not interrupted when the change is noted.
        var row = files.Rows.First(r => r.Item is not null);
        files.SelectedRow = row;
        Assert.False(files.HasPermissions);
        files.ChangePermissionsCommand.Execute(null);
        var editor = files.Permissions!;
        Assert.Equal((PermissionTarget.File, row.Item!.Id), (editor.Target, editor.TargetId));
        editor.Entries[0].Account = "?";
        await Shoot(window, "86-files-file-permissions");
        var name = window.GetVisualDescendants().OfType<VariableTextBox>().Single(t => t.PlaceholderText?.StartsWith("DOMAIN") == true && t.IsEffectivelyVisible);
        name.FocusAll();
        name.Text = "CONTOSO\\Editors";
        workspace.Settle();
        await Task.Delay(50);
        Assert.True(name.IsKeyboardFocusWithin && files.SelectedFile == row.Item);
        Assert.Equal("CONTOSO\\Editors", workspace.Model.PermissionEntries.Last().Account);

        // Back to the folder shows the folder's, without it being asked for.
        files.SelectedRow = null;
        Assert.True(files.IsFolderShown && files.HasPermissions);
        Assert.Equal("INSTALLDIR", editor.TargetId);
        workspace.Filter = PackageFormats.Msix;
        Assert.False(files.HasSelection);
        workspace.Filter = PackageFormats.Both;

        // What leaves the package takes its permissions along.
        files.Selection = [files.Rows.First(r => r.Item == row.Item)];
        files.RemoveFilesCommand.Execute(null);
        Assert.Equal("INSTALLDIR", Assert.Single(workspace.Model.Permissions).TargetId);
        Assert.Single(workspace.Model.PermissionEntries);
        files.RemovePermissionsCommand.Execute(null);
        Assert.Empty(workspace.Model.PermissionEntries);
        Assert.True(files.IsFolderShown && !files.HasPermissions);
        files.ChangePermissionsCommand.Execute(null);

        workspace.NavigateTo("permissions");
        var page = Assert.IsType<PermissionsPage>(workspace.CurrentPage);
        Assert.Equal("INSTALLDIR", page.TargetId);
        Assert.Equal("BU", Assert.Single(page.Entries).Account);
        page.AddEntryCommand.Execute(null);
        page.Entries[1].Account = "?";
        page.Entries[1].CustomName = "CONTOSO\\Editors";
        page.Entries[1].Kind = "Deny";
        var item = Assert.Single(workspace.Model.Permissions);
        Assert.Equal("D:AI(D;OICI;FR;;;<CONTOSO\\Editors>)(A;OICI;0x1301bf;;;BU)", Sddl.Build(item, workspace.Model.PermissionEntries));
        await Shoot(window, "70-permissions");
        Assert.NotEmpty(window.GetVisualDescendants().OfType<ListBoxItem>());

        page.IsCustom = true;
        Assert.Contains("CONTOSO", item.CustomSddl);
        page.IsCustom = false;
        page.Target = PermissionTarget.Service;
        Assert.Equal(workspace.Model.Services[0].Id, item.TargetId);
        await Shoot(window, "71-permissions-service");
        Assert.DoesNotContain(ProjectValidator.Validate(workspace.Model, workspace.Paths), d => d is { Section: "permissions", Severity: Severity.Error });
        page.Editor.RemoveCommand.Execute(null);
        Assert.Empty(workspace.Model.PermissionEntries);
    });

    [Fact]
    public Task The_wizard_designer_adds_pages_and_questions() => Run(async () =>
    {
        var (window, main) = Open();
        var project = Sample();
        File.WriteAllText(Path.Combine(folder, "licence.txt"), "Use it well.");
        project.Msi.LicensePath = Path.Combine(folder, "licence.txt");
        project.Msi.Ui = InstallerUi.None;
        main.Show(new ProjectDocument(project));
        var workspace = main.Workspace!;
        workspace.NavigateTo("setup-ui");
        var page = workspace.Page<SetupUiPage>()!;
        await Shoot(window, "60-wizard-off");
        page.TurnOnCommand.Execute(null);
        foreach (var step in page.Steps.ToList())
        {
            page.SelectedStep = step;
            await Shoot(window, "61-wizard-" + step.Name.ToLowerInvariant());
            Assert.NotEmpty(window.GetVisualDescendants().OfType<SetupPreview>().Single().Children);
        }

        page.SelectedStep = page.Steps.First(s => s.Name == "Folder");
        page.AddPageCommand.Execute(null);
        Assert.Equal(["Folder", "A few questions", "Ready"], page.Steps.Select(s => s.Name).SkipWhile(n => n != "Folder").Take(3));
        page.AddQuestionCommand.Execute(SetupQuestionKind.CheckBox);
        page.AddQuestionCommand.Execute(SetupQuestionKind.RadioButtons);
        page.AddQuestionCommand.Execute(SetupQuestionKind.DropDown);
        page.MoveQuestionUpCommand.Execute(null);
        Assert.Equal([SetupQuestionKind.TextBox, SetupQuestionKind.CheckBox, SetupQuestionKind.DropDown, SetupQuestionKind.RadioButtons], page.Questions.Select(q => q.Kind));
        Assert.Equal(4, page.Questions.Select(q => q.Property).Distinct().Count());
        Assert.DoesNotContain(ProjectValidator.Validate(project, workspace.Paths), d => d is { Section: "setup-ui", Severity: Severity.Error });
        await Shoot(window, "62-wizard-question");

        // Clicking a question in the preview selects it.
        var preview = window.GetVisualDescendants().OfType<SetupPreview>().Single();
        var area = preview.Children.OfType<Border>().First(b => b.Name == "Hit");
        var point = area.TranslatePoint(new(20, 10), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Assert.Same(page.Questions[0], page.SelectedQuestion);

        page.BackToPageCommand.Execute(null);
        page.MovePageUpCommand.Execute(null);
        Assert.Equal(["A few questions", "Folder"], page.Steps.Select(s => s.Name).SkipWhile(n => n != "A few questions").Take(2));
        page.SkipCondition = page.ConditionChoices[1].Id;
        Assert.Equal("Sometimes shown", page.SelectedStep!.Note);
        await Shoot(window, "63-wizard-questions");
        page.ShowLookCommand.Execute(null);
        page.Design.AccentColor = "#7C3AED";
        await Shoot(window, "64-wizard-look");
        workspace.Settle();
        // How many steps there are depends on how fast the computer is, because quick changes are undone together.
        while (workspace.UndoCommand.CanExecute(null)) workspace.UndoCommand.Execute(null);
        Assert.DoesNotContain(workspace.Model.SetupPages, p => p.Kind == SetupPageKind.Questions);
    });

    private sealed class PickingShell(string folder, Func<string, int> answer) : IShell
    {
        public List<string> Asked { get; } = [];
        public Task<IReadOnlyList<string>> PickFilesAsync(string title, bool multiple, params FileKind[] kinds) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(folder);
        public Task<string?> PickSaveAsync(string title, string suggestedName, FileKind kind) => Task.FromResult<string?>(null);
        public Task<int> AskAsync(string title, string text, params string[] buttons) { Asked.Add(title + "\n" + text); return Task.FromResult(answer(title)); }
        public Task<bool> ShowAsync(string title, IDialogContent content, string confirm) => Task.FromResult(false);
        public Task<string?> PromptAsync(string title, string label, string initial = "", string confirm = "OK") => Task.FromResult<string?>(null);
        public async Task<bool> RunAsync(string title, Func<IProgress<BuildProgress>, CancellationToken, Task> work) { await work(new Progress<BuildProgress>(), CancellationToken.None); return true; }
        public void Notify(string message) { }
        public void OpenWebPage(string url) { }
        public void OpenInExplorer(string path) { }
    }

    [Fact]
    public Task Importing_an_msi_creates_a_project_and_says_what_is_missing() => Run(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows Installer.");
        var (window, main) = Open();
        await Shoot(window, "01-start-import");
        var project = Sample();
        project.Certificates.Clear();
        project.Msi.Ui = InstallerUi.Wizard;
        project.Msi.Compression = CabCompression.MsZip;
        var msi = Path.Combine(folder, "made.msi");
        await new MsiBuilder().BuildAsync(project, new PathResolver(folder), new BuildOptions { OutputPath = msi, Sign = false });
        var target = Directory.CreateDirectory(Path.Combine(folder, "imported")).FullName;
        var shell = new PickingShell(target, _ => 0);
        var path = await MsiImport.RunAsync(shell, _ => MsiDocument.Open(msi), true);
        Assert.NotNull(path);
        Assert.Contains("setup windows were left out", Assert.Single(shell.Asked));
        Assert.True(File.Exists(Path.Combine(target, "Import notes.txt")));
        await main.OpenAsync(path);
        Assert.True(main.Workspace!.IsProject);
        Assert.Contains(main.Workspace.Model.Files, f => f.Name == project.Files[0].Name);
        Assert.DoesNotContain(ProjectValidator.Validate(main.Workspace.Model, main.Workspace.Paths, PackageFormats.Msi), d => d.Severity == Severity.Error);

        // Importing again into the same folder asks first, and does nothing without a yes.
        Assert.Null(await MsiImport.RunAsync(new PickingShell(target, _ => 1), _ => throw new InvalidOperationException(), true));
        await window.Shell.RunAsync("Nothing", (_, _) => Task.CompletedTask);
        _ = window.Shell.AskAsync("Project created", shell.Asked[0].Split('\n', 2)[1], "Open the project", "Not now");
        await Shoot(window, "02-import-result");
    });

    /// <summary>A change can start another refresh while one is running.</summary>
    private static async Task Rendered(LogoPage page)
    {
        Task current;
        do { current = page.Rendering; await current; } while (current != page.Rendering);
    }

    [Fact]
    public Task The_logo_page_makes_every_size_and_lets_one_be_replaced() => Run(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        var (window, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        var workspace = main.Workspace!;
        workspace.NavigateTo("logo");
        var page = workspace.Page<LogoPage>()!;
        await Rendered(page);
        await Shoot(window, "70-logo-none");
        Assert.Equal(6, page.Groups.Count);

        var picture = Path.Combine(folder, "logo.png");
        using (var placeholder = OpenPackager.Core.Services.LogoImages.Placeholder("N")) File.WriteAllBytes(picture, OpenPackager.Core.Services.LogoImages.Render(placeholder, 512, 512));
        await page.UseAsync(picture);
        await Rendered(page);
        Assert.True(page.HasLogo);
        var tile = page.Groups.Single(g => g.Title == "Wide tile").Tiles[^1];
        Assert.Equal("620 x 300", tile.Size);
        await page.ReplaceWithAsync(tile, picture);
        await Rendered(page);
        Assert.True(tile.IsOwn);
        Assert.Single(workspace.Model.LogoImages);
        await Shoot(window, "71-logo");
        page.OnDark = true;
        window.GetVisualDescendants().OfType<LogoView>().Single().GetVisualDescendants().OfType<ScrollViewer>().First().Offset = new(0, 560);
        await Shoot(window, "72-logo-dark");
        page.ResetCommand.Execute(tile);
        await Rendered(page);
        Assert.False(tile.IsOwn);
        Assert.Empty(workspace.Model.LogoImages);

        // The replacement setting of single files, on the way.
        workspace.NavigateTo("files");
        var files = workspace.Page<FilesPage>()!;
        files.Reveal(workspace.Model.Files[0].Id);
        files.Replacement = "always";
        Assert.True(workspace.Model.Files[0].AlwaysOverwrite);
        files.Replacement = "never";
        Assert.True(workspace.Model.Files[0] is { AlwaysOverwrite: false, NeverOverwrite: true });
        await Shoot(window, "73-file-replacement");
        workspace.NavigateTo("general");
        await Shoot(window, "74-general");
    });

    [Fact]
    public Task The_launcher_of_Advanced_Installer_shows_what_it_does() => Run(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        var (window, main) = Open();
        var path = Path.Combine(folder, "stub.msix");
        var project = Sample();
        project.Registry.Clear(); // Wine does not implement private registry hives.
        File.WriteAllText(Path.Combine(folder, "stub.txt"), "stands in for the launcher");
        project.Files.Add(new() { Id = "Stub", Name = "AiStubX64.exe", DirectoryId = project.GetOrAddDirectory(@"INSTALLDIR\AI_STUBS").Id, SourcePath = "stub.txt" });
        project.Applications[0].FileId = "Stub";
        await new MsixBuilder().BuildAsync(project, new PathResolver(folder), new BuildOptions { OutputPath = path, Sign = false });
        main.Show(MsixDocument.Open(path));
        var workspace = main.Workspace!;
        workspace.NavigateTo("applications");
        var page = Assert.IsType<ApplicationsPage>(workspace.CurrentPage);
        page.Editor.Selected = page.Editor.Visible[0];
        Assert.True(page is { HasLauncher: true, LauncherHasNothing: true });
        Assert.False(page.ChangeLauncherCommand.CanExecute(null));
        foreach (var (name, value) in new[] { ("PathAI", @"[{AppVPackageRoot}]\VFS\ProgramFilesX64\Contoso\Notes.exe"), ("Args", "/profile default"), ("WorkingDirectoryAI", @"[{AppVPackageRoot}]\VFS\ProgramFilesX64\Contoso") })
            workspace.Model.Registry.Add(new() { Id = name, Root = RegistryRoot.LocalMachine, Key = @"Software\Caphyon\Advanced Installer\" + page.Editor.Selected!.Id, Name = name, Value = value });
        page.Activated();
        Assert.Equal([@"VFS\ProgramFilesX64\Contoso\Notes.exe", "/profile default", @"VFS\ProgramFilesX64\Contoso"], page.Launcher.Select(l => l.Value));
        foreach (var (name, value) in new[] { ("RunMode", "1"), ("WorkingDirectorySys", "") }) workspace.Model.Registry.Add(new() { Id = name, Root = RegistryRoot.LocalMachine, Key = @"Software\Caphyon\Advanced Installer\" + page.Editor.Selected!.Id, Name = name, Value = value });
        page.Activated();
        Assert.Equal("RunMode = 1", page.Launcher[^1].Value);
        await Shoot(window, "msix-launcher");
        page.ChangeLauncherCommand.Execute(null);
        Assert.Equal("PathAI", Assert.IsType<RegistryPage>(workspace.CurrentPage).Selected?.Name);
        workspace.IsDirty = false;
    });

    [Fact]
    public Task An_existing_msix_shows_its_logos_and_takes_a_new_one() => Run(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        var (window, main) = Open();
        var path = Path.Combine(folder, "made.msix");
        var project = Sample();
        project.Registry.Clear(); // Wine does not implement private registry hives.
        await new MsixBuilder().BuildAsync(project, new PathResolver(folder), new BuildOptions { OutputPath = path, Sign = false });
        main.Show(MsixDocument.Open(path));
        main.Workspace!.NavigateTo("logo");
        var page = main.Workspace.Page<LogoPage>()!;
        await Rendered(page);
        Assert.Equal(6, page.Groups.Count);
        var before = page.Groups[0].Tiles[0].Data;
        var picture = Path.Combine(folder, "logo.png");
        using (var placeholder = OpenPackager.Core.Services.LogoImages.Placeholder("Z")) File.WriteAllBytes(picture, OpenPackager.Core.Services.LogoImages.Render(placeholder, 512, 512));
        await page.UseAsync(picture);
        await Rendered(page);
        Assert.All(page.Groups.SelectMany(g => g.Tiles), t => Assert.True(t.IsOwn));
        Assert.NotEqual(before, page.Groups[0].Tiles[0].Data);
        await Shoot(window, "75-logo-msix");
        page.ResetCommand.Execute(page.Groups[0].Tiles[0]);
        await Rendered(page);
        Assert.Equal(before, page.Groups[0].Tiles[0].Data);
    });

    [Fact]
    public Task Building_then_editing_the_msi_works_from_the_ui() => Run(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows Installer.");
        var (window, main) = Open();
        var project = Sample();
        project.Certificates.Clear();
        project.Msi.Compression = CabCompression.MsZip;
        project.Output.Folder = Path.Combine(folder, "out");
        main.Show(new ProjectDocument(project));
        var workspace = main.Workspace!;

        workspace.NavigateTo("tables");
        var tables = workspace.Page<TablesPage>()!;
        for (var i = 0; i < 100 && (tables.IsLoading || tables.Tables.Count == 0); i++) await Task.Delay(50);
        Assert.Equal("", tables.Problem);
        tables.SelectedTable = tables.Tables.First(t => t.Name == "Property");
        tables.NewRowCommand.Execute(null);
        tables.Cells[0].Value = "FROMTABLE";
        tables.Cells[1].Value = "yes";
        tables.ApplyRowCommand.Execute(null);
        Assert.Equal("", tables.Problem);
        Assert.Equal("FROMTABLE", tables.SelectedRow?.Cells[0]);
        Assert.Single(workspace.Model.TableEdits);
        await Shoot(window, "50-tables-project");

        // Looks through every table, and goes to the row that is chosen.
        async Task Searched(string text) { tables.SearchText = text; for (var i = 0; i < 100 && (tables.SearchResult is "" or "Searching" || i < 8); i++) await Task.Delay(50); }
        await Searched("contososync");
        Assert.Contains(tables.Matches, m => m.Table == "File");
        Assert.Contains(tables.Matches, m => m.Table == "ServiceInstall" || m.Table == "CustomAction");
        Assert.All(tables.Matches, m => Assert.Contains("contososync", m.Text, StringComparison.OrdinalIgnoreCase));
        tables.TableFilter = "Prop";
        tables.SelectedMatch = tables.Matches.First(m => m.Table == "File");
        Assert.Equal(("File", ""), (tables.SelectedTable!.Name, tables.TableFilter));
        Assert.Equal(tables.SelectedMatch.Keys, string.Join('\t', tables.SelectedRow!.Row.Keys));
        Assert.True(tables.IsEditing);
        await Shoot(window, "92-tables-search");
        await Searched("no such text");
        Assert.Equal(("Nothing found", 0), (tables.SearchResult, tables.Matches.Count));
        await Searched("fromtable");
        Assert.Equal("Property", Assert.Single(tables.Matches, m => m.Column == "Property").Table);
        tables.SelectedMatch = tables.Matches[0];
        tables.SearchText = "";
        Assert.Equal("FROMTABLE", tables.SelectedRow?.Cells[0]);
        Assert.Empty(tables.Matches);

        workspace.NavigateTo("build");
        var build = workspace.Page<BuildPage>()!;
        build.BuildMsix = false;
        await build.BuildCommand.ExecuteAsync(null);
        Assert.Null(window.Shell.Current?.Text);
        Assert.Equal([".msi", ".exe"], build.Results.Select(r => Path.GetExtension(r.Path)));
        var output = build.Results[0];
        await Shoot(window, "51-built");
        workspace.NavigateTo("distribute");
        var distribute = workspace.Page<DistributePage>()!;
        Assert.Equal([".exe", ".msi"], distribute.Packages.Select(p => Path.GetExtension(p.Id)));
        await distribute.CreateIntuneCommand.ExecuteAsync(null);
        Assert.True(File.Exists(distribute.Intune!.Path));
        await Shoot(window, "51-distribute");
        workspace.NavigateTo("build");
        workspace.IsDirty = false;

        await main.OpenAsync(output.Path);
        workspace = main.Workspace!;
        Assert.Equal(DocumentKind.Msi, workspace.Document.Kind);
        Assert.False(workspace.IsDirty);
        // What only shapes a new MSI is not offered.
        await Shoot(window, "51-opened-msi");
        var boxes = window.GetVisualDescendants().OfType<Field>().Where(f => f.IsEffectivelyVisible).Select(f => f.Label).ToList();
        Assert.Contains("Upgrade code", boxes);
        Assert.DoesNotContain(boxes, b => b is "Setup window" or "Older versions" or "Compression" or "Language code");
        foreach (var page in workspace.AllPages.Where(p => p.Formats.HasFlag(PackageFormats.Msi)).ToList()) { workspace.CurrentPage = page; await Shoot(window, "52-msi-" + page.Key); }
        Assert.False(workspace.IsDirty, "Showing pages must not change the package.");

        workspace.Model.Product.Name = "Contoso Desk 2";
        workspace.Settle();
        workspace.NavigateTo("tables");
        tables = workspace.Page<TablesPage>()!;
        for (var i = 0; i < 100 && (tables.IsLoading || tables.Tables.Count == 0); i++) await Task.Delay(50);
        tables.SelectedTable = tables.Tables.First(t => t.Name == "Property");
        tables.SelectedRow = tables.Rows.First(r => r.Cells[0] == "FROMTABLE");
        tables.Cells[1].Value = "changed";
        tables.ApplyRowCommand.Execute(null);
        tables = workspace.Page<TablesPage>()!;
        Assert.Equal("", tables.Problem);
        Assert.Equal("Property", tables.SelectedTable?.Name);
        tables.SearchText = "FROMTABLE";
        for (var i = 0; i < 100 && tables.Matches.Count == 0; i++) await Task.Delay(50);
        Assert.Equal("changed", tables.Rows.First(r => r.Cells[0] == "FROMTABLE").Cells[1]);
        await Shoot(window, "53-tables-msi");
        var copy = Path.Combine(folder, "edited.msi");
        workspace.Document.Save(copy);
        workspace.IsDirty = false;

        await main.OpenAsync(copy);
        Assert.Equal("Contoso Desk 2", main.Workspace!.Model.Product.Name);
        Assert.Equal("changed", main.Workspace.Model.Properties.Single(p => p.Name == "FROMTABLE").Value);
        await main.GoHomeCommand.ExecuteAsync(null);
    });

    [Fact]
    public Task A_task_from_task_scheduler_is_imported() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        var workspace = main.Workspace!;
        workspace.NavigateTo("tasks");
        var page = workspace.Page<TasksPage>()!;
        var before = page.Count;
        var file = Path.Combine(folder, "Contoso Sync.xml");
        File.WriteAllText(file, """
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers><CalendarTrigger><StartBoundary>2026-01-05T04:30:00</StartBoundary><ScheduleByWeek><DaysOfWeek><Tuesday /><Friday /></DaysOfWeek><WeeksInterval>1</WeeksInterval></ScheduleByWeek></CalendarTrigger><IdleTrigger /></Triggers>
              <Principals><Principal id="Author"><UserId>S-1-5-18</UserId></Principal></Principals>
              <Settings><WakeToRun>true</WakeToRun></Settings>
              <Actions><Exec><Command>D:\Old place\ContosoSync.exe</Command><Arguments>/now</Arguments></Exec></Actions>
            </Task>
            """, System.Text.Encoding.Unicode);
        var import = page.ImportFilesAsync([file]);
        await Shoot(window, "90-task-notes");
        Assert.False(import.IsCompleted);
        window.GetVisualDescendants().OfType<Button>().Last(b => b.Content as string == "OK" && b.IsEffectivelyVisible).Command!.Execute(null);
        await import;
        var task = page.Editor.Selected!;
        Assert.Equal((before + 1, "Contoso Sync", "/now", TaskTrigger.Weekly, "TUE,FRI", "04:30"), (page.Count, task.Name, task.Arguments, task.Trigger, task.Days, task.StartTime));
        Assert.Equal("ContosoSync.exe", workspace.FileChoices.Single(f => f.Id == task.FileId).Name);
        await Shoot(window, "91-task-imported");
    });

    [Fact]
    public Task Selected_files_of_an_opened_msi_are_extracted() => Run(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows Installer.");
        var project = Sample();
        project.Certificates.Clear();
        project.Msi.Compression = CabCompression.MsZip;
        var (window, main) = Open();
        await main.OpenAsync((await new MsiBuilder().BuildAsync(project, new PathResolver(folder), new())).Path);
        main.Workspace!.NavigateTo("files");
        var files = main.Workspace.Page<FilesPage>()!;
        await Shoot(window, "87-files-none");
        Assert.False(files.ExtractSelectedCommand.CanExecute(null));

        // A right click selects the file and offers to extract it.
        var grid = window.GetVisualDescendants().OfType<DataGrid>().Single(g => g.IsEffectivelyVisible);
        var row = grid.GetVisualDescendants().OfType<DataGridRow>().OrderBy(r => r.Bounds.Y).ElementAt(1);
        var point = row.TranslatePoint(new(30, 10), window)!.Value;
        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
        await Shoot(window, "88-files-extract-menu");
        Assert.True(grid.ContextMenu!.IsOpen);
        Assert.Same(row.DataContext, Assert.Single(files.Selection));
        Assert.True(files.ExtractSelectedCommand.CanExecute(null));
        grid.ContextMenu.Close();

        grid.SelectedItems.Add(files.Rows.First(r => !r.Equals(row.DataContext)));
        Assert.Equal("Extract 2 files", files.ExtractLabel);
        await Shoot(window, "89-files-extract-two");
        var target = Directory.CreateDirectory(Path.Combine(folder, "taken")).FullName;
        Assert.True(await files.ExtractAsync([.. files.Selection.Select(r => r.Item!)], target, false));
        Assert.Equal(files.Selection.Select(r => (r.Name, r.Size)).Order(), new DirectoryInfo(target).GetFiles("*", SearchOption.AllDirectories).Select(f => (f.Name, f.Length)).Order());
        main.Workspace.IsDirty = false;
    });

    [Fact]
    public Task File_types_of_an_opened_msi_are_edited_like_our_own() => Run(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows Installer.");
        var project = Sample();
        project.FileAssociations.Clear();
        project.Certificates.Clear();
        project.ScheduledTasks.Clear();
        project.Drivers.Clear();
        var msi = (await new Msi.MsiBuilder().BuildAsync(project, new(folder), new())).Path;
        using (var db = MsiDatabase.Open(msi, MsiOpenMode.Transact))
        {
            foreach (var table in (string[])["Extension", "ProgId", "Verb"]) db.CreateTable(table, MsiSchema.Tables[table]);
            var file = db.ReadTable("File").First(f => f.Text("FileName").EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
            db.Execute("INSERT INTO `Extension` (`Extension`, `Component_`, `ProgId_`, `Feature_`) VALUES ('scp', ?, 'Suite.Project', ?)", file.Text("Component_"), db.ReadTable("Feature")[0].Text("Feature"));
            db.Execute("INSERT INTO `ProgId` (`ProgId`, `Description`, `Icon_`, `IconIndex`) VALUES ('Suite.Project', 'Suite project', 'suite.ico', 0)");
            db.Execute("INSERT INTO `Verb` (`Extension_`, `Verb`, `Sequence`, `Command`, `Argument`) VALUES ('scp', 'open', 0, '&Open', '\"%1\"')");
            db.Execute("INSERT INTO `Verb` (`Extension_`, `Verb`, `Sequence`, `Command`, `Argument`) VALUES ('scp', 'print', 1, '&Print', '/p \"%1\"')");
            db.Commit();
        }
        var (window, main) = Open();
        await main.OpenAsync(msi);
        main.Workspace!.NavigateTo("associations");
        var page = Assert.IsType<AssociationsPage>(main.Workspace.CurrentPage);
        Assert.False(page.HasRelated);
        page.Types.Selected = Assert.Single(page.Types.Visible);
        Assert.Equal(("scp", "Suite project"), (page.Types.Selected.Extension, page.Types.Selected.Description));
        Assert.Equal("The right-click menu also has: Print. These files have an icon of their own in the package.", page.TypeNote);
        Assert.False(page.CanChooseIcon);
        await Shoot(window, "151-file-types-of-an-msi");
        page.Types.Selected.Description = "Suite file";
        Assert.True(main.Workspace.IsDirty);
        page.Types.AddCommand.Execute(null);
        Assert.True(page is { CanChooseIcon: true, TypeNote: "" });
        await Shoot(window, "152-own-file-type");
    });

    [Fact]
    public Task Navigation_shows_what_an_opened_msi_contains() => Run(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows Installer.");
        var project = Sample();
        project.Certificates.Clear();
        project.ScheduledTasks.Clear();
        project.Drivers.Clear();
        project.Environment.Clear();
        project.CustomActions.Add(new() { Id = "t", Name = "AddTask", Kind = CustomActionKind.RunCommand, Target = "schtasks /create /tn A /tr b" });
        project.CustomActions.Add(new() { Id = "s", Name = "Choose", Kind = CustomActionKind.PowerShell, Target = "[int]$n = 1", Anchor = "InstallFiles" });
        var msi = (await new Msi.MsiBuilder().BuildAsync(project, new(folder), new())).Path;
        var (window, main) = Open();
        await main.OpenAsync(msi);
        var workspace = main.Workspace!;
        PageViewModel Page(string key) => workspace.AllPages.Single(p => p.Key == key);
        Assert.True(Page("files").HasCount && !Page("files").HasNothing);
        Assert.True(Page("environment").HasNothing && Page("drivers").HasNothing);
        Assert.False(Page("general").HasNothing || Page("tables").HasNothing || Page("signing").HasNothing);
        Assert.Equal(("+", false), (Page("tasks").CountText, Page("tasks").HasNothing));
        workspace.NavigateTo("tasks");
        await Shoot(window, "50-opened-msi");
        workspace.OpenRelatedCommand.Execute(Page("tasks").Related[0]);
        var actions = Assert.IsType<ActionsPage>(workspace.CurrentPage);
        Assert.Equal("AddTask", actions.Editor.Selected!.Name);

        // Setting a property moves the script to the stage where that works.
        actions.Reveal("Choose");
        await Shoot(window, "51-script");
        actions.SetPropertyCommand.Execute("INSTALLDIR");
        Assert.Equal(("[int]$n = 1\nSet-MsiProperty 'INSTALLDIR' 'value'", CustomActionTiming.Immediate, "CostFinalize"), (actions.Editor.Selected.Target.Replace("\r", ""), actions.Editor.Selected.Timing, actions.Editor.Selected.Anchor));
        actions.ReadPropertyCommand.Execute("Another property");
        Assert.EndsWith("$myproperty = Get-MsiProperty 'MYPROPERTY'", actions.Editor.Selected.Target);
        await Shoot(window, "52-script-set");

        workspace.NavigateTo("signing");
        workspace.Model.Signing.Source = SigningSource.SelfSigned;
        await Shoot(window, "53-self-signed");
        if (PackageSigner.FindSignTool() is not null)
        {
            // Saving signs with the certificate chosen here, and the choice stays for the next time.
            Assert.True(await workspace.SaveCoreAsync(false));
            Assert.Equal(SigningSource.SelfSigned, workspace.Model.Signing.Source);
#pragma warning disable SYSLIB0057 // The replacement does not read signed files.
            using var signer = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(msi);
#pragma warning restore SYSLIB0057
            using var own = PackageSigner.GetSelfSigned(workspace.Model.Msix.Publisher is { Length: > 0 } publisher ? publisher : "CN=OpenPackager test");
            using var store = new System.Security.Cryptography.X509Certificates.X509Store(System.Security.Cryptography.X509Certificates.StoreName.My, System.Security.Cryptography.X509Certificates.StoreLocation.CurrentUser);
            store.Open(System.Security.Cryptography.X509Certificates.OpenFlags.ReadWrite);
            store.Remove(own);
            Assert.Equal(own.GetCertHashString(), signer.GetCertHashString());
        }
        workspace.IsDirty = false;
    });

    [Fact]
    public Task Unsaved_project_work_survives_a_crash() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        var workspace = main.Workspace!;
        Assert.DoesNotContain("*", main.WindowTitle);
        workspace.Model.Product.Name = "Contoso Desk Pro";
        Assert.StartsWith("Contoso Desk Pro*", main.WindowTitle);
        workspace.Model.Product.Version = "9.9.9";
        workspace.Settle();
        await workspace.RecoveryWritten;
        Assert.Empty(Recovery.Find()); // Still running, so another window must not offer it.
        var copy = CrashCopy();

        workspace.IsDirty = false;
        workspace.Dispose();
        Directory.Move(copy, Path.Combine(Recovery.Root, "crashed"));
        (window, main) = Open();
        await Shoot(window, "02-recovered");
        await main.RestoreAsync(Assert.Single(main.Home.Recovered));
        Assert.Equal("9.9.9", main.Workspace!.Model.Product.Version);
        Assert.StartsWith("Contoso Desk Pro*", main.WindowTitle);
        Assert.Single(Directory.GetDirectories(Recovery.Root)); // The restored session protects itself again.
        main.Workspace.Dispose();
        Assert.Empty(Directory.GetDirectories(Recovery.Root));
    });

    [Fact]
    public Task Unsaved_table_and_manifest_edits_survive_a_crash() => Run(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows Installer.");
        var project = Sample();
        project.Certificates.Clear();
        project.Msi.Compression = CabCompression.MsZip;
        project.Registry.Clear();
        var paths = new PathResolver(folder);
        var msi = (await new Msi.MsiBuilder().BuildAsync(project, paths, new())).Path;
        var msix = (await new Msix.MsixBuilder().BuildAsync(project, paths, new())).Path;

        var (window, main) = Open();
        await main.OpenAsync(msi);
        await EditTable(main.Workspace!, "FIRST");
        await main.Workspace!.Page<FilesPage>()!.DropAsync([Path.Combine(folder, "readme.txt")]);
        main.Workspace.Model.Files.Add(new() { Id = "added.txt", Name = "added.txt", DirectoryId = "INSTALLDIR", SourcePath = Path.Combine(folder, "readme.txt") });
        main.Workspace.Settle();
        await EditTable(main.Workspace, "SECOND");
        main.Workspace.Model.Product.Manufacturer = "Restored Ltd";
        main.Workspace.Settle();
        main = await CrashAndRestore(main);
        Assert.Equal("Restored Ltd", main.Workspace!.Model.Product.Manufacturer);
        var saved = Path.Combine(folder, "restored.msi");
        main.Workspace.Document.Save(saved);
        main.Workspace.IsDirty = false;
        await main.OpenAsync(saved);
        Assert.Equal(["FIRST", "SECOND"], main.Workspace!.Model.Properties.Select(p => p.Name).Where(n => n is "FIRST" or "SECOND").Order());
        Assert.Contains(main.Workspace.Model.Files, f => f.Name == "added.txt");
        Assert.True(await main.Workspace.Page<FilesPage>()!.ExtractAsync(main.Workspace.Model.Files, Path.Combine(folder, "x"), true));

        await main.OpenAsync(msix);
        var manifest = main.Workspace!.Page<ManifestPage>()!;
        main.Workspace.NavigateTo("manifest");
        manifest.Xml = manifest.Xml.Replace("10.0.19041.0", "10.0.22000.0");
        manifest.ApplyCommand.Execute(null);
        main.Workspace.Model.Msix.DisplayName = "After manifest";
        main.Workspace.Settle();
        main = await CrashAndRestore(main);
        Assert.Equal(("10.0.22000.0", "After manifest"), (main.Workspace!.Model.Msix.MinVersion, main.Workspace.Model.Msix.DisplayName));
        main.Workspace.Dispose();
    });

    [Fact]
    public Task BuildsTheManifest() => Run(async () =>
    {
        var (window, main) = Open();
        ProjectSerializer.Save(Sample(), Path.Combine(folder, "manifest.opkg"));
        await main.OpenAsync(Path.Combine(folder, "manifest.opkg"));
        var workspace = main.Workspace!;
        workspace.NavigateTo("manifest");
        var page = workspace.Page<ManifestPage>()!;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("", page.Problem);
        ManifestNode Node(string title) => page.Nodes.SelectMany(n => n.All()).First(n => n.Title == title);
        Assert.DoesNotContain(page.Nodes[0].All(), n => n.HasMistake || n.IsEdited);
        await Shoot(window, "manifest");

        // What other pages have can be seen here and changed there.
        page.Selected = Node("Identity");
        Dispatcher.UIThread.RunJobs();
        Assert.True(page.Selected.Fields.First(f => f.Label == "Version").IsLocked);
        Assert.False(page.Selected.CanRemove);
        await Shoot(window, "manifest-identity");
        page.OpenPageCommand.Execute("general");
        Assert.Equal("general", workspace.CurrentPage!.Key);
        workspace.NavigateTo("manifest");

        // A setting, by hand.
        page.Selected = Node("Application");
        Dispatcher.UIThread.RunJobs();
        var several = page.Selected.Fields.Single(f => f.Label == "Can run several times");
        Assert.Equal(["Not set", "Yes", "No"], several.Choices);
        Assert.Equal("Not set", several.Choice);
        several.Choice = "Yes";
        workspace.Settle();
        Assert.True(workspace.IsDirty);
        Assert.Contains("desktop4:SupportsMultipleInstances=\"true\"", page.Xml);
        Assert.True(Node("Application").IsEdited && !Node("Identity").IsEdited);
        // The page is still the same after it was saved in the project, so that nobody loses the cursor.
        Assert.Same(several, page.Selected.Fields.Single(f => f.Label == "Can run several times"));
        await Shoot(window, "manifest-application");

        // Something new, with a mistake to put right.
        var add = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "AddButton");
        add.Flyout!.ShowAt(add);
        Dispatcher.UIThread.RunJobs();
        await Shoot(window, "manifest-add");
        Assert.True(add.Flyout.IsOpen);
        add.Flyout.Hide();
        page.Selected.Additions.Single(a => a.Title == "Right-click menu").Command.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Entries in the right-click menu", page.Selected!.Title);
        page.Selected = Node("Menu entry");
        Dispatcher.UIThread.RunJobs();
        var id = page.Selected.Fields.Single(f => f.Label == "Class ID");
        Assert.Contains("No COM server", id.Problem);
        Assert.True(Node("Entries in the right-click menu").HasMistake && page.Nodes[0].HasMistake && page.Selected.Parent!.IsExpanded);
        await Shoot(window, "manifest-mistake");
        page.Selected = Node("Application");
        page.Selected.Additions.Single(a => a.Title == "COM server in a program").Command.Execute(null);
        Node("COM class").Fields.Single(f => f.Label == "Class ID").Value = id.Value;
        Assert.False(Node("Menu entry").HasMistake);

        // An example from the web. A mistake in it changes nothing.
        page.Selected = Node("Application");
        page.Pasted = "<uap3:Extension Category=\"windows.appUriHandler\">";
        page.PasteCommand.Execute(null);
        Assert.Contains("not valid XML", page.Problem);
        page.Pasted = "<uap3:Extension Category=\"windows.appUriHandler\"><uap3:AppUriHandler><uap3:Host Name=\"example.com\" /></uap3:AppUriHandler></uap3:Extension>";
        page.PasteCommand.Execute(null);
        Assert.Equal(("", "", "Opens web links"), (page.Problem, page.Pasted, page.Selected!.Title));
        workspace.Settle();
        window.RequestedThemeVariant = ThemeVariant.Dark;
        await Shoot(window, "manifest-dark");
        window.RequestedThemeVariant = ThemeVariant.Light;

        // Undo, redo and remove.
        workspace.UndoCommand.Execute(null);
        page = workspace.Page<ManifestPage>()!;
        Assert.DoesNotContain("example.com", page.Xml);
        workspace.RedoCommand.Execute(null);
        page = workspace.Page<ManifestPage>()!;
        Assert.Contains("example.com", page.Xml);
        page.RemoveCommand.Execute(Node("Opens web links"));
        Assert.DoesNotContain("example.com", page.Xml);
        Assert.Equal("Application", page.Selected!.Title);

        // As text. A value of another page stays there, everything else can be changed.
        page.View = "XML";
        Dispatcher.UIThread.RunJobs();
        var version = System.Text.RegularExpressions.Regex.Match(page.Xml, " Version=\"([^\"]+)\"").Groups[1].Value;
        page.Xml = page.Xml.Replace($" Version=\"{version}\"", " Version=\"9.9.9.9\"");
        Assert.True(page.IsChanged);
        page.ApplyCommand.Execute(null);
        Assert.Contains("on the General page", page.Problem);
        page.RevertCommand.Execute(null);
        page.Xml = page.Xml.Replace("SupportsMultipleInstances=\"true\"", "SupportsMultipleInstances=\"false\"");
        page.ApplyCommand.Execute(null);
        Assert.Equal("", page.Problem);
        await Shoot(window, "manifest-xml");
        page.View = "Builder";
        Assert.Equal("No", Node("Application").Fields.Single(f => f.Label == "Can run several times").Choice);

        // It is in the project file, and gone after a reset.
        workspace.Settle();
        Assert.NotEmpty(ProjectSerializer.Deserialize(ProjectSerializer.Serialize(workspace.Model)).Msix.ManifestEdits);
        page.ResetCommand.Execute(null);
        Assert.False(page.HasChanges);
        Assert.DoesNotContain("SupportsMultipleInstances", page.Xml);
        window.Width = 1000;
        await Shoot(window, "manifest-narrow");
        workspace.IsDirty = false;
    });

    [Fact]
    public Task HelpsProgramsThatBreakTheRules() => Run(async () =>
    {
        var (window, main) = Open();
        var project = Sample();
        project.Environment.Add(new() { Id = "home", Name = "CONTOSO_HOME", Value = "C:\\Contoso" });
        ProjectSerializer.Save(project, Path.Combine(folder, "fixups.opkg"));
        await main.OpenAsync(Path.Combine(folder, "fixups.opkg"));
        var workspace = main.Workspace!;
        workspace.NavigateTo("fixups");
        var page = workspace.Page<FixupsPage>()!;
        await Shoot(window, "fixups-empty");
        page.SuggestCommand.Execute(null);
        Assert.Contains(page.Workspace.Model.Fixups, f => f is { Kind: FixupKind.Variable, Name: "CONTOSO_HOME" });
        Assert.Contains(page.Workspace.Model.Fixups, f => f.Kind == FixupKind.Libraries); // de\Contoso.resources.dll
        var known = page.Count;
        page.SuggestCommand.Execute(null);
        Assert.Equal(known, page.Count);

        page.Editor.AddCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var item = page.Editor.Selected!;
        Assert.True(page.IsFiles && page.HasFolder && !page.IsRegistry);
        item.Files = "*.log; *.ini";
        await Shoot(window, "fixups");
        item.Kind = FixupKind.Registry;
        Assert.True(page.IsRegistry && !page.HasFolder);
        Assert.Contains(ProjectValidator.Validate(workspace.Model, workspace.Paths, PackageFormats.Msix), p => p.Section == "fixups" && p.ItemId == item.Id);
        item.Key = "Software\\Contoso";
        item.RegistryFix = RegistryFix.IgnoreDelete;
        Assert.Contains("told that it worked", page.Explanation);
        window.RequestedThemeVariant = ThemeVariant.Dark;
        await Shoot(window, "fixups-registry-dark");
        window.RequestedThemeVariant = ThemeVariant.Light;

        // The manifest shows the launcher, and where the program is chosen.
        workspace.NavigateTo("manifest");
        Assert.Contains("PsfLauncher64.exe", workspace.Page<ManifestPage>()!.Xml);

        // An MSIX that has them shows them.
        project.Fixups.Add(new() { Id = "f", Kind = FixupKind.SaveFiles, Files = "*.log" });
        project.Certificates.Clear();
        project.Registry.Clear(); // Wine has no hives.
        var path = Path.Combine(folder, "fixups.msix");
        await new MsixBuilder().BuildAsync(project, new PathResolver(folder), new BuildOptions { OutputPath = path, Sign = false });
        workspace.IsDirty = false;
        await main.OpenAsync(path);
        workspace = main.Workspace!;
        workspace.NavigateTo("fixups");
        page = workspace.Page<FixupsPage>()!;
        Assert.Equal("*.log", Assert.Single(workspace.Model.Fixups).Files);
        Assert.True(page.CanEdit);
        await Shoot(window, "fixups-msix");
        workspace.IsDirty = false;
    });

    [Fact]
    public Task WarnsPeopleBeforeAnInstallation() => Run(async () =>
    {
        Assert.Equal(["999", "9999", "10k", "100k", "1.2M"], ((int[])[999, 9999, 10_000, 100_000, 1_250_000]).Select(n => Text.ShortCount(n).Replace(',', '.')));

        var (window, main) = Open();
        ProjectSerializer.Save(Sample(), Path.Combine(folder, "warning.opkg"));
        await main.OpenAsync(Path.Combine(folder, "warning.opkg"));
        var workspace = main.Workspace!;
        workspace.NavigateTo("warning");
        var page = workspace.Page<UserWarningPage>()!;
        await Shoot(window, "warning-off");
        Assert.False(page.IsOn);
        page.TurnOnCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var view = window.GetVisualDescendants().OfType<UserWarningView>().Single();
        var card = view.GetVisualDescendants().OfType<WarningCard>().Single();
        T Find<T>(string name) where T : Control => view.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        void Press(string name) { Find<Button>(name).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }
        await Shoot(window, "warning");
        // The preview has a theme of its own, also when that is the app's.
        Assert.NotNull(Find<Avalonia.Controls.Shapes.Path>("ActionIcon").Fill);
        Assert.StartsWith(workspace.Model.Product.Name + " is about to be updated", string.Concat(Find<TextBlock>("Message").Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text)));

        // The marks of the popup's text.
        Assert.Equal("[color=#D13438][size=20][b]Now[/b][/size][/color] [[b] [ProductName]", RichText.Serialize(RichText.Parse("[size=20][b][color=#D13438]Now[/color][/b][/size] [[b] [ProductName]")));
        Assert.Equal([new("A ", default), new("[b]&Co 1.0", new(true, false, null, null)), new("!", default)], RichText.Fill("A [b][ProductName] [ProductVersion][/b]!", "[b]&Co", "1.0"));
        Assert.Equal("[/b] a [size=x] [b", string.Concat(RichText.Parse("[/b] a [size=x] [b").Select(r => r.Text)));
        foreach (var color in new[] { Avalonia.Media.Colors.White, Avalonia.Media.Colors.Black, Avalonia.Media.Colors.Yellow, Avalonia.Media.Colors.Navy })
            Assert.InRange(ReadableColors.Luminance(ReadableColors.Clamp(color)), 0.12, 0.30);

        for (var hue = 0; hue < 360; hue += 15)
            foreach (var (strength, level) in new[] { (0.0, 0.0), (0.0, 1.0), (1.0, 0.0), (1.0, 1.0), (0.5, 0.5) }) Assert.True(ReadableColors.IsReadable(ReadableColors.At(hue, strength, level)));
        Assert.All(Text.Accents, a => Assert.True(ReadableColors.StandsOut(Avalonia.Media.Color.Parse(a)), a));

        // The editor shows the text as it will look, and its buttons change what is selected.
        var editor = Find<RichTextEditor>("Editor");
        T Tool<T>(string name) where T : Control => editor.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        var box = Tool<RichTextBox>("Box");
        void Toggle(string name) { var b = Tool<Avalonia.Controls.Primitives.ToggleButton>(name); b.IsChecked = b.IsChecked != true; Dispatcher.UIThread.RunJobs(); }
        void Select(int from, int to) { (box.SelectionStart, box.SelectionEnd) = (from, to); Dispatcher.UIThread.RunJobs(); }
        box.Focus();
        box.Text = "Save your work now.";
        Select(5, 9);
        Toggle("Bold");
        Assert.Equal("Save [b]your[/b] work now.", page.Settings.Message);
        Toggle("Italic");
        Assert.Equal("Save [b][i]your[/i][/b] work now.", page.Settings.Message);
        Toggle("Bold");
        Assert.Equal("Save [i]your[/i] work now.", page.Settings.Message);
        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.I, Avalonia.Input.RawInputModifiers.Control);
        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.B, Avalonia.Input.RawInputModifiers.Control);
        Assert.Equal("Save [b]your[/b] work now.", page.Settings.Message);
        Select(15, 18);
        Assert.False(Tool<Avalonia.Controls.Primitives.ToggleButton>("Bold").IsChecked);
        Tool<NumericUpDown>("Size").Value = 18;
        Tool<ReadableColorPicker>("Colour").Color = Avalonia.Media.Color.Parse("#D13438");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Save [b]your[/b] work [color=#D13438][size=18]now[/size][/color].", page.Settings.Message);
        // What is typed inside a word looks like the word.
        Select(9, 9);
        window.KeyTextInput("s");
        Assert.Equal("Save [b]yours[/b] work [color=#D13438][size=18]now[/size][/color].", page.Settings.Message);
        var runs = Find<TextBlock>("Message").Inlines!.OfType<Avalonia.Controls.Documents.Run>().ToList();
        Assert.Contains(runs, r => r.Text == "yours" && r.FontWeight == Avalonia.Media.FontWeight.Bold);
        Assert.Contains(runs, r => r.Text == "now" && r.FontSize == 18);
        await Shoot(window, "warning-editor");
        var colours = Tool<ReadableColorPicker>("Colour").GetVisualDescendants().OfType<DropDownButton>().Single();
        Select(16, 19);
        colours.Flyout!.ShowAt(colours);
        Dispatcher.UIThread.RunJobs();
        await Shoot(window, "warning-colour");
        // A click on the field, and the arrow keys.
        var field = ((Control)((Flyout)colours.Flyout!).Content!).GetVisualDescendants().OfType<ReadableColorField>().Single();
        var from = Tool<ReadableColorPicker>("Colour").Color;
        field.Focus();
        var top = TopLevel.GetTopLevel(field)!;
        var at = field.TranslatePoint(new(field.Bounds.Width * 0.6, 20), top)!.Value;
        top.MouseDown(at, Avalonia.Input.MouseButton.Left);
        top.MouseUp(at, Avalonia.Input.MouseButton.Left);
        var picked = Tool<ReadableColorPicker>("Colour").Color;
        Assert.NotEqual(from, picked);
        Assert.InRange(picked.ToHsv().H, 205, 227);
        Assert.Contains($"[color=#{picked.R:X2}{picked.G:X2}{picked.B:X2}][size=18]now", page.Settings.Message);
        await Shoot(window, "warning-colour2");
        colours.Flyout!.Hide();
        Select(16, 19);
        Tool<Button>("NoColour").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("Save [b]yours[/b] work [size=18]now[/size].", page.Settings.Message);
        box.SelectAll();
        Tool<Button>("Plain").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("Save yours work now.", page.Settings.Message);
        // Changed from outside, such as by going back a step.
        page.Settings.Message = "[b][ProductName][/b] is about to be updated, which can [i]interrupt your work[/i] or a call. [color=#D13438]Please save your work[/color] before you continue.";
        Dispatcher.UIThread.RunJobs();
        Assert.StartsWith("[ProductName] is about", box.Text);

        // The preview follows the settings. A picture that does not exist is left out.
        (page.Settings.Action, page.Settings.Minutes, page.Settings.CanDelay, page.Settings.Accent) = ("Upgrade", 20, true, "#C7F9CC");
        (page.Settings.Programs, page.Settings.LogoPath) = ("teams.exe; outlook.exe; Contoso Customer Desktop.exe", "missing.png");
        page.SelectedIcon = page.Icons.First(i => i.Name == "Network");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(("Network", true, 4), (page.Settings.Icon, card.Warning.DaysLeft > 0, card.Warning.Programs.Count));
        Assert.Contains("If no choice is made, the Upgrade will Continue after the timer below expires in 20min", Find<TextBlock>("Countdown").Text);
        Assert.False(Find<Canvas>("Tab").IsVisible);
        page.Settings.WhenTimeIsUp = WarningFallback.Stop;
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("the Upgrade will Skip", Find<TextBlock>("Countdown").Text);
        page.Settings.WhenTimeIsUp = WarningFallback.Continue;
        File.WriteAllBytes(Path.Combine(folder, "company.png"), LogoImages.Render(LogoImages.Placeholder("Contoso"), 128, 128));
        page.Settings.LogoPath = Path.Combine(folder, "company.png");
        page.OnDark = true;
        Dispatcher.UIThread.RunJobs();
        Assert.True(Find<Canvas>("Tab").IsVisible);
        await Shoot(window, "warning-dark");

        // The app has the logo of the package, or one of its own.
        Assert.Equal((false, true), (page.HasAppLogo, page.HasAppLogoText));
        page.Settings.AppLogoPath = Path.Combine(folder, "company.png");
        Dispatcher.UIThread.RunJobs();
        Assert.True(page.HasAppLogo && Find<Image>("ProductIcon").IsVisible);
        // And the days that are left.
        Assert.Equal("7 days remaining", ToolTip.GetTip(Find<Button>("Later")));
        page.Settings.DaysToDelay = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("1 day remaining", ToolTip.GetTip(Find<Button>("Later")));
        Press("Later");
        Assert.True(Find<StackPanel>("FinalNotice").IsVisible);
        await Shoot(window, "warning-final-dark");
        Press("Understood");
        Assert.True(Find<StackPanel>("Picker").IsVisible);
        Press("Back");
        Assert.True(Find<StackPanel>("Question").IsVisible);
        page.Settings.DaysToDelay = 3;
        window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Company logo").BringIntoView();
        await Shoot(window, "warning-look-dark");
        window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "When the time is up").BringIntoView();
        await Shoot(window, "warning-days-dark");

        // Later asks for a time on the same day.
        DateTime? until = null;
        card.Clock = () => new(2026, 3, 5, 14, 2, 0);
        card.Decided += time => until = time;
        Press("Later");
        await Shoot(window, "warning-later-dark");
        var clock = Find<ClockTimePicker>("Time");
        T Part<T>(string name) where T : Control => clock.GetLogicalDescendants().OfType<T>().Single(c => c.Name == name);
        Assert.Equal(new TimeSpan(14, 32, 0), clock.Time);
        clock.IsOpen = true;
        await Shoot(window, "warning-clock-dark");
        // A click on the hour, after which it asks for the minute.
        void Click(double x, double y)
        {
            var face = Part<Canvas>("Face");
            var root = TopLevel.GetTopLevel(face)!;
            var place = face.TranslatePoint(new(x, y), root)!.Value;
            root.MouseDown(place, Avalonia.Input.MouseButton.Left);
            root.MouseUp(place, Avalonia.Input.MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
        Click(139, 32);
        Assert.Equal(new TimeSpan(13, 32, 0), clock.Time);
        Assert.False(Find<Button>("Delay").IsEnabled);
        Assert.True(Find<TextBlock>("PickerNote").IsVisible);
        Click(32, 139);
        Assert.Equal(new TimeSpan(13, 40, 0), clock.Time);
        await Shoot(window, "warning-minutes-dark");
        Part<Avalonia.Controls.Primitives.ToggleButton>("Am").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(new TimeSpan(1, 40, 0), clock.Time);
        Part<Avalonia.Controls.Primitives.ToggleButton>("Pm").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Part<Button>("Hour").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Part<Canvas>("Face").Focus();
        TopLevel.GetTopLevel(Part<Canvas>("Face"))!.KeyPressQwerty(Avalonia.Input.PhysicalKey.ArrowUp, Avalonia.Input.RawInputModifiers.None);
        TopLevel.GetTopLevel(Part<Canvas>("Face"))!.KeyPressQwerty(Avalonia.Input.PhysicalKey.ArrowUp, Avalonia.Input.RawInputModifiers.None);
        Assert.Equal(new TimeSpan(15, 40, 0), clock.Time);
        Part<Button>("Done").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.False(clock.IsOpen);
        Assert.False(Find<TextBlock>("PickerNote").IsVisible);
        page.OnDark = false;
        await Shoot(window, "warning-later");
        Press("Delay");
        Assert.Equal(new DateTime(2026, 3, 5, 15, 40, 0), until);
        Assert.False(Find<StackPanel>("Picker").IsVisible);
        // Late in the evening, the last time of the day, and then none.
        card.Clock = () => new(2026, 3, 5, 23, 40, 0);
        Press("Later");
        Press("Delay");
        Assert.Equal(new DateTime(2026, 3, 5, 23, 59, 0), until);
        card.Clock = () => new(2026, 3, 5, 23, 59, 30);
        card.SetRemaining(TimeSpan.FromMinutes(5));
        Assert.False(Find<Button>("Later").IsVisible);
        // Midnight goes by while the message is there.
        card.Day = new(2026, 3, 5);
        card.Clock = () => new(2026, 3, 6, 0, 1, 0);
        card.SetRemaining(TimeSpan.FromMinutes(5));
        Assert.False(Find<Button>("Later").IsVisible);
        card.Day = null;
        card.SetRemaining(TimeSpan.FromMinutes(5));
        Assert.True(Find<Button>("Later").IsVisible);

        // When the days have run out there is no Later.
        page.LastTime = true;
        workspace.Model.Product.Name = "Contoso Secure Network Access and Telephony Client for Enterprises";
        Dispatcher.UIThread.RunJobs();
        Assert.False(Find<Button>("Later").IsVisible);
        Assert.StartsWith("The Upgrade will Continue", Find<TextBlock>("Countdown").Text);
        await Shoot(window, "warning-last");
        window.Width = 1000;
        await Shoot(window, "warning-narrow");

        // The real window closes with the answer.
        WarningResult? result = null;
        var popup = new WarningWindow(page.Content) { RequestedThemeVariant = ThemeVariant.Light };
        popup.Finished += r => result = r;
        popup.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(popup.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single(p => p.Name == "ActionIcon").Fill);
        popup.Close();
        Assert.True(popup.IsVisible);
        popup.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "Continue").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(WarningAnswer.Continue, result!.Answer);
        // Only once whatever pressed the button has its reply.
        Dispatcher.UIThread.RunJobs();
        Assert.False(popup.IsVisible);
        workspace.IsDirty = false;
    });

    [Fact]
    public Task CompanyLook() => Run(async () =>
    {
        var logo = Path.Combine(folder, "logo.png");
        using (var picture = new System.Drawing.Bitmap(64, 64)) { using (var g = System.Drawing.Graphics.FromImage(picture)) g.Clear(System.Drawing.Color.White); picture.Save(logo); }
        var (window, main) = Open();
        main.CompanyCommand.Execute(null);
        var look = Assert.IsType<CompanyViewModel>(((ToolHost)main.Current).Tool);
        look.Accent = "nonsense";
        Assert.False(CompanySettings.Personal.HasAccent);
        look.Accent = "#8A2BE2";
        // What the button does once a file is chosen.
        CompanySettings.Personal.WithLogo(logo).Save(CompanySettings.PersonalPath);
        main.CloseTool();
        main.CompanyCommand.Execute(null);
        look = (CompanyViewModel)((ToolHost)main.Current).Tool;
        Assert.Equal(("#8A2BE2", true, false, ""), (look.Accent, look.HasLogo, look.HasShared, look.Problem));
        Assert.NotNull(look.Preview.CompanyLogo);
        await Shoot(window, "company");

        // A new warning starts with it, and it can still be changed.
        ProjectSerializer.Save(Sample(), Path.Combine(folder, "look.opkg"));
        await main.OpenAsync(Path.Combine(folder, "look.opkg"));
        var workspace = main.Workspace!;
        workspace.NavigateTo("warning");
        var page = workspace.Page<UserWarningPage>()!;
        page.IsOn = true;
        Assert.Equal("#8A2BE2", page.Settings.Accent);
        Assert.Equal(File.ReadAllBytes(logo), File.ReadAllBytes(page.Settings.LogoPath));
        Assert.True(page is { CanChangeLogo: true, CanChangeAccent: true, HasCompanyText: false });
        page.Settings.Accent = "#112233";
        (page.IsOn, page.IsOn) = (false, true);
        Assert.Equal("#112233", page.Settings.Accent);

        // The administrator's choice wins, and leaves the project alone.
        new CompanySettings { Accent = "#007A5A" }.WithLogo(logo).Save(CompanySettings.SharedPath);
        page.CompanyCommand.Execute(null);
        await Shoot(window, "company-shared");
        Assert.True(((CompanyViewModel)((ToolHost)main.Current).Tool).HasShared);
        main.CloseTool();
        workspace.NavigateTo("general");
        workspace.NavigateTo("warning");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(("#007A5A", "#112233"), (page.Content.Accent, page.Settings.Accent));
        Assert.True(page is { CanChangeLogo: false, CanChangeAccent: false, HasCompanyText: true });
        window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == page.CompanyText).BringIntoView();
        await Shoot(window, "warning-company");
        workspace.IsDirty = false;
    });

    private static async Task EditTable(WorkspaceViewModel workspace, string property)
    {
        workspace.NavigateTo("general");
        workspace.NavigateTo("tables");
        var tables = workspace.Page<TablesPage>()!;
        for (var i = 0; i < 100 && (tables.IsLoading || tables.Tables.Count == 0); i++) await Task.Delay(50);
        tables.SelectedTable = tables.Tables.First(t => t.Name == "Property");
        tables.NewRowCommand.Execute(null);
        (tables.Cells[0].Value, tables.Cells[1].Value) = (property, "1");
        tables.ApplyRowCommand.Execute(null);
        Assert.Equal("", tables.Problem);
    }

    /// <summary>Copies the recovery folder the way a crash would leave it.</summary>
    private string CrashCopy()
    {
        var copy = Directory.CreateDirectory(Path.Combine(folder, "crash-" + Guid.NewGuid().ToString("N"))).FullName;
        File.Copy(Path.Combine(Assert.Single(Directory.GetDirectories(Recovery.Root)), "state.json"), Path.Combine(copy, "state.json"));
        File.WriteAllText(Path.Combine(copy, "in-use"), ""); // Left behind, but no longer held open.
        return copy;
    }

    private async Task<MainWindowViewModel> CrashAndRestore(MainWindowViewModel main)
    {
        await main.Workspace!.RecoveryWritten;
        var copy = CrashCopy();
        main.Workspace.IsDirty = false;
        main.Workspace.Dispose();
        Directory.Move(copy, Path.Combine(Recovery.Root, "crashed"));
        (var window, main) = Open();
        await main.RestoreAsync(Assert.Single(main.Home.Recovered));
        Assert.Null(window.Shell.Current?.Text);
        return main;
    }

    // ---- Variables ----

    private static VariableTextBox Box(MainWindow window, string label) =>
        window.GetVisualDescendants().OfType<Field>().Single(f => f.Label == label && f.IsEffectivelyVisible).GetVisualDescendants().OfType<VariableTextBox>().Single();
    private static List<string> Pills(VariableTextBox box) => [.. box.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("variable")).OrderBy(b => b.Bounds.X).Select(b => ((TextBlock)b.Child!).Text!)];
    private static async Task Settled() { for (var i = 0; i < 3; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); } }
    private static async Task Press(MainWindow window, params PhysicalKey[] keys) { foreach (var key in keys) { window.KeyPressQwerty(key, RawInputModifiers.None); await Settled(); } }
    private static async Task Hold(MainWindow window, PhysicalKey key) { window.KeyPressQwerty(key, RawInputModifiers.Control); await Settled(); }
    private static async Task Type(MainWindow window, string text) { foreach (var c in text) window.KeyTextInput(c.ToString()); await Settled(); }

    [Fact]
    public Task Variables_are_searched_and_inserted_while_typing() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Sample()));
        var workspace = main.Workspace!;
        workspace.NavigateTo("build");
        await Settled();
        var output = workspace.Model.Output;
        var box = Box(window, "File name");
        Assert.Equal(["ProductName", "Version", "Architecture"], Pills(box));
        await Shoot(window, "v01-build");

        // Typed, searched and chosen with Enter. The project keeps its own way of writing them.
        box.FocusAll();
        await Type(window, "setup-$");
        Assert.True(box.List.IsOpen);
        Assert.Equal(["ProductName", "Version", "Architecture", "Manufacturer"], box.List.Shown.Select(v => v.Name));
        Assert.Equal(workspace.Model.Product.Name, box.List.Shown[0].Value);
        await Shoot(window, "v02-list");
        await Type(window, "{product n");
        await Shoot(window, "v02b-search");
        Assert.Equal("ProductName", box.List.Shown[0].Name);
        await Press(window, PhysicalKey.Enter);
        Assert.False(box.List.IsOpen);
        Assert.Equal("setup-${Name}", output.FileName);
        await Type(window, "_{");
        await Press(window, PhysicalKey.ArrowDown, PhysicalKey.ArrowDown, PhysicalKey.ArrowUp, PhysicalKey.Tab);
        Assert.Equal("setup-${Name}_${Version}", output.FileName);
        Assert.Equal(["ProductName", "Version"], Pills(box));
        Assert.True(box.IsKeyboardFocusWithin);

        // One piece for the caret and for Backspace, and undo brings it back.
        await Press(window, PhysicalKey.ArrowLeft, PhysicalKey.ArrowLeft);
        Assert.Equal("setup-${Name}".Length, box.Editor.CaretOffset);
        await Press(window, PhysicalKey.Backspace);
        Assert.Equal("setup-_${Version}", output.FileName);
        await Hold(window, PhysicalKey.Z);
        Assert.Equal("setup-${Name}_${Version}", output.FileName);
        Assert.Equal(["ProductName", "Version"], Pills(box));
        await Hold(window, PhysicalKey.Y);
        Assert.Equal("setup-_${Version}", output.FileName);

        // Copied text is what the project has, and pasting it gives the same variables. Lines have no place in a name.
        await Hold(window, PhysicalKey.A);
        await Hold(window, PhysicalKey.C);
        await Press(window, PhysicalKey.End);
        await Hold(window, PhysicalKey.V);
        Assert.Equal("setup-_${Version}setup-_${Version}", output.FileName);
        Assert.Equal(2, Pills(box).Count);
        await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(window.Clipboard!, "a\r\nb\r\n");
        await Hold(window, PhysicalKey.A);
        await Hold(window, PhysicalKey.V);
        Assert.Equal("a b", output.FileName);
        await Press(window, PhysicalKey.Enter);
        Assert.Equal("a b", output.FileName);

        // Escape leaves the text alone, until another one is begun.
        await Type(window, "$");
        await Press(window, PhysicalKey.Escape);
        Assert.False(box.List.IsOpen);
        await Type(window, "V");
        Assert.False(box.List.IsOpen);
        await Type(window, "ersion $nothing");
        Assert.False(box.List.IsOpen);
        Assert.Equal("a b$Version $nothing", output.FileName);

        // Ctrl+Space and the button need no opening character. What is typed next still searches.
        output.FileName = "";
        await Hold(window, PhysicalKey.Space);
        Assert.True(box.List.IsOpen);
        await Type(window, "arch");
        await Press(window, PhysicalKey.Enter);
        Assert.Equal("${Architecture}", output.FileName);
        var button = box.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "Insert");
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Settled();
        var item = box.List.Items[1];
        var top = TopLevel.GetTopLevel(item)!;
        var at = item.TranslatePoint(new(20, 10), top)!.Value;
        top.MouseDown(at, MouseButton.Left);
        top.MouseUp(at, MouseButton.Left);
        await Settled();
        Assert.Equal("${Architecture}${Version}", output.FileName);
        Assert.True(box.IsKeyboardFocusWithin && !box.List.IsOpen);

        // The Tab key goes on to the next box, and an issue leads to this one.
        await Press(window, PhysicalKey.Tab);
        Assert.False(box.IsKeyboardFocusWithin);
        Assert.Equal("${Architecture}${Version}", output.FileName);
        box.FocusAll();
        Assert.Equal(output.FileName, box.Editor.SelectedText);
        await Hold(window, PhysicalKey.A);
        await Type(window, "[x]{");
        await Press(window, PhysicalKey.Escape);
        window.RequestedThemeVariant = ThemeVariant.Dark;
        output.FileName = "${Name}-${Version} ${Unknown.Thing}";
        await Hold(window, PhysicalKey.Space);
        await Shoot(window, "v03-list-dark");
        Assert.Equal(["ProductName", "Version"], Pills(box));
    });

    [Fact]
    public Task Boxes_offer_the_variables_that_work_there_and_keep_other_text() => Run(async () =>
    {
        var (window, main) = Open();
        var project = Sample();
        project.Formats = PackageFormats.Msi;
        project.Properties.Add(new() { Id = "SERVER", Name = "SERVER", Value = "example.com" });
        main.Show(new ProjectDocument(project));
        var workspace = main.Workspace!;
        var model = workspace.Model;

        // Showing a text never changes it, whatever is in it.
        workspace.NavigateTo("registry", "r2");
        await Settled();
        var item = model.Registry.Single(r => r.Id == "r2");
        item.Type = RegistryValueType.String;
        var box = Box(window, "Value");
        foreach (var (text, pills) in new (string, string[])[]
        {
            (@"[INSTALLDIR]data", ["INSTALLDIR"]), (@"[\[]INSTALLDIR[\]]", []), ("[[SERVER]]", ["SERVER"]), ("{[SERVER]:80}", ["SERVER"]), ("[server] [Nothing] [~]", []), ("[%PATH];[SERVER]", ["%PATH%", "SERVER"]),
            ("a\r\nb\n[SERVER]\r\n", ["SERVER"]), ("[#Contoso", []), ("tab\there [", []), ("[SERVER][SERVER]", ["SERVER", "SERVER"])
        })
        {
            item.Value = text;
            await Settled();
            Assert.Equal((text, text), (item.Value, box.Editor.Text));
            Assert.Equal(pills, Pills(box));
        }

        // Known text that is typed by hand becomes a variable as well. An escaped bracket opens nothing.
        item.Value = "";
        box.FocusAll();
        await Type(window, "[SERVER]");
        Assert.False(box.List.IsOpen);
        Assert.Equal(["SERVER"], Pills(box));
        await Type(window, @"[\[");
        Assert.False(box.List.IsOpen);
        await Type(window, "]");
        await Press(window, PhysicalKey.Enter);
        await Type(window, "[install f");
        Assert.Equal("INSTALLDIR", box.List.Shown[0].Name);
        await Shoot(window, "v04-registry");
        await Press(window, PhysicalKey.Enter);
        Assert.Equal(@"[SERVER][\[]" + "\n[INSTALLDIR]", item.Value.ReplaceLineEndings("\n"));

        IReadOnlyList<string> Offered(VariableTextBox b) => [.. ProjectVariables.For(workspace, b.Use).All.Select(v => v.Token)];
        Assert.Superset(new HashSet<string> { "[ProductName]", "[SERVER]", "[INSTALLDIR]", "[ProgramFiles64Folder]" }, new HashSet<string>(Offered(box)));
        Assert.Contains(Offered(box), t => t.StartsWith("[#"));
        item.Type = RegistryValueType.DWord;
        Assert.Contains("[SERVER]", Offered(box));
        Assert.DoesNotContain("[INSTALLDIR]", Offered(box));
        item.Type = RegistryValueType.Binary;
        Assert.Empty(Offered(box));
        item.Type = RegistryValueType.String;
        model.Formats = PackageFormats.Msix;
        Assert.Equal(["[INSTALLDIR]"], Offered(new() { Use = ((RegistryPage)workspace.CurrentPage!).ValueVariables }));
        model.Formats = PackageFormats.Msi;

        // Folders are not known yet at the start of setup.
        workspace.NavigateTo("requirements", "l1");
        await Settled();
        box = Box(window, "Otherwise show this message");
        Assert.Contains("[ProductName]", Offered(box));
        Assert.DoesNotContain("[INSTALLDIR]", Offered(box));
        workspace.NavigateTo("actions");
        var actions = (ActionsPage)workspace.CurrentPage!;
        var action = new CustomActionItem { Id = "x", Name = "X", Kind = CustomActionKind.RunCommand, Anchor = "InstallFiles", Target = "\"[INSTALLDIR]tool.exe\" /name \"[ProductName]\"" };
        model.CustomActions.Add(action);
        actions.Editor.Selected = action;
        Assert.Equal(VariableUse.Installed, actions.TargetVariables);
        await Settled();
        await Shoot(window, "v05-action");
        action.Anchor = "LaunchConditions";
        Assert.Equal(VariableUse.Early, actions.TargetVariables);
        action.Kind = CustomActionKind.CallEmbeddedDll;
        Assert.Equal(VariableUse.None, actions.TargetVariables);

        // On a narrow window too.
        window.Width = window.MinWidth;
        workspace.NavigateTo("shortcuts", "s1");
        await Settled();
        box = Box(window, "Arguments");
        box.FocusAll();
        await Type(window, "/open [");
        await Shoot(window, "v06-narrow");
        Assert.True(box.List.IsOpen);
        workspace.NavigateTo("services", "ContosoSync");
        await Settled();
        await Shoot(window, "v07-services");
        model.Msi.Ui = InstallerUi.Wizard;
        workspace.NavigateTo("setup-ui");
        await Settled();
        window.Width = 1360;
        await Shoot(window, "v08-wizard");
    });

    [Fact]
    public Task The_variable_list_works_with_an_ordinary_text_box() => Run(async () =>
    {
        var (window, shell) = Open();
        shell.Show(new ProjectDocument(Sample()));
        var workspace = shell.Workspace!;
        foreach (var content in new Control[] { new TextBox { Text = "Hello " }, new RichTextEditor { Markup = "Hello " } })
        {
            ConditionBox.SetWorkspace(content, workspace);
            window.Content = new StackPanel { Children = { content } };
            await Settled();
            var box = content as TextBox ?? content.GetVisualDescendants().OfType<RichTextBox>().Single();
            Assert.Equal("Hello ", box.Text);
            var list = (content as RichTextEditor)?.Variables ?? VariableList.Attach(box, () => new(VariableSyntax.Property, () => [new("[ProductName]", "ProductName", "Name", "Contoso"), new("[ProductVersion]", "ProductVersion", "Version", "1.0")]));
            await Settled();
            box.Focus();
            box.CaretIndex = 6;
            await Type(window, "[prod");
            Assert.True(list.IsOpen);
            await Press(window, PhysicalKey.ArrowDown, PhysicalKey.Enter);
            Assert.Equal(("Hello [ProductVersion]", 22, false), (box.Text, box.CaretIndex, list.IsOpen));
            await Hold(window, PhysicalKey.Space);
            await Press(window, PhysicalKey.Tab);
            Assert.Equal("Hello [ProductVersion][ProductName]", box.Text);
            await Hold(window, PhysicalKey.Z);
            Assert.Equal("Hello [ProductVersion]", box.Text);
            Assert.True(box.IsFocused);
            if (content is RichTextEditor editor) 
            {
                Assert.Contains("Hello [ProductVersion]", editor.Markup);
                Assert.Equal(2, ProjectVariables.For(workspace, VariableUse.Message).All.Count);
                editor.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "Insert").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Settled();
                Assert.True(list.IsOpen);
                await Shoot(window, "v09-message");
            }
        }
    });

    [Fact]
    public Task Whoever_installs_it_can_choose() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(PackageProject.CreateNew("Notes", "Contoso")));
        var workspace = main.Workspace!;
        workspace.NavigateTo("general");
        var general = (GeneralPage)workspace.CurrentPage!;
        Assert.False(general.CanChoose);
        general.Msi.Scope = InstallScope.Choice;
        // Without the wizard, nobody would be asked.
        Assert.Equal(InstallerUi.Wizard, general.Msi.Ui);
        Assert.True(general.CanChoose);
        await Settled();
        var box = window.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Content is string text && text.StartsWith("Suggest installing"));
        Assert.True(box.IsEffectivelyVisible);
        box.BringIntoView();
        await Shoot(window, "80-choice");
        workspace.NavigateTo("setup-ui");
        var wizard = (SetupUiPage)workspace.CurrentPage!;
        wizard.SelectedStep = wizard.Steps.Single(s => s.Page.Kind == SetupPageKind.Scope);
        Assert.True(wizard.SelectedStep.IsUsed);
        Assert.False(wizard.CanMove);
        await Shoot(window, "81-choice-page");
        general.Msi.Scope = InstallScope.PerMachine;
        workspace.NavigateTo("general");
        workspace.NavigateTo("setup-ui");
        Assert.False(wizard.Steps.Single(s => s.Page.Kind == SetupPageKind.Scope).IsUsed);
    });
}
