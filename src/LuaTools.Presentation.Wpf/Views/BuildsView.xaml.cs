using System.Windows;
using System.Windows.Controls;
using LuaTools.Presentation.ViewModels;

namespace LuaTools.Presentation.Views;

public partial class BuildsView : UserControl
{
    private readonly BuildsViewModel _viewModel;

    public BuildsView(BuildsViewModel viewModel, Services.ShortcutService shortcuts)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        // On a page change, jump the list back to the top (the new page starts fresh).
        _viewModel.ScrollToTop = () => VisualTree.ScrollToTop(GameList);
        // Re-scan stplug-in each time the page is shown (lua files change as games are added/switched).
        Loaded += (_, _) => _ = _viewModel.LoadAsync();

        // UX-KEY: page-scoped shortcuts — F5 refresh, F2 rename selected variant,
        // Delete removes it (the VM's own CanExecute/confirm flow still applies).
        shortcuts.Register(new Services.AppCommand("builds.refresh", "Cmd_Refresh", System.Windows.Input.Key.F5,
            Context: nameof(BuildsView), Category: Services.CommandCategory.View,
            CanExecute: () => _viewModel.RefreshCommand.CanExecute(null),
            Execute: () => _viewModel.RefreshCommand.ExecuteAsync(null)));
        shortcuts.Register(new Services.AppCommand("builds.rename", "Cmd_Rename", System.Windows.Input.Key.F2,
            Context: nameof(BuildsView), Category: Services.CommandCategory.View,
            CanExecute: () => _viewModel.SelectedVariant is not null,
            Execute: () => { _viewModel.StartRenameCommand.Execute(null); return Task.CompletedTask; }));
        shortcuts.Register(new Services.AppCommand("builds.deleteVariant", "Cmd_Delete", System.Windows.Input.Key.Delete,
            Context: nameof(BuildsView), Category: Services.CommandCategory.View, Risk: Services.CommandRisk.Destructive,
            CanExecute: () => _viewModel.CanDelete,
            Execute: () => _viewModel.DeleteVariantCommand.ExecuteAsync(null)));
    }

    // Both fire as a virtualized game row is realized/scrolled into view. Resolve its cover.
    // EnsureResolvedAsync is idempotent (skips if a cover is already loaded), so double-firing is safe.
    private void GameRow_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is LuaTileViewModel game) _viewModel.ResolveGame(game);
    }

    private void GameRow_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LuaTileViewModel game }) _viewModel.ResolveGame(game);
    }

    // DEP-004: keyboard affordances in the inline rename — Enter commits, Escape cancels.
    private void RenameBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            _viewModel.CommitRenameCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == System.Windows.Input.Key.Escape)
        {
            _viewModel.CancelRenameCommand.Execute(null);
            e.Handled = true;
        }
    }
}
