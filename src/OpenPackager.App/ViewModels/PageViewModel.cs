using CommunityToolkit.Mvvm.ComponentModel;
using OpenPackager.App.Services;
using OpenPackager.Core.Models;

namespace OpenPackager.App.ViewModels;

/// <summary>One entry in the navigation bar.</summary>
public abstract partial class PageViewModel(WorkspaceViewModel workspace) : ObservableObject
{
    public WorkspaceViewModel Workspace { get; } = workspace;
    protected PackageProject Model { get; } = workspace.Model;
    protected IShell Shell => Workspace.Shell;

    /// <summary>Identifies the page in diagnostics, for example "registry".</summary>
    public abstract string Key { get; }
    public abstract string Title { get; }
    public abstract string Description { get; }
    public abstract string Icon { get; }
    public abstract string Group { get; }
    public virtual PackageFormats Formats => PackageFormats.Both;
    public virtual int Count => 0;
    public bool HasCount => Count > 0;

    [ObservableProperty] public partial bool IsCurrent { get; set; }
    [ObservableProperty] public partial bool HasError { get; set; }

    /// <summary>Called each time the page is shown.</summary>
    public virtual void Activated() { }
    /// <summary>Called shortly after the project changed.</summary>
    public virtual void ProjectChanged() { OnPropertyChanged(nameof(Count)); OnPropertyChanged(nameof(HasCount)); }
    /// <summary>Called at once for every change while the page is shown.</summary>
    public virtual void Touched() { }
    /// <summary>Selects the item a diagnostic points to.</summary>
    public virtual void Reveal(string itemId) { }
}

public sealed record PageGroup(string Name, IReadOnlyList<PageViewModel> Pages);
