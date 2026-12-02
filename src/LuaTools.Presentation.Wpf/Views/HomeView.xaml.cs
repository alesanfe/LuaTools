using System.Windows.Controls;
using LuaTools.Presentation.ViewModels;

namespace LuaTools.Presentation.Views;

public partial class HomeView : UserControl
{
    private readonly HomeViewModel _viewModel;

    public HomeView(HomeViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        Loaded += (_, _) => _ = _viewModel.LoadAsync();
    }
}
