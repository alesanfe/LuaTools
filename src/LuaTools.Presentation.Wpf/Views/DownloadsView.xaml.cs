using System.Windows.Controls;
using LuaTools.Presentation.ViewModels;

namespace LuaTools.Presentation.Views;

public partial class DownloadsView : UserControl
{
    public DownloadsView(DownloadsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
