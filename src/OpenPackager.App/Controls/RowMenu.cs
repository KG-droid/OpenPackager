using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace OpenPackager.App.Controls;

/// <summary>An entry of the menu that a right-click on a list opens.</summary>
/// <param name="Command">Asked for each time, because the page behind the list can change.</param>
/// <param name="Shown">Null when it is always there.</param>
public sealed record RowAction(string Header, string Icon, Func<ICommand?> Command, KeyGesture? Key = null, Func<bool>? Shown = null);

/// <summary>Gives a list a menu for the row under the mouse. The row is selected first, so that it is clear what the menu is about.</summary>
public static class RowMenu
{
    public static readonly KeyGesture Delete = new(Key.Delete);

    public static void Attach(Control list, params RowAction[] actions)
    {
        var menu = new ContextMenu();
        foreach (var action in actions)
        {
            var item = new MenuItem { Header = action.Header, InputGesture = action.Key };
            if (Application.Current!.TryGetResource(action.Icon, null, out var icon) && icon is Geometry data) item.Icon = new PathIcon { Data = data };
            item.Click += (_, _) => { if (action.Command() is { } command && command.CanExecute(null)) command.Execute(null); };
            menu.Items.Add(item);
        }
        list.ContextMenu = menu;
        list.AddHandler(InputElement.ContextRequestedEvent, (_, e) =>
        {
            // Typing in a cell or a search box has a menu of its own.
            if (e.Source is TextBox || (e.Source as Visual)?.FindAncestorOfType<TextBox>() is not null) return;
            var row = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => c is ListBoxItem or TreeViewItem or DataGridRow);
            // Next to the rows, or on a heading, there is nothing to do anything with. The keyboard's menu key has no position.
            if (row is null && e.TryGetPosition(list, out Point _)) { e.Handled = true; return; }
            if (row is not null) Select(list, row);
            var any = false;
            foreach (var (item, action) in menu.Items.OfType<MenuItem>().Zip(actions))
            {
                item.IsVisible = action.Shown?.Invoke() ?? true;
                item.IsEnabled = action.Command()?.CanExecute(null) == true;
                any |= item is { IsVisible: true, IsEnabled: true };
            }
            if (!any) e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    private static void Select(Control list, Control row)
    {
        switch (list)
        {
            case ListBox box when row is ListBoxItem { IsSelected: false }: box.SelectedItem = box.ItemFromContainer(row); break;
            case TreeView tree when row is TreeViewItem { IsSelected: false }: tree.SelectedItem = row.DataContext; break;
            // Several rows can be selected. A click on one of them is about all of them.
            case DataGrid grid when row is DataGridRow && !grid.SelectedItems.Contains(row.DataContext): grid.SelectedItem = row.DataContext; break;
        }
    }
}
