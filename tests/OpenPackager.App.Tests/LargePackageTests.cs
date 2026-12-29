using System.Diagnostics;
using Avalonia;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenPackager.App.Controls;
using OpenPackager.App.ViewModels;
using OpenPackager.App.ViewModels.Pages;
using OpenPackager.App.Views;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Core;
using OpenPackager.App.Services;
using Xunit;

namespace OpenPackager.App.Tests;

public sealed partial class UiTests
{
    private static PackageProject Large(int folders, int filesEach, int keys, int valuesEach)
    {
        var p = PackageProject.CreateNew("Large", "Contoso");
        for (var d = 0; d < folders; d++)
        {
            // Ten folders in each, a few levels deep.
            p.Directories.Add(new() { Id = "dir" + d, Name = "Folder " + d, ParentId = d < 10 ? PackageProject.InstallDirId : "dir" + (d / 10 - 1) });
            for (var f = 0; f < filesEach; f++) p.Files.Add(new() { Id = $"f{d}_{f}", Name = $"file{f}.dll", DirectoryId = "dir" + d, Size = 1000 });
        }
        for (var k = 0; k < keys; k++)
            for (var v = 0; v < valuesEach; v++) p.Registry.Add(new() { Id = $"r{k}_{v}", Root = k % 2 == 0 ? RegistryRoot.LocalMachine : RegistryRoot.ClassesRoot, Key = k % 2 == 0 ? $@"SOFTWARE\Contoso\Group {k / 100}\Key {k}" : $@"CLSID\{{{k:D8}}}\InprocServer32", Name = "Value " + v, Value = "x" });
        return p;
    }

    [Fact]
    public Task A_large_package_opens_its_pages_quickly() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Large(3000, 10, 3000, 13)));
        var workspace = main.Workspace!;
        async Task Quick(string what, Action work)
        {
            var clock = Stopwatch.StartNew();
            work();
            Dispatcher.UIThread.RunJobs();
            // It takes a fraction of a second. The limit is for a computer that is busy with other tests, and far below the time it took when every line had controls.
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"{what} took {clock.ElapsedMilliseconds} ms");
            await Task.Delay(1);
        }
        LongTree Tree() => window.GetVisualDescendants().OfType<LongTree>().First(t => t.IsEffectivelyVisible);
        await Quick("files", () => workspace.NavigateTo("files"));
        await Shoot(window, "90-large-files");
        var files = workspace.Page<FilesPage>()!;
        await Quick("every folder", () => { void All(FolderNode n) { n.IsExpanded = true; foreach (var c in n.Children) All(c); } foreach (var r in files.Roots) All(r); });
        Assert.True(Tree().ItemCount > 3000);
        await Quick("the end", () => Tree().ScrollIntoView(Tree().ItemCount - 1));
        Assert.InRange(Tree().GetVisualDescendants().OfType<LongTreeItem>().Count(), 5, 100);
        await Shoot(window, "91-large-files-end");
        await Quick("search", () => files.SearchText = "file5");
        await Quick("registry", () => workspace.NavigateTo("registry"));
        var classes = workspace.Page<RegistryPage>()!.Roots.Single(r => r.Root == RegistryRoot.ClassesRoot).Children.Single();
        Assert.Equal(1500, classes.Children.Count);
        Assert.False(classes.IsExpanded);
        await Quick("1500 keys", () => classes.IsExpanded = true);
        await Shoot(window, "92-large-registry");
        await Quick("problems", () => workspace.NavigateTo("build"));
    });

    [Fact]
    public Task Something_large_says_that_it_is_loading() => Run(async () =>
    {
        var (window, main) = Open();
        var opening = main.ShowAsync(new ProjectDocument(Large(300, 10, 10, 1)));
        Assert.Equal("Preparing the pages", main.Busy);
        Assert.Null(main.Workspace);
        await opening;
        Assert.Equal("", main.Busy);
        var workspace = main.Workspace!;
        async Task Says(string text, Task work, Func<bool> done)
        {
            Assert.Equal(text, workspace.Busy);
            Assert.False(done());
            Assert.Single(window.GetVisualDescendants().OfType<BusyCard>(), c => c.IsEffectivelyVisible);
            await work;
            Assert.True(done());
            Assert.Equal("", workspace.Busy);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<BusyCard>(), c => c.IsVisible);
        }
        await Says("Opening Files", workspace.NavigateCommand.ExecuteAsync(workspace.Page<FilesPage>()), () => workspace.CurrentPage is FilesPage);
        workspace.Model.Product.Name = "Other";
        workspace.Settle();
        await Says("Undoing", workspace.UndoCommand.ExecuteAsync(null), () => workspace.Model.Product.Name == "Large");
        // A small one is there at once.
        main.Show(new ProjectDocument(Sample()));
        main.Workspace!.NavigateCommand.Execute(main.Workspace.Page<FilesPage>());
        Assert.IsType<FilesPage>(main.Workspace.CurrentPage);
        Assert.Equal("", main.Workspace.Busy);
    });

    [Fact]
    public Task The_tree_works_like_a_tree() => Run(async () =>
    {
        var (window, main) = Open();
        main.Show(new ProjectDocument(Large(30, 1, 40, 1)));
        var workspace = main.Workspace!;
        workspace.NavigateTo("files");
        await Settled();
        var files = workspace.Page<FilesPage>()!;
        var tree = window.GetVisualDescendants().OfType<LongTree>().First(t => t.IsEffectivelyVisible);
        string[] Lines() => [.. tree.Items.OfType<TreeRow>().Select(r => r.Node.Name)];
        LongTreeItem Line(string name) => tree.GetVisualDescendants().OfType<LongTreeItem>().Single(i => i.IsEffectivelyVisible && (i.DataContext as TreeRow)?.Node.Name == name);
        void Click(Visual at, int times = 1) { var p = at.TranslatePoint(new Point(at.Bounds.Width / 2, at.Bounds.Height / 2), window)!.Value; for (var i = 0; i < times; i++) { window.MouseDown(p, MouseButton.Left); window.MouseUp(p, MouseButton.Left); } }

        // Closed at first, apart from what leads to the install folder.
        var install = files.SelectedFolder!;
        Assert.True(install.IsInstallFolder);
        Assert.DoesNotContain("Folder 0", Lines());
        Assert.Contains(install.Name, Lines());
        await Shoot(window, "93-tree-closed");

        // The arrow opens it without choosing something else.
        Click(Line(install.Name).GetVisualDescendants().OfType<TreeArrow>().Single());
        await Settled();
        Assert.True(install.IsExpanded);
        Assert.Contains("Folder 0", Lines());
        Assert.Equal(install, files.SelectedFolder);
        Click(Line("Folder 0"));
        await Settled();
        Assert.Equal("Folder 0", files.SelectedFolder!.Name);

        // The keyboard: open, go in, go back out, close.
        await Press(window, PhysicalKey.ArrowRight);
        Assert.Contains("Folder 10", Lines());
        await Press(window, PhysicalKey.ArrowRight);
        Assert.Equal("Folder 10", files.SelectedFolder!.Name);
        await Press(window, PhysicalKey.ArrowDown);
        Assert.Equal("Folder 11", files.SelectedFolder!.Name);
        await Shoot(window, "94-tree-open");
        await Press(window, PhysicalKey.ArrowLeft);
        Assert.Equal("Folder 0", files.SelectedFolder!.Name);
        await Press(window, PhysicalKey.ArrowLeft);
        Assert.DoesNotContain("Folder 10", Lines());

        // Closing what is around the chosen one chooses that.
        Click(Line(install.Name).GetVisualDescendants().OfType<TreeArrow>().Single());
        await Settled();
        Assert.Equal(install, files.SelectedFolder);
        Assert.DoesNotContain("Folder 0", Lines());

        // What is opened from elsewhere is shown, and stays open after undo.
        files.Reveal("f25_0");
        await Settled();
        Assert.Equal("Folder 25", files.SelectedFolder!.Name);
        Assert.Contains("Folder 25", Lines());
        Assert.True(Line("Folder 25").IsSelected);
        workspace.Model.Product.Name = "Other";
        workspace.Settle();
        workspace.UndoCommand.Execute(null);
        await Settled();
        tree = window.GetVisualDescendants().OfType<LongTree>().First(t => t.IsEffectivelyVisible);
        Assert.Contains("Folder 25", Lines());

        // A screen reader hears a tree with lines that can be opened.
        var peer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(Line("Folder 0"));
        Assert.Equal((Avalonia.Automation.Peers.AutomationControlType.TreeItem, "Folder 0"), (peer.GetAutomationControlType(), peer.GetName()));
        var expand = peer.GetProvider<Avalonia.Automation.Provider.IExpandCollapseProvider>()!;
        expand.Expand();
        await Settled();
        Assert.Equal(Avalonia.Automation.ExpandCollapseState.Expanded, expand.ExpandCollapseState);
        Assert.Contains("Folder 10", Lines());
    });
}
