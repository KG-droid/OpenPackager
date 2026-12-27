using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Templates;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using OpenPackager.App.Services;
using OpenPackager.App.ViewModels;
using OpenPackager.App.ViewModels.Pages;
using OpenPackager.App.Views;
using OpenPackager.App.Views.Pages;

namespace OpenPackager.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);
    static App() => Controls.AccessibleNames.Register();

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settings = AppSettings.Load();
            ApplyTheme(settings.Theme);
            var window = new MainWindow();
            var viewModel = new MainWindowViewModel(window.Shell, settings);
            window.DataContext = viewModel;
            desktop.MainWindow = window;
            new ErrorGuard(window.Shell, () => window.IsVisible, window.UpdateLayout).Attach(Avalonia.Threading.Dispatcher.UIThread);
            window.Opened += async (_, _) => await viewModel.Home.Updates.CheckDailyAsync();
            // Lets Explorer's "Open with" and the command line open a file directly.
            if (desktop.Args is [var file, ..]) window.Opened += async (_, _) =>
            {
                await viewModel.OpenAsync(Path.GetFullPath(file));
                if (viewModel.Home.HasRecovered) window.Shell.Notify("Unsaved work from last time is waiting on the start page.");
            };
        }
        base.OnFrameworkInitializationCompleted();
    }

    public static void ApplyTheme(string theme) => Current!.RequestedThemeVariant = theme switch { "Light" => ThemeVariant.Light, "Dark" => ThemeVariant.Dark, _ => ThemeVariant.Default };
}

/// <summary>Connects each view model to its view.</summary>
public sealed class ViewLocator : IDataTemplate
{
    private static readonly Dictionary<Type, Func<Control>> Views = new()
    {
        [typeof(HomeViewModel)] = () => new HomeView(), [typeof(WorkspaceViewModel)] = () => new WorkspaceView(), [typeof(ToolHost)] = () => new ToolView(), [typeof(GuideViewModel)] = () => new GuideView(), [typeof(AssistantViewModel)] = () => new AssistantView(), [typeof(CaptureViewModel)] = () => new CaptureView(), [typeof(CompanyViewModel)] = () => new CompanyView(), [typeof(CompareViewModel)] = () => new CompareView(), [typeof(ReviewViewModel)] = () => new ReviewView(), [typeof(RecordViewModel)] = () => new RecordView(), [typeof(LogViewModel)] = () => new LogView(), [typeof(SandboxViewModel)] = () => new SandboxView(),
        [typeof(ConditionBuilder)] = () => new ConditionBuilderView(), [typeof(TestSetup)] = () => new TestSetupView(),
        [typeof(GeneralPage)] = () => new GeneralView(), [typeof(LogoPage)] = () => new LogoView(), [typeof(FeaturesPage)] = () => new FeaturesView(), [typeof(FilesPage)] = () => new FilesView(), [typeof(RegistryPage)] = () => new RegistryView(),
        [typeof(ShortcutsPage)] = () => new ShortcutsView(), [typeof(AssociationsPage)] = () => new AssociationsView(), [typeof(ServicesPage)] = () => new ServicesView(), [typeof(EnvironmentPage)] = () => new EnvironmentView(),
        [typeof(TasksPage)] = () => new TasksView(), [typeof(CertificatesPage)] = () => new CertificatesView(), [typeof(DriversPage)] = () => new DriversView(), [typeof(AccountsPage)] = () => new AccountsView(),
        [typeof(RequirementsPage)] = () => new RequirementsView(), [typeof(UserWarningPage)] = () => new UserWarningView(), [typeof(PropertiesPage)] = () => new PropertiesView(), [typeof(ActionsPage)] = () => new ActionsView(), [typeof(DistributePage)] = () => new DistributeView(), [typeof(LanguagesPage)] = () => new LanguagesView(), [typeof(PrerequisitesPage)] = () => new PrerequisitesView(), [typeof(FontsPage)] = () => new FontsView(), [typeof(LinksPage)] = () => new LinksView(), [typeof(ComLibrariesPage)] = () => new ComLibrariesView(), [typeof(BrowserExtensionsPage)] = () => new BrowserExtensionsView(), [typeof(ClosingPage)] = () => new ClosingView(),
        [typeof(FirewallPage)] = () => new FirewallView(), [typeof(PermissionsPage)] = () => new PermissionsView(), [typeof(SetupUiPage)] = () => new SetupUiView(), [typeof(TablesPage)] = () => new TablesView(),
        [typeof(ApplicationsPage)] = () => new ApplicationsView(), [typeof(FixupsPage)] = () => new FixupsView(), [typeof(CapabilitiesPage)] = () => new CapabilitiesView(), [typeof(ManifestPage)] = () => new ManifestView(), [typeof(SigningPage)] = () => new SigningView(), [typeof(BuildPage)] = () => new BuildView()
    };
    public bool Match(object? data) => data is not null && Views.ContainsKey(data.GetType());
    public Control? Build(object? data) => data is null ? null : Views[data.GetType()]();
}
