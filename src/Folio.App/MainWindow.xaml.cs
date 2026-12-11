using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Folio.App.ViewModels;
using Microsoft.Win32;

namespace Folio.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();
    private bool _allowClose;
    private bool _isClosingPromptActive;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;

        _viewModel.FilePicker = PickFile;
        _viewModel.SaveFilePicker = PickSaveFile;
        _viewModel.UnsavedChangesPrompt = ConfirmUnsavedChanges;
        _viewModel.ErrorOccurred += ShowError;
        _viewModel.ScrollToOffsetRequested += OnScrollToOffsetRequested;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        AddKeyBinding(_viewModel.OpenCommand, Key.O);
        AddKeyBinding(_viewModel.SaveCommand, Key.S);
        AddKeyBinding(_viewModel.SaveAsCommand, Key.S, ModifierKeys.Control | ModifierKeys.Shift);
        AddKeyBinding(_viewModel.ZoomInCommand, Key.OemPlus);
        AddKeyBinding(_viewModel.ZoomInCommand, Key.Add);
        AddKeyBinding(_viewModel.ZoomOutCommand, Key.OemMinus);
        AddKeyBinding(_viewModel.ZoomOutCommand, Key.Subtract);
        AddKeyBinding(_viewModel.ActualSizeCommand, Key.D0);
        AddKeyBinding(_viewModel.ActualSizeCommand, Key.NumPad0);
        AddKeyBinding(_viewModel.FitWidthCommand, Key.D9);
        AddKeyBinding(_viewModel.FitWidthCommand, Key.NumPad9);

        Loaded += OnLoaded;
        Closed += (_, _) => _viewModel.Dispose();
    }

    private void AddKeyBinding(ICommand command, Key key, ModifierKeys modifiers = ModifierKeys.Control)
        => InputBindings.Add(new KeyBinding(command, key, modifiers));

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _viewModel.DpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;

        // Permite "Folio.App.exe arquivo.pdf" e "Abrir com..." do Explorador.
        var path = Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(File.Exists);
        if (path is not null)
            await _viewModel.OpenAsync(path);
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_allowClose) return;

        if (!_viewModel.HasUnsavedChanges && !_viewModel.IsBusy) return;

        // Cancela o fechamento síncrono para poder confirmar e salvar em segundo plano sem travar a janela.
        e.Cancel = true;
        if (_isClosingPromptActive || _viewModel.IsBusy) return;

        _isClosingPromptActive = true;
        try
        {
            if (await _viewModel.ConfirmCloseAsync())
            {
                _allowClose = true;
                Close();
            }
        }
        finally
        {
            _isClosingPromptActive = false;
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _viewModel.DpiScale = newDpi.DpiScaleX;
    }

    // ---- Diálogos ----

    private string? PickFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Abrir PDF",
            Filter = "Documentos PDF (*.pdf)|*.pdf|Todos os arquivos (*.*)|*.*",
            CheckFileExists = true,
        };

        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private string? PickSaveFile(string? currentPath)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Salvar como",
            Filter = "Documentos PDF (*.pdf)|*.pdf|Todos os arquivos (*.*)|*.*",
            DefaultExt = ".pdf",
            AddExtension = true,
            OverwritePrompt = true,
        };

        if (!string.IsNullOrEmpty(currentPath))
        {
            var directory = Path.GetDirectoryName(currentPath);
            if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                dialog.InitialDirectory = directory;
            dialog.FileName = Path.GetFileName(currentPath);
        }

        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private UnsavedChangesChoice ConfirmUnsavedChanges(string documentName)
        => UnsavedChangesDialog.Show(this, documentName);

    private void ShowError(string message)
        => MessageBox.Show(this, message, "Folio", MessageBoxButton.OK, MessageBoxImage.Error);

    // ---- Arrastar e soltar ----

    protected override void OnPreviewDragOver(DragEventArgs e)
    {
        base.OnPreviewDragOver(e);
        e.Effects = GetDroppedPdf(e) is not null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    protected override async void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        if (GetDroppedPdf(e) is { } path)
            await _viewModel.OpenAsync(path);
    }

    private static string? GetDroppedPdf(DragEventArgs e)
        => e.Data.GetData(DataFormats.FileDrop) is string[] files
            ? files.FirstOrDefault(f => string.Equals(Path.GetExtension(f), ".pdf", StringComparison.OrdinalIgnoreCase))
            : null;

    // ---- Área das páginas ----

    private void PageScroller_ScrollChanged(object sender, ScrollChangedEventArgs e)
        => _viewModel.SetViewport(PageScroller.VerticalOffset, PageScroller.ViewportWidth, PageScroller.ViewportHeight);

    private void PageScroller_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Como no Preview: Home e End vão para a primeira e a última página. (O ScrollViewer do WPF
        // usaria essas teclas para rolar na horizontal quando há barra horizontal.)
        if (Keyboard.Modifiers != ModifierKeys.None) return;

        switch (e.Key)
        {
            case Key.Home:
                _viewModel.GoToFirstPage();
                e.Handled = true;
                break;
            case Key.End:
                _viewModel.GoToLastPage();
                e.Handled = true;
                break;
        }
    }

    private void PageScroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;

        e.Handled = true; // Ctrl + roda do mouse muda o zoom em vez de rolar
        if (e.Delta > 0) _viewModel.ZoomIn();
        else if (e.Delta < 0) _viewModel.ZoomOut();
    }

    private void OnScrollToOffsetRequested(double verticalOffset, double? horizontalOffset)
    {
        // Adiado para depois do layout: o tamanho do conteúdo só é atualizado ao fim da passagem de layout atual.
        Dispatcher.BeginInvoke(() =>
        {
            PageScroller.UpdateLayout();
            PageScroller.ScrollToVerticalOffset(Math.Max(0, verticalOffset));
            if (horizontalOffset is { } x)
                PageScroller.ScrollToHorizontalOffset(Math.Max(0, x));
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Depois de abrir um documento, o teclado (PageUp/PageDown, setas, Home/End) passa a rolar as páginas.
        if (e.PropertyName == nameof(MainViewModel.FilePath))
            Dispatcher.BeginInvoke(() => PageScroller.Focus(), System.Windows.Threading.DispatcherPriority.Loaded);

        // Mantém a miniatura da página atual visível na barra lateral enquanto o usuário rola.
        // Usa a página do ViewModel, e não ThumbnailList.SelectedItem: neste momento o binding ainda não
        // atualizou a seleção da lista, e ela ficaria um passo atrasada.
        if (e.PropertyName == nameof(MainViewModel.CurrentPageIndex)
            && _viewModel.CurrentPageIndex >= 0 && _viewModel.CurrentPageIndex < _viewModel.Pages.Count)
            ThumbnailList.ScrollIntoView(_viewModel.Pages[_viewModel.CurrentPageIndex]);
    }

    // ---- Miniaturas ----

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
}
