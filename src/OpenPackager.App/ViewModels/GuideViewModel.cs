using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Services;

namespace OpenPackager.App.ViewModels;

/// <summary>The whole guide, with a search box.</summary>
public sealed partial class GuideViewModel(MainWindowViewModel main) : ToolViewModel(main)
{
    public override string Title => "Guide";
    public override string Description => "How to do things in OpenPackager, page by page.";

    [ObservableProperty] public partial GuideTopic Topic { get; set; } = Guide.Topics[0];
    [ObservableProperty] public partial IReadOnlyList<GuideGroup> Groups { get; set; } = Guide.Search("");
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NothingFound))]
    public partial string SearchText { get; set; } = "";
    public bool NothingFound => Groups.Count == 0;

    partial void OnSearchTextChanged(string value)
    {
        Groups = Guide.Search(value);
        var found = Groups.SelectMany(g => g.Topics).ToList();
        if (found.Count > 0 && !found.Contains(Topic)) Topic = found.FirstOrDefault(t => t.Title.Contains(value.Trim(), StringComparison.CurrentCultureIgnoreCase)) ?? found[0];
    }

    [RelayCommand] private void Show(GuideTopic topic) => Topic = topic;
}
