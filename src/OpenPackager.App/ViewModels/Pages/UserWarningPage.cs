using System.ComponentModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Services;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;
using OpenPackager.Popup.Ui;

namespace OpenPackager.App.ViewModels.Pages;

/// <summary>Designs the message people see before an MSI that runs as SYSTEM changes anything.</summary>
public sealed partial class UserWarningPage : PageViewModel
{
    public UserWarningPage(WorkspaceViewModel workspace) : base(workspace) => Content = MakeContent();

    public override string Key => "warning";
    public override string Title => "User warning";
    public override string Description => "Tell people before a silent installation starts, and let them delay it.";
    public override string Icon => "Warn";
    public override string Group => "Setup behavior";
    public override PackageFormats Formats => PackageFormats.Msi;

    public UserWarning Settings => Model.Warning;
    public decimal MaxMinutes => UserWarning.MaxMinutes;
    public decimal MaxDays => UserWarning.MaxDays;
    /// <summary>What the administrator chose for everyone.</summary>
    private CompanySettings shared = ReadShared();
    private static CompanySettings ReadShared() { try { return CompanySettings.Shared; } catch (BuildException) { return new(); } }
    public bool CanChangeLogo => !shared.HasLogo;
    public bool CanChangeAccent => !shared.HasAccent;
    public string CompanyText => (shared.HasLogo, shared.HasAccent) switch
    {
        (true, true) => "Your administrator has set the logo and the colour.",
        (true, false) => "Your administrator has set the logo.",
        (false, true) => "Your administrator has set the colour.",
        _ => ""
    };
    public bool HasCompanyText => CompanyText.Length > 0;
    [RelayCommand] private void Company() => Workspace.ShowCompany();

    public bool IsOn
    {
        get => Settings.Enabled;
        set
        {
            if (value == Settings.Enabled) return;
            if (value) CompanySettings.StartWarning(Settings, Workspace.Document is MsiDocument);
            Settings.Enabled = value;
        }
    }
    [RelayCommand] private void TurnOn() => IsOn = true;
    [RelayCommand] private void RemoveLogo() => (Settings.LogoPath, Settings.LogoInPackage) = ("", false);
    [RelayCommand] private void RemoveAppLogo() => (Settings.AppLogoPath, Settings.AppLogoInPackage) = ("", false);
    public bool HasAppLogo => Settings.AppLogoInPackage || Settings.AppLogoPath.Length > 0;
    public string AppLogoText => Settings.AppLogoPath.Length > 0 ? "" : Settings.AppLogoInPackage ? "This package has its own logo for the message. Choose a file to replace it."
        : Content.ProductIcon is not null ? "This is the logo of the package. Choose a file to show another one here." : "The package has no logo yet. Choose one here for the message only, or on the Logo page for everything.";
    public bool HasAppLogoText => AppLogoText.Length > 0;
    [RelayCommand] private void OpenLogo() => Workspace.NavigateTo("logo");
    /// <summary>The logo came with the opened package, and nothing replaces it.</summary>
    public bool KeepsLogo => Settings.LogoInPackage && Settings.LogoPath.Length == 0;
    public bool HasLogo => Settings.LogoInPackage || Settings.LogoPath.Length > 0;
    public bool HasPrograms => Settings.Programs.Trim().Length > 0 || ClosesPrograms;
    public bool HasOwnPrograms => Settings.Programs.Trim().Length > 0;
    private IEnumerable<string> Closing => Model.Closing.Where(c => c.Kind == ClosingKind.Program && c.Name.Trim().Length > 0).Select(c => c.Name.Trim());
    public bool ClosesPrograms => Closing.Any();
    public string ClosingText => ClosesPrograms ? $"The message also shows {string.Join(", ", Closing)}, which the installation closes once people agree." : "The installation can also close programs and keep them closed until it has finished.";
    [RelayCommand] private void OpenClosing() => Workspace.NavigateTo("closing");

    public sealed record IconChoice(string Name, Avalonia.Media.Geometry Shape);
    public IReadOnlyList<IconChoice> Icons { get; } = [.. WarningIcons.Names.Select(n => new IconChoice(n, WarningIcons.Find(n)))];
    public IconChoice? SelectedIcon
    {
        get => Icons.FirstOrDefault(i => i.Name == Settings.Icon) ?? Icons.First(i => i.Name == WarningIcons.Default);
        // The list clears its selection while it is taken off the screen.
        set { if (value is not null) Settings.Icon = value.Name; }
    }

    // ---- Preview -------------------------------------------------------------------------------------------------------

    /// <summary>What the card shows. Replaced when anything it shows changes.</summary>
    [ObservableProperty] public partial WarningContent Content { get; private set; }
    [ObservableProperty] public partial bool OnDark { get; set; }
    /// <summary>Shows the message as it is when it cannot be delayed any more.</summary>
    [ObservableProperty] public partial bool LastTime { get; set; }
    public bool CanDelay => Settings.CanDelay;

    partial void OnLastTimeChanged(bool value) => Refresh();
    public override void Activated() { pictures.Clear(); shared = ReadShared(); Refresh(); }
    public override void Touched() => Refresh();
    public override void ProjectChanged() { base.ProjectChanged(); if (IsCurrent) Refresh(); }

    private void Refresh()
    {
        foreach (var name in (string[])[nameof(IsOn), nameof(KeepsLogo), nameof(HasAppLogo), nameof(HasLogo), nameof(HasPrograms), nameof(HasOwnPrograms), nameof(ClosingText), nameof(SelectedIcon), nameof(CanDelay), nameof(CanChangeLogo), nameof(CanChangeAccent), nameof(CompanyText), nameof(HasCompanyText)]) OnPropertyChanged(name);
        var next = MakeContent();
        // A list is only equal to itself, so the programs are compared one by one.
        if (next with { Programs = Content.Programs } != Content || !next.Programs.SequenceEqual(Content.Programs)) Content = next;
        OnPropertyChanged(nameof(AppLogoText));
        OnPropertyChanged(nameof(HasAppLogoText));
    }

    /// <summary>Whether a build replaces the look of this one with the administrator's.</summary>
    private bool TakesShared => Workspace.Document is not MsiDocument;
    private string SharedLogo() { try { return TakesShared ? shared.GetLogoFile() : ""; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; } }

    private WarningContent MakeContent() => new()
    {
        ProductName = Model.Product.Name, Version = Model.Product.Version, Accent = TakesShared && shared.HasAccent ? shared.Accent : Settings.Accent, Action = Settings.Action, Icon = Settings.Icon, Minutes = Settings.Minutes,
        Message = Settings.Message,
        ProductIcon = Settings.AppLogoPath.Length > 0 ? Picture(Settings.AppLogoPath) : Settings.AppLogoInPackage ? InPackage(false) : Picture(Model.Product.IconPath) ?? Picture(Model.Msix.LogoPath) ?? (Workspace.Document is MsiDocument msi && Model.Product.IconPath.Length == 0 ? Picture(msi.ExtractIcon() ?? "") : null),
        CompanyLogo = Picture(SharedLogo() is { Length: > 0 } logo ? logo : Settings.LogoPath) ?? (KeepsLogo ? InPackage(true) : null),
        ContinuesByItself = Settings.WhenTimeIsUp == WarningFallback.Continue || (CanDelay && LastTime),
        DaysLeft = CanDelay && !LastTime ? Math.Max(1, Settings.DaysToDelay) : 0,
        Programs = [.. ProjectResolver.Split(Settings.Programs).Concat(Closing).Distinct(StringComparer.OrdinalIgnoreCase).Select(p => new AffectedProgram(p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p[..^4] : p, null))]
    };

    private Bitmap? InPackage(bool company)
    {
        var key = company ? "|company" : "|app";
        return pictures.TryGetValue(key, out var known) ? known : pictures[key] = (Workspace.Document as MsiDocument)?.ExtractWarningLogo(company) is { } path ? Picture(path) : null;
    }
    private readonly Dictionary<string, Bitmap?> pictures = [];
    private Bitmap? Picture(string path)
    {
        if (path.Length == 0) return null;
        if (pictures.TryGetValue(path, out var known)) return known;
        try
        {
            using var picture = LogoImages.Load(Workspace.Paths.Resolve(path));
            return pictures[path] = new(new MemoryStream(LogoImages.Render(picture, 96, 96)));
        }
        // Building tells what is wrong with the file. The preview does without it.
        catch (Exception ex) when (ex is BuildException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or Win32Exception) { return pictures[path] = null; }
    }

    /// <summary>Says what an answer in the preview would do.</summary>
    public void Answered(WarningResult result) => Shell.Notify(result switch
    {
        { Answer: WarningAnswer.Later, Until: { } until } => $"This message would come back today at {until:t}.",
        { Answer: WarningAnswer.TimeIsUp } when Settings.WhenTimeIsUp == WarningFallback.Stop => "The time is up. The installation would stop with exit code 1602.",
        { Answer: WarningAnswer.TimeIsUp } => "The time is up. The installation would start now.",
        _ => "The installation would start now."
    });
}
