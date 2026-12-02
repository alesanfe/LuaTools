using System.Windows.Controls;
using LuaTools.Presentation.ViewModels;

namespace LuaTools.Presentation.Views;

public partial class AddView : UserControl
{
    public AddView(AddViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        // Warm the featured strips in the background (best-effort; no-op if already loaded).
        _ = viewModel.LoadFeaturedAsync();
        // Pull the latest FastFetch value each time the view appears (it's also toggleable in Settings).
        Loaded += (_, _) => viewModel.SyncFastFetch();
    }
}
