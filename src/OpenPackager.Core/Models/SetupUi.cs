using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace OpenPackager.Core.Models;

public enum SetupPageKind { Welcome, Scope, License, Features, Folder, Questions, Ready, Progress, Finish }

public enum SetupQuestionKind { TextBox, Password, CheckBox, RadioButtons, DropDown, Text }

/// <summary>The look of the setup wizard, shared by all its pages.</summary>
public sealed partial class SetupDesign : ObservableObject
{
    public const string DefaultAccent = "#255FD9";
    [ObservableProperty] public partial string WindowTitle { get; set; } = "[ProductName] Setup";
    [ObservableProperty] public partial string FontName { get; set; } = "Segoe UI";
    [ObservableProperty] public partial string AccentColor { get; set; } = DefaultAccent;
    /// <summary>Picture beside the first and last page (123 x 234 units). BMP or JPEG, which is all Windows Installer shows.</summary>
    [ObservableProperty] public partial string SideImagePath { get; set; } = "";
    /// <summary>Small picture at the top right of the other pages.</summary>
    [ObservableProperty] public partial string LogoPath { get; set; } = "";
    [ObservableProperty] public partial string NextText { get; set; } = "Next";
    [ObservableProperty] public partial string BackText { get; set; } = "Back";
    [ObservableProperty] public partial string CancelText { get; set; } = "Cancel";
    [ObservableProperty] public partial string InstallText { get; set; } = "Install";
    [ObservableProperty] public partial string FinishText { get; set; } = "Finish";
    /// <summary>An installed program the last page offers to start. Empty for none.</summary>
    [ObservableProperty] public partial string RunFileId { get; set; } = "";
    [ObservableProperty] public partial string RunText { get; set; } = "Start [ProductName]";
    [ObservableProperty] public partial bool RunByDefault { get; set; } = true;
}

/// <summary>A page of the setup wizard.</summary>
public sealed partial class SetupPage : PackageItem
{
    [ObservableProperty] public partial SetupPageKind Kind { get; set; } = SetupPageKind.Questions;
    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial string Text { get; set; } = "";
    [ObservableProperty] public partial bool IsShown { get; set; } = true;
    /// <summary>An MSI condition. The page is skipped when it is false. Only for question pages.</summary>
    [ObservableProperty] public partial string Condition { get; set; } = "";

    /// <summary>The pages of a new project, which can be reworded, hidden and reordered but not removed.</summary>
    public static ObservableCollection<SetupPage> CreateDefaults() =>
    [
        new() { Id = "Welcome", Kind = SetupPageKind.Welcome, Title = "Welcome to [ProductName]", Text = "This wizard installs [ProductName] [ProductVersion] on your computer. Select Next to continue, or Cancel to leave." },
        new() { Id = "Scope", Kind = SetupPageKind.Scope, Title = "Choose who to install for", Text = "Decide who can use [ProductName] on this computer." },
        new() { Id = "License", Kind = SetupPageKind.License, Title = "Licence agreement", Text = "Please read the agreement below before you continue." },
        new() { Id = "Features", Kind = SetupPageKind.Features, Title = "Choose features", Text = "Select the icons to change what is installed." },
        new() { Id = "Folder", Kind = SetupPageKind.Folder, Title = "Choose where to install", Text = "Use this folder, or change it to a different one." },
        new() { Id = "Ready", Kind = SetupPageKind.Ready, Title = "Ready to install", Text = "Select Install to begin. Select Back to review or change any of your settings." },
        new() { Id = "Progress", Kind = SetupPageKind.Progress, Title = "Working on it", Text = "Please wait while [ProductName] is being set up." },
        new() { Id = "Finish", Kind = SetupPageKind.Finish, Title = "All done", Text = "[ProductName] setup finished successfully." }
    ];
}

/// <summary>Something a wizard page asks. The answer is stored in an MSI property.</summary>
public sealed partial class SetupQuestion : PackageItem
{
    [ObservableProperty] public partial string PageId { get; set; } = "";
    [ObservableProperty] public partial SetupQuestionKind Kind { get; set; } = SetupQuestionKind.TextBox;
    [ObservableProperty] public partial string Label { get; set; } = "";
    [ObservableProperty] public partial string Property { get; set; } = "";
    [ObservableProperty] public partial string DefaultValue { get; set; } = "";
    /// <summary>The property's value while a check box is ticked. Unticked leaves it empty.</summary>
    [ObservableProperty] public partial string CheckedValue { get; set; } = "1";
    [ObservableProperty] public partial bool IsChecked { get; set; }
    /// <summary>One choice per line: the text shown, optionally followed by | and the value to store.</summary>
    [ObservableProperty] public partial string Choices { get; set; } = "";
    [ObservableProperty] public partial bool IsRequired { get; set; }

    [System.Text.Json.Serialization.JsonIgnore] public bool HasAnswer => Kind != SetupQuestionKind.Text;
    [System.Text.Json.Serialization.JsonIgnore] public bool HasChoices => Kind is SetupQuestionKind.RadioButtons or SetupQuestionKind.DropDown;

    public IReadOnlyList<(string Text, string Value)> ParseChoices() =>
        [.. Choices.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(line => line.LastIndexOf('|') is > 0 and var bar ? (line[..bar].Trim(), line[(bar + 1)..].Trim()) : (line, line))];

    /// <summary>The value the property starts with.</summary>
    public string InitialValue => Kind switch
    {
        SetupQuestionKind.CheckBox => IsChecked ? CheckedValue : "",
        SetupQuestionKind.RadioButtons or SetupQuestionKind.DropDown when DefaultValue.Length == 0 => ParseChoices().FirstOrDefault().Value ?? "",
        SetupQuestionKind.Text => "",
        _ => DefaultValue
    };
}

/// <summary>Another language that setup speaks. The main one is in the MSI settings.</summary>
public sealed partial class SetupLanguage : PackageItem
{
    /// <summary>Windows' number for the language, such as 1031 for German.</summary>
    [ObservableProperty] public partial int Code { get; set; } = 1031;
    /// <summary>The licence in this language. Empty to use the main one.</summary>
    [ObservableProperty] public partial string LicensePath { get; set; } = "";
}

/// <summary>A text of the project in another language.</summary>
public sealed partial class SetupTranslation : PackageItem
{
    [ObservableProperty] public partial int Language { get; set; }
    /// <summary>The text as it is written in the project.</summary>
    [ObservableProperty] public partial string Source { get; set; } = "";
    [ObservableProperty] public partial string Text { get; set; } = "";
}
