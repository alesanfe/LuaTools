using System.Windows.Controls;
using LuaTools.Presentation.ViewModels;

namespace LuaTools.Presentation.Views;

public partial class NotificationsView : UserControl
{
    public NotificationsView(NotificationsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (_, _) => viewModel.OnOpened(); // opening the page marks the feed seen
    }
}
