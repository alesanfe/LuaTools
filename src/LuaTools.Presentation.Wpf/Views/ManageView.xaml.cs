using System.Windows;
using System.Windows.Controls;
using LuaTools.Presentation.ViewModels;
using WpfToolkit.Controls;

namespace LuaTools.Presentation.Views;

public partial class ManageView : UserControl
{
    private readonly ManageViewModel _viewModel;

    public ManageView(ManageViewModel viewModel, Services.ShortcutService shortcuts)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        // On a page change, jump the grid back to the top (the new page starts fresh).
        _viewModel.ScrollToTop = () => VisualTree.ScrollToTop(TileScroller);
        // Re-scan stplug-in each time the page is shown (lua files change as games are added).
        Loaded += (_, _) => _ = _viewModel.LoadAsync();
        // A11Y-001: Escape dismisses the detail flyout — wired in XAML via local:DismissOnEscape.

        // UX-KEY: page-scoped F5 refresh.
        shortcuts.Register(new Services.AppCommand("manage.refresh", "Cmd_Refresh", System.Windows.Input.Key.F5,
            Context: nameof(ManageView), Category: Services.CommandCategory.View,
            CanExecute: () => _viewModel.RefreshCommand.CanExecute(null),
            Execute: () => _viewModel.RefreshCommand.ExecuteAsync(null)));
    }

    // Both fire as a virtualized tile is realized/scrolled into view. Resolve its cover.
    // EnsureResolvedAsync is idempotent (skips if a cover is already loaded), so double-firing is safe.
    private void Tile_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is LuaTileViewModel tile) _viewModel.ResolveTile(tile);
    }

    private void Tile_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LuaTileViewModel tile }) _viewModel.ResolveTile(tile);
    }

    // Click a tile → toggle selection while in selection mode, otherwise open the detail flyout.
    private void Tile_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // Ignore clicks on a button/checkbox so they don't also trigger the tile action.
        if (e.OriginalSource is DependencyObject src && VisualTree.FindAncestor<System.Windows.Controls.Primitives.ButtonBase>(src) is not null)
            return;
        if (sender is not FrameworkElement { DataContext: LuaTileViewModel tile }) return;

        if (_viewModel.IsSelecting) tile.IsSelected = !tile.IsSelected;
        else _viewModel.OpenDetailCommand.Execute(tile);
    }

    private void ToggleSelect_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LuaTileViewModel tile })
            tile.IsSelected = !tile.IsSelected;
    }

    // ── A11Y: arrow-key navigation across the tile grid ──────────────
    // Tab lands on the first tile (TabNavigation=Once), arrows move within the grid,
    // Enter/Space activates the focused tile like a click. Columns are derived from
    // the realized panel width, not hardcoded.

    /// <summary>Tile pitch = width 248 + right margin 12.</summary>
    private const int TilePitch = 260;

    private int GridColumns => Math.Max(1, (int)(TileScroller.ActualWidth / TilePitch));

    private void TileGrid_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (_viewModel.Items.Count == 0) return;
        if (FocusedTileRoot() is not { } tile) return; // focus is elsewhere in the page

        switch (e.Key)
        {
            case System.Windows.Input.Key.Enter:
            case System.Windows.Input.Key.Space:
                ActivateTile(tile);
                break;
            case System.Windows.Input.Key.Left: MoveTileFocus(tile, -1); break;
            case System.Windows.Input.Key.Right: MoveTileFocus(tile, +1); break;
            case System.Windows.Input.Key.Up: MoveTileFocus(tile, -GridColumns); break;
            case System.Windows.Input.Key.Down: MoveTileFocus(tile, +GridColumns); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>The realized TileRoot ancestor of the currently focused element, or null.</summary>
    private static Border? FocusedTileRoot() =>
        System.Windows.Input.Keyboard.FocusedElement is DependencyObject cur
            ? VisualTree.FindAncestor<Border>(cur, b => string.Equals(b.Name, "TileRoot", System.StringComparison.Ordinal))
            : null;

    /// <summary>Same action as a tile click: toggle while selecting, else open details.</summary>
    private void ActivateTile(Border tile)
    {
        if (tile.DataContext is not LuaTileViewModel t) return;
        if (_viewModel.IsSelecting) t.IsSelected = !t.IsSelected;
        else _viewModel.OpenDetailCommand.Execute(t);
    }

    private void MoveTileFocus(Border tile, int delta)
    {
        var items = _viewModel.Items;
        int index = items.IndexOf((LuaTileViewModel)tile.DataContext);
        int next = Math.Clamp(index + delta, 0, items.Count - 1);
        if (next != index) FocusTile(next);
    }

    /// <summary>Focus the given tile; virtualized tiles are brought into view first,
    /// so the second pass (after layout) can always find a realized container.</summary>
    private void FocusTile(int index, bool retried = false)
    {
        var container = TileScroller.ItemContainerGenerator.ContainerFromIndex(index);
        if (container is null)
        {
            if (retried) return;
            VisualTree.FindDescendant<VirtualizingWrapPanel>(TileScroller)?.BringIndexIntoViewPublic(index);
#pragma warning disable VSTHRD001 // DispatcherPriority.Loaded — must run after the wrap panel
            // materializes the index; the IUiMarshaller seam has no priority knob.
            _ = Dispatcher.InvokeAsync(() => FocusTile(index, retried: true),
                System.Windows.Threading.DispatcherPriority.Loaded);
#pragma warning restore VSTHRD001
            return;
        }
        if (FindTileRoot(container) is { } root)
        {
            root.Focus();
            root.BringIntoView();
        }
    }

    private static Border? FindTileRoot(DependencyObject root) =>
        VisualTree.FindDescendant<Border>(root, b => string.Equals(b.Name, "TileRoot", System.StringComparison.Ordinal));

    // Keyboard focus ring — the Border's BorderBrush is a local value so a Style trigger
    // can't restyle it; swap it here instead.
    private void Tile_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is Border b)
        {
            b.BorderBrush = (System.Windows.Media.Brush)FindResource("AccentBrush");
            b.BorderThickness = new Thickness(2);
        }
    }

    private void Tile_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is Border b)
        {
            b.BorderBrush = (System.Windows.Media.Brush)FindResource("CardBorderBrush");
            b.BorderThickness = new Thickness(1);
        }
    }
}
