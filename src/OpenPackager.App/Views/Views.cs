using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenPackager.App.Controls;
using OpenPackager.App.ViewModels.Pages;

namespace OpenPackager.App.Views
{
    public partial class HomeView : UserControl { public HomeView() => InitializeComponent(); }

    public partial class WorkspaceView : UserControl
    {
        private ViewModels.WorkspaceViewModel? model;
        public WorkspaceView()
        {
            InitializeComponent();
            DataContextChanged += (_, _) =>
            {
                if (model is not null) model.FieldRequested -= FocusField;
                model = DataContext as ViewModels.WorkspaceViewModel;
                if (model is null) return;
                model.FieldRequested += FocusField;
                PathBox.SetRelativize(this, model.Relative);
                ConditionBox.SetWorkspace(this, model);
            };
        }

        /// <summary>Puts the cursor into the box with this label, once the page is there.</summary>
        private void FocusField(string label) => Dispatcher.UIThread.Post(() =>
        {
            var field = this.GetVisualDescendants().OfType<Field>().Where(f => f.IsEffectivelyVisible && f.Label is { } l && (l == label || l.StartsWith(label + " on ", StringComparison.Ordinal))).OrderBy(f => f.Label != label).FirstOrDefault();
            if (field is null)
            {
                // It may be in a closed section.
                field = this.GetLogicalDescendants().OfType<Expander>().SelectMany(e => e.GetLogicalDescendants()).OfType<Field>().FirstOrDefault(f => f.Label == label);
                if (field?.FindLogicalAncestorOfType<Expander>() is not { } section) return;
                section.IsExpanded = true;
                UpdateLayout();
            }
            field.BringIntoView();
            if (field.GetVisualDescendants().OfType<VariableTextBox>().FirstOrDefault(b => b is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }) is { } variables) { variables.FocusAll(); return; }
            if ((field.GetVisualDescendants().OfType<RichTextBox>().FirstOrDefault() ?? field.GetVisualDescendants().OfType<InputElement>().FirstOrDefault(c => c is { Focusable: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true })) is not { } box) return;
            box.Focus(NavigationMethod.Tab);
            if (box is TextBox text) text.SelectAll();
        }, DispatcherPriority.Background);
    }

    public partial class GuideView : UserControl
    {
        public GuideView()
        {
            InitializeComponent();
            // A new topic starts at its top.
            Page.PropertyChanged += (_, e) => { if (e.Property == ScrollViewer.ExtentProperty) Page.Offset = default; };
        }
    }

    public partial class CompanyView : UserControl
    {
        private ViewModels.CompanyViewModel? model;
        public CompanyView()
        {
            InitializeComponent();
            DataContextChanged += (_, _) =>
            {
                if (model is not null) model.PropertyChanged -= OnModel;
                model = DataContext as ViewModels.CompanyViewModel;
                if (model is null) return;
                model.PropertyChanged += OnModel;
                Card.Warning = model.Preview;
            };
        }
        private void OnModel(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(ViewModels.CompanyViewModel.Preview)) Card.Warning = model!.Preview; }
    }

    public partial class ToolView : UserControl { public ToolView() => InitializeComponent(); }
    public partial class TestSetupView : UserControl { public TestSetupView() => InitializeComponent(); }
    public partial class MachinePickerView : UserControl { public MachinePickerView() => InitializeComponent(); }
    public partial class SandboxView : UserControl { public SandboxView() => InitializeComponent(); }
    public partial class LogView : UserControl
    {
        private ViewModels.LogViewModel? model;
        public LogView()
        {
            InitializeComponent();
            AvaloniaEdit.Search.SearchPanel.Install(Editor);
            DataContextChanged += (_, _) =>
            {
                if (model is not null) { model.PropertyChanged -= OnModel; model.LineRequested -= ShowLine; }
                model = DataContext as ViewModels.LogViewModel;
                if (model is null) return;
                model.PropertyChanged += OnModel;
                model.LineRequested += ShowLine;
                Load();
            };
        }

        private void OnModel(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(ViewModels.LogViewModel.Log)) Load(); }
        private void Load()
        {
            Editor.Document = new AvaloniaEdit.Document.TextDocument(model?.Log?.Text ?? "");
            if (model?.Log is { KeyLine: > 0 } log) ShowLine(log.KeyLine);
        }

        private void ShowLine(int number) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (number < 1 || number > Editor.Document.LineCount) return;
            var line = Editor.Document.GetLineByNumber(number);
            Editor.Select(line.Offset, line.Length);
            Editor.TextArea.Caret.Offset = line.Offset;
            // Leave what led up to it in view.
            Editor.ScrollTo(number, 0);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }
    public partial class CompareView : UserControl { public CompareView() => InitializeComponent(); }
    public partial class ReviewView : UserControl { public ReviewView() => InitializeComponent(); }
    public partial class RecordView : UserControl { public RecordView() => InitializeComponent(); }
    public partial class AssistantView : UserControl
    {
        public AssistantView()
        {
            InitializeComponent();
            // The newest message is the one to read.
            Scroll.ScrollChanged += (_, e) => { if (e.ExtentDelta.Y > 0) Scroll.ScrollToEnd(); };
            PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) Box.Focus(); };
        }
    }
    public partial class ModelRunnerView : UserControl { public ModelRunnerView() => InitializeComponent(); }
    public partial class PackageAssistantView : UserControl
    {
        public PackageAssistantView()
        {
            InitializeComponent();
            Scroll.ScrollChanged += (_, e) => { if (e.ExtentDelta.Y > 0) Scroll.ScrollToEnd(); };
        }
    }
    public partial class MirrorReportView : UserControl { public MirrorReportView() => InitializeComponent(); }
    public partial class CaptureView : UserControl { public CaptureView() => InitializeComponent(); }

    public partial class ConditionBuilderView : UserControl { public ConditionBuilderView() => InitializeComponent(); }
}

// Views that need nothing beyond their markup.
namespace OpenPackager.App.Views.Pages
{
    public partial class GeneralView : UserControl { public GeneralView() => InitializeComponent(); }
    public partial class FeaturesView : UserControl { public FeaturesView() => InitializeComponent(); }
    public partial class ShortcutsView : UserControl { public ShortcutsView() => InitializeComponent(); }
    public partial class AssociationsView : UserControl { public AssociationsView() => InitializeComponent(); }
    public partial class ServicesView : UserControl { public ServicesView() => InitializeComponent(); }
    public partial class EnvironmentView : UserControl { public EnvironmentView() => InitializeComponent(); }
    public partial class DistributeView : UserControl { public DistributeView() => InitializeComponent(); }
    public partial class PrerequisitesView : UserControl { public PrerequisitesView() => InitializeComponent(); }
    public partial class LanguagesView : UserControl
    {
        public LanguagesView()
        {
            InitializeComponent();
            RowMenu.Attach(List, new RowAction("Remove", "Icon.Delete", () => (DataContext as LanguagesPage)?.RemoveCommand, Shown: () => (DataContext as LanguagesPage)?.IsExtra == true));
        }
    }
    public partial class LinksView : UserControl { public LinksView() => InitializeComponent(); }
    public partial class ComLibrariesView : UserControl { public ComLibrariesView() => InitializeComponent(); }
    public partial class FontsView : UserControl { public FontsView() => InitializeComponent(); }
    public partial class ClosingView : UserControl { public ClosingView() => InitializeComponent(); }
    public partial class FirewallView : UserControl { public FirewallView() => InitializeComponent(); }
    public partial class TasksView : UserControl { public TasksView() => InitializeComponent(); }
    public partial class CertificatesView : UserControl { public CertificatesView() => InitializeComponent(); }
    public partial class DriversView : UserControl { public DriversView() => InitializeComponent(); }
    public partial class AccountsView : UserControl { public AccountsView() => InitializeComponent(); }
    public partial class RequirementsView : UserControl { public RequirementsView() => InitializeComponent(); }
    public partial class PropertiesView : UserControl { public PropertiesView() => InitializeComponent(); }
    public partial class ActionsView : UserControl
    {
        public ActionsView()
        {
            InitializeComponent();
            DataContextChanged += (_, _) => { if (DataContext is ViewModels.Pages.ActionsPage page) page.Insert = Script.InsertLine; };
        }
    }
    public partial class ApplicationsView : UserControl { public ApplicationsView() => InitializeComponent(); }
    public partial class CapabilitiesView : UserControl { public CapabilitiesView() => InitializeComponent(); }
    public partial class BuildView : UserControl { public BuildView() => InitializeComponent(); }
    public partial class SigningView : UserControl { public SigningView() => InitializeComponent(); }
    public partial class FixupsView : UserControl { public FixupsView() => InitializeComponent(); }
    public partial class ManifestView : UserControl
    {
        public ManifestView() => InitializeComponent();
        private void OnAdd(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => AddButton.Flyout?.Hide();
    }
}
