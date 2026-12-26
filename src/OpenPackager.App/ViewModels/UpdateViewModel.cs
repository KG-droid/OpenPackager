using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Services;
using OpenPackager.Core.Services;

namespace OpenPackager.App.ViewModels;

/// <summary>Tells the user about a new version of the app. Downloading and installing it stays with them.</summary>
public sealed partial class UpdateViewModel(IShell shell, AppSettings settings) : ObservableObject
{
    /// <summary>Tests answer in place of GitHub.</summary>
    public static Func<Task<AppRelease?>> Find { get; set; } = () => UpdateCheck.FindLatestAsync();

    // Kept between launches, so that the notice stays without asking GitHub every time.
    private AppRelease? Found => UpdateCheck.Read(settings.LatestVersion, settings.LatestVersionPage) is { } release && release.Version > UpdateCheck.Current ? release : null;
    /// <summary>The version to tell the user about, or null.</summary>
    public AppRelease? Available => Found is { } release && release.Version.ToString() != settings.SkippedVersion ? release : null;
    public bool IsAvailable => Available is not null;
    public string Title => Available is { } release ? $"OpenPackager {release.Version} is available" : "";
    public string VersionText => $"Version {UpdateCheck.Current}";

    public bool Automatic
    {
        get => settings.CheckForUpdates;
        set { settings.CheckForUpdates = value; settings.Save(); OnPropertyChanged(); }
    }

    /// <summary>Asks once a day, and says nothing when that does not work.</summary>
    public async Task CheckDailyAsync()
    {
        var age = DateTime.UtcNow - settings.LastUpdateCheck;
        // A date in the future comes from a clock that was wrong.
        if (!settings.CheckForUpdates || age >= TimeSpan.Zero && age < TimeSpan.FromDays(1)) return;
        try { await AskAsync(); } catch (HttpRequestException) { }
    }

    [RelayCommand]
    private async Task Check()
    {
        try { await AskAsync(); }
        catch (HttpRequestException) { shell.Notify("GitHub could not be reached. Try again later."); return; }
        // Someone who asks wants to hear about a version they skipped, too.
        settings.SkippedVersion = "";
        settings.Save();
        OnPropertyChanged("");
        shell.Notify(Found is { } release ? $"OpenPackager {release.Version} is available." : "You have the latest version.");
    }

    private async Task AskAsync()
    {
        var release = await Find();
        (settings.LastUpdateCheck, settings.LatestVersion, settings.LatestVersionPage) = (DateTime.UtcNow, release?.Version.ToString() ?? "", release?.Url ?? "");
        settings.Save();
        OnPropertyChanged("");
    }

    [RelayCommand] private void Open() { if (Found is { } release) shell.OpenWebPage(release.Url); }

    [RelayCommand]
    private void Skip()
    {
        settings.SkippedVersion = Found?.Version.ToString() ?? "";
        settings.Save();
        OnPropertyChanged("");
    }
}
