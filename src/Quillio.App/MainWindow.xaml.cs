using System.ComponentModel;
using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Xps;
using Quillio.App.Services;
using Quillio.App.ViewModels;
using Quillio.Core;
using Microsoft.Win32;

namespace Quillio.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();
    private bool _allowClose;
    private bool _isClosingPromptActive;
    private TextBox? _currentInlineTextBox;
    private TextAnnotationViewModel? _draggingAnnotation;
    private Point _dragStartPoint;
    private double _dragStartLeft;
    private double _dragStartTop;
    private double _dragStartWidth;
    private bool _isResizingAnnotation;
    private int _areaSelectionPageIndex = -1;
    private Point _areaDragStartPoints;
    private int _highlightDragPageIndex = -1;
    private Point _highlightDragStartPoints;
    private int _normalTextDragPageIndex = -1;
    private Point _normalTextDragStartPoints;
    private readonly System.Windows.Threading.DispatcherTimer _normalHoverTimer;
    private (int PageIndex, double XPt, double YPt)? _pendingHoverPoint;
    private bool _isPointerOverNormalTextActionBar;
    private bool _isDraggingPendingImage;
    private Point _pendingImageDragStartPoint;
    private double _pendingImageStartLeft;
    private double _pendingImageStartTop;
    private CancellationTokenSource? _statusNotificationCts;
    private XpsDocumentWriter? _printWriter;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        _normalHoverTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(160),
        };
        _normalHoverTimer.Tick += NormalHoverTimer_Tick;

        _viewModel.FilePicker = PickFile;
        _viewModel.ImportPagesPicker = PickImportPages;
        _viewModel.SaveFilePicker = PickSaveFile;
        _viewModel.UnsavedChangesPrompt = ConfirmUnsavedChanges;
        _viewModel.CloseWindowPrompt = ConfirmCloseWindow;
        _viewModel.PrintHandler = PrintAsync;
        _viewModel.CopyImageToClipboard = Clipboard.SetImage;
        _viewModel.PickImageFromFile = PickImageFromFile;
        _viewModel.ReadImageFromClipboard = ReadImageFromClipboard;
        _viewModel.ErrorOccurred += ShowError;
        _viewModel.StatusNotificationRequested += ShowTransientStatus;
        _viewModel.ScrollToOffsetRequested += OnScrollToOffsetRequested;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        AddKeyBinding(_viewModel.OpenCommand, Key.O);
        AddKeyBinding(_viewModel.CloseActiveTabCommand, Key.W);
        AddKeyBinding(_viewModel.SaveCommand, Key.S);
        AddKeyBinding(_viewModel.SaveAsCommand, Key.S, ModifierKeys.Control | ModifierKeys.Shift);
        AddKeyBinding(_viewModel.PrintCommand, Key.P);
        AddKeyBinding(_viewModel.UndoCommand, Key.Z);
        AddKeyBinding(_viewModel.RedoCommand, Key.Z, ModifierKeys.Control | ModifierKeys.Shift);
        AddKeyBinding(_viewModel.RedoCommand, Key.Y);
        AddKeyBinding(_viewModel.ToggleAnnotationModeCommand, Key.A, ModifierKeys.Control | ModifierKeys.Shift);
        AddKeyBinding(_viewModel.ToggleAreaSelectionModeCommand, Key.C, ModifierKeys.Control | ModifierKeys.Shift);
        AddKeyBinding(_viewModel.InsertBlankPageCommand, Key.B, ModifierKeys.Control | ModifierKeys.Shift);
        AddKeyBinding(_viewModel.ZoomInCommand, Key.OemPlus);
        AddKeyBinding(_viewModel.ZoomInCommand, Key.Add);
        AddKeyBinding(_viewModel.ZoomOutCommand, Key.OemMinus);
        AddKeyBinding(_viewModel.ZoomOutCommand, Key.Subtract);
        AddKeyBinding(_viewModel.ActualSizeCommand, Key.D0);
        AddKeyBinding(_viewModel.ActualSizeCommand, Key.NumPad0);
        AddKeyBinding(_viewModel.FitWidthCommand, Key.D9);
        AddKeyBinding(_viewModel.FitWidthCommand, Key.NumPad9);

        PreviewKeyDown += Window_PreviewKeyDown;
        Loaded += OnLoaded;
        Closed += (_, _) =>
        {
            _statusNotificationCts?.Cancel();
            _statusNotificationCts?.Dispose();
            _viewModel.Dispose();
        };
    }

    private void AddKeyBinding(ICommand command, Key key, ModifierKeys modifiers = ModifierKeys.Control)
        => InputBindings.Add(new KeyBinding(command, key, modifiers));

    private void TabItem_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DocumentTabViewModel tab }) return;

        if (e.ChangedButton == MouseButton.Left)
        {
            _viewModel.ActiveTab = tab;
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.Middle)
        {
            _ = _viewModel.CloseTabAsync(tab);
            e.Handled = true;
        }
    }

    private void OpenButtonMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;

        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.DataContext = DataContext;
        menu.IsOpen = true;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _viewModel.DpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;

        // Permite "Quillio.exe arquivo.pdf" e "Abrir com..." do Explorador.
        var path = Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(File.Exists);
        if (path is not null)
            await _viewModel.OpenAsync(path);
        else
            await _viewModel.LoadRecentThumbnailsAsync();
    }

    /// <summary>Traz a janela existente para frente quando outro arquivo é aberto pelo Explorador.</summary>
    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    /// <summary>Abre um PDF enviado por outra instância (ex.: clique duplo no Explorador) em uma nova aba.</summary>
    public async Task OpenFileFromExternalAsync(string path)
    {
        while (_viewModel.IsBusy)
            await Task.Delay(50);

        await _viewModel.OpenAsync(path);
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_allowClose) return;

        var needsPrompt = _viewModel.Tabs.Count > 1 || _viewModel.HasUnsavedChanges;
        if (!needsPrompt && !_viewModel.IsBusy) return;

        // Cancela o fechamento síncrono para poder confirmar e salvar em segundo plano sem travar a janela.
        e.Cancel = true;
        if (_isClosingPromptActive || _viewModel.IsBusy) return;

        _isClosingPromptActive = true;
        try
        {
            if (await _viewModel.ConfirmCloseAsync())
            {
                _allowClose = true;
                // Agenda o Close() para depois do retorno de OnClosing, evitando reentrância no WPF
                // quando ConfirmCloseAsync() conclui de forma síncrona (ex.: ao escolher "Não salvar").
                _ = Dispatcher.BeginInvoke(Close);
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

    private PendingImageData? PickImageFromFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Inserir imagem",
            Filter = "Imagens (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|Todos os arquivos (*.*)|*.*",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(this) != true)
            return null;

        var path = dialog.FileName;
        var rawBytes = File.ReadAllBytes(path);
        using var stream = new MemoryStream(rawBytes, writable: false);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (decoder.Frames.Count == 0)
            return null;

        BitmapSource frame = decoder.Frames[0];
        if (frame.CanFreeze)
            frame.Freeze();

        var ext = Path.GetExtension(path);
        var pdfBytes = string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase)
            ? rawBytes
            : EncodeAsPng(frame);

        return new PendingImageData(pdfBytes, frame, frame.PixelWidth, frame.PixelHeight);
    }

    private PendingImageData? ReadImageFromClipboard()
    {
        if (!Clipboard.ContainsImage())
            return null;

        var bitmap = Clipboard.GetImage();
        if (bitmap is null)
            return null;

        if (bitmap.CanFreeze)
            bitmap.Freeze();

        var pngBytes = EncodeAsPng(bitmap);
        return new PendingImageData(pngBytes, bitmap, bitmap.PixelWidth, bitmap.PixelHeight);
    }

    private static byte[] EncodeAsPng(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private ImportPagesSelection? PickImportPages(ImportPagesRequest request)
    {
        var sourcePath = request.InitialSourcePath;
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            var fileDialog = new OpenFileDialog
            {
                Title = "Inserir páginas de outro PDF",
                Filter = "Documentos PDF (*.pdf)|*.pdf|Todos os arquivos (*.*)|*.*",
                CheckFileExists = true,
            };
            if (fileDialog.ShowDialog(this) != true)
                return null;
            sourcePath = fileDialog.FileName;
        }

        using var importVm = ImportPagesViewModel.Open(
            sourcePath,
            request.TargetPageCount,
            request.DefaultInsertIndex,
            _viewModel.DpiScale);
        if (importVm.SourcePages.Count == 0)
            return null;

        return ImportPagesDialog.Show(this, importVm);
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

    private CloseWindowChoice ConfirmCloseWindow(int tabCount)
        => CloseWindowDialog.Show(this, tabCount);

    private void ShowError(string message)
        => MessageBox.Show(this, message, "Quillio", MessageBoxButton.OK, MessageBoxImage.Error);

    // ---- Impressão ----

    /// <summary>
    /// Mostra o diálogo de impressão do Windows e envia as páginas escolhidas sem travar a janela: o
    /// <see cref="XpsDocumentWriter"/> pede uma página por vez ao <see cref="PdfPrintPaginator"/> e informa o progresso.
    /// </summary>
    private async Task PrintAsync(PrintJob job)
    {
        using var renderer = job.Renderer;
        var pageCount = renderer.PageCount;
        var dialog = new PrintDialog
        {
            MinPage = 1,
            MaxPage = (uint)pageCount,
            PageRange = new PageRange(1, pageCount),
            UserPageRangeEnabled = true,
            CurrentPageEnabled = true,
        };
        if (dialog.ShowDialog() != true)
            return;

        var scope = dialog.PageRangeSelection switch
        {
            PageRangeSelection.CurrentPage => PrintScope.CurrentPage,
            PageRangeSelection.UserPages => PrintScope.Range,
            _ => PrintScope.All,
        };
        IReadOnlyList<int> pages;
        try
        {
            pages = PrintLayout.Pages(scope, pageCount, job.CurrentPageIndex, dialog.PageRange.PageFrom, dialog.PageRange.PageTo);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            ShowError(ex.Message.Split(Environment.NewLine)[0]);
            return;
        }

        var ticket = dialog.PrintTicket;
        var paper = new Size(dialog.PrintableAreaWidth, dialog.PrintableAreaHeight);
        var area = new Rect(paper);
        if (dialog.PrintQueue.GetPrintCapabilities(ticket).PageImageableArea is { } imageable)
            area = new Rect(imageable.OriginWidth, imageable.OriginHeight, imageable.ExtentWidth, imageable.ExtentHeight);
        var dpi = ticket.PageResolution?.X ?? PrintLayout.DefaultDpi;

        dialog.PrintQueue.CurrentJobSettings.Description = job.DocumentName;
        var paginator = new PdfPrintPaginator(renderer, pages, paper, area, dpi);
        var writer = PrintQueue.CreateXpsDocumentWriter(dialog.PrintQueue);
        var finished = new TaskCompletionSource<Exception?>();
        writer.WritingProgressChanged += (_, e) =>
            ShowPrintStatus($"Imprimindo página {Math.Min(e.Number, pages.Count)} de {pages.Count}… (Esc cancela)");
        writer.WritingCompleted += (_, e) => finished.TrySetResult(e.Cancelled ? null : e.Error);
        writer.WritingCancelled += (_, _) => finished.TrySetResult(null);

        _printWriter = writer;
        ShowPrintStatus($"Preparando a impressão de {pages.Count} página(s)… (Esc cancela)");
        try
        {
            writer.WriteAsync(paginator, ticket);
            var error = await finished.Task;
            if (error is not null)
                ShowError($"Não foi possível imprimir: {error.Message}");
        }
        finally
        {
            _printWriter = null;
            ShowPrintStatus(null);
        }
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _printWriter is not null)
        {
            _printWriter.CancelAsync();
            ShowPrintStatus("Cancelando a impressão…");
            e.Handled = true;
            return;
        }

        if (Keyboard.FocusedElement is not TextBox)
        {
            if (_viewModel.HasPendingImage)
            {
                if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
                {
                    e.Handled = true;
                    await _viewModel.CommitPendingImageAsync();
                    return;
                }

                if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
                {
                    _viewModel.CancelPendingImage();
                    e.Handled = true;
                    return;
                }
            }

            if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && _viewModel.HasDocument && !_viewModel.IsBusy)
            {
                e.Handled = true;
                _ = _viewModel.BeginInsertImageFromClipboardAsync();
                return;
            }

            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && _viewModel.HasAreaSelection)
            {
                e.Handled = true;
                await _viewModel.CopySelectedAreaAsync();
                return;
            }

            if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
            {
                if (_viewModel.HasAreaSelection)
                {
                    _viewModel.ClearAreaSelection();
                    e.Handled = true;
                    return;
                }

                if (_viewModel.IsAreaSelectionMode)
                {
                    _viewModel.IsAreaSelectionMode = false;
                    e.Handled = true;
                    return;
                }

                if (_viewModel.HasNormalTextAction)
                {
                    _viewModel.ClearNormalTextAction();
                    e.Handled = true;
                    return;
                }
            }
        }

        // Enquanto digita na caixa de texto, Ctrl+Z/Ctrl+Y pertencem ao próprio TextBox;
        // bloqueamos Ctrl+Shift+Z para o InputBinding da janela não desfazer/refazer o PDF inteiro.
        if (Keyboard.FocusedElement is TextBox
            && e.Key == Key.Z
            && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
        }
    }

    private void ShowPrintStatus(string? text)
    {
        if (text is not null)
            _statusNotificationCts?.Cancel();

        PrintStatusText.Text = text ?? "";
        PrintStatusText.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void ShowTransientStatus(string text)
    {
        if (_printWriter is not null) return;

        _statusNotificationCts?.Cancel();
        _statusNotificationCts?.Dispose();
        var cts = _statusNotificationCts = new CancellationTokenSource();

        PrintStatusText.Text = text;
        PrintStatusText.Visibility = Visibility.Visible;

        try
        {
            await Task.Delay(3000, cts.Token);
            if (_printWriter is null && ReferenceEquals(_statusNotificationCts, cts))
            {
                PrintStatusText.Text = "";
                PrintStatusText.Visibility = Visibility.Collapsed;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // ---- Arrastar e soltar ----

    protected override void OnPreviewDragOver(DragEventArgs e)
    {
        base.OnPreviewDragOver(e);
        if (GetDroppedPdf(e) is null)
        {
            HideThumbnailDropIndicator();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        if (_viewModel.HasDocument && _viewModel.IsSidebarShown && IsPointInside(ThumbnailSidebar, e))
        {
            var (_, indicatorY) = GetThumbnailDropTarget(e);
            ShowThumbnailDropIndicator(indicatorY);
        }
        else
        {
            HideThumbnailDropIndicator();
        }

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    protected override void OnPreviewDragLeave(DragEventArgs e)
    {
        base.OnPreviewDragLeave(e);
        HideThumbnailDropIndicator();
    }

    protected override async void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        var dropOnThumbnails = _viewModel.HasDocument
            && _viewModel.IsSidebarShown
            && IsPointInside(ThumbnailSidebar, e);
        var (insertIndex, _) = dropOnThumbnails ? GetThumbnailDropTarget(e) : (0, 0.0);
        HideThumbnailDropIndicator();

        if (GetDroppedPdf(e) is not { } path) return;

        if (dropOnThumbnails)
            await _viewModel.InsertPagesFromFileAtAsync(path, insertIndex);
        else
            await _viewModel.OpenAsync(path);
    }

    private static bool IsPointInside(FrameworkElement element, DragEventArgs e)
    {
        if (!element.IsVisible) return false;
        var pos = e.GetPosition(element);
        return pos.X >= 0 && pos.Y >= 0 && pos.X <= element.ActualWidth && pos.Y <= element.ActualHeight;
    }

    private (int InsertIndex, double IndicatorY) GetThumbnailDropTarget(DragEventArgs e)
    {
        var y = e.GetPosition(ThumbnailList).Y;
        var lastBottom = 4.0;
        var lastIndex = 0;

        for (var i = 0; i < _viewModel.Pages.Count; i++)
        {
            if (ThumbnailList.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem item || !item.IsVisible)
                continue;

            var topLeft = item.TranslatePoint(new Point(0, 0), ThumbnailList);
            var height = item.ActualHeight;
            var mid = topLeft.Y + height / 2.0;
            if (y < mid)
                return (i, Math.Max(2, topLeft.Y - 1));

            lastBottom = topLeft.Y + height;
            lastIndex = i + 1;
        }

        return (_viewModel.Pages.Count > 0 ? Math.Clamp(lastIndex, 0, _viewModel.Pages.Count) : 0,
            Math.Max(2, Math.Min(ThumbnailList.ActualHeight - 4, lastBottom + 1)));
    }

    private void ShowThumbnailDropIndicator(double y)
    {
        ThumbnailDropIndicator.Width = Math.Max(0, ThumbnailSidebar.ActualWidth - 16);
        Canvas.SetLeft(ThumbnailDropIndicator, 8);
        Canvas.SetTop(ThumbnailDropIndicator, y);
        ThumbnailDropIndicator.Visibility = Visibility.Visible;
    }

    private void HideThumbnailDropIndicator()
        => ThumbnailDropIndicator.Visibility = Visibility.Collapsed;

    private static string? GetDroppedPdf(DragEventArgs e)
        => e.Data.GetData(DataFormats.FileDrop) is string[] files
            ? files.FirstOrDefault(f => string.Equals(Path.GetExtension(f), ".pdf", StringComparison.OrdinalIgnoreCase))
            : null;

    // ---- Área das páginas ----

    private void PageScroller_ScrollChanged(object sender, ScrollChangedEventArgs e)
        => _viewModel.SetViewport(PageScroller.VerticalOffset, PageScroller.ViewportWidth, PageScroller.ViewportHeight);

    private async void PageScroller_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Enquanto digita na caixa de texto, todas as teclas ficam para o TextBox (Home/End/Delete/Esc).
        if (Keyboard.FocusedElement is TextBox) return;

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
            case Key.Delete when _viewModel.HasSelectedAnnotation:
                e.Handled = true;
                await _viewModel.DeleteSelectedAnnotationAsync();
                break;
            case Key.Delete when _viewModel.CanRemoveSelectedPages:
                e.Handled = true;
                await _viewModel.RemoveSelectedPagesAsync();
                break;
            case Key.Escape when _viewModel.HasSelectedAnnotation:
                _viewModel.SelectAnnotation(null);
                e.Handled = true;
                break;
        }
    }

    // ---- Anotações na página ----

    private async void ColorSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AnnotationColorOption option })
            await _viewModel.SetAnnotationColorAsync(option.Color);
    }

    private void FontSizeCombo_DropDownClosed(object? sender, EventArgs e)
    {
        if (_currentInlineTextBox is { IsVisible: true } tb)
            Dispatcher.BeginInvoke(() => tb.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    private async void PageOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Canvas canvas || canvas.DataContext is not PageViewModel page) return;

        if (_viewModel.HasActiveEditor)
        {
            e.Handled = true;
            await _viewModel.CommitActiveEditorAsync();
            PageScroller.Focus();
            return;
        }

        if (_viewModel.SelectedTool == AnnotationTool.Text)
        {
            var pos = e.GetPosition(canvas);
            var scale = _viewModel.Zoom * PageViewModel.DipPerPoint;
            if (scale > 0)
            {
                _viewModel.BeginNewTextAt(page.Index, pos.X / scale, pos.Y / scale);
                e.Handled = true;
            }
        }
        else if (_viewModel.SelectedTool is AnnotationTool.Highlight or AnnotationTool.Comment)
        {
            var pos = e.GetPosition(canvas);
            var scale = _viewModel.Zoom * PageViewModel.DipPerPoint;
            if (scale > 0)
            {
                _viewModel.SelectAnnotation(null);
                _viewModel.SelectHighlight(null);
                _highlightDragPageIndex = page.Index;
                _highlightDragStartPoints = new Point(pos.X / scale, pos.Y / scale);
                canvas.CaptureMouse();
                e.Handled = true;
            }
        }
        else
        {
            _viewModel.SelectAnnotation(null);
            _viewModel.SelectHighlight(null);
            PageScroller.Focus();
        }
    }

    private void PageOverlay_MouseMove(object sender, MouseEventArgs e)
    {
        if (_highlightDragPageIndex < 0
            || sender is not Canvas canvas
            || canvas.DataContext is not PageViewModel page
            || page.Index != _highlightDragPageIndex)
            return;

        var pos = e.GetPosition(canvas);
        var scale = _viewModel.Zoom * PageViewModel.DipPerPoint;
        if (scale <= 0) return;

        _viewModel.PreviewHighlightDrag(
            page.Index,
            _highlightDragStartPoints.X,
            _highlightDragStartPoints.Y,
            pos.X / scale,
            pos.Y / scale);
    }

    private async void PageOverlay_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_highlightDragPageIndex < 0
            || sender is not Canvas canvas
            || canvas.DataContext is not PageViewModel page
            || page.Index != _highlightDragPageIndex)
            return;

        var pageIndex = _highlightDragPageIndex;
        var start = _highlightDragStartPoints;
        _highlightDragPageIndex = -1;
        canvas.ReleaseMouseCapture();

        var pos = e.GetPosition(canvas);
        var scale = _viewModel.Zoom * PageViewModel.DipPerPoint;
        if (scale <= 0)
        {
            _viewModel.ClearHighlightPreview(pageIndex);
            return;
        }

        e.Handled = true;
        await _viewModel.CommitHighlightDragAsync(pageIndex, start.X, start.Y, pos.X / scale, pos.Y / scale);
        PageScroller.Focus();
    }

    private async void HighlightBox_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: HighlightAnnotationViewModel highlight })
            return;

        e.Handled = true;

        if (_viewModel.HasActiveEditor)
            await _viewModel.CommitActiveEditorAsync();

        _viewModel.SelectHighlight(highlight);
        PageScroller.Focus();
    }

    private void AnnotationListItem_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source
            && (FindVisualParent<Button>(source) is not null
                || FindVisualParent<System.Windows.Controls.Primitives.TextBoxBase>(source) is not null))
            return;

        if (sender is FrameworkElement { DataContext: AnnotationListItemViewModel item })
            _viewModel.NavigateToAnnotation(item);
    }

    private async void ReactionChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement button
            || button.DataContext is not AnnotationReactionGroupViewModel group
            || FindVisualParent<ListBoxItem>(button)?.DataContext is not AnnotationListItemViewModel item)
            return;

        e.Handled = true;
        await _viewModel.ToggleHighlightReactionAsync(item, group.Emoji);
    }

    private async void QuickEmoji_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement button
            || button.DataContext is not string emoji
            || FindVisualParent<ListBoxItem>(button)?.DataContext is not AnnotationListItemViewModel item)
            return;

        e.Handled = true;
        await _viewModel.ToggleHighlightReactionAsync(item, emoji);
    }

    private async void CommentDraftBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AnnotationListItemViewModel item })
            return;

        if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            await _viewModel.SaveHighlightCommentAsync(item);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _viewModel.CancelEditHighlightComment(item);
        }
    }

    private async void ReplyDraftBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AnnotationListItemViewModel item })
            return;

        if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            await _viewModel.SaveHighlightReplyAsync(item);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _viewModel.CancelReplyHighlight(item);
        }
    }

    private void AuthorNameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _viewModel.SaveAuthorName();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _viewModel.CancelEditAuthorName();
        }
    }

    private static T? FindVisualParent<T>(DependencyObject child) where T : DependencyObject
    {
        var current = child;
        while (current is not null)
        {
            if (current is T target) return target;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private async void AnnotationBox_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not TextAnnotationViewModel annotation)
            return;

        e.Handled = true;

        if (_viewModel.HasActiveEditor)
            await _viewModel.CommitActiveEditorAsync();

        if (e.ClickCount >= 2)
        {
            _viewModel.BeginEditAnnotation(annotation);
            return;
        }

        _viewModel.SelectAnnotation(annotation);
        PageScroller.Focus();

        _draggingAnnotation = annotation;
        _isResizingAnnotation = false;
        _dragStartPoint = e.GetPosition(PageScroller);
        _dragStartLeft = annotation.Left;
        _dragStartTop = annotation.Top;
        _dragStartWidth = annotation.Width;
        element.CaptureMouse();
    }

    private void AnnotationBox_MouseMove(object sender, MouseEventArgs e)
    {
        if (_draggingAnnotation is null || _isResizingAnnotation || sender is not FrameworkElement element || !element.IsMouseCaptured)
            return;

        var scale = _viewModel.Zoom * PageViewModel.DipPerPoint;
        if (!(scale > 0) || _draggingAnnotation.PageIndex < 0 || _draggingAnnotation.PageIndex >= _viewModel.Pages.Count)
            return;

        var current = e.GetPosition(PageScroller);
        var dx = (current.X - _dragStartPoint.X) / scale;
        var dy = (current.Y - _dragStartPoint.Y) / scale;
        var page = _viewModel.Pages[_draggingAnnotation.PageIndex];
        var left = Math.Clamp(_dragStartLeft + dx, 4, Math.Max(4, page.WidthPoints - _draggingAnnotation.Width - 4));
        var top = Math.Clamp(_dragStartTop + dy, 4, Math.Max(4, page.HeightPoints - Math.Max(16, _draggingAnnotation.Height)));
        _draggingAnnotation.PreviewBounds(left, top, _draggingAnnotation.Width);
    }

    private async void AnnotationBox_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggingAnnotation is null || _isResizingAnnotation || sender is not FrameworkElement element)
            return;

        var target = _draggingAnnotation;
        _draggingAnnotation = null;
        if (element.IsMouseCaptured) element.ReleaseMouseCapture();
        e.Handled = true;

        if (Math.Abs(target.Left - _dragStartLeft) > 0.5 || Math.Abs(target.Top - _dragStartTop) > 0.5)
            await _viewModel.MoveOrResizeAnnotationAsync(target, target.Left, target.Top, target.Width);
    }

    private async void ResizeHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not TextAnnotationViewModel annotation)
            return;

        e.Handled = true;
        if (_viewModel.HasActiveEditor)
            await _viewModel.CommitActiveEditorAsync();

        _viewModel.SelectAnnotation(annotation);
        _draggingAnnotation = annotation;
        _isResizingAnnotation = true;
        _dragStartPoint = e.GetPosition(PageScroller);
        _dragStartLeft = annotation.Left;
        _dragStartTop = annotation.Top;
        _dragStartWidth = annotation.Width;
        element.CaptureMouse();
    }

    private void ResizeHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (_draggingAnnotation is null || !_isResizingAnnotation || sender is not FrameworkElement element || !element.IsMouseCaptured)
            return;

        var scale = _viewModel.Zoom * PageViewModel.DipPerPoint;
        if (!(scale > 0) || _draggingAnnotation.PageIndex < 0 || _draggingAnnotation.PageIndex >= _viewModel.Pages.Count)
            return;

        var current = e.GetPosition(PageScroller);
        var dx = (current.X - _dragStartPoint.X) / scale;
        var page = _viewModel.Pages[_draggingAnnotation.PageIndex];
        var maxWidth = Math.Max(40, page.WidthPoints - _dragStartLeft - 4);
        var width = Math.Clamp(_dragStartWidth + dx, 40, maxWidth);
        _draggingAnnotation.PreviewBounds(_dragStartLeft, _dragStartTop, width);
    }

    private async void ResizeHandle_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggingAnnotation is null || !_isResizingAnnotation || sender is not FrameworkElement element)
            return;

        var target = _draggingAnnotation;
        _draggingAnnotation = null;
        _isResizingAnnotation = false;
        if (element.IsMouseCaptured) element.ReleaseMouseCapture();
        e.Handled = true;

        if (Math.Abs(target.Width - _dragStartWidth) > 0.5)
            await _viewModel.MoveOrResizeAnnotationAsync(target, target.Left, target.Top, target.Width);
    }

    private void InlineTextBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBox tb) return;
        if (e.NewValue is true)
        {
            _currentInlineTextBox = tb;
            Dispatcher.BeginInvoke(() =>
            {
                if (!tb.IsVisible) return;
                tb.Focus();
                tb.CaretIndex = tb.Text.Length;
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
        else if (ReferenceEquals(_currentInlineTextBox, tb))
        {
            _currentInlineTextBox = null;
        }
    }

    private async void InlineTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _viewModel.CancelActiveEditor();
            PageScroller.Focus();
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            await _viewModel.CommitActiveEditorAsync();
            PageScroller.Focus();
        }
    }

    private async void InlineTextBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Trocar tamanho da fonte na barra de anotação tira o foco do TextBox temporariamente: não fecha o editor.
        if (AnnotationToolbar.IsKeyboardFocusWithin || FontSizeCombo.IsDropDownOpen)
            return;

        if (_viewModel.HasActiveEditor)
            await _viewModel.CommitActiveEditorAsync();
    }

    private void PageScroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;

        e.Handled = true; // Ctrl + roda do mouse muda o zoom em vez de rolar
        if (e.Delta > 0) _viewModel.ZoomIn();
        else if (e.Delta < 0) _viewModel.ZoomOut();
    }

    // ---- Seleção de área na página ----

    private void PageGrid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Grid grid || grid.DataContext is not PageViewModel page) return;
        if (!_viewModel.HasDocument || _viewModel.IsBusy || _viewModel.HasPendingImage)
            return;
        if (IsInsideButton(e.OriginalSource as DependencyObject))
            return;

        if (!_viewModel.IsAreaSelectionMode && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            _normalHoverTimer.Stop();
            _viewModel.ClearNormalTextAction();
            BeginAreaSelectionDrag(grid, page, e);
            return;
        }

        if (!_viewModel.IsNormalMode)
            return;

        var scale = _viewModel.Zoom * PageViewModel.DipPerPoint;
        if (!(scale > 0)) return;

        _normalHoverTimer.Stop();
        var pos = e.GetPosition(grid);
        _normalTextDragPageIndex = page.Index;
        _normalTextDragStartPoints = new Point(
            Math.Clamp(pos.X / scale, 0, page.WidthPoints),
            Math.Clamp(pos.Y / scale, 0, page.HeightPoints));
        grid.CaptureMouse();
    }

    private void PageGrid_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not Grid grid || grid.DataContext is not PageViewModel page) return;

        if (_areaSelectionPageIndex >= 0)
        {
            MoveAreaSelectionDrag(grid, page, e);
            return;
        }

        var scale = _viewModel.Zoom * PageViewModel.DipPerPoint;
        if (!(scale > 0)) return;

        var pos = e.GetPosition(grid);
        var xPt = Math.Clamp(pos.X / scale, 0, page.WidthPoints);
        var yPt = Math.Clamp(pos.Y / scale, 0, page.HeightPoints);

        if (_normalTextDragPageIndex == page.Index && grid.IsMouseCaptured)
        {
            if (Math.Abs(xPt - _normalTextDragStartPoints.X) >= 3 || Math.Abs(yPt - _normalTextDragStartPoints.Y) >= 3)
                _viewModel.PreviewNormalTextDrag(page.Index, _normalTextDragStartPoints.X, _normalTextDragStartPoints.Y, xPt, yPt);
            return;
        }

        if (!_viewModel.IsNormalMode || _isPointerOverNormalTextActionBar || _viewModel.HasDraggedNormalTextSelection)
            return;

        _pendingHoverPoint = (page.Index, xPt, yPt);
        _normalHoverTimer.Stop();
        _normalHoverTimer.Start();
    }

    private void PageGrid_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Grid grid || grid.DataContext is not PageViewModel page) return;

        if (_areaSelectionPageIndex >= 0)
        {
            EndAreaSelectionDrag(grid, e);
            return;
        }

        if (_normalTextDragPageIndex != page.Index || !grid.IsMouseCaptured)
            return;

        _normalTextDragPageIndex = -1;
        grid.ReleaseMouseCapture();

        var scale = _viewModel.Zoom * PageViewModel.DipPerPoint;
        if (!(scale > 0))
        {
            _viewModel.ClearNormalTextAction();
            return;
        }

        var pos = e.GetPosition(grid);
        var xPt = Math.Clamp(pos.X / scale, 0, page.WidthPoints);
        var yPt = Math.Clamp(pos.Y / scale, 0, page.HeightPoints);

        if (Math.Abs(xPt - _normalTextDragStartPoints.X) >= 3 || Math.Abs(yPt - _normalTextDragStartPoints.Y) >= 3)
        {
            _viewModel.CommitNormalTextDrag(page.Index, _normalTextDragStartPoints.X, _normalTextDragStartPoints.Y, xPt, yPt);
        }
        else
        {
            _viewModel.ClearNormalTextAction();
            _viewModel.UpdateNormalTextHover(page.Index, xPt, yPt);
        }
    }

    private void PageGrid_MouseLeave(object sender, MouseEventArgs e)
    {
        _normalHoverTimer.Stop();
        _pendingHoverPoint = null;
        if (!_isPointerOverNormalTextActionBar)
            _viewModel.ClearNormalTextAction(onlyIfHover: true);
    }

    private void NormalHoverTimer_Tick(object? sender, EventArgs e)
    {
        _normalHoverTimer.Stop();
        if (_pendingHoverPoint is not { } pt || _isPointerOverNormalTextActionBar || !_viewModel.IsNormalMode)
            return;

        _viewModel.UpdateNormalTextHover(pt.PageIndex, pt.XPt, pt.YPt);
    }

    private void NormalTextActionBar_MouseEnter(object sender, MouseEventArgs e)
    {
        _isPointerOverNormalTextActionBar = true;
        _normalHoverTimer.Stop();
    }

    private void NormalTextActionBar_MouseLeave(object sender, MouseEventArgs e)
    {
        _isPointerOverNormalTextActionBar = false;
    }

    private void AreaSelectionCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Canvas canvas || canvas.DataContext is not PageViewModel page) return;
        if (!_viewModel.IsAreaSelectionMode && Keyboard.Modifiers != ModifierKeys.Alt) return;

        BeginAreaSelectionDrag(canvas, page, e);
    }

    private void AreaSelectionCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not Canvas canvas || canvas.DataContext is not PageViewModel page) return;
        MoveAreaSelectionDrag(canvas, page, e);
    }

    private void AreaSelectionCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Canvas canvas) return;
        EndAreaSelectionDrag(canvas, e);
    }

    private void BeginAreaSelectionDrag(FrameworkElement surface, PageViewModel page, MouseButtonEventArgs e)
    {
        var scale = _viewModel.Zoom * PageViewModel.DipPerPoint;
        if (!(scale > 0)) return;

        var pos = e.GetPosition(surface);
        var xPt = Math.Clamp(pos.X / scale, 0, page.WidthPoints);
        var yPt = Math.Clamp(pos.Y / scale, 0, page.HeightPoints);

        _areaSelectionPageIndex = page.Index;
        _areaDragStartPoints = new Point(xPt, yPt);
        _viewModel.UpdateAreaSelection(page.Index, xPt, yPt, 0, 0, isDragging: true);

        surface.CaptureMouse();
        PageScroller.Focus();
        e.Handled = true;
    }

    private void MoveAreaSelectionDrag(FrameworkElement surface, PageViewModel page, MouseEventArgs e)
    {
        if (!surface.IsMouseCaptured || page.Index != _areaSelectionPageIndex)
            return;

        var scale = _viewModel.Zoom * PageViewModel.DipPerPoint;
        if (!(scale > 0)) return;

        var pos = e.GetPosition(surface);
        var currentX = Math.Clamp(pos.X / scale, 0, page.WidthPoints);
        var currentY = Math.Clamp(pos.Y / scale, 0, page.HeightPoints);

        var left = Math.Min(_areaDragStartPoints.X, currentX);
        var top = Math.Min(_areaDragStartPoints.Y, currentY);
        var width = Math.Abs(currentX - _areaDragStartPoints.X);
        var height = Math.Abs(currentY - _areaDragStartPoints.Y);

        _viewModel.UpdateAreaSelection(page.Index, left, top, width, height, isDragging: true);
    }

    private void EndAreaSelectionDrag(FrameworkElement surface, MouseButtonEventArgs e)
    {
        if (!surface.IsMouseCaptured)
            return;

        surface.ReleaseMouseCapture();
        _areaSelectionPageIndex = -1;
        _viewModel.FinishAreaSelection();
        e.Handled = true;
    }

    private static bool IsInsideButton(DependencyObject? current)
    {
        while (current is not null)
        {
            if (current is Button) return true;
            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private void AreaResizeHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag } element
            || !Enum.TryParse<AreaResizeCorner>(tag, out var corner)
            || _viewModel.AreaSelection is not { } selection)
            return;

        var (anchorX, anchorY) = MainViewModel.GetOppositeCorner(selection, corner);
        _areaSelectionPageIndex = selection.PageIndex;
        _areaDragStartPoints = new Point(anchorX, anchorY);
        element.CaptureMouse();
        PageScroller.Focus();
        e.Handled = true;
    }

    private void AreaResizeHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement element || !element.IsMouseCaptured)
            return;
        if (_areaSelectionPageIndex < 0 || _areaSelectionPageIndex >= _viewModel.Pages.Count)
            return;
        if (VisualTreeHelper.GetParent(element) is not Canvas canvas)
            return;

        var scale = _viewModel.Zoom * PageViewModel.DipPerPoint;
        if (!(scale > 0)) return;

        var page = _viewModel.Pages[_areaSelectionPageIndex];
        var pos = e.GetPosition(canvas);
        var currentX = Math.Clamp(pos.X / scale, 0, page.WidthPoints);
        var currentY = Math.Clamp(pos.Y / scale, 0, page.HeightPoints);

        _viewModel.ResizeAreaSelection(
            _areaSelectionPageIndex,
            _areaDragStartPoints.X,
            _areaDragStartPoints.Y,
            currentX,
            currentY,
            isDragging: true);
    }

    private void AreaResizeHandle_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || !element.IsMouseCaptured)
            return;

        element.ReleaseMouseCapture();
        _areaSelectionPageIndex = -1;
        _viewModel.FinishAreaSelection();
        e.Handled = true;
    }

    // ---- Posicionamento de imagem pendente ----

    private void PendingImage_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || _viewModel.PendingImage is not { } pending)
            return;

        _isDraggingPendingImage = true;
        _pendingImageDragStartPoint = e.GetPosition(PageScroller);
        _pendingImageStartLeft = pending.Left;
        _pendingImageStartTop = pending.Top;
        _viewModel.MovePendingImage(pending.Left, pending.Top, isDragging: true);
        element.CaptureMouse();
        PageScroller.Focus();
        e.Handled = true;
    }

    private void PendingImage_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingPendingImage || sender is not FrameworkElement element || !element.IsMouseCaptured)
            return;

        var scale = _viewModel.Zoom * PageViewModel.DipPerPoint;
        if (!(scale > 0)) return;

        var current = e.GetPosition(PageScroller);
        var dx = (current.X - _pendingImageDragStartPoint.X) / scale;
        var dy = (current.Y - _pendingImageDragStartPoint.Y) / scale;
        _viewModel.MovePendingImage(_pendingImageStartLeft + dx, _pendingImageStartTop + dy, isDragging: true);
    }

    private void PendingImage_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingPendingImage || sender is not FrameworkElement element)
            return;

        _isDraggingPendingImage = false;
        if (element.IsMouseCaptured)
            element.ReleaseMouseCapture();
        _viewModel.FinishPendingImageGesture();
        e.Handled = true;
    }

    private void PendingImageResizeHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag } element
            || !Enum.TryParse<AreaResizeCorner>(tag, out _)
            || _viewModel.PendingImage is null)
            return;

        element.CaptureMouse();
        PageScroller.Focus();
        e.Handled = true;
    }

    private void PendingImageResizeHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag } element
            || !element.IsMouseCaptured
            || !Enum.TryParse<AreaResizeCorner>(tag, out var corner)
            || _viewModel.PendingImage is not { } pending)
            return;
        if (pending.PageIndex < 0 || pending.PageIndex >= _viewModel.Pages.Count)
            return;
        if (VisualTreeHelper.GetParent(element) is not Canvas canvas)
            return;

        var scale = _viewModel.Zoom * PageViewModel.DipPerPoint;
        if (!(scale > 0)) return;

        var page = _viewModel.Pages[pending.PageIndex];
        var pos = e.GetPosition(canvas);
        var currentX = Math.Clamp(pos.X / scale, 0, page.WidthPoints);
        var currentY = Math.Clamp(pos.Y / scale, 0, page.HeightPoints);
        _viewModel.ResizePendingImage(corner, currentX, currentY, isDragging: true);
    }

    private void PendingImageResizeHandle_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || !element.IsMouseCaptured)
            return;

        element.ReleaseMouseCapture();
        _viewModel.FinishPendingImageGesture();
        e.Handled = true;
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
        // Depois de abrir ou trocar de aba, o teclado (PageUp/PageDown, setas, Home/End) passa a rolar as páginas.
        if (e.PropertyName == nameof(MainViewModel.ActiveTab) && _viewModel.HasDocument)
            Dispatcher.BeginInvoke(() => PageScroller.Focus(), System.Windows.Threading.DispatcherPriority.Loaded);

        // Mantém a miniatura da página atual visível na barra lateral enquanto o usuário rola.
        // Usa a página do ViewModel, e não ThumbnailList.SelectedItem: neste momento o binding ainda não
        // atualizou a seleção da lista, e ela ficaria um passo atrasada.
        if (e.PropertyName == nameof(MainViewModel.CurrentPageIndex)
            && _viewModel.CurrentPageIndex >= 0 && _viewModel.CurrentPageIndex < _viewModel.Pages.Count)
            ThumbnailList.ScrollIntoView(_viewModel.Pages[_viewModel.CurrentPageIndex]);
    }

    // ---- Miniaturas ----

    private void ThumbnailList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.AddedItems[^1] is PageViewModel page && !_viewModel.IsBusy)
            _viewModel.GoToPage(page.Index);
    }

    private void ThumbnailItem_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.None
            && sender is ListBoxItem { DataContext: PageViewModel page }
            && !_viewModel.IsBusy)
            _viewModel.GoToPage(page.Index);
    }

    private async void ThumbnailList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None && _viewModel.SelectedPageCount > 0)
        {
            e.Handled = true;
            await _viewModel.RemoveSelectedPagesAsync();
        }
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
}
