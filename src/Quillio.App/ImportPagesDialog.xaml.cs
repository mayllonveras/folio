using System.Windows;
using System.Windows.Media;
using Quillio.App.ViewModels;

namespace Quillio.App;

public partial class ImportPagesDialog : Window
{
    private readonly ImportPagesViewModel _viewModel;

    private ImportPagesDialog(ImportPagesViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
    }

    public static ImportPagesSelection? Show(Window owner, ImportPagesViewModel viewModel)
    {
        viewModel.DpiScale = VisualTreeHelper.GetDpi(owner).DpiScaleX;
        var dialog = new ImportPagesDialog(viewModel) { Owner = owner };
        if (dialog.ShowDialog() != true)
            return null;

        var bytes = viewModel.SourcePdfBytes.ToArray();
        return new ImportPagesSelection(bytes, viewModel.SelectedSourcePageIndexes, viewModel.ResolveInsertIndex());
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _viewModel.DpiScale = newDpi.DpiScaleX;
    }

    private void ThumbnailItem_Loaded(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is PageViewModel page)
            page.ActivateThumbnail();
    }

    private void ThumbnailItem_Unloaded(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is PageViewModel page)
            page.DeactivateThumbnail();
    }

    private void Insert_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanConfirm) return;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
