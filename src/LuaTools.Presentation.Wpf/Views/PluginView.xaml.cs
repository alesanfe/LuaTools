using System.Windows.Controls;
using LuaTools.Presentation.ViewModels;

namespace LuaTools.Presentation.Views;

public partial class PluginView : UserControl
{
    public PluginView(PluginViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (_, _) => _ = viewModel.LoadAsync();
    }
}
