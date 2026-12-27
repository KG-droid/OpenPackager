using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

public enum SetupElementKind { Panel, Accent, SideImage, Logo, Heading, Text, Line, Button, TextBox, Password, CheckBox, RadioButtons, DropDown, License, FeatureTree, FeatureText, Progress }

/// <summary>One control of a wizard page. Positions are in Windows Installer's dialog units.</summary>
/// <param name="ItemId">The question it belongs to, if any.</param>
public sealed record SetupElement(string Name, SetupElementKind Kind, int X, int Y, int Width, int Height, string Text = "", string Property = "", string? ItemId = null, bool IsEnabled = true, bool IsDefault = false, IReadOnlyList<(string Text, string Value)>? Choices = null, string Initial = "");

public sealed record SetupScreen(SetupPage Page, IReadOnlyList<SetupElement> Elements, bool Overflows);

/// <summary>Places the controls of the setup wizard. The MSI and the preview in the app both use it, so they agree.</summary>
public static class SetupLayout
{
    public const int Width = 370, Height = 270, FooterTop = 234, HeaderHeight = 48, SideWidth = 123, RadioHeight = 14;
    private const int Left = 20, Wide = 330, BodyTop = 56, BodyBottom = 230;

    /// <summary>The property and the answers of the page that asks who the package is for.</summary>
    public const string ScopeProperty = "INSTALLFOR", ForEveryone = "everyone", ForMe = "me";
    private const int ScopeHeight = 14;

    public static bool IsFull(SetupPageKind kind) => kind is SetupPageKind.Welcome or SetupPageKind.Finish;

    /// <summary>All pages in the order they appear. Only the middle ones can be reordered.</summary>
    public static IReadOnlyList<SetupPage> Order(PackageProject project) => [.. project.SetupPages.OrderBy(p => p.Kind switch { SetupPageKind.Welcome => 0, SetupPageKind.Scope => 1, SetupPageKind.Ready => 3, SetupPageKind.Progress => 4, SetupPageKind.Finish => 5, _ => 2 })];

    /// <summary>Whether the page takes part in the wizard at all.</summary>
    public static bool IsUsed(PackageProject project, SetupPage page) => page.Kind switch
    {
        SetupPageKind.Progress or SetupPageKind.Finish => true,
        SetupPageKind.Scope => page.IsShown && project.Msi.Scope == InstallScope.Choice,
        SetupPageKind.License => page.IsShown && project.Msi.LicensePath.Length > 0,
        SetupPageKind.Features => page.IsShown && project.Features.Count > 1,
        SetupPageKind.Questions => page.IsShown && project.SetupQuestions.Any(q => q.PageId == page.Id),
        _ => page.IsShown
    };

    /// <summary>The pages shown before the installation starts.</summary>
    public static IReadOnlyList<SetupPage> Steps(PackageProject project)
    {
        var steps = Order(project).Where(p => p.Kind < SetupPageKind.Progress && IsUsed(project, p)).ToList();
        // The last step holds the Install button, so it must always be there.
        if (steps.Count == 0 || steps[^1].Condition.Length > 0) steps.Add(project.SetupPages.FirstOrDefault(p => p.Kind == SetupPageKind.Ready) ?? SetupPage.CreateDefaults().First(p => p.Kind == SetupPageKind.Ready));
        return steps;
    }

    public static IEnumerable<SetupQuestion> Questions(PackageProject project, SetupPage page) => project.SetupQuestions.Where(q => q.PageId == page.Id);

    /// <summary>Answers of question pages that are part of the wizard.</summary>
    public static IEnumerable<SetupQuestion> Answers(PackageProject project) => project.SetupPages.Where(p => p.Kind == SetupPageKind.Questions && IsUsed(project, p)).SelectMany(p => Questions(project, p)).Where(q => q.HasAnswer);

    public static SetupScreen Build(PackageProject project, SetupPage page)
    {
        var design = project.SetupDesign;
        var full = IsFull(page.Kind);
        string T(string text) => SetupTexts.Get(project, project.Msi.Language, text);
        var e = Frame(design, page.Title, page.Text, full);
        var overflows = false;
        switch (page.Kind)
        {
            case SetupPageKind.Scope:
                e.Add(new("Choice", SetupElementKind.RadioButtons, Left, 72, Wide, 2 * ScopeHeight, Property: ScopeProperty, Initial: project.Msi.SuggestPerUser ? ForMe : ForEveryone,
                    Choices: [(T("Everyone who uses this computer (needs administrator rights)"), ForEveryone), (T("Only me"), ForMe)]));
                break;
            case SetupPageKind.License:
                e.Add(new("Agreement", SetupElementKind.License, Left, BodyTop, Wide, 146));
                e.Add(new("Accept", SetupElementKind.CheckBox, Left, 210, Wide, 16, T("I accept the terms of the licence agreement"), "LicenseAccepted"));
                break;
            case SetupPageKind.Features:
                e.Add(new("Tree", SetupElementKind.FeatureTree, Left, BodyTop, 194, 170, "", "_BrowseProperty"));
                e.Add(new("Description", SetupElementKind.FeatureText, 224, BodyTop + 4, 126, 100));
                e.Add(new("Size", SetupElementKind.FeatureText, 224, 172, 126, 50));
                break;
            case SetupPageKind.Folder:
                e.Add(new("FolderLabel", SetupElementKind.Text, Left, 72, Wide, 12, T("Install to:")));
                e.Add(new("Path", SetupElementKind.TextBox, Left, 86, 262, 18, "", PackageProject.InstallDirId));
                e.Add(new("Change", SetupElementKind.Button, 290, 86, 60, 18, T("Change...")));
                break;
            case SetupPageKind.Questions:
                var y = BodyTop;
                foreach (var (i, q) in Questions(project, page).Index())
                {
                    var name = "Q" + (i + 1);
                    if (q.Kind is not SetupQuestionKind.CheckBox && q.Label.Length > 0)
                    {
                        // About 78 characters of 9 point text fit on a line.
                        var height = 12 * Math.Max(1, q.Label.Split('\n').Sum(l => (l.Length + 77) / 78));
                        e.Add(new(name + "Label", SetupElementKind.Text, Left, y, Wide, height, q.Label, "", q.Id));
                        y += height + (q.HasAnswer ? 1 : 0);
                    }
                    var (kind, h) = q.Kind switch
                    {
                        SetupQuestionKind.TextBox => (SetupElementKind.TextBox, 17), SetupQuestionKind.Password => (SetupElementKind.Password, 17), SetupQuestionKind.CheckBox => (SetupElementKind.CheckBox, 16),
                        SetupQuestionKind.DropDown => (SetupElementKind.DropDown, 17), SetupQuestionKind.RadioButtons => (SetupElementKind.RadioButtons, RadioHeight * Math.Max(1, q.ParseChoices().Count)), _ => (SetupElementKind.Text, 0)
                    };
                    if (h > 0) e.Add(new(name, kind, Left, y, q.Kind is SetupQuestionKind.TextBox or SetupQuestionKind.Password or SetupQuestionKind.DropDown ? 240 : Wide, h, q.Kind == SetupQuestionKind.CheckBox ? q.Label : "", q.Property, q.Id));
                    y += h + 8;
                }
                overflows = y - 8 > BodyBottom;
                break;
            case SetupPageKind.Progress:
                e.Add(new("ActionText", SetupElementKind.Text, Left, 96, Wide, 12, T("Copying files")));
                e.Add(new("Bar", SetupElementKind.Progress, Left, 112, Wide, 10));
                break;
            case SetupPageKind.Finish when design.RunFileId.Length > 0:
                // On the grey strip, because Windows Installer cannot draw a check box on top of a picture.
                e.Add(new("Run", SetupElementKind.CheckBox, 14, 243, 220, 17, design.RunText, "RUNAFTERSETUP"));
                break;
        }

        if (page.Kind == SetupPageKind.Finish) e.Add(new("Finish", SetupElementKind.Button, 304, 243, 56, 17, design.FinishText, IsDefault: true));
        else
        {
            var steps = Steps(project);
            var index = steps.ToList().FindIndex(s => s.Id == page.Id);
            if (page.Kind != SetupPageKind.Progress)
            {
                e.Add(new("Next", SetupElementKind.Button, 236, 243, 56, 17, index == steps.Count - 1 ? design.InstallText : design.NextText, IsDefault: true));
                e.Add(new("Back", SetupElementKind.Button, 180, 243, 56, 17, design.BackText, IsEnabled: index != 0));
            }
            e.Add(new("Cancel", SetupElementKind.Button, 304, 243, 56, 17, design.CancelText));
        }
        return new(page, e, overflows);
    }

    /// <summary>The background, heading and introduction that every page has.</summary>
    public static List<SetupElement> Frame(SetupDesign design, string heading, string text, bool full) => full
        ?
        [
            new("Panel", SetupElementKind.Panel, SideWidth, 0, Width - SideWidth, FooterTop),
            new("Side", design.SideImagePath.Length > 0 ? SetupElementKind.SideImage : SetupElementKind.Accent, 0, 0, SideWidth, FooterTop),
            new("Heading", SetupElementKind.Heading, 139, 22, 216, 44, heading),
            new("Intro", SetupElementKind.Text, 139, 72, 216, 140, text),
            new("Rule", SetupElementKind.Line, 0, FooterTop, Width, 0)
        ]
        :
        [
            new("Panel", SetupElementKind.Panel, 0, 0, Width, HeaderHeight),
            new("Accent", SetupElementKind.Accent, 0, HeaderHeight, Width, 2),
            .. design.LogoPath.Length > 0 ? [new SetupElement("Logo", SetupElementKind.Logo, 326, 8, 32, 32)] : Array.Empty<SetupElement>(),
            new("Heading", SetupElementKind.Heading, 14, 5, 300, 18, heading),
            // Room for two lines.
            new("Intro", SetupElementKind.Text, 14, 22, 300, 25, text),
            new("Rule", SetupElementKind.Line, 0, FooterTop, Width, 0)
        ];

    /// <summary>Reads #RRGGBB.</summary>
    public static bool TryParseColor(string text, out (byte R, byte G, byte B) color)
    {
        color = default;
        if (text.Length != 7 || text[0] != '#' || !int.TryParse(text.AsSpan(1), System.Globalization.NumberStyles.AllowHexSpecifier, null, out var rgb)) return false;
        color = ((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }

    /// <summary>The condition under which every required answer of the page is filled in, or null when nothing is required.</summary>
    public static string? RequiredCondition(PackageProject project, SetupPage page) =>
        page.Kind == SetupPageKind.Questions && Questions(project, page).Where(q => q.HasAnswer && q.IsRequired).Select(q => q.Property).ToList() is { Count: > 0 } names ? string.Join(" AND ", names) : null;
}
