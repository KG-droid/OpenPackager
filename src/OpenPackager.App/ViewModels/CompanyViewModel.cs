using System.ComponentModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Services;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Popup.Ui;

namespace OpenPackager.App.ViewModels;

/// <summary>The logo and the colour of the company, for this person or as a file for everyone.</summary>
public sealed partial class CompanyViewModel : ToolViewModel
{
    private CompanySettings settings = CompanySettings.Personal;

    public CompanyViewModel(MainWindowViewModel main) : base(main)
    {
        var shared = new CompanySettings();
        try { shared = CompanySettings.Shared; }
        catch (BuildException ex) { Problem = ex.Message; }
        SharedText = shared.IsEmpty ? "" : $"Your administrator has set {(shared is { HasLogo: true, HasAccent: true } ? "the logo and the colour" : shared.HasLogo ? "the logo" : "the colour")} for everyone. {(shared is { HasLogo: true, HasAccent: true } ? "They are" : "It is")} used in every project instead of what you choose here.";
        accent = settings.HasAccent ? settings.Accent : SetupDesign.DefaultAccent;
        Show();
    }

    public override string Title => "Company look";
    public override string Description => "The logo and the colour that every new user warning starts with.";
    public override string GuideKey => "company";

    public string SharedText { get; }
    public bool HasShared => SharedText.Length > 0;
    public string SharedPath => CompanySettings.SharedPath;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string Problem { get; set; } = "";
    public bool HasProblem => Problem.Length > 0;

    private string accent;
    public string Accent
    {
        get => accent;
        set
        {
            if (!SetProperty(ref accent, value)) return;
            if (SetupLayout.TryParseColor(value, out _)) Keep(settings with { Accent = value });
        }
    }
    [RelayCommand] private void ChooseAccent(string value) => Accent = value;

    [ObservableProperty] public partial Bitmap? Logo { get; private set; }
    public bool HasLogo => settings.HasLogo;
    [ObservableProperty] public partial WarningContent Preview { get; private set; } = new();

    [RelayCommand]
    private async Task ChooseLogo()
    {
        if ((await Shell.PickFilesAsync("Choose your company's logo", false, FileKind.Image)).FirstOrDefault() is not { } path) return;
        try
        {
            using (LogoImages.Load(path)) { }
            Keep(settings.WithLogo(path));
        }
        catch (Exception ex) when (ex is BuildException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or Win32Exception) { Problem = $"This picture cannot be used. {ex.Message}"; }
    }
    [RelayCommand] private void RemoveLogo() => Keep(settings.WithLogo(""));

    [RelayCommand]
    private async Task Export()
    {
        if (await Shell.PickSaveAsync("Save the company settings", CompanySettings.FileName, FileKind.Company) is not { } path) return;
        try { (settings with { Accent = settings.HasAccent ? settings.Accent : Accent }).Save(path); Shell.Notify("Saved. Now put the file into OpenPackager's folder on each computer."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problem = $"The file could not be saved. {ex.Message}"; }
    }

    private void Keep(CompanySettings next)
    {
        settings = next;
        try { settings.Save(CompanySettings.PersonalPath); Problem = ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problem = $"Your choice could not be saved. {ex.Message}"; }
        Show();
    }

    private void Show()
    {
        Logo = null;
        if (settings.HasLogo)
            try { using var picture = LogoImages.Load(settings.GetLogoFile()); Logo = new(new MemoryStream(LogoImages.Render(picture, 96, 96))); }
            catch (Exception ex) when (ex is BuildException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or Win32Exception) { Problem = $"The logo cannot be shown. {ex.Message}"; }
        OnPropertyChanged(nameof(HasLogo));
        var sample = new UserWarning();
        Preview = new() { ProductName = "Your app", Version = "1.0.0", Accent = settings.HasAccent ? settings.Accent : SetupDesign.DefaultAccent, Action = sample.Action, Icon = sample.Icon, Minutes = sample.Minutes, DaysLeft = sample.DelayDays, CompanyLogo = Logo, Message = sample.Message.Replace("[ProductName]", "Your app") };
    }
}
