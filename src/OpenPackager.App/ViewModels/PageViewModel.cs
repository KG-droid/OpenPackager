using CommunityToolkit.Mvvm.ComponentModel;
using OpenPackager.App.Services;
using OpenPackager.Core.Models;
using OpenPackager.Msi;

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
    /// <summary>Whether <see cref="Count"/> says how much the package has of this.</summary>
    protected virtual bool CountsContent => GetType().GetProperty(nameof(Count))!.DeclaringType != typeof(PageViewModel);
    /// <summary>What an opened package does about this in ways that this page cannot show.</summary>
    public IReadOnlyList<RelatedContent> Related => related ??= [.. Workspace.Related.Where(r => r.Section == Key)];
    private IReadOnlyList<RelatedContent>? related;
    public bool HasRelated => Related.Count > 0;
    /// <summary>Opened packages show at a glance which pages have nothing in them. A new project has everything still to come.</summary>
    public bool HasNothing => !Workspace.IsProject && CountsContent && !HasCount && !HasRelated;
    public string CountText => HasCount ? HasRelated ? $"{Text.ShortCount(Count)}+" : Text.ShortCount(Count) : HasRelated ? "+" : "";
    public string? CountTip => HasRelated ? "This package also does this in another way. Open the page to see how." : HasCount ? $"{Count:N0} in this {(Workspace.IsProject ? "project" : "package")}" : null;
    public bool ShowsCount => HasCount || HasRelated;

    [ObservableProperty] public partial bool IsCurrent { get; set; }
    [ObservableProperty] public partial bool HasError { get; set; }

    /// <summary>Called each time the page is shown.</summary>
    public virtual void Activated() { }
    /// <summary>Called shortly after the project changed.</summary>
    public virtual void ProjectChanged() { OnPropertyChanged(nameof(Count)); OnPropertyChanged(nameof(HasCount)); OnPropertyChanged(nameof(HasNothing)); OnPropertyChanged(nameof(CountText)); OnPropertyChanged(nameof(CountTip)); OnPropertyChanged(nameof(ShowsCount)); }
    /// <summary>Called at once for every change while the page is shown.</summary>
    public virtual void Touched() { }
    /// <summary>Selects the item a diagnostic points to.</summary>
    public virtual void Reveal(string itemId) { }
}

public sealed record PageGroup(string Name, IReadOnlyList<PageViewModel> Pages);
