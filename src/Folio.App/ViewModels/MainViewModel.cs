using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Folio.App.Infrastructure;
using Folio.App.Services;
using Folio.Core;

namespace Folio.App.ViewModels;

/// <summary>
/// O que a janela precisa para imprimir: uma cópia do documento só para a impressão (o chamador a descarta), a página
/// atual (para "Página atual" no diálogo) e o nome do trabalho na fila da impressora.
/// </summary>
public sealed record PrintJob(PdfRenderer Renderer, int CurrentPageIndex, string DocumentName);

/// <summary>Escolha do usuário ao fechar ou trocar um documento com alterações pendentes.</summary>
public enum UnsavedChangesChoice
{
    Save,
    Discard,
    Cancel,
}

/// <summary>Dados iniciais para abrir o seletor de páginas de outro PDF.</summary>
public sealed record ImportPagesRequest(string? InitialSourcePath, int TargetPageCount, int DefaultInsertIndex);

/// <summary>Páginas escolhidas de outro PDF e a posição onde elas devem entrar no documento atual.</summary>
public sealed record ImportPagesSelection(
    ReadOnlyMemory<byte> SourcePdfBytes,
    IReadOnlyList<int> SourcePageIndexes,
    int InsertAtIndex);

/// <summary>
/// Estado da janela principal: documento aberto, lista de páginas, zoom e página atual.
/// Não conhece controles WPF: a janela informa o tamanho da área visível e a rolagem
/// (<see cref="SetViewport"/>) e executa os pedidos de rolagem (<see cref="ScrollToOffsetRequested"/>).
/// Os cálculos de posição, zoom e rolagem ficam em <see cref="PageLayout"/>; aqui só a coordenação.
/// </summary>
public sealed class MainViewModel : ObservableObject, IPageImageProvider, IDisposable
{
    private EditableDocument? _document;
    private PageImageRenderer? _images;
    private ObservableCollection<PageViewModel> _pages = new();
    private readonly PageLayout _layout = new();
    private string? _filePath;
    private double _zoom = 1.0;
    private double _dpiScale = 1.0;
    private double _scrollOffset;
    private double _viewportWidth;
    private double _viewportHeight;
    private int _currentPageIndex;
    private bool _updatingCurrentFromScroll;
    private bool _skipNextCurrentPageUpdate;
    private bool _pendingInitialFit;
    private bool _showSidebar = true;
    private bool _isBusy;
    private bool _isAnnotationMode;
    private AnnotationTool _selectedTool = AnnotationTool.Text;
    private PdfColor _annotationColor = PdfColor.Black;
    private double _annotationFontSize = 14;
    private bool _syncingStyleFromSelection;
    private TextAnnotationViewModel? _selectedAnnotation;
    private ActiveTextEditorViewModel? _activeEditor;
    private readonly RecentFilesStore _recentFiles;
    private readonly ObservableCollection<RecentFileViewModel> _recentFilesList = new();
    private CancellationTokenSource? _recentThumbnailsCts;
    private int _activeFirst = -1;
    private int _activeLast = -2;

    public MainViewModel(RecentFilesStore? recentFiles = null)
    {
        _recentFiles = recentFiles ?? new RecentFilesStore();

        AvailableColors = new[]
        {
            new AnnotationColorOption("Preto", PdfColor.Black) { IsSelected = true },
            new AnnotationColorOption("Azul", new PdfColor(29, 78, 216)),
            new AnnotationColorOption("Vermelho", new PdfColor(220, 38, 38)),
            new AnnotationColorOption("Verde", new PdfColor(21, 128, 61)),
        };

        OpenCommand = new RelayCommand(() => _ = OpenFromPickerAsync(), () => !_isBusy);
        OpenRecentCommand = new RelayCommand<RecentFileViewModel>(
            item => { if (item is not null) _ = OpenAsync(item.FilePath); },
            item => item is not null && !_isBusy);
        RemoveRecentCommand = new RelayCommand<RecentFileViewModel>(
            item => { if (item is not null) RemoveRecentFile(item); },
            item => item is not null && !_isBusy);
        ClearRecentFilesCommand = new RelayCommand(ClearRecentFiles, () => HasRecentFiles && !_isBusy);
        SaveCommand = new RelayCommand(() => _ = SaveAsync(), () => HasDocument && !_isBusy);
        SaveAsCommand = new RelayCommand(() => _ = SaveAsAsync(), () => HasDocument && !_isBusy);
        PrintCommand = new RelayCommand(() => _ = PrintAsync(), () => HasDocument && !_isBusy);
        UndoCommand = new RelayCommand(() => _ = UndoAsync(), () => CanUndo && !_isBusy);
        RedoCommand = new RelayCommand(() => _ = RedoAsync(), () => CanRedo && !_isBusy);
        ToggleAnnotationModeCommand = new RelayCommand(() => IsAnnotationMode = !IsAnnotationMode, () => HasDocument);
        SelectToolCommand = new RelayCommand(() => SelectedTool = AnnotationTool.Select, () => IsAnnotationBarShown);
        TextToolCommand = new RelayCommand(() => SelectedTool = AnnotationTool.Text, () => IsAnnotationBarShown);
        EditSelectedAnnotationCommand = new RelayCommand(
            () => { if (_selectedAnnotation is not null) BeginEditAnnotation(_selectedAnnotation); },
            () => HasSelectedAnnotation && !_isBusy);
        DeleteSelectedAnnotationCommand = new RelayCommand(
            () => _ = DeleteSelectedAnnotationAsync(),
            () => HasSelectedAnnotation && !_isBusy);
        InsertBlankPageCommand = new RelayCommand(
            () => _ = InsertBlankPageAsync(before: false),
            () => HasDocument && !_isBusy);
        InsertBlankPageBeforeCommand = new RelayCommand(
            () => _ = InsertBlankPageAsync(before: true),
            () => HasDocument && !_isBusy);
        InsertPagesFromFileCommand = new RelayCommand(
            () => _ = InsertPagesFromFileAsync(before: false),
            () => HasDocument && !_isBusy);
        InsertPagesFromFileBeforeCommand = new RelayCommand(
            () => _ = InsertPagesFromFileAsync(before: true),
            () => HasDocument && !_isBusy);
        RemoveSelectedPagesCommand = new RelayCommand(
            () => _ = RemoveSelectedPagesAsync(),
            () => CanRemoveSelectedPages);
        ZoomInCommand = new RelayCommand(ZoomIn, () => HasDocument);
        ZoomOutCommand = new RelayCommand(ZoomOut, () => HasDocument);
        ActualSizeCommand = new RelayCommand(() => SetZoom(1.0), () => HasDocument);
        FitWidthCommand = new RelayCommand(FitWidth, () => HasDocument);

        ReloadRecentFiles();
    }

    // ---- Comandos e ganchos da janela ----

    public ICommand OpenCommand { get; }
    public ICommand OpenRecentCommand { get; }
    public ICommand RemoveRecentCommand { get; }
    public ICommand ClearRecentFilesCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand SaveAsCommand { get; }
    public ICommand PrintCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand RedoCommand { get; }
    public ICommand ToggleAnnotationModeCommand { get; }
    public ICommand SelectToolCommand { get; }
    public ICommand TextToolCommand { get; }
    public ICommand EditSelectedAnnotationCommand { get; }
    public ICommand DeleteSelectedAnnotationCommand { get; }
    public ICommand InsertBlankPageCommand { get; }
    public ICommand InsertBlankPageBeforeCommand { get; }
    public ICommand InsertPagesFromFileCommand { get; }
    public ICommand InsertPagesFromFileBeforeCommand { get; }
    public ICommand RemoveSelectedPagesCommand { get; }
    public ICommand ZoomInCommand { get; }
    public ICommand ZoomOutCommand { get; }
    public ICommand ActualSizeCommand { get; }
    public ICommand FitWidthCommand { get; }

    /// <summary>Mostra o diálogo de abrir arquivo e devolve o caminho escolhido (ou null se cancelou).</summary>
    public Func<string?>? FilePicker { get; set; }

    /// <summary>Mostra o diálogo de importação de páginas (escolhe arquivo, páginas e posição) ou null se cancelou.</summary>
    public Func<ImportPagesRequest, ImportPagesSelection?>? ImportPagesPicker { get; set; }

    /// <summary>Mostra o diálogo "Salvar como…" sugerindo o caminho atual e devolve o caminho escolhido (ou null se cancelou).</summary>
    public Func<string?, string?>? SaveFilePicker { get; set; }

    /// <summary>Pergunta ao usuário o que fazer com alterações pendentes (recebe o nome exibido do documento).</summary>
    public Func<string, UnsavedChangesChoice>? UnsavedChangesPrompt { get; set; }

    /// <summary>
    /// Mostra o diálogo de impressão e imprime o trabalho recebido. A janela é dona do <see cref="PrintJob.Renderer"/>
    /// e deve descartá-lo ao terminar. O <see cref="Task"/> termina quando a impressão acaba ou é cancelada.
    /// </summary>
    public Func<PrintJob, Task>? PrintHandler { get; set; }

    /// <summary>Pede à janela para mostrar uma mensagem de erro.</summary>
    public event Action<string>? ErrorOccurred;

    /// <summary>
    /// Pede à janela para rolar a área das páginas até estes deslocamentos (vertical, horizontal).
    /// O horizontal é null quando deve ficar como está.
    /// </summary>
    public event Action<double, double?>? ScrollToOffsetRequested;

    // ---- Estado exposto à interface ----

    /// <summary>Documento atualmente aberto em memória, ou <c>null</c> quando não há documento.</summary>
    public EditableDocument? Document => _document;

    public ObservableCollection<PageViewModel> Pages
    {
        get => _pages;
        private set => Set(ref _pages, value);
    }

    public ObservableCollection<RecentFileViewModel> RecentFiles => _recentFilesList;

    public bool HasRecentFiles => _recentFilesList.Count > 0;

    public string? FilePath
    {
        get => _filePath;
        private set
        {
            if (!Set(ref _filePath, value)) return;
            Raise(nameof(Title));
        }
    }

    public bool HasDocument => _document is not null;

    public bool HasUnsavedChanges => (_document?.HasUnsavedChanges ?? false) || (_activeEditor?.HasPendingChanges ?? false);

    public bool CanUndo => _document?.CanUndo ?? false;

    public bool CanRedo => _document?.CanRedo ?? false;

    public bool IsBusy => _isBusy;

    public string Title
    {
        get
        {
            if (_document is null) return "Folio";
            return HasUnsavedChanges ? $"• {DocumentDisplayName} — Folio" : $"{DocumentDisplayName} — Folio";
        }
    }

    // ---- Estado da barra de anotação ----

    public IReadOnlyList<AnnotationColorOption> AvailableColors { get; }

    public IReadOnlyList<double> AvailableFontSizes { get; } = new double[] { 10, 12, 14, 16, 18, 24, 32 };

    public bool IsAnnotationMode
    {
        get => _isAnnotationMode;
        set
        {
            if (!Set(ref _isAnnotationMode, value)) return;
            Raise(nameof(IsAnnotationBarShown));
            Raise(nameof(PageOverlayCursor));
            Raise(nameof(AnnotationHint));
            if (value)
            {
                SelectedTool = AnnotationTool.Text;
                ReloadAllAnnotations();
            }
            else
            {
                _ = CommitActiveEditorAsync();
                SelectAnnotation(null);
            }

            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool IsAnnotationBarShown => _isAnnotationMode && HasDocument;

    public AnnotationTool SelectedTool
    {
        get => _selectedTool;
        set
        {
            if (!Set(ref _selectedTool, value)) return;
            Raise(nameof(IsSelectTool));
            Raise(nameof(IsTextTool));
            Raise(nameof(PageOverlayCursor));
            Raise(nameof(AnnotationHint));
        }
    }

    public bool IsSelectTool
    {
        get => _selectedTool == AnnotationTool.Select;
        set { if (value) SelectedTool = AnnotationTool.Select; }
    }

    public bool IsTextTool
    {
        get => _selectedTool == AnnotationTool.Text;
        set { if (value) SelectedTool = AnnotationTool.Text; }
    }

    public Cursor PageOverlayCursor => _isAnnotationMode && _selectedTool == AnnotationTool.Text
        ? Cursors.IBeam
        : Cursors.Arrow;

    public PdfColor AnnotationColor
    {
        get => _annotationColor;
        private set
        {
            if (!Set(ref _annotationColor, value)) return;
            foreach (var option in AvailableColors)
                option.IsSelected = option.Color == value;
        }
    }

    public double AnnotationFontSize
    {
        get => _annotationFontSize;
        set
        {
            if (!(value > 0) || Math.Abs(value - _annotationFontSize) < 0.001) return;
            _annotationFontSize = value;
            Raise();

            if (_syncingStyleFromSelection) return;
            if (_activeEditor is not null)
                _activeEditor.FontSize = value;
            else if (_selectedAnnotation is not null)
                _ = ApplyStyleToSelectedAnnotationAsync();
        }
    }

    public TextAnnotationViewModel? SelectedAnnotation => _selectedAnnotation;

    public bool HasSelectedAnnotation => _selectedAnnotation is not null;

    public ActiveTextEditorViewModel? ActiveEditor => _activeEditor;

    public bool HasActiveEditor => _activeEditor is not null;

    public string AnnotationHint
    {
        get
        {
            if (_activeEditor is not null)
                return "Ctrl+Enter confirma · Esc cancela · Clique fora para aplicar";
            if (_selectedAnnotation is not null)
                return "Arraste para mover · Borda direita redimensiona · Duplo clique edita · Delete remove";
            return _selectedTool == AnnotationTool.Text
                ? "Clique na página para escrever · Clique num texto para selecionar"
                : "Clique num texto para selecionar ou mover";
        }
    }

    private string DocumentDisplayName => _filePath is null ? "Sem título" : Path.GetFileName(_filePath);

    public double Zoom => _zoom;

    public string ZoomText => $"{Math.Round(_zoom * 100)}%";

    public bool ShowSidebar
    {
        get => _showSidebar;
        set
        {
            if (Set(ref _showSidebar, value))
                Raise(nameof(IsSidebarShown));
        }
    }

    public bool IsSidebarShown => _showSidebar && HasDocument;

    /// <summary>Índice (a partir de zero) da página em foco. Escrever aqui rola até a página.</summary>
    public int CurrentPageIndex
    {
        get => _currentPageIndex;
        set
        {
            if (value < 0 || value >= _pages.Count)
            {
                Raise(); // desfaz uma seleção inválida vinda da interface (ex.: lista recriada)
                return;
            }

            if (value == _currentPageIndex) return;

            _currentPageIndex = value;
            Raise();
            Raise(nameof(PageIndicator));

            if (!_updatingCurrentFromScroll)
            {
                _skipNextCurrentPageUpdate = true;
                ScrollToOffsetRequested?.Invoke(_layout.ScrollOffsetForPage(value), CenteredHorizontalOffset());
            }
        }
    }

    /// <summary>Rola até o topo da página (a partir de zero), mesmo que ela já seja a atual.</summary>
    public void GoToPage(int index)
    {
        if (_pages.Count == 0) return;

        index = Math.Clamp(index, 0, _pages.Count - 1);
        if (index != _currentPageIndex)
        {
            CurrentPageIndex = index; // o setter pede a rolagem
            return;
        }

        _skipNextCurrentPageUpdate = true;
        ScrollToOffsetRequested?.Invoke(_layout.ScrollOffsetForPage(index), CenteredHorizontalOffset());
    }

    public void GoToFirstPage() => GoToPage(0);

    public void GoToLastPage() => GoToPage(_pages.Count - 1);

    public string PageIndicator => HasDocument ? $"Página {_currentPageIndex + 1} de {_pages.Count}" : "";

    /// <summary>Quantidade de páginas selecionadas na barra de miniaturas.</summary>
    public int SelectedPageCount
    {
        get
        {
            var count = 0;
            for (var i = 0; i < _pages.Count; i++)
            {
                if (_pages[i].IsSelected) count++;
            }

            return count;
        }
    }

    /// <summary>Verdadeiro quando há pelo menos uma página selecionada e ainda restará ao menos uma no documento.</summary>
    public bool CanRemoveSelectedPages
    {
        get
        {
            if (!HasDocument || _isBusy) return false;
            var selected = SelectedPageCount;
            return selected > 0 && selected < _pages.Count;
        }
    }

    /// <summary>
    /// Remove as páginas selecionadas nas miniaturas, mantendo pelo menos uma página no documento,
    /// e passa a seleção e a página atual para a vizinha.
    /// </summary>
    public async Task<bool> RemoveSelectedPagesAsync()
    {
        if (_document is null || _isBusy) return false;

        var toRemove = new List<int>();
        for (var i = 0; i < _pages.Count; i++)
        {
            if (_pages[i].IsSelected)
                toRemove.Add(i);
        }

        if (toRemove.Count == 0) return false;

        if (toRemove.Count >= _pages.Count)
        {
            ErrorOccurred?.Invoke("Não é possível remover todas as páginas do documento.");
            return false;
        }

        if (_selectedAnnotation is not null && toRemove.Contains(_selectedAnnotation.PageIndex))
            SelectAnnotation(null);
        if (_activeEditor is not null && toRemove.Contains(_activeEditor.PageIndex))
            CloseActiveEditorUi();

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            await _document.RemovePagesAsync(toRemove);

            if (_pages.Count > 0)
            {
                var neighborIndex = Math.Clamp(toRemove[0], 0, _pages.Count - 1);
                _pages[neighborIndex].IsSelected = true;
                GoToPage(neighborIndex);
            }

            return true;
        }
        catch (Exception ex)
        {
            var reason = ex is PdfEditException ? ex.Message : $"Erro inesperado: {ex.Message}";
            ErrorOccurred?.Invoke($"Não foi possível remover as páginas.\n\n{reason}");
            return false;
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>
    /// Insere uma página em branco com o tamanho da vizinha, depois da página selecionada
    /// (ou da página atual se não houver seleção), seleciona a página nova e rola até ela.
    /// Quando <paramref name="before"/> é verdadeiro, insere antes da página escolhida.
    /// </summary>
    public async Task<bool> InsertBlankPageAsync(bool before = false)
    {
        if (_document is null || _isBusy || _pages.Count == 0) return false;

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            if (!await CommitActiveEditorCoreAsync())
                return false;

            var anchorIndex = FindAnchorPageIndex(preferLast: !before);
            var atIndex = before ? anchorIndex : anchorIndex + 1;

            await _document.InsertBlankPageAsync(atIndex);

            if (atIndex >= 0 && atIndex < _pages.Count)
            {
                foreach (var page in _pages)
                    page.IsSelected = false;
                _pages[atIndex].IsSelected = true;
                GoToPage(atIndex);
            }

            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var reason = ex is PdfEditException ? ex.Message : $"Erro inesperado: {ex.Message}";
            ErrorOccurred?.Invoke($"Não foi possível inserir a página em branco.\n\n{reason}");
            return false;
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>
    /// Pede ao usuário outro PDF, quais páginas importar e onde inseri-las, usando como sugestão
    /// depois (ou antes) da página selecionada/atual.
    /// </summary>
    public Task<bool> InsertPagesFromFileAsync(bool before = false)
    {
        if (_document is null || _isBusy || _pages.Count == 0) return Task.FromResult(false);

        var anchorIndex = FindAnchorPageIndex(preferLast: !before);
        var defaultIndex = before ? anchorIndex : anchorIndex + 1;
        return InsertPagesFromFileCoreAsync(initialSourcePath: null, defaultIndex);
    }

    /// <summary>
    /// Abre o seletor de páginas para <paramref name="sourcePath"/> já sugerindo a posição <paramref name="atIndex"/>
    /// (por exemplo, ao soltar um PDF na barra de miniaturas).
    /// </summary>
    public Task<bool> InsertPagesFromFileAtAsync(string sourcePath, int atIndex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        if (_document is null || _isBusy || _pages.Count == 0) return Task.FromResult(false);

        return InsertPagesFromFileCoreAsync(sourcePath, Math.Clamp(atIndex, 0, _pages.Count));
    }

    private async Task<bool> InsertPagesFromFileCoreAsync(string? initialSourcePath, int defaultInsertIndex)
    {
        if (_document is null || _isBusy || _pages.Count == 0) return false;

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            if (!await CommitActiveEditorCoreAsync())
                return false;

            var selection = ImportPagesPicker?.Invoke(
                new ImportPagesRequest(initialSourcePath, _pages.Count, defaultInsertIndex));
            if (selection is null || selection.SourcePageIndexes.Count == 0)
                return false;

            var atIndex = Math.Clamp(selection.InsertAtIndex, 0, _pages.Count);
            await _document.InsertPagesFromAsync(selection.SourcePdfBytes, selection.SourcePageIndexes, atIndex);

            var insertedCount = selection.SourcePageIndexes.Count;
            if (atIndex >= 0 && atIndex < _pages.Count)
            {
                foreach (var page in _pages)
                    page.IsSelected = false;
                var end = Math.Min(_pages.Count, atIndex + insertedCount);
                for (var i = atIndex; i < end; i++)
                    _pages[i].IsSelected = true;
                GoToPage(atIndex);
            }

            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var reason = ex is PdfOpenException or PdfEditException
                ? ex.Message
                : $"Erro inesperado: {ex.Message}";
            ErrorOccurred?.Invoke($"Não foi possível inserir as páginas.\n\n{reason}");
            return false;
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private int FindAnchorPageIndex(bool preferLast)
    {
        if (preferLast)
        {
            for (var i = _pages.Count - 1; i >= 0; i--)
            {
                if (_pages[i].IsSelected) return i;
            }
        }
        else
        {
            for (var i = 0; i < _pages.Count; i++)
            {
                if (_pages[i].IsSelected) return i;
            }
        }

        return Math.Clamp(_currentPageIndex, 0, _pages.Count - 1);
    }

    // ---- IPageImageProvider ----

    public double DpiScale
    {
        get => _dpiScale;
        set
        {
            if (!Set(ref _dpiScale, value)) return;
            foreach (var page in _pages)
                page.RefreshImages();
        }
    }

    Task<BitmapSource> IPageImageProvider.RenderAsync(int pageIndex, double scale, CancellationToken cancellationToken)
        => _images is { } images
            ? images.RenderAsync(pageIndex, scale, cancellationToken)
            : Task.FromException<BitmapSource>(new ObjectDisposedException(nameof(PageImageRenderer)));

    // ---- Abrir e salvar ----

    private async Task OpenFromPickerAsync()
    {
        if (_isBusy) return;
        var path = FilePicker?.Invoke();
        if (path is not null)
            await OpenAsync(path);
    }

    /// <summary>
    /// Abre o PDF. Se o documento atual tiver alterações não salvas, pergunta antes o que fazer.
    /// Em caso de erro ou cancelamento, mantém o documento atual intacto e avisa via <see cref="ErrorOccurred"/>.
    /// </summary>
    public async Task OpenAsync(string path)
    {
        if (_isBusy) return;
        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();

        try
        {
            if (!await EnsureUnsavedChangesHandledCoreAsync())
                return;

            EditableDocument document;
            try
            {
                document = await Task.Run(() => EditableDocument.Open(path));
            }
            catch (Exception ex)
            {
                if (!File.Exists(path))
                    RemoveRecentByPath(path);

                // PdfOpenException já traz uma mensagem em português; qualquer outra coisa é inesperada.
                var reason = ex is PdfOpenException ? ex.Message : $"Erro inesperado: {ex.Message}";
                ErrorOccurred?.Invoke($"Não foi possível abrir \"{Path.GetFileName(path)}\".\n\n{reason}");
                return;
            }

            AttachDocument(document);
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>
    /// Grava o documento atual no próprio caminho (ou abre "Salvar como…" se ainda não tiver caminho).
    /// Devolve <c>true</c> se salvou; <c>false</c> se cancelou ou falhou (avisando via <see cref="ErrorOccurred"/>).
    /// </summary>
    public async Task<bool> SaveAsync()
    {
        if (_isBusy || _document is null) return false;
        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            return await SaveCoreAsync();
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>
    /// Abre "Salvar como…", grava no novo caminho sem alterar o original e passa a apontar para ele.
    /// Devolve <c>true</c> se salvou; <c>false</c> se cancelou ou falhou.
    /// </summary>
    public async Task<bool> SaveAsAsync()
    {
        if (_isBusy || _document is null) return false;
        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            return await SaveAsCoreAsync();
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>
    /// Chamado antes de fechar a janela: se houver alterações pendentes, pergunta Salvar / Não salvar / Cancelar.
    /// Devolve <c>true</c> quando é seguro fechar a janela.
    /// </summary>
    public async Task<bool> ConfirmCloseAsync()
    {
        if (_isBusy) return false;
        if (!HasUnsavedChanges) return true;

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            return await EnsureUnsavedChangesHandledCoreAsync();
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>
    /// Imprime o documento como está na tela, inclusive o texto que ainda está sendo digitado numa caixa (ele é gravado
    /// antes). Durante a impressão o documento fica ocupado, para que as páginas não mudem no meio do caminho.
    /// </summary>
    public async Task PrintAsync()
    {
        if (_isBusy || _document is null || PrintHandler is null) return;
        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            if (!await CommitActiveEditorCoreAsync())
                return;

            var name = string.IsNullOrWhiteSpace(_document.FilePath) ? "Documento" : Path.GetFileName(_document.FilePath);
            await PrintHandler(new PrintJob(_document.OpenRenderer(), _currentPageIndex, name));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ErrorOccurred?.Invoke($"Não foi possível imprimir: {ex.Message}");
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Desfaz a última edição de página ou anotação no documento atual.</summary>
    public Task<bool> UndoAsync()
        => RunHistoryStepAsync(doc => doc.CanUndo ? doc.UndoAsync() : Task.FromResult<DocumentChange?>(null), "desfazer");

    /// <summary>Refaz a última edição desfeita no documento atual.</summary>
    public Task<bool> RedoAsync()
        => RunHistoryStepAsync(doc => doc.CanRedo ? doc.RedoAsync() : Task.FromResult<DocumentChange?>(null), "refazer");

    private async Task<bool> RunHistoryStepAsync(Func<EditableDocument, Task<DocumentChange?>> step, string verb)
    {
        if (_document is null || _isBusy) return false;
        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            if (!await CommitActiveEditorCoreAsync())
                return false;

            var change = await step(_document);
            return change is not null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var reason = ex is PdfOpenException or PdfEditException ? ex.Message : $"Erro inesperado: {ex.Message}";
            ErrorOccurred?.Invoke($"Não foi possível {verb} a alteração.\n\n{reason}");
            return false;
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task<bool> SaveCoreAsync()
    {
        if (_document is null) return false;
        if (!await CommitActiveEditorCoreAsync())
            return false;

        if (string.IsNullOrWhiteSpace(_document.FilePath))
            return await SaveAsCoreAsync();

        return await TryWriteAsync(_document.FilePath, () => _document.SaveAsync());
    }

    private async Task<bool> SaveAsCoreAsync()
    {
        if (_document is null) return false;
        if (!await CommitActiveEditorCoreAsync())
            return false;

        var path = SaveFilePicker?.Invoke(_document.FilePath);
        if (string.IsNullOrWhiteSpace(path))
            return false;

        return await TryWriteAsync(path, () => _document.SaveAsAsync(path));
    }

    private async Task<bool> TryWriteAsync(string targetPath, Func<Task> write)
    {
        try
        {
            await write();
            return true;
        }
        catch (Exception ex)
        {
            // PdfSaveException já traz uma mensagem em português; qualquer outra coisa é inesperada.
            var reason = ex is PdfSaveException ? ex.Message : $"Erro inesperado: {ex.Message}";
            ErrorOccurred?.Invoke($"Não foi possível salvar \"{Path.GetFileName(targetPath)}\".\n\n{reason}");
            return false;
        }
    }

    private async Task<bool> EnsureUnsavedChangesHandledCoreAsync()
    {
        if (!HasUnsavedChanges) return true;

        var choice = UnsavedChangesPrompt?.Invoke(DocumentDisplayName) ?? UnsavedChangesChoice.Cancel;
        switch (choice)
        {
            case UnsavedChangesChoice.Save:
                return await SaveCoreAsync();
            case UnsavedChangesChoice.Discard:
                CancelActiveEditor();
                return true;
            default:
                return false;
        }
    }

    // ---- Anotações de texto ----

    /// <summary>Abre um editor de texto inline na posição visual (em pontos da página) onde o usuário clicou.</summary>
    public void BeginNewTextAt(int pageIndex, double visualX, double visualY)
    {
        if (_document is null || pageIndex < 0 || pageIndex >= _pages.Count) return;

        SelectAnnotation(null);
        CloseActiveEditorUi();

        var page = _pages[pageIndex];
        const double margin = 4;
        var minWidth = Math.Min(60.0, Math.Max(20.0, page.WidthPoints - 2 * margin));
        var left = Math.Clamp(visualX, margin, Math.Max(margin, page.WidthPoints - minWidth - margin));
        var width = Math.Min(220.0, Math.Max(minWidth, page.WidthPoints - left - margin));
        var top = Math.Clamp(visualY, margin, Math.Max(margin, page.HeightPoints - Math.Max(24.0, _annotationFontSize * 1.5)));

        var editor = new ActiveTextEditorViewModel(
            pageIndex,
            existingAnnotationId: null,
            left,
            top,
            width,
            initialText: "",
            _annotationFontSize,
            _annotationColor,
            _zoom);
        AttachActiveEditor(page, editor);
    }

    /// <summary>Abre o editor inline sobre uma anotação de texto existente para editar o conteúdo.</summary>
    public void BeginEditAnnotation(TextAnnotationViewModel annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        if (_document is null || annotation.PageIndex < 0 || annotation.PageIndex >= _pages.Count) return;

        CloseActiveEditorUi();
        SelectAnnotation(annotation);
        annotation.IsBeingEdited = true;

        var page = _pages[annotation.PageIndex];
        var editor = new ActiveTextEditorViewModel(
            annotation.PageIndex,
            annotation.Id,
            annotation.Left,
            annotation.Top,
            annotation.Width,
            annotation.Text,
            annotation.FontSize,
            annotation.Color,
            _zoom);
        AttachActiveEditor(page, editor);
    }

    /// <summary>Grava no PDF o texto que está no editor inline ativo (ou remove a anotação se o texto ficou vazio).</summary>
    public async Task<bool> CommitActiveEditorAsync()
    {
        if (_activeEditor is null || _document is null) return true;
        if (_isBusy) return false;

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            return await CommitActiveEditorCoreAsync();
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Fecha o editor inline ativo sem aplicar alterações ao PDF.</summary>
    public void CancelActiveEditor()
    {
        if (_activeEditor is null) return;
        CloseActiveEditorUi();
        Raise(nameof(HasUnsavedChanges));
        Raise(nameof(Title));
        Raise(nameof(AnnotationHint));
    }

    /// <summary>Seleciona uma anotação de texto (ou limpa a seleção quando <c>null</c>) e sincroniza cor/tamanho na barra.</summary>
    public void SelectAnnotation(TextAnnotationViewModel? annotation)
    {
        if (ReferenceEquals(_selectedAnnotation, annotation)) return;

        if (_selectedAnnotation is not null)
        {
            _selectedAnnotation.IsSelected = false;
            _selectedAnnotation.IsBeingEdited = false;
        }

        _selectedAnnotation = annotation;
        if (_selectedAnnotation is not null)
        {
            _selectedAnnotation.IsSelected = true;
            SyncStyleFrom(_selectedAnnotation.Color, _selectedAnnotation.FontSize);
        }

        Raise(nameof(SelectedAnnotation));
        Raise(nameof(HasSelectedAnnotation));
        Raise(nameof(AnnotationHint));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Altera a cor ativa; se houver editor aberto ou anotação selecionada, aplica imediatamente.</summary>
    public async Task SetAnnotationColorAsync(PdfColor color)
    {
        AnnotationColor = color;
        if (_activeEditor is not null)
        {
            _activeEditor.Color = color;
            return;
        }

        if (_selectedAnnotation is not null)
            await ApplyStyleToSelectedAnnotationAsync();
    }

    /// <summary>Grava no PDF a nova posição ou largura após arrastar ou redimensionar uma caixa de texto.</summary>
    public async Task<bool> MoveOrResizeAnnotationAsync(
        TextAnnotationViewModel annotation, double newLeft, double newTop, double newWidth)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        if (_document is null || _isBusy || annotation.PageIndex < 0 || annotation.PageIndex >= _pages.Count)
            return false;

        var page = _pages[annotation.PageIndex];
        const double margin = 4;
        var minWidth = Math.Min(40.0, Math.Max(20.0, page.WidthPoints - 2 * margin));
        var width = Math.Clamp(newWidth, minWidth, Math.Max(minWidth, page.WidthPoints - 2 * margin));
        var left = Math.Clamp(newLeft, margin, Math.Max(margin, page.WidthPoints - width - margin));
        var top = Math.Clamp(newTop, margin, Math.Max(margin, page.HeightPoints - Math.Max(16.0, annotation.Height)));

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var (_, updated) = await _document.UpdateFreeTextAsync(
                annotation.PageIndex, annotation.Id, left, top, width, annotation.Text, annotation.FontSize, annotation.Color);
            RefreshPageAnnotations(annotation.PageIndex, selectId: updated.Id);
            return true;
        }
        catch (Exception ex)
        {
            ReportAnnotationError(ex);
            RefreshPageAnnotations(annotation.PageIndex, selectId: annotation.Id);
            return false;
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Remove do PDF a anotação de texto atualmente selecionada.</summary>
    public async Task<bool> DeleteSelectedAnnotationAsync()
    {
        if (_document is null || _selectedAnnotation is null || _isBusy) return false;

        var target = _selectedAnnotation;
        var pageIndex = target.PageIndex;
        CloseActiveEditorUi();
        SelectAnnotation(null);

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            await _document.RemoveAnnotationAsync(pageIndex, target.Id);
            RefreshPageAnnotations(pageIndex, selectId: null);
            return true;
        }
        catch (Exception ex)
        {
            ReportAnnotationError(ex);
            RefreshPageAnnotations(pageIndex, selectId: target.Id);
            return false;
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task<bool> CommitActiveEditorCoreAsync()
    {
        if (_activeEditor is null || _document is null) return true;

        var editor = _activeEditor;
        var existingTarget = _selectedAnnotation;
        CloseActiveEditorUi();

        if (string.IsNullOrWhiteSpace(editor.Text))
        {
            if (editor.ExistingAnnotationId is null)
            {
                Raise(nameof(HasUnsavedChanges));
                Raise(nameof(Title));
                return true;
            }

            try
            {
                SelectAnnotation(null);
                await _document.RemoveAnnotationAsync(editor.PageIndex, editor.ExistingAnnotationId);
                RefreshPageAnnotations(editor.PageIndex, selectId: null);
                return true;
            }
            catch (Exception ex)
            {
                ReportAnnotationError(ex);
                RefreshPageAnnotations(editor.PageIndex, selectId: editor.ExistingAnnotationId);
                return false;
            }
        }

        try
        {
            if (editor.ExistingAnnotationId is null)
            {
                await _document.AddFreeTextAsync(
                    editor.PageIndex, editor.Left, editor.Top, editor.Width, editor.Text, editor.FontSize, editor.Color);
                RefreshPageAnnotations(editor.PageIndex, selectId: null);
            }
            else
            {
                var unchanged = existingTarget is not null
                    && string.Equals(editor.Text, existingTarget.Text, StringComparison.Ordinal)
                    && Math.Abs(editor.FontSize - existingTarget.FontSize) < 0.001
                    && editor.Color == existingTarget.Color;
                if (unchanged)
                {
                    Raise(nameof(HasUnsavedChanges));
                    Raise(nameof(Title));
                    return true;
                }

                var (_, updated) = await _document.UpdateFreeTextAsync(
                    editor.PageIndex, editor.ExistingAnnotationId,
                    editor.Left, editor.Top, editor.Width, editor.Text, editor.FontSize, editor.Color);
                RefreshPageAnnotations(editor.PageIndex, selectId: updated.Id);
            }

            return true;
        }
        catch (Exception ex)
        {
            ReportAnnotationError(ex);
            Raise(nameof(HasUnsavedChanges));
            Raise(nameof(Title));
            return false;
        }
    }

    private async Task ApplyStyleToSelectedAnnotationAsync()
    {
        if (_document is null || _selectedAnnotation is null || _isBusy) return;

        var target = _selectedAnnotation;
        if (target.Color == _annotationColor && Math.Abs(target.FontSize - _annotationFontSize) < 0.001)
            return;

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var (_, updated) = await _document.UpdateFreeTextAsync(
                target.PageIndex, target.Id, target.Left, target.Top, target.Width,
                target.Text, _annotationFontSize, _annotationColor);
            RefreshPageAnnotations(target.PageIndex, selectId: updated.Id);
        }
        catch (Exception ex)
        {
            ReportAnnotationError(ex);
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private void AttachActiveEditor(PageViewModel page, ActiveTextEditorViewModel editor)
    {
        editor.TextChanged = () =>
        {
            Raise(nameof(HasUnsavedChanges));
            Raise(nameof(Title));
        };
        _activeEditor = editor;
        page.ActiveEditor = editor;
        Raise(nameof(ActiveEditor));
        Raise(nameof(HasActiveEditor));
        Raise(nameof(AnnotationHint));
    }

    private void CloseActiveEditorUi()
    {
        if (_activeEditor is null) return;

        var editor = _activeEditor;
        editor.TextChanged = null;
        _activeEditor = null;

        if (editor.PageIndex >= 0 && editor.PageIndex < _pages.Count)
            _pages[editor.PageIndex].ActiveEditor = null;
        if (_selectedAnnotation is not null)
            _selectedAnnotation.IsBeingEdited = false;

        Raise(nameof(ActiveEditor));
        Raise(nameof(HasActiveEditor));
        Raise(nameof(AnnotationHint));
    }

    private void SyncStyleFrom(PdfColor color, double fontSize)
    {
        _syncingStyleFromSelection = true;
        try
        {
            AnnotationColor = color;
            AnnotationFontSize = fontSize;
        }
        finally
        {
            _syncingStyleFromSelection = false;
        }
    }

    private void ReloadAllAnnotations()
    {
        if (_document is null) return;

        try
        {
            var byPage = _document.GetAllFreeTextAnnotations();
            for (var i = 0; i < _pages.Count; i++)
            {
                _pages[i].SetAnnotations(
                    byPage.TryGetValue(i, out var items) ? items : Array.Empty<FreeTextAnnotation>());
            }
        }
        catch (Exception ex)
        {
            ReportAnnotationError(ex);
        }
    }

    private void RefreshPageAnnotations(int pageIndex, string? selectId)
    {
        if (_document is null || pageIndex < 0 || pageIndex >= _pages.Count) return;

        var items = _document.GetFreeTextAnnotations(pageIndex);
        _pages[pageIndex].SetAnnotations(items);
        var toSelect = selectId is null
            ? null
            : _pages[pageIndex].Annotations.FirstOrDefault(a => a.Id == selectId);
        SelectAnnotation(toSelect);
    }

    private void ReportAnnotationError(Exception ex)
    {
        var reason = ex is PdfEditException ? ex.Message : $"Erro inesperado: {ex.Message}";
        ErrorOccurred?.Invoke($"Não foi possível editar a anotação.\n\n{reason}");
    }

    /// <summary>Anexa um <see cref="EditableDocument"/> já aberto em memória (passa a ser dono do seu ciclo de vida).</summary>
    public void AttachDocument(EditableDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var wasEmpty = !HasDocument;
        CloseDocument();

        _document = document;
        _document.Changed += OnDocumentChanged;
        _document.Saved += OnDocumentSaved;
        _images = new PageImageRenderer(document);

        var pages = document.PageSizes.Select((size, i) => new PageViewModel(i, size, this)).ToList();

        _zoom = 1.0;
        _scrollOffset = 0;
        _currentPageIndex = 0;
        _skipNextCurrentPageUpdate = false;
        Pages = new ObservableCollection<PageViewModel>(pages);
        FilePath = document.FilePath;

        // Ao abrir o primeiro documento a barra de miniaturas aparece e estreita a área visível, então
        // o ajuste à largura espera a janela medir a área já com a barra (próximo SetViewport).
        // Também espera quando a janela ainda não mediu nada.
        _pendingInitialFit = wasEmpty || _viewportWidth <= 0;
        if (!_pendingInitialFit)
            _zoom = PageLayout.InitialZoom(_viewportWidth, pages[0].WidthPoints);

        foreach (var page in pages)
            page.ApplyZoom(_zoom);
        Relayout();

        if (_isAnnotationMode)
            ReloadAllAnnotations();

        CancelRecentThumbnails();
        if (!string.IsNullOrWhiteSpace(document.FilePath))
            RecordRecentFile(document.FilePath);

        Raise(nameof(Document));
        Raise(nameof(HasDocument));
        Raise(nameof(HasUnsavedChanges));
        Raise(nameof(CanUndo));
        Raise(nameof(CanRedo));
        Raise(nameof(IsSidebarShown));
        Raise(nameof(IsAnnotationBarShown));
        Raise(nameof(Title));
        Raise(nameof(Zoom));
        Raise(nameof(ZoomText));
        Raise(nameof(CurrentPageIndex));
        Raise(nameof(PageIndicator));
        CommandManager.InvalidateRequerySuggested();

        ScrollToOffsetRequested?.Invoke(0, CenteredHorizontalOffset());
        if (!_pendingInitialFit)
            SyncVisiblePages(force: true); // com o ajuste pendente, as páginas visíveis são ativadas depois dele
    }

    // ---- Atualização incremental após edição ----

    private void OnDocumentChanged(object? sender, DocumentChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, _document)) return;
        ApplyDocumentChange(e.Change);
    }

    private void OnDocumentSaved(object? sender, EventArgs e)
    {
        if (_document is null || !ReferenceEquals(sender, _document)) return;
        FilePath = _document.FilePath;
        if (!string.IsNullOrWhiteSpace(_document.FilePath))
            RecordRecentFile(_document.FilePath);
        Raise(nameof(HasUnsavedChanges));
        Raise(nameof(Title));
        CommandManager.InvalidateRequerySuggested();
    }

    private void ApplyDocumentChange(DocumentChange change)
    {
        if (_document is null) return;

        var newSizes = _document.PageSizes;
        var modifiedSet = change.ModifiedIndexes.Count > 0 ? new HashSet<int>(change.ModifiedIndexes) : null;

        // Evita que ajustes intermediários da seleção da ListBox durante a mutação da coleção
        // disparem rolagens indesejadas.
        _updatingCurrentFromScroll = true;
        try
        {
            ReconcilePages(change, newSizes, modifiedSet);

            Relayout();

            if (_viewportHeight > 0)
            {
                _scrollOffset = Math.Clamp(_scrollOffset, 0, _layout.MaxScrollOffset(_viewportHeight));
                _currentPageIndex = _layout.PageAtAnchor(_scrollOffset, _viewportHeight);
            }
            else
            {
                _scrollOffset = Math.Max(0, _scrollOffset);
                _currentPageIndex = Math.Clamp(_currentPageIndex, 0, Math.Max(0, _pages.Count - 1));
            }
        }
        finally
        {
            _updatingCurrentFromScroll = false;
        }

        if (_isAnnotationMode)
        {
            var selectedId = _selectedAnnotation?.Id;
            ReloadAllAnnotations();
            if (selectedId is not null)
            {
                var match = _pages
                    .SelectMany(p => p.Annotations)
                    .FirstOrDefault(a => a.Id == selectedId);
                SelectAnnotation(match);
            }
        }

        Raise(nameof(HasUnsavedChanges));
        Raise(nameof(CanUndo));
        Raise(nameof(CanRedo));
        Raise(nameof(Title));
        Raise(nameof(CurrentPageIndex));
        Raise(nameof(PageIndicator));
        CommandManager.InvalidateRequerySuggested();

        SyncVisiblePages(force: true);

        ScrollToOffsetRequested?.Invoke(_scrollOffset, null);
    }

    private void ReconcilePages(
        DocumentChange change,
        IReadOnlyList<PdfPageSize> newSizes,
        HashSet<int>? modifiedSet)
    {
        var oldPages = _pages.ToArray();
        var target = new PageViewModel[newSizes.Count];
        var keep = new HashSet<PageViewModel>(newSizes.Count);
        for (var i = 0; i < newSizes.Count; i++)
        {
            var oldIndex = change.NewToOldPageMap[i];
            PageViewModel vm;
            if (oldIndex >= 0)
            {
                vm = oldPages[oldIndex];
                if (modifiedSet is not null && modifiedSet.Contains(i))
                    vm.UpdatePage(i, newSizes[i], _zoom);
                else
                    vm.SetIndex(i);
            }
            else
            {
                vm = new PageViewModel(i, newSizes[i], this);
                vm.ApplyZoom(_zoom);
            }

            target[i] = vm;
            keep.Add(vm);
        }

        for (var i = _pages.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(_pages[i]))
            {
                _pages[i].Shutdown();
                _pages.RemoveAt(i);
            }
        }

        for (var i = 0; i < target.Length; i++)
        {
            if (i < _pages.Count && ReferenceEquals(_pages[i], target[i]))
                continue;

            var existingIndex = -1;
            if (change.NewToOldPageMap[i] >= 0)
            {
                for (var j = i + 1; j < _pages.Count; j++)
                {
                    if (ReferenceEquals(_pages[j], target[i]))
                    {
                        existingIndex = j;
                        break;
                    }
                }
            }

            if (existingIndex >= 0)
                _pages.Move(existingIndex, i);
            else
                _pages.Insert(i, target[i]);
        }
    }

    // ---- Área visível ----

    /// <summary>A janela chama quando a rolagem ou o tamanho da área das páginas muda.</summary>
    public void SetViewport(double verticalOffset, double viewportWidth, double viewportHeight)
    {
        _scrollOffset = verticalOffset;
        _viewportWidth = viewportWidth;
        _viewportHeight = viewportHeight;

        if (_pendingInitialFit && _viewportWidth > 0 && _pages.Count > 0)
        {
            _pendingInitialFit = false;
            SetZoom(PageLayout.InitialZoom(_viewportWidth, _pages[0].WidthPoints), keepAnchor: false);
        }

        SyncVisiblePages(force: false);

        if (_skipNextCurrentPageUpdate)
            _skipNextCurrentPageUpdate = false; // acabamos de rolar a pedido do usuário: mantém a página escolhida
        else
            UpdateCurrentPageFromScroll();
    }

    private void SyncVisiblePages(bool force)
    {
        if (_pages.Count == 0)
        {
            _activeFirst = -1;
            _activeLast = -2;
            return;
        }

        var (first, last) = _layout.ActiveRange(_scrollOffset, _viewportHeight);

        if (force)
        {
            for (var i = 0; i < _pages.Count; i++)
            {
                if (i >= first && i <= last)
                    _pages[i].ActivatePage();
                else
                    _pages[i].DeactivatePage();
            }

            _activeFirst = first;
            _activeLast = last;
            return;
        }

        if (first == _activeFirst && last == _activeLast) return;

        for (var i = _activeFirst; i <= _activeLast; i++)
            if ((i < first || i > last) && i >= 0 && i < _pages.Count)
                _pages[i].DeactivatePage();

        for (var i = first; i <= last; i++)
            if (i < _activeFirst || i > _activeLast)
                _pages[i].ActivatePage();

        _activeFirst = first;
        _activeLast = last;
    }

    private void UpdateCurrentPageFromScroll()
    {
        if (_pages.Count == 0) return;

        var index = _layout.PageAtAnchor(_scrollOffset, _viewportHeight);
        _updatingCurrentFromScroll = true;
        try { CurrentPageIndex = index; }
        finally { _updatingCurrentFromScroll = false; }
    }

    // ---- Zoom ----

    public void ZoomIn() => SetZoom(PageLayout.NextZoomStep(_zoom));

    public void ZoomOut() => SetZoom(PageLayout.PreviousZoomStep(_zoom));

    /// <summary>Ajusta o zoom para a largura da página atual caber na área visível.</summary>
    public void FitWidth()
    {
        if (_pages.Count == 0 || _viewportWidth <= 0) return;
        SetZoom(PageLayout.FitWidthZoom(_viewportWidth, _pages[_currentPageIndex].WidthPoints));
    }

    /// <summary>Muda o zoom mantendo, se possível, o mesmo ponto do documento na área visível.</summary>
    public void SetZoom(double zoom, bool keepAnchor = true)
    {
        if (_pages.Count == 0) return;

        zoom = Math.Clamp(zoom, PageLayout.MinZoom, PageLayout.MaxZoom);
        if (Math.Abs(zoom - _zoom) < 0.0001) return;

        var anchor = _layout.AnchorAt(_scrollOffset, _viewportHeight);

        _zoom = zoom;
        foreach (var page in _pages)
            page.ApplyZoom(zoom);
        Relayout();

        Raise(nameof(Zoom));
        Raise(nameof(ZoomText));

        _scrollOffset = keepAnchor ? _layout.ScrollOffsetForAnchor(anchor, _viewportHeight) : 0;

        SyncVisiblePages(force: false);
        ScrollToOffsetRequested?.Invoke(_scrollOffset, CenteredHorizontalOffset());
    }

    private void Relayout()
    {
        _layout.Arrange(_pages.Select(page => (page.DisplayWidth, page.DisplayHeight)).ToArray());
        for (var i = 0; i < _pages.Count; i++)
            _pages[i].Top = _layout.Tops[i];
    }

    private double CenteredHorizontalOffset() => _layout.CenteredHorizontalOffset(_viewportWidth);

    // ---- Arquivos recentes ----

    public async Task LoadRecentThumbnailsAsync()
    {
        if (HasDocument || _recentFilesList.Count == 0)
            return;

        CancelRecentThumbnails();
        var cts = new CancellationTokenSource();
        _recentThumbnailsCts = cts;
        var dpi = _dpiScale;
        var items = _recentFilesList.ToArray();

        try
        {
            foreach (var item in items)
            {
                if (cts.Token.IsCancellationRequested || HasDocument)
                    break;

                await item.LoadThumbnailAsync(dpi, cts.Token);
            }
        }
        finally
        {
            if (ReferenceEquals(_recentThumbnailsCts, cts))
            {
                _recentThumbnailsCts = null;
                cts.Dispose();
            }
        }
    }

    public void RemoveRecentFile(RecentFileViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _recentFiles.Remove(item.FilePath);
        _recentFilesList.Remove(item);
        Raise(nameof(HasRecentFiles));
        CommandManager.InvalidateRequerySuggested();
    }

    public void ClearRecentFiles()
    {
        CancelRecentThumbnails();
        _recentFiles.Clear();
        _recentFilesList.Clear();
        Raise(nameof(HasRecentFiles));
        CommandManager.InvalidateRequerySuggested();
    }

    private void ReloadRecentFiles()
    {
        _recentFilesList.Clear();
        foreach (var entry in _recentFiles.Load())
            _recentFilesList.Add(new RecentFileViewModel(entry.FilePath));
        Raise(nameof(HasRecentFiles));
    }

    private void RecordRecentFile(string filePath)
    {
        var entries = _recentFiles.Record(filePath);
        var existingByPath = _recentFilesList.ToDictionary(x => x.FilePath, StringComparer.OrdinalIgnoreCase);

        _recentFilesList.Clear();
        foreach (var entry in entries)
        {
            _recentFilesList.Add(existingByPath.TryGetValue(entry.FilePath, out var vm)
                ? vm
                : new RecentFileViewModel(entry.FilePath));
        }

        Raise(nameof(HasRecentFiles));
        CommandManager.InvalidateRequerySuggested();
    }

    private void RemoveRecentByPath(string filePath)
    {
        var fullPath = Path.GetFullPath(filePath);
        _recentFiles.Remove(fullPath);
        var match = _recentFilesList.FirstOrDefault(
            x => string.Equals(x.FilePath, fullPath, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            _recentFilesList.Remove(match);
            Raise(nameof(HasRecentFiles));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private void CancelRecentThumbnails()
    {
        _recentThumbnailsCts?.Cancel();
        _recentThumbnailsCts?.Dispose();
        _recentThumbnailsCts = null;
    }

    // ---- Encerramento ----

    private void CloseDocument()
    {
        CloseActiveEditorUi();
        SelectAnnotation(null);

        if (_document is not null)
        {
            _document.Changed -= OnDocumentChanged;
            _document.Saved -= OnDocumentSaved;
        }

        foreach (var page in _pages)
            page.Shutdown();

        _activeFirst = -1;
        _activeLast = -2;
        _images = null;
        _document?.Dispose();
        _document = null;
        Raise(nameof(CanUndo));
        Raise(nameof(CanRedo));
    }

    public void Dispose()
    {
        CancelRecentThumbnails();
        CloseDocument();
    }
}
