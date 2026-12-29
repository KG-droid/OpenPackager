using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Controls;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.App.ViewModels;

/// <summary>Selection, search, add, duplicate and remove for one collection of the project.</summary>
public sealed partial class ListEditor<T> : ObservableObject, IListEditor where T : PackageItem
{
    private readonly ObservableCollection<T> items;
    private readonly Func<Task<IEnumerable<T>>> create;
    private readonly Func<T, string> search;

    public ListEditor(ObservableCollection<T> items, Func<Task<IEnumerable<T>>> create, Func<T, string> search)
    {
        this.items = items;
        this.create = create;
        this.search = search;
        AddCommand = new AsyncRelayCommand(AddAsync);
        removeCommand = new RelayCommand(Remove, () => HasSelection);
        duplicateCommand = new RelayCommand(Duplicate, () => HasSelection);
        items.CollectionChanged += OnItems;
        Refresh();
    }

    public ListEditor(ObservableCollection<T> items, Func<T?> create, Func<T, string> search) : this(items, () => Task.FromResult<IEnumerable<T>>(create() is { } item ? [item] : []), search) { }

    private readonly RelayCommand removeCommand, duplicateCommand;
    public ICommand AddCommand { get; }
    public ICommand RemoveCommand => removeCommand;
    public ICommand DuplicateCommand => duplicateCommand;
    public required string AddLabel { get; init; }
    public required string EmptyTitle { get; init; }
    public required string EmptyText { get; init; }

    /// <summary>The items that match the search box and <see cref="Filter"/>.</summary>
    public ObservableCollection<T> Visible { get; } = [];
    public Func<T, bool>? Filter { get; set; }
    public bool IsEmpty => Filter is null ? items.Count == 0 : !items.Any(Filter);
    public bool HasSelection => Selected is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial T? Selected { get; set; }
    [ObservableProperty] public partial string SearchText { get; set; } = "";

    public event Action? SelectionChanged;
    /// <summary>Raised when the user added something, so that its first box can be filled in at once.</summary>
    public event Action? Added;
    public event Action<T>? Removed;
    /// <summary>Raised with the original and its copy.</summary>
    public event Action<T, T>? Duplicated;

    partial void OnSelectedChanged(T? value) { removeCommand.NotifyCanExecuteChanged(); duplicateCommand.NotifyCanExecuteChanged(); SelectionChanged?.Invoke(); }
    partial void OnSearchTextChanged(string value) => Refresh();

    private async Task AddAsync()
    {
        foreach (var item in await create())
        {
            if (item.Id.Length == 0) item.Id = NewId();
            if (!items.Contains(item)) items.Add(item);
            Selected = item;
            Added?.Invoke();
        }
    }

    private string NewId() => Names.UniqueId(typeof(T).Name.Replace("Item", "").ToLowerInvariant() + "_" + Guid.NewGuid().ToString("N")[..8], items.Select(i => i.Id));

    private void Remove()
    {
        if (Selected is not { } item) return;
        var index = Visible.IndexOf(item);
        items.Remove(item);
        Removed?.Invoke(item);
        Selected = Visible.Count > 0 ? Visible[Math.Clamp(index, 0, Visible.Count - 1)] : null;
    }

    private void Duplicate()
    {
        if (Selected is not { } item) return;
        var copy = System.Text.Json.JsonSerializer.Deserialize<T>(System.Text.Json.JsonSerializer.Serialize(item))!;
        (copy.Id, copy.IsImported, copy.ComponentId) = (NewId(), false, null);
        if (copy.GetType().GetProperty("Name") is { CanWrite: true } name && typeof(T) != typeof(RegistryItem)) name.SetValue(copy, name.GetValue(copy) + (typeof(T) == typeof(CustomActionItem) || typeof(T) == typeof(PropertyItem) ? "_COPY" : " copy"));
        items.Insert(items.IndexOf(item) + 1, copy);
        Duplicated?.Invoke(item, copy);
        Selected = copy;
    }

    private void OnItems(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Thousands of files can come and go without one of them being for this list.
        if (Filter is { } filter && e.Action is NotifyCollectionChangedAction.Add && !e.NewItems!.OfType<T>().Any(filter)) return;
        if (Filter is not null && e.Action is NotifyCollectionChangedAction.Remove && !e.OldItems!.OfType<T>().Any(Visible.Contains)) return;
        Refresh();
        OnPropertyChanged(nameof(IsEmpty));
    }

    public void Refresh()
    {
        var wanted = items.Where(i => (Filter?.Invoke(i) ?? true) && (SearchText.Length == 0 || search(i).Contains(SearchText, StringComparison.OrdinalIgnoreCase))).ToList();
        var selected = Selected;
        // Touch only what differs so the list keeps its scroll position.
        var stay = wanted.ToHashSet<T>(ReferenceEqualityComparer.Instance);
        for (var i = Visible.Count - 1; i >= 0; i--) if (!stay.Contains(Visible[i])) Visible.RemoveAt(i);
        var had = Visible.ToHashSet<T>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < wanted.Count; i++) if (i >= Visible.Count || !ReferenceEquals(Visible[i], wanted[i])) { if (had.Contains(wanted[i])) Visible.Remove(wanted[i]); Visible.Insert(i, wanted[i]); }
        if (Filter is not null) OnPropertyChanged(nameof(IsEmpty));
        if (selected is not null) Selected = stay.Contains(selected) ? selected : null;
    }

    public void SelectById(string id) { if (items.FirstOrDefault(i => i.Id == id && (Filter?.Invoke(i) ?? true)) is { } item) { SearchText = ""; Selected = item; } }
}
