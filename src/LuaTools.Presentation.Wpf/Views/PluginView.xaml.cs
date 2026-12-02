using System.Windows.Controls;
using LuaTools.Presentation.ViewModels;

namespace LuaTools.Presentation.Views;

public partial class PluginView : UserControl
{
    public PluginView(PluginViewModel viewModel, Services.ShortcutService shortcuts)
    {
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (_, _) => _ = viewModel.LoadAsync();

        // UX-KEY: page-scoped F5 refresh (PluginViewModel.LoadAsync is the refresh entry).
        shortcuts.Register(new Services.AppCommand("plugin.refresh", "Cmd_Refresh",
            System.Windows.Input.Key.F5,
            Context: nameof(PluginView), Category: Services.CommandCategory.View,
            Execute: () => viewModel.LoadAsync()));
    }
}
