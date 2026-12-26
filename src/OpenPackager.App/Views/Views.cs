using Avalonia.Controls;
using OpenPackager.App.Controls;

namespace OpenPackager.App.Views
{
    public partial class HomeView : UserControl { public HomeView() => InitializeComponent(); }

    public partial class ConditionBuilderView : UserControl { public ConditionBuilderView() => InitializeComponent(); }

    public partial class WorkspaceView : UserControl
    {
        public WorkspaceView() => InitializeComponent();
        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            if (DataContext is ViewModels.WorkspaceViewModel workspace) { PathBox.SetRelativize(this, workspace.Relative); ConditionBox.SetWorkspace(this, workspace); }
        }
    }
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
    public partial class ManifestView : UserControl { public ManifestView() => InitializeComponent(); }
}
