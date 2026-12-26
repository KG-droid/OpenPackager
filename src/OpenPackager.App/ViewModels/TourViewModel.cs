using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Services;
using OpenPackager.App.ViewModels.Pages;
using OpenPackager.Core.Models;

namespace OpenPackager.App.ViewModels;

/// <param name="Target">The control the step is about, by its TourLayer.Id.</param>
/// <param name="Done">Whether the user did what the step asks for. A step without it only explains.</param>
/// <param name="Do">Does it for the user.</param>
/// <param name="Page">The page the step belongs to. The step is left out when the project does not show that page.</param>
public sealed record TourStep(string Target, string Title, string Text, Func<bool>? Done = null, Action? Do = null, string Page = "", Action? Enter = null);

/// <summary>A tour in which the user makes a small package. It moves on by itself when a step has been done.</summary>
public sealed partial class TourViewModel : ObservableObject
{
    private readonly MainWindowViewModel main;
    private readonly List<TourStep> steps;
    private int index, shortcuts;

    public TourViewModel(MainWindowViewModel main)
    {
        this.main = main;
        var home = main.Home;
        steps =
        [
            new("new", "Make your first package", "You will package a small practice program, which takes a few minutes. Nothing gets installed on your computer.\n\nPress New project to start.", () => home.IsCreating, () => home.StartNewCommand.Execute(null)),
            new("new-form", "Say what you are packaging", "Here you choose the folder your program runs from. For now, the tour filled in the practice program. Its name and version were read from the program.", Enter: () =>
            {
                home.Folder = Folder;
                if (home.Manufacturer.Length == 0) home.Manufacturer = "My Company";
            }),
            new("create", "Create the project", "Press Create project. You can change everything later.", () => main.Workspace is not null, () => home.CreateCommand.Execute(null)),
            new("filter", "One project, two formats", "The project can build an MSI and an MSIX. This switch shows the pages for one of them, or for both.", Enter: () => Space!.Model.Output.Folder = Path.Combine(Path.GetDirectoryName(Folder)!, "Packages")),
            Go("files", "What gets installed", "Open the Files page."),
            new("content", "Files", "On the left are the places on the computer. On the right are the files that go there. The practice folder is mirrored, so new files in it are part of the next build.\n\nYou can also drop files here from Explorer.", Page: "files"),
            Go("shortcuts", "How people start it", "Open the Shortcuts page."),
            new("add", "Add a shortcut", "The Start menu shortcut is already there. Press Add shortcut to make another one.", () => Links.Editor.HasSelection && Space!.Model.Shortcuts.Count > shortcuts, () => Links.Editor.AddCommand.Execute(null), "shortcuts",
                () => shortcuts = Space!.Model.Shortcuts.Count),
            new("shortcut-place", "Put it on the desktop", "Choose Desktop under Place.", () => Links.FolderId == "DesktopFolder", () => Links.FolderId = "DesktopFolder", "shortcuts"),
            Go("setup-ui", "What people see", "Open the Setup wizard page."),
            new("wizard-on", "Turn on the wizard", "Without it, setup only shows its progress. Press Turn on the wizard.", () => Space!.Model.Msi.Ui == InstallerUi.Wizard, () => Space!.Model.Msi.Ui = InstallerUi.Wizard, "setup-ui"),
            new("content", "Design it", "This is what people will see. Look through the pages, or change a text and watch it change in the preview.\n\nYou can add pages with your own questions, too.", Page: "setup-ui"),
            new("status", "Is everything all right?", "This line always says whether the package is ready. Press it to see what needs fixing."),
            new("build-page", "Build it", "Press Build, or F5.", () => Space!.CurrentPage is BuildPage, () => Space!.NavigateTo("build")),
            new("build-now", "Create the packages", "Press Build once more to create the files.", () => Space!.Page<BuildPage>()!.HasResults, () => Space!.Page<BuildPage>()!.BuildCommand.Execute(null), "build"),
            new("results", "Your packages are ready", "The MSI is a real installer. To try it, press Show in folder and open it. Remove it again in Windows Settings, under Installed apps.\n\nThe MSIX has to be signed before Windows installs it. The Signing page does that.", Page: "build"),
            new("guide", "That was it", "This button explains the page you are on, whichever page that is. The start page has the whole guide, and this tour again.")
        ];
        Settle();
    }

    private WorkspaceViewModel? Space => main.Workspace;
    private ShortcutsPage Links => Space!.Page<ShortcutsPage>()!;
    private TourStep Go(string page, string title, string text) => new("page:" + page, title, text, () => Space!.CurrentPage?.Key == page, () => Space!.NavigateTo(page), page);

    private TourStep Step => steps[index];
    public string Title => Step.Title;
    public string Text => Step.Text;
    public string Target => Step.Target;
    public int Number => index + 1;
    public string Progress => $"{Number} of {steps.Count}";
    /// <summary>Whether the step waits for the user to do something.</summary>
    public bool IsAction => Step.Done is not null;
    public bool IsLast => index == steps.Count - 1;
    public string NextText => IsLast ? "Finish" : "Next";

    [RelayCommand]
    private void Next()
    {
        if (IsLast) { End(); return; }
        index++;
        Settle();
    }

    /// <summary>For a step the user cannot or does not want to do. The tour moves on when it worked.</summary>
    [RelayCommand] private void DoIt() { Step.Do?.Invoke(); Check(); }
    [RelayCommand] public void End() => main.Tour = null;

    /// <summary>Moves on when the step has been done, and ends when the practice project was closed.</summary>
    public void Check()
    {
        if (index > 2 && Space is null) End();
        else if (Step.Done?.Invoke() == true) Next();
    }

    private void Settle()
    {
        while (Step.Page.Length > 0 && !Space!.Groups.Any(g => g.Pages.Any(p => p.Key == Step.Page))) index++;
        Step.Enter?.Invoke();
        OnPropertyChanged("");
    }

    // ---- The practice program --------------------------------------------------------------------------------------------------

    private static string Folder => Path.Combine(Path.GetDirectoryName(AppSettings.FilePath)!, "Practice", "Program");

    public static void CopyPractice()
    {
        Directory.CreateDirectory(Folder);
        foreach (var name in (string[])["Practice.exe", "Read me.txt"])
        {
            using var from = typeof(TourViewModel).Assembly.GetManifestResourceStream(name)!;
            using var to = File.Create(Path.Combine(Folder, name));
            from.CopyTo(to);
        }
    }
}
