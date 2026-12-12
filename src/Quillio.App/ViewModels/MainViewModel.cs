using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Quillio.App.Infrastructure;
using Quillio.App.Services;
using Quillio.Core;

namespace Quillio.App.ViewModels;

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

/// <summary>Escolha do usuário ao fechar a janela com várias abas abertas.</summary>
public enum CloseWindowChoice
{
    CloseAllTabs,
    CloseActiveTab,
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
/// Estado da janela principal: abas de documentos abertos, documento ativo, zoom e página atual.
/// Não conhece controles WPF: a janela informa o tamanho da área visível e a rolagem
/// (<see cref="SetViewport"/>) e executa os pedidos de rolagem (<see cref="ScrollToOffsetRequested"/>).
/// Os cálculos de posição, zoom e rolagem ficam em <see cref="PageLayout"/>; aqui só a coordenação.
/// </summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly ObservableCollection<DocumentTabViewModel> _tabs = new();
    private readonly ObservableCollection<PageViewModel> _emptyPages = new();
    private DocumentTabViewModel? _activeTab;
    private double _dpiScale = 1.0;
    private double _viewportWidth;
    private double _viewportHeight;
    private bool _updatingCurrentFromScroll;
    private bool _skipNextCurrentPageUpdate;
    private bool _showSidebar = true;
    private bool _isAnnotationsSidebarOpen;
    private bool _isBusy;
    private bool _isAnnotationMode;
    private bool _isAreaSelectionMode;
    private AnnotationTool _selectedTool = AnnotationTool.Text;
    private PdfColor _annotationColor = PdfColor.Black;
    private double _annotationFontSize = 14;
    private bool _syncingStyleFromSelection;
    private readonly RecentFilesStore _recentFiles;
    private readonly UserProfileStore _userProfileStore;
    private UserProfile _userProfile;
    private bool _isEditingAuthorName;
    private string _draftAuthorName = string.Empty;
    private readonly ObservableCollection<RecentFileViewModel> _recentFilesList = new();
    private CancellationTokenSource? _recentThumbnailsCts;

    /// <summary>Resolução mínima (DPI) usada ao copiar uma área da página como imagem.</summary>
    public const double AreaCopyMinDpi = 300.0;

    public MainViewModel(RecentFilesStore? recentFiles = null, UserProfileStore? userProfileStore = null)
    {
        _recentFiles = recentFiles ?? new RecentFilesStore();
        _userProfileStore = userProfileStore ?? new UserProfileStore();
        _userProfile = _userProfileStore.Load();
        _draftAuthorName = _userProfile.DisplayName;

        AvailableColors = new[]
        {
            new AnnotationColorOption("Preto", PdfColor.Black) { IsSelected = true },
            new AnnotationColorOption("Amarelo", PdfColor.HighlightYellow),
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
        SelectTabCommand = new RelayCommand<DocumentTabViewModel>(
            tab => { if (tab is not null) ActiveTab = tab; },
            tab => tab is not null && !_isBusy);
        CloseTabCommand = new RelayCommand<DocumentTabViewModel>(
            tab => { if (tab is not null) _ = CloseTabAsync(tab); },
            tab => tab is not null && !_isBusy);
        CloseActiveTabCommand = new RelayCommand(
            () => { if (_activeTab is not null) _ = CloseTabAsync(_activeTab); },
            () => _activeTab is not null && !_isBusy);
        SaveCommand = new RelayCommand(() => _ = SaveAsync(), () => HasDocument && !_isBusy);
        SaveAsCommand = new RelayCommand(() => _ = SaveAsAsync(), () => HasDocument && !_isBusy);
        PrintCommand = new RelayCommand(() => _ = PrintAsync(), () => HasDocument && !_isBusy);
        UndoCommand = new RelayCommand(() => _ = UndoAsync(), () => CanUndo && !_isBusy);
        RedoCommand = new RelayCommand(() => _ = RedoAsync(), () => CanRedo && !_isBusy);
        ToggleAnnotationModeCommand = new RelayCommand(() => IsAnnotationMode = !IsAnnotationMode, () => HasDocument);
        ToggleAnnotationsSidebarCommand = new RelayCommand(
            () => IsAnnotationsSidebarOpen = !IsAnnotationsSidebarOpen, () => HasDocument);
        ToggleAreaSelectionModeCommand = new RelayCommand(() => IsAreaSelectionMode = !IsAreaSelectionMode, () => HasDocument);
        CopySelectedAreaCommand = new RelayCommand(() => _ = CopySelectedAreaAsync(), () => HasAreaSelection && !_isBusy);
        HighlightSelectedAreaCommand = new RelayCommand(
            () => _ = CreateHighlightFromAreaSelectionAsync(startComment: false),
            () => HasAreaSelection && !_isBusy);
        CommentSelectedAreaCommand = new RelayCommand(
            () => _ = CreateHighlightFromAreaSelectionAsync(startComment: true),
            () => HasAreaSelection && !_isBusy);
        ClearAreaSelectionCommand = new RelayCommand(ClearAreaSelection, () => HasAreaSelection);
        MarkNormalTextCommand = new RelayCommand(
            () => _ = ApplyNormalTextActionAsync(startComment: false),
            () => HasNormalTextAction && !_isBusy);
        CommentNormalTextCommand = new RelayCommand(
            () => _ = ApplyNormalTextActionAsync(startComment: true),
            () => HasNormalTextAction && !_isBusy);
        SelectToolCommand = new RelayCommand(() => SelectedTool = AnnotationTool.Select, () => IsAnnotationBarShown);
        TextToolCommand = new RelayCommand(() => SelectedTool = AnnotationTool.Text, () => IsAnnotationBarShown);
        HighlightToolCommand = new RelayCommand(() => SelectedTool = AnnotationTool.Highlight, () => IsAnnotationBarShown);
        CommentToolCommand = new RelayCommand(() => SelectedTool = AnnotationTool.Comment, () => IsAnnotationBarShown);
        EditSelectedAnnotationCommand = new RelayCommand(
            () => { if (SelectedAnnotation is not null) BeginEditAnnotation(SelectedAnnotation); },
            () => HasSelectedAnnotation && !_isBusy);
        DeleteSelectedAnnotationCommand = new RelayCommand(
            () => _ = DeleteSelectedAnnotationAsync(),
            () => (HasSelectedAnnotation || HasSelectedHighlight) && !_isBusy);
        NavigateToAnnotationCommand = new RelayCommand<AnnotationListItemViewModel>(
            item => { if (item is not null) NavigateToAnnotation(item); },
            item => item is not null && HasDocument);
        DeleteAnnotationItemCommand = new RelayCommand<AnnotationListItemViewModel>(
            item => { if (item is not null) _ = DeleteAnnotationItemAsync(item); },
            item => item is not null && HasDocument && !_isBusy);
        BeginEditHighlightCommentCommand = new RelayCommand<AnnotationListItemViewModel>(
            item => { if (item is not null) BeginEditHighlightComment(item); },
            item => item is not null && item.IsHighlight && HasDocument && !_isBusy);
        SaveHighlightCommentCommand = new RelayCommand<AnnotationListItemViewModel>(
            item => { if (item is not null) _ = SaveHighlightCommentAsync(item); },
            item => item is not null && item.IsHighlight && HasDocument && !_isBusy);
        CancelEditHighlightCommentCommand = new RelayCommand<AnnotationListItemViewModel>(
            item => { if (item is not null) CancelEditHighlightComment(item); },
            item => item is not null);
        BeginReplyHighlightCommand = new RelayCommand<AnnotationListItemViewModel>(
            item => { if (item is not null) BeginReplyHighlight(item); },
            item => item is not null && item.IsHighlight && HasDocument && !_isBusy);
        SaveHighlightReplyCommand = new RelayCommand<AnnotationListItemViewModel>(
            item => { if (item is not null) _ = SaveHighlightReplyAsync(item); },
            item => item is not null && item.IsHighlight && HasDocument && !_isBusy);
        CancelReplyHighlightCommand = new RelayCommand<AnnotationListItemViewModel>(
            item => { if (item is not null) CancelReplyHighlight(item); },
            item => item is not null);
        ToggleHighlightResolvedCommand = new RelayCommand<AnnotationListItemViewModel>(
            item => { if (item is not null) _ = ToggleHighlightResolvedAsync(item); },
            item => item is not null && item.IsHighlight && HasDocument && !_isBusy);
        ToggleReactionPickerCommand = new RelayCommand<AnnotationListItemViewModel>(
            item => { if (item is not null) item.IsReactionPickerOpen = !item.IsReactionPickerOpen; },
            item => item is not null && item.IsHighlight && HasDocument && !_isBusy);
        BeginEditAuthorNameCommand = new RelayCommand(BeginEditAuthorName);
        SaveAuthorNameCommand = new RelayCommand(SaveAuthorName);
        CancelEditAuthorNameCommand = new RelayCommand(CancelEditAuthorName);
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
        InsertImageFromFileCommand = new RelayCommand(
            () => _ = BeginInsertImageFromFileAsync(),
            () => HasDocument && !_isBusy);
        InsertImageFromClipboardCommand = new RelayCommand(
            () => _ = BeginInsertImageFromClipboardAsync(),
            () => HasDocument && !_isBusy);
        CommitPendingImageCommand = new RelayCommand(
            () => _ = CommitPendingImageAsync(),
            () => HasPendingImage && !_isBusy);
        CancelPendingImageCommand = new RelayCommand(
            CancelPendingImage,
            () => HasPendingImage && !_isBusy);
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
    public ICommand SelectTabCommand { get; }
    public ICommand CloseTabCommand { get; }
    public ICommand CloseActiveTabCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand SaveAsCommand { get; }
    public ICommand PrintCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand RedoCommand { get; }
    public ICommand ToggleAnnotationModeCommand { get; }
    public ICommand ToggleAnnotationsSidebarCommand { get; }
    public ICommand ToggleAreaSelectionModeCommand { get; }
    public ICommand CopySelectedAreaCommand { get; }
    public ICommand HighlightSelectedAreaCommand { get; }
    public ICommand CommentSelectedAreaCommand { get; }
    public ICommand ClearAreaSelectionCommand { get; }
    public ICommand MarkNormalTextCommand { get; }
    public ICommand CommentNormalTextCommand { get; }
    public ICommand SelectToolCommand { get; }
    public ICommand TextToolCommand { get; }
    public ICommand HighlightToolCommand { get; }
    public ICommand CommentToolCommand { get; }
    public ICommand EditSelectedAnnotationCommand { get; }
    public ICommand DeleteSelectedAnnotationCommand { get; }
    public ICommand NavigateToAnnotationCommand { get; }
    public ICommand DeleteAnnotationItemCommand { get; }
    public ICommand BeginEditHighlightCommentCommand { get; }
    public ICommand SaveHighlightCommentCommand { get; }
    public ICommand CancelEditHighlightCommentCommand { get; }
    public ICommand BeginReplyHighlightCommand { get; }
    public ICommand SaveHighlightReplyCommand { get; }
    public ICommand CancelReplyHighlightCommand { get; }
    public ICommand ToggleHighlightResolvedCommand { get; }
    public ICommand ToggleReactionPickerCommand { get; }
    public ICommand BeginEditAuthorNameCommand { get; }
    public ICommand SaveAuthorNameCommand { get; }
    public ICommand CancelEditAuthorNameCommand { get; }
    public ICommand InsertBlankPageCommand { get; }
    public ICommand InsertBlankPageBeforeCommand { get; }
    public ICommand InsertPagesFromFileCommand { get; }
    public ICommand InsertPagesFromFileBeforeCommand { get; }
    public ICommand InsertImageFromFileCommand { get; }
    public ICommand InsertImageFromClipboardCommand { get; }
    public ICommand CommitPendingImageCommand { get; }
    public ICommand CancelPendingImageCommand { get; }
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

    /// <summary>Pergunta ao usuário se deseja fechar apenas a aba ativa ou todas as abas (recebe a quantidade de abas).</summary>
    public Func<int, CloseWindowChoice>? CloseWindowPrompt { get; set; }

    /// <summary>
    /// Mostra o diálogo de impressão e imprime o trabalho recebido. A janela é dona do <see cref="PrintJob.Renderer"/>
    /// e deve descartá-lo ao terminar. O <see cref="Task"/> termina quando a impressão acaba ou é cancelada.
    /// </summary>
    public Func<PrintJob, Task>? PrintHandler { get; set; }

    /// <summary>Coloca a imagem recortada na área de transferência do sistema.</summary>
    public Action<BitmapSource>? CopyImageToClipboard { get; set; }

    /// <summary>Pede ao usuário um arquivo de imagem e devolve os dados prontos para posicionamento (ou null se cancelou).</summary>
    public Func<PendingImageData?>? PickImageFromFile { get; set; }

    /// <summary>Lê uma imagem da área de transferência do sistema (ou null se não houver imagem).</summary>
    public Func<PendingImageData?>? ReadImageFromClipboard { get; set; }

    /// <summary>Pede à janela para mostrar uma mensagem de erro.</summary>
    public event Action<string>? ErrorOccurred;

    /// <summary>Pede à janela para mostrar uma notificação curta na barra de status.</summary>
    public event Action<string>? StatusNotificationRequested;

    /// <summary>
    /// Pede à janela para rolar a área das páginas até estes deslocamentos (vertical, horizontal).
    /// O horizontal é null quando deve ficar como está.
    /// </summary>
    public event Action<double, double?>? ScrollToOffsetRequested;

    // ---- Estado exposto à interface ----

    /// <summary>Abas de documentos abertos na janela.</summary>
    public ObservableCollection<DocumentTabViewModel> Tabs => _tabs;

    /// <summary>Aba atualmente ativa, ou <c>null</c> quando não há documento aberto.</summary>
    public DocumentTabViewModel? ActiveTab
    {
        get => _activeTab;
        set
        {
            if (value is not null && !_tabs.Contains(value)) return;
            SetActiveTab(value);
        }
    }

    /// <summary>Documento atualmente aberto em memória, ou <c>null</c> quando não há documento.</summary>
    public EditableDocument? Document => _activeTab?.Document;

    public ObservableCollection<PageViewModel> Pages => _activeTab?.Pages ?? _emptyPages;

    public ObservableCollection<RecentFileViewModel> RecentFiles => _recentFilesList;

    public bool HasRecentFiles => _recentFilesList.Count > 0;

    public string? FilePath => _activeTab?.FilePath;

    public bool HasDocument => _activeTab is not null;

    public bool HasUnsavedChanges => _activeTab?.HasUnsavedChanges ?? false;

    public bool CanUndo => _activeTab?.Document.CanUndo ?? false;

    public bool CanRedo => _activeTab?.Document.CanRedo ?? false;

    public bool IsBusy => _isBusy;

    public string Title
    {
        get
        {
            if (_activeTab is null) return "Quillio";
            return HasUnsavedChanges ? $"• {DocumentDisplayName} — Quillio" : $"{DocumentDisplayName} — Quillio";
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
            if (value && _isAreaSelectionMode)
                IsAreaSelectionMode = false;

            Raise(nameof(IsAnnotationBarShown));
            Raise(nameof(PageOverlayCursor));
            Raise(nameof(AnnotationHint));
            if (value)
            {
                ClearNormalTextAction();
                SelectedTool = AnnotationTool.Text;
                ReloadAllAnnotations();
            }
            else
            {
                _ = CommitActiveEditorAsync();
                SelectAnnotation(null);
                SelectHighlight(null);
            }

            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool IsAnnotationBarShown => _isAnnotationMode && HasDocument;

    public bool IsAreaSelectionMode
    {
        get => _isAreaSelectionMode;
        set
        {
            if (!Set(ref _isAreaSelectionMode, value)) return;
            if (value && _isAnnotationMode)
                IsAnnotationMode = false;

            if (!value)
                ClearAreaSelection();

            Raise(nameof(IsAreaSelectionActive));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool IsAreaSelectionActive => (_isAreaSelectionMode || HasAreaSelection) && HasDocument;

    public PageAreaSelectionViewModel? AreaSelection => _activeTab?.AreaSelection;

    public bool HasAreaSelection => _activeTab?.AreaSelection is not null;

    public PageImagePlacementViewModel? PendingImage => _activeTab?.PendingImage;

    public bool HasPendingImage => _activeTab?.PendingImage is not null;

    public AnnotationTool SelectedTool
    {
        get => _selectedTool;
        set
        {
            if (!Set(ref _selectedTool, value)) return;
            if (value is AnnotationTool.Highlight or AnnotationTool.Comment && _annotationColor == PdfColor.Black && _activeTab?.SelectedHighlight is null)
                AnnotationColor = PdfColor.HighlightYellow;
            else if (value == AnnotationTool.Text && _annotationColor == PdfColor.HighlightYellow && _activeTab?.SelectedAnnotation is null)
                AnnotationColor = PdfColor.Black;

            Raise(nameof(IsSelectTool));
            Raise(nameof(IsTextTool));
            Raise(nameof(IsHighlightTool));
            Raise(nameof(IsCommentTool));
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

    public bool IsHighlightTool
    {
        get => _selectedTool == AnnotationTool.Highlight;
        set { if (value) SelectedTool = AnnotationTool.Highlight; }
    }

    public bool IsCommentTool
    {
        get => _selectedTool == AnnotationTool.Comment;
        set { if (value) SelectedTool = AnnotationTool.Comment; }
    }

    public string CurrentAuthorName => _userProfile.DisplayName;

    public bool IsEditingAuthorName
    {
        get => _isEditingAuthorName;
        set => Set(ref _isEditingAuthorName, value);
    }

    public string DraftAuthorName
    {
        get => _draftAuthorName;
        set => Set(ref _draftAuthorName, value);
    }

    public Cursor PageOverlayCursor => _isAnnotationMode && _selectedTool is AnnotationTool.Text or AnnotationTool.Highlight or AnnotationTool.Comment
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
            if (_activeTab?.ActiveEditor is { } editor)
                editor.FontSize = value;
            else if (_activeTab?.SelectedAnnotation is not null)
                _ = ApplyStyleToSelectedAnnotationAsync();
        }
    }

    public TextAnnotationViewModel? SelectedAnnotation => _activeTab?.SelectedAnnotation;

    public bool HasSelectedAnnotation => _activeTab?.SelectedAnnotation is not null;

    public HighlightAnnotationViewModel? SelectedHighlight => _activeTab?.SelectedHighlight;

    public bool HasSelectedHighlight => _activeTab?.SelectedHighlight is not null;

    public ActiveTextEditorViewModel? ActiveEditor => _activeTab?.ActiveEditor;

    public bool HasActiveEditor => _activeTab?.ActiveEditor is not null;

    public string AnnotationHint
    {
        get
        {
            if (_activeTab?.ActiveEditor is not null)
                return "Ctrl+Enter confirma · Esc cancela · Clique fora para aplicar";
            if (_activeTab?.SelectedAnnotation is not null)
                return "Arraste para mover · Borda direita redimensiona · Duplo clique edita · Delete remove";
            if (_activeTab?.SelectedHighlight is not null)
                return "Clique numa cor para alterar o destaque · Delete remove";
            return _selectedTool switch
            {
                AnnotationTool.Text => "Clique na página para escrever · Clique num texto para selecionar",
                AnnotationTool.Highlight => "Arraste sobre o texto para destacar com marca-texto",
                AnnotationTool.Comment => "Arraste sobre um trecho para destacar e escrever um comentário",
                _ => "Clique numa marcação para selecionar, mover ou excluir",
            };
        }
    }

    private string DocumentDisplayName => _activeTab?.DisplayName ?? "Sem título";

    public double Zoom => _activeTab?.Zoom ?? 1.0;

    public string ZoomText => $"{Math.Round(Zoom * 100)}%";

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

    public bool IsAnnotationsSidebarOpen
    {
        get => _isAnnotationsSidebarOpen;
        set
        {
            if (!Set(ref _isAnnotationsSidebarOpen, value)) return;
            Raise(nameof(IsAnnotationsSidebarShown));
            if (value && _activeTab is { AnnotationsLoaded: false } tab)
                ReloadAllAnnotations(tab);
        }
    }

    public bool IsAnnotationsSidebarShown => _isAnnotationsSidebarOpen && HasDocument;

    private static readonly ObservableCollection<AnnotationListItemViewModel> EmptyDocumentAnnotations = new();

    public ObservableCollection<AnnotationListItemViewModel> DocumentAnnotations
        => _activeTab?.DocumentAnnotations ?? EmptyDocumentAnnotations;

    public bool HasDocumentAnnotations => DocumentAnnotations.Count > 0;

    public string AnnotationsSummary => DocumentAnnotations.Count == 1
        ? "1 marcação"
        : $"{DocumentAnnotations.Count} marcações";

    /// <summary>Índice (a partir de zero) da página em foco. Escrever aqui rola até a página.</summary>
    public int CurrentPageIndex
    {
        get => _activeTab?.CurrentPageIndex ?? 0;
        set
        {
            if (_activeTab is not { } tab || value < 0 || value >= tab.Pages.Count)
            {
                Raise(); // desfaz uma seleção inválida vinda da interface (ex.: lista recriada)
                return;
            }

            if (value == tab.CurrentPageIndex) return;

            tab.CurrentPageIndex = value;
            Raise();
            Raise(nameof(PageIndicator));

            if (!_updatingCurrentFromScroll)
            {
                _skipNextCurrentPageUpdate = true;
                ScrollToOffsetRequested?.Invoke(tab.Layout.ScrollOffsetForPage(value), CenteredHorizontalOffset(tab));
            }
        }
    }

    /// <summary>Rola até o topo da página (a partir de zero), mesmo que ela já seja a atual.</summary>
    public void GoToPage(int index)
    {
        if (_activeTab is not { } tab || tab.Pages.Count == 0) return;

        index = Math.Clamp(index, 0, tab.Pages.Count - 1);
        if (index != tab.CurrentPageIndex)
        {
            CurrentPageIndex = index; // o setter pede a rolagem
            return;
        }

        _skipNextCurrentPageUpdate = true;
        ScrollToOffsetRequested?.Invoke(tab.Layout.ScrollOffsetForPage(index), CenteredHorizontalOffset(tab));
    }

    public void GoToFirstPage() => GoToPage(0);

    public void GoToLastPage() => GoToPage(Pages.Count - 1);

    public string PageIndicator => _activeTab is { } tab ? $"Página {tab.CurrentPageIndex + 1} de {tab.Pages.Count}" : "";

    /// <summary>Quantidade de páginas selecionadas na barra de miniaturas.</summary>
    public int SelectedPageCount
    {
        get
        {
            var pages = Pages;
            var count = 0;
            for (var i = 0; i < pages.Count; i++)
            {
                if (pages[i].IsSelected) count++;
            }

            return count;
        }
    }

    /// <summary>Verdadeiro quando há pelo menos uma página selecionada e ainda restará ao menos uma no documento.</summary>
    public bool CanRemoveSelectedPages
    {
        get
        {
            if (_activeTab is not { } tab || _isBusy) return false;
            var selected = SelectedPageCount;
            return selected > 0 && selected < tab.Pages.Count;
        }
    }

    /// <summary>
    /// Remove as páginas selecionadas nas miniaturas, mantendo pelo menos uma página no documento,
    /// e passa a seleção e a página atual para a vizinha.
    /// </summary>
    public async Task<bool> RemoveSelectedPagesAsync()
    {
        if (_activeTab is not { } tab || _isBusy) return false;

        var toRemove = new List<int>();
        for (var i = 0; i < tab.Pages.Count; i++)
        {
            if (tab.Pages[i].IsSelected)
                toRemove.Add(i);
        }

        if (toRemove.Count == 0) return false;

        if (toRemove.Count >= tab.Pages.Count)
        {
            ErrorOccurred?.Invoke("Não é possível remover todas as páginas do documento.");
            return false;
        }

        if (tab.SelectedAnnotation is not null && toRemove.Contains(tab.SelectedAnnotation.PageIndex))
            SelectAnnotation(null);
        if (tab.ActiveEditor is not null && toRemove.Contains(tab.ActiveEditor.PageIndex))
            CloseActiveEditorUi(tab);

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            await tab.Document.RemovePagesAsync(toRemove);

            if (tab.Pages.Count > 0)
            {
                var neighborIndex = Math.Clamp(toRemove[0], 0, tab.Pages.Count - 1);
                tab.Pages[neighborIndex].IsSelected = true;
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
        if (_activeTab is not { } tab || _isBusy || tab.Pages.Count == 0) return false;

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            if (!await CommitPendingWorkCoreAsync(tab))
                return false;

            var anchorIndex = FindAnchorPageIndex(tab, preferLast: !before);
            var atIndex = before ? anchorIndex : anchorIndex + 1;

            await tab.Document.InsertBlankPageAsync(atIndex);

            if (atIndex >= 0 && atIndex < tab.Pages.Count)
            {
                foreach (var page in tab.Pages)
                    page.IsSelected = false;
                tab.Pages[atIndex].IsSelected = true;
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
        if (_activeTab is not { } tab || _isBusy || tab.Pages.Count == 0) return Task.FromResult(false);

        var anchorIndex = FindAnchorPageIndex(tab, preferLast: !before);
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
        if (_activeTab is not { } tab || _isBusy || tab.Pages.Count == 0) return Task.FromResult(false);

        return InsertPagesFromFileCoreAsync(sourcePath, Math.Clamp(atIndex, 0, tab.Pages.Count));
    }

    private async Task<bool> InsertPagesFromFileCoreAsync(string? initialSourcePath, int defaultInsertIndex)
    {
        if (_activeTab is not { } tab || _isBusy || tab.Pages.Count == 0) return false;

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            if (!await CommitPendingWorkCoreAsync(tab))
                return false;

            var selection = ImportPagesPicker?.Invoke(
                new ImportPagesRequest(initialSourcePath, tab.Pages.Count, defaultInsertIndex));
            if (selection is null || selection.SourcePageIndexes.Count == 0)
                return false;

            var atIndex = Math.Clamp(selection.InsertAtIndex, 0, tab.Pages.Count);
            await tab.Document.InsertPagesFromAsync(selection.SourcePdfBytes, selection.SourcePageIndexes, atIndex);

            var insertedCount = selection.SourcePageIndexes.Count;
            if (atIndex >= 0 && atIndex < tab.Pages.Count)
            {
                foreach (var page in tab.Pages)
                    page.IsSelected = false;
                var end = Math.Min(tab.Pages.Count, atIndex + insertedCount);
                for (var i = atIndex; i < end; i++)
                    tab.Pages[i].IsSelected = true;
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

    private static int FindAnchorPageIndex(DocumentTabViewModel tab, bool preferLast)
    {
        if (preferLast)
        {
            for (var i = tab.Pages.Count - 1; i >= 0; i--)
            {
                if (tab.Pages[i].IsSelected) return i;
            }
        }
        else
        {
            for (var i = 0; i < tab.Pages.Count; i++)
            {
                if (tab.Pages[i].IsSelected) return i;
            }
        }

        return Math.Clamp(tab.CurrentPageIndex, 0, tab.Pages.Count - 1);
    }

    // ---- Escala DPI ----

    public double DpiScale
    {
        get => _dpiScale;
        set
        {
            if (!Set(ref _dpiScale, value)) return;
            foreach (var tab in _tabs)
                foreach (var page in tab.Pages)
                    page.RefreshImages();
        }
    }

    // ---- Abrir, fechar abas e salvar ----

    private async Task OpenFromPickerAsync()
    {
        if (_isBusy) return;
        var path = FilePicker?.Invoke();
        if (path is not null)
            await OpenAsync(path);
    }

    /// <summary>
    /// Abre o PDF em uma nova aba na mesma janela (ou ativa a aba existente se o mesmo arquivo já estiver aberto).
    /// Em caso de erro, mantém as abas atuais intactas e avisa via <see cref="ErrorOccurred"/>.
    /// </summary>
    public async Task OpenAsync(string path)
    {
        if (_isBusy) return;
        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();

        try
        {
            var normalized = TryGetFullPath(path);
            var existing = _tabs.FirstOrDefault(t =>
                t.FilePath is not null &&
                string.Equals(TryGetFullPath(t.FilePath), normalized, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                SetActiveTab(existing);
                return;
            }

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
    /// Fecha a aba informada. Se ela tiver alterações não salvas, pergunta Salvar / Não salvar / Cancelar.
    /// Devolve <c>true</c> se a aba foi fechada.
    /// </summary>
    public async Task<bool> CloseTabAsync(DocumentTabViewModel tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (_isBusy || !_tabs.Contains(tab)) return false;

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            return await CloseTabCoreAsync(tab);
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task<bool> CloseTabCoreAsync(DocumentTabViewModel tab)
    {
        if (tab.HasUnsavedChanges)
        {
            SetActiveTab(tab);
            if (!await EnsureUnsavedChangesHandledCoreAsync(tab))
                return false;
        }

        var index = _tabs.IndexOf(tab);
        if (index < 0) return false;

        var wasActive = ReferenceEquals(_activeTab, tab);
        _tabs.RemoveAt(index);

        if (wasActive)
        {
            var nextTab = _tabs.Count > 0 ? _tabs[Math.Min(index, _tabs.Count - 1)] : null;
            SetActiveTab(nextTab);
        }

        DisposeTab(tab);
        return true;
    }

    /// <summary>
    /// Grava o documento ativo no próprio caminho (ou abre "Salvar como…" se ainda não tiver caminho).
    /// Devolve <c>true</c> se salvou; <c>false</c> se cancelou ou falhou (avisando via <see cref="ErrorOccurred"/>).
    /// </summary>
    public async Task<bool> SaveAsync()
    {
        if (_isBusy || _activeTab is null) return false;
        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            return await SaveCoreAsync(_activeTab);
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
        if (_isBusy || _activeTab is null) return false;
        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            return await SaveAsCoreAsync(_activeTab);
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>
    /// Chamado antes de fechar a janela: se houver várias abas, pergunta se deseja fechar apenas a aba ativa
    /// ou todas as abas; em seguida verifica alterações pendentes nas abas que serão fechadas.
    /// Devolve <c>true</c> quando a janela deve ser fechada por completo.
    /// </summary>
    public async Task<bool> ConfirmCloseAsync()
    {
        if (_isBusy) return false;
        if (_tabs.Count == 0) return true;

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            if (_tabs.Count > 1)
            {
                var choice = CloseWindowPrompt?.Invoke(_tabs.Count) ?? CloseWindowChoice.CloseAllTabs;
                switch (choice)
                {
                    case CloseWindowChoice.CloseActiveTab:
                        if (_activeTab is not null)
                            await CloseTabCoreAsync(_activeTab);
                        return false;
                    case CloseWindowChoice.CloseAllTabs:
                        break;
                    default:
                        return false;
                }
            }

            foreach (var tab in _tabs.ToArray())
            {
                if (!tab.HasUnsavedChanges) continue;
                SetActiveTab(tab);
                if (!await EnsureUnsavedChangesHandledCoreAsync(tab))
                    return false;
            }

            return true;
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
        if (_isBusy || _activeTab is not { } tab || PrintHandler is null) return;
        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            if (!await CommitPendingWorkCoreAsync(tab))
                return;

            var name = string.IsNullOrWhiteSpace(tab.Document.FilePath) ? "Documento" : Path.GetFileName(tab.Document.FilePath);
            await PrintHandler(new PrintJob(tab.Document.OpenRenderer(), tab.CurrentPageIndex, name));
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
        if (_activeTab is not { } tab || _isBusy) return false;
        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            if (!await CommitActiveEditorCoreAsync(tab))
                return false;

            var change = await step(tab.Document);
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

    private async Task<bool> CommitPendingWorkCoreAsync(DocumentTabViewModel tab)
        => await CommitActiveEditorCoreAsync(tab) && await CommitPendingImageCoreAsync(tab);

    private async Task<bool> SaveCoreAsync(DocumentTabViewModel tab)
    {
        if (!await CommitPendingWorkCoreAsync(tab))
            return false;

        if (string.IsNullOrWhiteSpace(tab.Document.FilePath))
            return await SaveAsCoreAsync(tab);

        return await TryWriteAsync(tab.Document.FilePath, () => tab.Document.SaveAsync());
    }

    private async Task<bool> SaveAsCoreAsync(DocumentTabViewModel tab)
    {
        if (!await CommitPendingWorkCoreAsync(tab))
            return false;

        var path = SaveFilePicker?.Invoke(tab.Document.FilePath);
        if (string.IsNullOrWhiteSpace(path))
            return false;

        return await TryWriteAsync(path, () => tab.Document.SaveAsAsync(path));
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

    private async Task<bool> EnsureUnsavedChangesHandledCoreAsync(DocumentTabViewModel tab)
    {
        if (!tab.HasUnsavedChanges) return true;

        var choice = UnsavedChangesPrompt?.Invoke(tab.DisplayName) ?? UnsavedChangesChoice.Cancel;
        switch (choice)
        {
            case UnsavedChangesChoice.Save:
                return await SaveCoreAsync(tab);
            case UnsavedChangesChoice.Discard:
                CancelActiveEditor(tab);
                ClearPendingImage(tab);
                return true;
            default:
                return false;
        }
    }

    private static string TryGetFullPath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return path; }
    }

    // ---- Anotações de texto ----

    /// <summary>Abre um editor de texto inline na posição visual (em pontos da página) onde o usuário clicou.</summary>
    public void BeginNewTextAt(int pageIndex, double visualX, double visualY)
    {
        if (_activeTab is not { } tab || pageIndex < 0 || pageIndex >= tab.Pages.Count) return;

        SelectAnnotation(null);
        CloseActiveEditorUi(tab);

        var page = tab.Pages[pageIndex];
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
            tab.Zoom);
        AttachActiveEditor(tab, page, editor);
    }

    /// <summary>Abre o editor inline sobre uma anotação de texto existente para editar o conteúdo.</summary>
    public void BeginEditAnnotation(TextAnnotationViewModel annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        if (_activeTab is not { } tab || annotation.PageIndex < 0 || annotation.PageIndex >= tab.Pages.Count) return;

        CloseActiveEditorUi(tab);
        SelectAnnotation(annotation);
        annotation.IsBeingEdited = true;

        var page = tab.Pages[annotation.PageIndex];
        var editor = new ActiveTextEditorViewModel(
            annotation.PageIndex,
            annotation.Id,
            annotation.Left,
            annotation.Top,
            annotation.Width,
            annotation.Text,
            annotation.FontSize,
            annotation.Color,
            tab.Zoom);
        AttachActiveEditor(tab, page, editor);
    }

    /// <summary>Grava no PDF o texto que está no editor inline ativo (ou remove a anotação se o texto ficou vazio).</summary>
    public async Task<bool> CommitActiveEditorAsync()
    {
        if (_activeTab is not { } tab || tab.ActiveEditor is null) return true;
        if (_isBusy) return false;

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            return await CommitActiveEditorCoreAsync(tab);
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
        if (_activeTab is { } tab)
            CancelActiveEditor(tab);
    }

    private void CancelActiveEditor(DocumentTabViewModel tab)
    {
        if (tab.ActiveEditor is null) return;
        CloseActiveEditorUi(tab);
        tab.NotifyUnsavedChangesChanged();
        if (ReferenceEquals(tab, _activeTab))
        {
            Raise(nameof(HasUnsavedChanges));
            Raise(nameof(Title));
            Raise(nameof(AnnotationHint));
        }
    }

    /// <summary>Seleciona uma anotação de texto (ou limpa a seleção quando <c>null</c>) e sincroniza cor/tamanho na barra.</summary>
    public void SelectAnnotation(TextAnnotationViewModel? annotation)
    {
        if (_activeTab is not { } tab) return;
        SelectAnnotation(tab, annotation);
    }

    private void SelectAnnotation(DocumentTabViewModel tab, TextAnnotationViewModel? annotation)
    {
        if (annotation is not null && tab.SelectedHighlight is not null)
            SelectHighlight(tab, null);

        if (ReferenceEquals(tab.SelectedAnnotation, annotation)) return;

        if (tab.SelectedAnnotation is not null)
        {
            tab.SelectedAnnotation.IsSelected = false;
            tab.SelectedAnnotation.IsBeingEdited = false;
        }

        tab.SelectedAnnotation = annotation;
        if (tab.SelectedAnnotation is not null)
        {
            tab.SelectedAnnotation.IsSelected = true;
            if (ReferenceEquals(tab, _activeTab))
                SyncStyleFrom(tab.SelectedAnnotation.Color, tab.SelectedAnnotation.FontSize);
        }

        SyncSidebarSelection(tab);

        if (ReferenceEquals(tab, _activeTab))
        {
            Raise(nameof(SelectedAnnotation));
            Raise(nameof(HasSelectedAnnotation));
            Raise(nameof(AnnotationHint));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Seleciona um destaque (ou limpa a seleção quando <c>null</c>) e sincroniza a cor na barra.</summary>
    public void SelectHighlight(HighlightAnnotationViewModel? highlight)
    {
        if (_activeTab is not { } tab) return;
        SelectHighlight(tab, highlight);
    }

    private void SelectHighlight(DocumentTabViewModel tab, HighlightAnnotationViewModel? highlight)
    {
        if (highlight is not null && tab.SelectedAnnotation is not null)
            SelectAnnotation(tab, null);

        if (ReferenceEquals(tab.SelectedHighlight, highlight)) return;

        if (tab.SelectedHighlight is not null)
            tab.SelectedHighlight.IsSelected = false;

        tab.SelectedHighlight = highlight;
        if (tab.SelectedHighlight is not null)
        {
            tab.SelectedHighlight.IsSelected = true;
            if (ReferenceEquals(tab, _activeTab))
                AnnotationColor = tab.SelectedHighlight.Color;
        }

        SyncSidebarSelection(tab);

        if (ReferenceEquals(tab, _activeTab))
        {
            Raise(nameof(SelectedHighlight));
            Raise(nameof(HasSelectedHighlight));
            Raise(nameof(AnnotationHint));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Altera a cor ativa; se houver editor aberto, texto ou destaque selecionado, aplica imediatamente.</summary>
    public async Task SetAnnotationColorAsync(PdfColor color)
    {
        AnnotationColor = color;
        if (_activeTab?.ActiveEditor is { } editor)
        {
            editor.Color = color;
            return;
        }

        if (_activeTab?.SelectedAnnotation is not null)
        {
            await ApplyStyleToSelectedAnnotationAsync();
            return;
        }

        if (_activeTab?.SelectedHighlight is not null)
            await ApplyColorToSelectedHighlightAsync(color);
    }

    /// <summary>Atualiza a pré-visualização do marca-texto enquanto o usuário arrasta sobre o texto da página.</summary>
    public void PreviewHighlightDrag(int pageIndex, double startX, double startY, double endX, double endY)
    {
        if (_activeTab is not { } tab || pageIndex < 0 || pageIndex >= tab.Pages.Count) return;

        var (rects, _) = ResolveHighlightDrag(tab, pageIndex, startX, startY, endX, endY);
        tab.Pages[pageIndex].SetHighlightPreview(rects, _annotationColor);
    }

    public void ClearHighlightPreview(int pageIndex)
    {
        if (_activeTab is not { } tab || pageIndex < 0 || pageIndex >= tab.Pages.Count) return;
        tab.Pages[pageIndex].ClearHighlightPreview();
    }

    /// <summary>Grava o destaque (ou comentário em trecho) no PDF ao soltar o mouse após arrastar.</summary>
    public async Task<bool> CommitHighlightDragAsync(int pageIndex, double startX, double startY, double endX, double endY)
    {
        if (_activeTab is not { } tab || _isBusy || pageIndex < 0 || pageIndex >= tab.Pages.Count)
            return false;

        tab.Pages[pageIndex].ClearHighlightPreview();

        var (rects, text) = ResolveHighlightDrag(tab, pageIndex, startX, startY, endX, endY);
        if (rects.Count == 0)
            return false;

        var startComment = _selectedTool == AnnotationTool.Comment;
        return await CreateHighlightCoreAsync(
            tab,
            pageIndex,
            rects,
            _annotationColor,
            startComment ? string.Empty : text,
            startComment);
    }

    /// <summary>Cria um destaque ou comentário sobre a área retangular selecionada (imagens, gráficos ou qualquer região).</summary>
    public async Task<bool> CreateHighlightFromAreaSelectionAsync(bool startComment)
    {
        if (_activeTab is not { } tab || tab.AreaSelection is not { } selection || _isBusy)
            return false;
        if (selection.Width < 1 || selection.Height < 1)
            return false;

        var pageIndex = selection.PageIndex;
        var rect = new VisualRect(selection.Left, selection.Top, selection.Left + selection.Width, selection.Top + selection.Height);
        var color = _annotationColor == PdfColor.Black ? PdfColor.HighlightYellow : _annotationColor;
        ClearAreaSelection();
        if (IsAreaSelectionMode)
            IsAreaSelectionMode = false;

        return await CreateHighlightCoreAsync(tab, pageIndex, new[] { rect }, color, string.Empty, startComment);
    }

    private async Task<bool> CreateHighlightCoreAsync(
        DocumentTabViewModel tab,
        int pageIndex,
        IReadOnlyList<VisualRect> rects,
        PdfColor color,
        string initialContents,
        bool startComment)
    {
        if (_isBusy || pageIndex < 0 || pageIndex >= tab.Pages.Count || rects.Count == 0)
            return false;

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var (_, created) = await tab.Document.AddHighlightAsync(
                pageIndex,
                rects,
                color,
                initialContents,
                _userProfile.DisplayName,
                _userProfile.AuthorId);
            RefreshPageAnnotations(tab, pageIndex, selectId: created.Id);

            if (startComment)
            {
                IsAnnotationsSidebarOpen = true;
                var listItem = tab.DocumentAnnotations.FirstOrDefault(item => item.Id == created.Id);
                if (listItem is not null)
                    BeginEditHighlightComment(listItem);
            }
            return true;
        }
        catch (Exception ex)
        {
            ReportAnnotationError(ex);
            RefreshPageAnnotations(tab, pageIndex, selectId: null);
            return false;
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private static readonly PdfColor NormalSelectionTint = new(59, 130, 246);

    public bool IsNormalMode => HasDocument && !_isAnnotationMode && !_isAreaSelectionMode && !HasPendingImage;

    public bool HasNormalTextAction
        => _activeTab?.Pages.Any(p => p.NormalTextAction is not null) == true;

    public bool HasDraggedNormalTextSelection
        => _activeTab?.Pages.Any(p => p.NormalTextAction is { IsFromHover: false }) == true;

    /// <summary>
    /// No modo normal, detecta se há texto sob o cursor e exibe o destaque suave da linha
    /// com as opções rápidas "Marcar" e "Comentar".
    /// </summary>
    public bool UpdateNormalTextHover(int pageIndex, double xPt, double yPt)
    {
        if (!IsNormalMode || _isBusy || _activeTab is not { } tab || pageIndex < 0 || pageIndex >= tab.Pages.Count)
            return false;

        if (HasDraggedNormalTextSelection)
            return true;

        var hit = tab.Document.HitTestTextAt(pageIndex, xPt, yPt);
        if (!hit.HasTextLayer || hit.Rects.Count == 0)
        {
            ClearNormalTextAction(onlyIfHover: true);
            return false;
        }

        ShowNormalTextAction(tab, pageIndex, hit.Rects, hit.Text, isFromHover: true);
        return true;
    }

    /// <summary>Atualiza a pré-visualização azulada enquanto o usuário arrasta sobre o texto no modo normal.</summary>
    public void PreviewNormalTextDrag(int pageIndex, double startX, double startY, double endX, double endY)
    {
        if (!IsNormalMode || _activeTab is not { } tab || pageIndex < 0 || pageIndex >= tab.Pages.Count)
            return;

        ClearNormalTextAction();
        var selection = tab.Document.SelectText(pageIndex, startX, startY, endX, endY);
        if (selection.HasTextLayer && selection.Rects.Count > 0)
            tab.Pages[pageIndex].SetHighlightPreview(selection.Rects, NormalSelectionTint);
    }

    /// <summary>Finaliza a seleção de texto no modo normal e exibe as opções "Marcar" e "Comentar".</summary>
    public bool CommitNormalTextDrag(int pageIndex, double startX, double startY, double endX, double endY)
    {
        if (!IsNormalMode || _activeTab is not { } tab || pageIndex < 0 || pageIndex >= tab.Pages.Count)
            return false;

        var selection = tab.Document.SelectText(pageIndex, startX, startY, endX, endY);
        if (!selection.HasTextLayer || selection.Rects.Count == 0)
        {
            ClearNormalTextAction();
            return false;
        }

        ShowNormalTextAction(tab, pageIndex, selection.Rects, selection.Text, isFromHover: false);
        return true;
    }

    private void ShowNormalTextAction(
        DocumentTabViewModel tab, int pageIndex, IReadOnlyList<VisualRect> rects, string text, bool isFromHover)
    {
        for (var i = 0; i < tab.Pages.Count; i++)
        {
            if (i == pageIndex) continue;
            tab.Pages[i].ClearHighlightPreview();
            tab.Pages[i].NormalTextAction = null;
        }

        var page = tab.Pages[pageIndex];
        page.SetHighlightPreview(rects, NormalSelectionTint);
        page.NormalTextAction = new NormalTextActionViewModel(
            pageIndex,
            rects,
            text,
            isFromHover,
            page.WidthPoints,
            page.HeightPoints,
            tab.Zoom);
        Raise(nameof(HasNormalTextAction));
        CommandManager.InvalidateRequerySuggested();
    }

    public void ClearNormalTextAction(bool onlyIfHover = false)
    {
        if (_activeTab is not { } tab) return;

        var changed = false;
        foreach (var page in tab.Pages)
        {
            if (page.NormalTextAction is null)
            {
                if (!onlyIfHover && page.HighlightPreview.Count > 0)
                    page.ClearHighlightPreview();
                continue;
            }

            if (onlyIfHover && !page.NormalTextAction.IsFromHover)
                continue;

            page.ClearHighlightPreview();
            page.NormalTextAction = null;
            changed = true;
        }

        if (changed)
        {
            Raise(nameof(HasNormalTextAction));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public async Task<bool> ApplyNormalTextActionAsync(bool startComment)
    {
        if (_activeTab is not { } tab || _isBusy)
            return false;

        var target = tab.Pages.Select(p => p.NormalTextAction).FirstOrDefault(a => a is not null);
        if (target is null)
            return false;

        var color = _annotationColor == PdfColor.Black ? PdfColor.HighlightYellow : _annotationColor;
        ClearNormalTextAction();
        return await CreateHighlightCoreAsync(
            tab,
            target.PageIndex,
            target.Rects,
            color,
            startComment ? string.Empty : target.Text,
            startComment);
    }

    private static (IReadOnlyList<VisualRect> Rects, string Text) ResolveHighlightDrag(
        DocumentTabViewModel tab, int pageIndex, double startX, double startY, double endX, double endY)
    {
        var selection = tab.Document.SelectText(pageIndex, startX, startY, endX, endY);
        if (selection.HasTextLayer && selection.Rects.Count > 0)
            return (selection.Rects, selection.Text);

        // PDF digitalizado ou área sem texto (imagem, gráfico): permite destaque retangular livre ao arrastar.
        var page = tab.Pages[pageIndex];
        var minX = Math.Clamp(Math.Min(startX, endX), 0, page.WidthPoints);
        var maxX = Math.Clamp(Math.Max(startX, endX), 0, page.WidthPoints);
        var minY = Math.Clamp(Math.Min(startY, endY), 0, page.HeightPoints);
        var maxY = Math.Clamp(Math.Max(startY, endY), 0, page.HeightPoints);
        if (maxX - minX < 6)
            return (Array.Empty<VisualRect>(), string.Empty);

        if (maxY - minY < 12)
        {
            var centerY = (minY + maxY) * 0.5;
            minY = Math.Max(0, centerY - 6);
            maxY = Math.Min(page.HeightPoints, minY + 12);
        }

        return (new[] { new VisualRect(minX, minY, maxX, maxY) }, string.Empty);
    }

    private async Task ApplyColorToSelectedHighlightAsync(PdfColor color)
    {
        if (_activeTab is not { } tab || tab.SelectedHighlight is null || _isBusy) return;

        var target = tab.SelectedHighlight;
        if (target.Color == color) return;

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            await tab.Document.UpdateHighlightColorAsync(target.PageIndex, target.Id, color);
            RefreshPageAnnotations(tab, target.PageIndex, selectId: target.Id);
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

    /// <summary>Grava no PDF a nova posição ou largura após arrastar ou redimensionar uma caixa de texto.</summary>
    public async Task<bool> MoveOrResizeAnnotationAsync(
        TextAnnotationViewModel annotation, double newLeft, double newTop, double newWidth)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        if (_activeTab is not { } tab || _isBusy || annotation.PageIndex < 0 || annotation.PageIndex >= tab.Pages.Count)
            return false;

        var page = tab.Pages[annotation.PageIndex];
        const double margin = 4;
        var minWidth = Math.Min(40.0, Math.Max(20.0, page.WidthPoints - 2 * margin));
        var width = Math.Clamp(newWidth, minWidth, Math.Max(minWidth, page.WidthPoints - 2 * margin));
        var left = Math.Clamp(newLeft, margin, Math.Max(margin, page.WidthPoints - width - margin));
        var top = Math.Clamp(newTop, margin, Math.Max(margin, page.HeightPoints - Math.Max(16.0, annotation.Height)));

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var (_, updated) = await tab.Document.UpdateFreeTextAsync(
                annotation.PageIndex, annotation.Id, left, top, width, annotation.Text, annotation.FontSize, annotation.Color);
            RefreshPageAnnotations(tab, annotation.PageIndex, selectId: updated.Id);
            return true;
        }
        catch (Exception ex)
        {
            ReportAnnotationError(ex);
            RefreshPageAnnotations(tab, annotation.PageIndex, selectId: annotation.Id);
            return false;
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Remove do PDF a anotação (texto ou destaque) atualmente selecionada.</summary>
    public async Task<bool> DeleteSelectedAnnotationAsync()
    {
        if (_activeTab is not { } tab || _isBusy) return false;

        int pageIndex;
        string targetId;
        if (tab.SelectedAnnotation is { } textTarget)
        {
            pageIndex = textTarget.PageIndex;
            targetId = textTarget.Id;
            CloseActiveEditorUi(tab);
            SelectAnnotation(tab, null);
        }
        else if (tab.SelectedHighlight is { } highlightTarget)
        {
            pageIndex = highlightTarget.PageIndex;
            targetId = highlightTarget.Id;
            SelectHighlight(tab, null);
        }
        else
        {
            return false;
        }

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            await tab.Document.RemoveAnnotationAsync(pageIndex, targetId);
            RefreshPageAnnotations(tab, pageIndex, selectId: null);
            return true;
        }
        catch (Exception ex)
        {
            ReportAnnotationError(ex);
            RefreshPageAnnotations(tab, pageIndex, selectId: targetId);
            return false;
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Rola o visualizador até a marcação clicada na barra lateral direita e a seleciona.</summary>
    public void NavigateToAnnotation(AnnotationListItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_activeTab is not { } tab || item.PageIndex < 0 || item.PageIndex >= tab.Pages.Count) return;

        var page = tab.Pages[item.PageIndex];
        var annotationOffsetInPage = item.Top * tab.Zoom * PageViewModel.DipPerPoint;
        var marginAbove = Math.Max(40.0, _viewportHeight * 0.25);
        var targetY = Math.Max(0, tab.Layout.ScrollOffsetForPage(item.PageIndex) + annotationOffsetInPage - marginAbove);
        ScrollToOffsetRequested?.Invoke(targetY, CenteredHorizontalOffset(tab));

        if (item.IsHighlight)
        {
            var match = page.Highlights.FirstOrDefault(h => h.Id == item.Id);
            SelectHighlight(tab, match);
        }
        else
        {
            var match = page.Annotations.FirstOrDefault(a => a.Id == item.Id);
            SelectAnnotation(tab, match);
        }
    }

    /// <summary>Remove uma marcação diretamente a partir do botão de excluir na barra lateral direita.</summary>
    public async Task<bool> DeleteAnnotationItemAsync(AnnotationListItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_activeTab is not { } tab || _isBusy || item.PageIndex < 0 || item.PageIndex >= tab.Pages.Count)
            return false;

        if (tab.SelectedAnnotation?.Id == item.Id)
        {
            CloseActiveEditorUi(tab);
            SelectAnnotation(tab, null);
        }
        else if (tab.SelectedHighlight?.Id == item.Id)
        {
            SelectHighlight(tab, null);
        }

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            await tab.Document.RemoveAnnotationAsync(item.PageIndex, item.Id);
            RefreshPageAnnotations(tab, item.PageIndex, selectId: null);
            return true;
        }
        catch (Exception ex)
        {
            ReportAnnotationError(ex);
            RefreshPageAnnotations(tab, item.PageIndex, selectId: null);
            return false;
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task<bool> CommitActiveEditorCoreAsync(DocumentTabViewModel tab)
    {
        if (tab.ActiveEditor is null) return true;

        var editor = tab.ActiveEditor;
        var existingTarget = tab.SelectedAnnotation;
        CloseActiveEditorUi(tab);

        if (string.IsNullOrWhiteSpace(editor.Text))
        {
            if (editor.ExistingAnnotationId is null)
            {
                tab.NotifyUnsavedChangesChanged();
                if (ReferenceEquals(tab, _activeTab))
                {
                    Raise(nameof(HasUnsavedChanges));
                    Raise(nameof(Title));
                }
                return true;
            }

            try
            {
                SelectAnnotation(tab, null);
                await tab.Document.RemoveAnnotationAsync(editor.PageIndex, editor.ExistingAnnotationId);
                RefreshPageAnnotations(tab, editor.PageIndex, selectId: null);
                return true;
            }
            catch (Exception ex)
            {
                ReportAnnotationError(ex);
                RefreshPageAnnotations(tab, editor.PageIndex, selectId: editor.ExistingAnnotationId);
                return false;
            }
        }

        try
        {
            if (editor.ExistingAnnotationId is null)
            {
                await tab.Document.AddFreeTextAsync(
                    editor.PageIndex, editor.Left, editor.Top, editor.Width, editor.Text, editor.FontSize, editor.Color);
                RefreshPageAnnotations(tab, editor.PageIndex, selectId: null);
            }
            else
            {
                var unchanged = existingTarget is not null
                    && string.Equals(editor.Text, existingTarget.Text, StringComparison.Ordinal)
                    && Math.Abs(editor.FontSize - existingTarget.FontSize) < 0.001
                    && editor.Color == existingTarget.Color;
                if (unchanged)
                {
                    tab.NotifyUnsavedChangesChanged();
                    if (ReferenceEquals(tab, _activeTab))
                    {
                        Raise(nameof(HasUnsavedChanges));
                        Raise(nameof(Title));
                    }
                    return true;
                }

                var (_, updated) = await tab.Document.UpdateFreeTextAsync(
                    editor.PageIndex, editor.ExistingAnnotationId,
                    editor.Left, editor.Top, editor.Width, editor.Text, editor.FontSize, editor.Color);
                RefreshPageAnnotations(tab, editor.PageIndex, selectId: updated.Id);
            }

            return true;
        }
        catch (Exception ex)
        {
            ReportAnnotationError(ex);
            tab.NotifyUnsavedChangesChanged();
            if (ReferenceEquals(tab, _activeTab))
            {
                Raise(nameof(HasUnsavedChanges));
                Raise(nameof(Title));
            }
            return false;
        }
    }

    private async Task ApplyStyleToSelectedAnnotationAsync()
    {
        if (_activeTab is not { } tab || tab.SelectedAnnotation is null || _isBusy) return;

        var target = tab.SelectedAnnotation;
        if (target.Color == _annotationColor && Math.Abs(target.FontSize - _annotationFontSize) < 0.001)
            return;

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var (_, updated) = await tab.Document.UpdateFreeTextAsync(
                target.PageIndex, target.Id, target.Left, target.Top, target.Width,
                target.Text, _annotationFontSize, _annotationColor);
            RefreshPageAnnotations(tab, target.PageIndex, selectId: updated.Id);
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

    private void AttachActiveEditor(DocumentTabViewModel tab, PageViewModel page, ActiveTextEditorViewModel editor)
    {
        editor.TextChanged = () =>
        {
            tab.NotifyUnsavedChangesChanged();
            if (ReferenceEquals(tab, _activeTab))
            {
                Raise(nameof(HasUnsavedChanges));
                Raise(nameof(Title));
            }
        };
        tab.ActiveEditor = editor;
        page.ActiveEditor = editor;
        if (ReferenceEquals(tab, _activeTab))
        {
            Raise(nameof(ActiveEditor));
            Raise(nameof(HasActiveEditor));
            Raise(nameof(AnnotationHint));
        }
    }

    private void CloseActiveEditorUi(DocumentTabViewModel tab)
    {
        if (tab.ActiveEditor is null) return;

        var editor = tab.ActiveEditor;
        editor.TextChanged = null;
        tab.ActiveEditor = null;

        if (editor.PageIndex >= 0 && editor.PageIndex < tab.Pages.Count)
            tab.Pages[editor.PageIndex].ActiveEditor = null;
        if (tab.SelectedAnnotation is not null)
            tab.SelectedAnnotation.IsBeingEdited = false;

        if (ReferenceEquals(tab, _activeTab))
        {
            Raise(nameof(ActiveEditor));
            Raise(nameof(HasActiveEditor));
            Raise(nameof(AnnotationHint));
        }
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
        if (_activeTab is not null)
            ReloadAllAnnotations(_activeTab);
    }

    private void ReloadAllAnnotations(DocumentTabViewModel tab)
    {
        try
        {
            var freeTextsByPage = tab.Document.GetAllFreeTextAnnotations();
            var highlightsByPage = tab.Document.GetAllHighlightAnnotations();
            for (var i = 0; i < tab.Pages.Count; i++)
            {
                tab.Pages[i].SetAnnotations(
                    freeTextsByPage.TryGetValue(i, out var textItems) ? textItems : Array.Empty<FreeTextAnnotation>());
                tab.Pages[i].SetHighlights(
                    highlightsByPage.TryGetValue(i, out var highlightItems) ? highlightItems : Array.Empty<HighlightAnnotation>());
            }

            RebuildDocumentAnnotationsList(tab);
            tab.AnnotationsLoaded = true;
        }
        catch (Exception ex)
        {
            ReportAnnotationError(ex);
        }
    }

    private void RefreshPageAnnotations(DocumentTabViewModel tab, int pageIndex, string? selectId)
    {
        if (pageIndex < 0 || pageIndex >= tab.Pages.Count) return;

        var textItems = tab.Document.GetFreeTextAnnotations(pageIndex);
        var highlightItems = tab.Document.GetHighlightAnnotations(pageIndex);
        tab.Pages[pageIndex].SetAnnotations(textItems);
        tab.Pages[pageIndex].SetHighlights(highlightItems);
        RebuildDocumentAnnotationsList(tab);

        if (selectId is null)
        {
            SelectAnnotation(tab, null);
            SelectHighlight(tab, null);
            return;
        }

        var textMatch = tab.Pages[pageIndex].Annotations.FirstOrDefault(a => a.Id == selectId);
        if (textMatch is not null)
        {
            SelectAnnotation(tab, textMatch);
            return;
        }

        var highlightMatch = tab.Pages[pageIndex].Highlights.FirstOrDefault(h => h.Id == selectId);
        SelectHighlight(tab, highlightMatch);
    }

    private void RebuildDocumentAnnotationsList(DocumentTabViewModel tab)
    {
        var items = new List<AnnotationListItemViewModel>();
        for (var i = 0; i < tab.Pages.Count; i++)
        {
            var page = tab.Pages[i];
            var pageItems = new List<AnnotationListItemViewModel>(page.Annotations.Count + page.Highlights.Count);
            foreach (var h in page.Highlights)
            {
                var replies = h.Replies
                    .Select(r => new AnnotationReplyViewModel(r.Id, r.Author, r.Text, r.CreatedAt))
                    .ToArray();
                var reactionGroups = GroupReactions(h.Reactions);
                pageItems.Add(new AnnotationListItemViewModel(
                    h.Id,
                    i,
                    h.Top,
                    isHighlight: true,
                    h.Text,
                    h.Color,
                    h.Author,
                    h.ModifiedAt,
                    h.IsResolved,
                    h.ResolvedBy,
                    replies,
                    reactionGroups));
            }
            foreach (var a in page.Annotations)
                pageItems.Add(new AnnotationListItemViewModel(a.Id, i, a.Top, isHighlight: false, a.Text, a.Color));
            pageItems.Sort((x, y) => x.Top.CompareTo(y.Top));
            items.AddRange(pageItems);
        }

        tab.DocumentAnnotations.Clear();
        foreach (var item in items)
            tab.DocumentAnnotations.Add(item);

        SyncSidebarSelection(tab);

        if (ReferenceEquals(tab, _activeTab))
        {
            Raise(nameof(DocumentAnnotations));
            Raise(nameof(HasDocumentAnnotations));
            Raise(nameof(AnnotationsSummary));
        }
    }

    private IReadOnlyList<AnnotationReactionGroupViewModel> GroupReactions(IReadOnlyList<AnnotationReaction> reactions)
    {
        if (reactions.Count == 0)
            return Array.Empty<AnnotationReactionGroupViewModel>();

        return reactions
            .GroupBy(r => r.Emoji, StringComparer.Ordinal)
            .Select(g =>
            {
                var isMine = g.Any(r => IsCurrentUser(r.Author, r.AuthorId));
                var names = g.Select(r => r.Author).Distinct(StringComparer.OrdinalIgnoreCase);
                var tooltip = string.Join(", ", names);
                return new AnnotationReactionGroupViewModel(g.Key, g.Count(), isMine, tooltip);
            })
            .ToArray();
    }

    private bool IsCurrentUser(string author, string? authorId)
    {
        if (!string.IsNullOrWhiteSpace(authorId))
            return string.Equals(authorId, _userProfile.AuthorId, StringComparison.Ordinal);

        return string.Equals(author.Trim(), _userProfile.DisplayName, StringComparison.OrdinalIgnoreCase);
    }

    public void BeginEditHighlightComment(AnnotationListItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!item.IsHighlight) return;

        item.DraftCommentText = item.RawText.Trim();
        item.IsEditingComment = true;
    }

    public void CancelEditHighlightComment(AnnotationListItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.DraftCommentText = item.RawText.Trim();
        item.IsEditingComment = false;
    }

    public async Task<bool> SaveHighlightCommentAsync(AnnotationListItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_activeTab is not { } tab || _isBusy || !item.IsHighlight)
            return false;

        var comment = item.DraftCommentText?.Trim() ?? string.Empty;
        item.IsEditingComment = false;

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            await tab.Document.UpdateHighlightCommentAsync(
                item.PageIndex,
                item.Id,
                comment,
                _userProfile.DisplayName,
                _userProfile.AuthorId);
            RefreshPageAnnotations(tab, item.PageIndex, selectId: item.Id);
            return true;
        }
        catch (Exception ex)
        {
            ReportAnnotationError(ex);
            return false;
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public void BeginReplyHighlight(AnnotationListItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!item.IsHighlight) return;

        item.DraftReplyText = string.Empty;
        item.IsReplying = true;
    }

    public void CancelReplyHighlight(AnnotationListItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.DraftReplyText = string.Empty;
        item.IsReplying = false;
    }

    public async Task<bool> SaveHighlightReplyAsync(AnnotationListItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_activeTab is not { } tab || _isBusy || !item.IsHighlight)
            return false;

        var replyText = item.DraftReplyText?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(replyText))
        {
            item.IsReplying = false;
            return false;
        }

        item.IsReplying = false;
        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            await tab.Document.AddHighlightReplyAsync(
                item.PageIndex,
                item.Id,
                replyText,
                _userProfile.DisplayName,
                _userProfile.AuthorId);
            RefreshPageAnnotations(tab, item.PageIndex, selectId: item.Id);
            return true;
        }
        catch (Exception ex)
        {
            ReportAnnotationError(ex);
            return false;
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public async Task<bool> ToggleHighlightResolvedAsync(AnnotationListItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_activeTab is not { } tab || _isBusy || !item.IsHighlight)
            return false;

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            await tab.Document.SetHighlightResolvedAsync(
                item.PageIndex,
                item.Id,
                !item.IsResolved,
                _userProfile.DisplayName,
                _userProfile.AuthorId);
            RefreshPageAnnotations(tab, item.PageIndex, selectId: item.Id);
            return true;
        }
        catch (Exception ex)
        {
            ReportAnnotationError(ex);
            return false;
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public async Task<bool> ToggleHighlightReactionAsync(AnnotationListItemViewModel item, string emoji)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_activeTab is not { } tab || _isBusy || !item.IsHighlight || string.IsNullOrWhiteSpace(emoji))
            return false;

        item.IsReactionPickerOpen = false;
        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            await tab.Document.ToggleHighlightReactionAsync(
                item.PageIndex,
                item.Id,
                emoji,
                _userProfile.DisplayName,
                _userProfile.AuthorId);
            RefreshPageAnnotations(tab, item.PageIndex, selectId: item.Id);
            return true;
        }
        catch (Exception ex)
        {
            ReportAnnotationError(ex);
            return false;
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public void BeginEditAuthorName()
    {
        DraftAuthorName = _userProfile.DisplayName;
        IsEditingAuthorName = true;
    }

    public void CancelEditAuthorName()
    {
        DraftAuthorName = _userProfile.DisplayName;
        IsEditingAuthorName = false;
    }

    public void SaveAuthorName()
    {
        _userProfile = _userProfileStore.SaveDisplayName(_draftAuthorName);
        DraftAuthorName = _userProfile.DisplayName;
        IsEditingAuthorName = false;
        Raise(nameof(CurrentAuthorName));

        if (_activeTab is { } tab)
            RebuildDocumentAnnotationsList(tab);
    }

    private static void SyncSidebarSelection(DocumentTabViewModel tab)
    {
        var selectedId = tab.SelectedAnnotation?.Id ?? tab.SelectedHighlight?.Id;
        foreach (var item in tab.DocumentAnnotations)
            item.IsSelected = selectedId is not null && item.Id == selectedId;
    }

    private void ReportAnnotationError(Exception ex)
    {
        var reason = ex is PdfEditException ? ex.Message : $"Erro inesperado: {ex.Message}";
        ErrorOccurred?.Invoke($"Não foi possível editar a anotação.\n\n{reason}");
    }

    /// <summary>Anexa um <see cref="EditableDocument"/> já aberto em memória como uma nova aba e a torna ativa.</summary>
    public void AttachDocument(EditableDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var wasEmpty = _tabs.Count == 0;
        var tab = new DocumentTabViewModel(document, () => _dpiScale);
        document.Changed += OnDocumentChanged;
        document.Saved += OnDocumentSaved;

        // Ao abrir o primeiro documento a barra de miniaturas e a barra de abas aparecem e reduzem a área visível,
        // então o ajuste à largura espera a janela medir a área já com elas (próximo SetViewport).
        // Também espera quando a janela ainda não mediu nada.
        tab.PendingInitialFit = wasEmpty || _viewportWidth <= 0;
        if (!tab.PendingInitialFit && tab.Pages.Count > 0)
            tab.Zoom = PageLayout.InitialZoom(_viewportWidth, tab.Pages[0].WidthPoints);

        foreach (var page in tab.Pages)
            page.ApplyZoom(tab.Zoom);
        Relayout(tab);

        if (_isAnnotationMode || _isAnnotationsSidebarOpen)
            ReloadAllAnnotations(tab);

        CancelRecentThumbnails();
        if (!string.IsNullOrWhiteSpace(document.FilePath))
            RecordRecentFile(document.FilePath);

        _tabs.Add(tab);
        SetActiveTab(tab);
    }

    private void SetActiveTab(DocumentTabViewModel? newTab)
    {
        if (ReferenceEquals(_activeTab, newTab)) return;

        if (_activeTab is { } oldTab)
        {
            oldTab.IsActive = false;
            oldTab.DeactivateAllPages();
        }

        _activeTab = newTab;
        _skipNextCurrentPageUpdate = false;

        if (newTab is not null)
        {
            newTab.IsActive = true;
            if ((_isAnnotationMode || _isAnnotationsSidebarOpen) && !newTab.AnnotationsLoaded)
                ReloadAllAnnotations(newTab);
            if (newTab.SelectedAnnotation is { } selected)
                SyncStyleFrom(selected.Color, selected.FontSize);
            else if (newTab.SelectedHighlight is { } selectedHighlight)
                AnnotationColor = selectedHighlight.Color;
        }

        Raise(nameof(ActiveTab));
        Raise(nameof(Document));
        Raise(nameof(Pages));
        Raise(nameof(FilePath));
        Raise(nameof(HasDocument));
        Raise(nameof(HasUnsavedChanges));
        Raise(nameof(CanUndo));
        Raise(nameof(CanRedo));
        Raise(nameof(IsSidebarShown));
        Raise(nameof(IsAnnotationsSidebarShown));
        Raise(nameof(IsAnnotationBarShown));
        Raise(nameof(IsAreaSelectionActive));
        Raise(nameof(Title));
        Raise(nameof(Zoom));
        Raise(nameof(ZoomText));
        Raise(nameof(CurrentPageIndex));
        Raise(nameof(PageIndicator));
        Raise(nameof(SelectedAnnotation));
        Raise(nameof(HasSelectedAnnotation));
        Raise(nameof(SelectedHighlight));
        Raise(nameof(HasSelectedHighlight));
        Raise(nameof(DocumentAnnotations));
        Raise(nameof(HasDocumentAnnotations));
        Raise(nameof(AnnotationsSummary));
        Raise(nameof(ActiveEditor));
        Raise(nameof(HasActiveEditor));
        Raise(nameof(AreaSelection));
        Raise(nameof(HasAreaSelection));
        Raise(nameof(PendingImage));
        Raise(nameof(HasPendingImage));
        Raise(nameof(AnnotationHint));
        CommandManager.InvalidateRequerySuggested();

        if (newTab is not null)
        {
            ScrollToOffsetRequested?.Invoke(newTab.ScrollOffset, CenteredHorizontalOffset(newTab));
            if (!newTab.PendingInitialFit)
                SyncVisiblePages(newTab, force: true); // com o ajuste pendente, as páginas visíveis são ativadas depois dele
        }
        else
        {
            _ = LoadRecentThumbnailsAsync();
        }
    }

    // ---- Atualização incremental após edição ----

    private void OnDocumentChanged(object? sender, DocumentChangedEventArgs e)
    {
        if (sender is not EditableDocument doc) return;
        var tab = _tabs.FirstOrDefault(t => ReferenceEquals(t.Document, doc));
        if (tab is null) return;

        ApplyDocumentChange(tab, e.Change);
    }

    private void OnDocumentSaved(object? sender, EventArgs e)
    {
        if (sender is not EditableDocument doc) return;
        var tab = _tabs.FirstOrDefault(t => ReferenceEquals(t.Document, doc));
        if (tab is null) return;

        tab.FilePath = doc.FilePath;
        tab.NotifyUnsavedChangesChanged();
        if (!string.IsNullOrWhiteSpace(doc.FilePath))
            RecordRecentFile(doc.FilePath);

        if (ReferenceEquals(tab, _activeTab))
        {
            Raise(nameof(FilePath));
            Raise(nameof(HasUnsavedChanges));
            Raise(nameof(Title));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private void ApplyDocumentChange(DocumentTabViewModel tab, DocumentChange change)
    {
        var newSizes = tab.Document.PageSizes;
        var modifiedSet = change.ModifiedIndexes.Count > 0 ? new HashSet<int>(change.ModifiedIndexes) : null;
        var isActive = ReferenceEquals(tab, _activeTab);

        // Evita que ajustes intermediários da seleção da ListBox durante a mutação da coleção
        // disparem rolagens indesejadas.
        _updatingCurrentFromScroll = true;
        try
        {
            ReconcilePages(tab, change, newSizes, modifiedSet);

            Relayout(tab);

            if (_viewportHeight > 0)
            {
                tab.ScrollOffset = Math.Clamp(tab.ScrollOffset, 0, tab.Layout.MaxScrollOffset(_viewportHeight));
                tab.CurrentPageIndex = tab.Layout.PageAtAnchor(tab.ScrollOffset, _viewportHeight);
            }
            else
            {
                tab.ScrollOffset = Math.Max(0, tab.ScrollOffset);
                tab.CurrentPageIndex = Math.Clamp(tab.CurrentPageIndex, 0, Math.Max(0, tab.Pages.Count - 1));
            }
        }
        finally
        {
            _updatingCurrentFromScroll = false;
        }

        if (tab.AreaSelection is { } area)
        {
            var stillPresent = area.PageIndex >= 0
                && area.PageIndex < tab.Pages.Count
                && ReferenceEquals(tab.Pages[area.PageIndex].AreaSelection, area);
            if (!stillPresent || (modifiedSet is not null && modifiedSet.Contains(area.PageIndex)))
                ClearAreaSelection(tab);
        }

        if (tab.PendingImage is { } pending)
        {
            var stillPresent = pending.PageIndex >= 0
                && pending.PageIndex < tab.Pages.Count
                && ReferenceEquals(tab.Pages[pending.PageIndex].PendingImage, pending);
            if (!stillPresent || (modifiedSet is not null && modifiedSet.Contains(pending.PageIndex)))
                ClearPendingImage(tab);
        }

        if (_isAnnotationMode || _isAnnotationsSidebarOpen)
        {
            var selectedTextId = tab.SelectedAnnotation?.Id;
            var selectedHighlightId = tab.SelectedHighlight?.Id;
            ReloadAllAnnotations(tab);
            if (selectedTextId is not null)
            {
                var match = tab.Pages
                    .SelectMany(p => p.Annotations)
                    .FirstOrDefault(a => a.Id == selectedTextId);
                SelectAnnotation(tab, match);
            }
            else if (selectedHighlightId is not null)
            {
                var match = tab.Pages
                    .SelectMany(p => p.Highlights)
                    .FirstOrDefault(h => h.Id == selectedHighlightId);
                SelectHighlight(tab, match);
            }
        }
        else
        {
            tab.AnnotationsLoaded = false;
        }

        tab.NotifyUnsavedChangesChanged();

        if (isActive)
        {
            Raise(nameof(HasUnsavedChanges));
            Raise(nameof(CanUndo));
            Raise(nameof(CanRedo));
            Raise(nameof(Title));
            Raise(nameof(CurrentPageIndex));
            Raise(nameof(PageIndicator));
            CommandManager.InvalidateRequerySuggested();

            SyncVisiblePages(tab, force: true);

            ScrollToOffsetRequested?.Invoke(tab.ScrollOffset, null);
        }
    }

    private static void ReconcilePages(
        DocumentTabViewModel tab,
        DocumentChange change,
        IReadOnlyList<PdfPageSize> newSizes,
        HashSet<int>? modifiedSet)
    {
        var pages = tab.Pages;
        var oldPages = pages.ToArray();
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
                    vm.UpdatePage(i, newSizes[i], tab.Zoom);
                else
                    vm.SetIndex(i);
            }
            else
            {
                vm = new PageViewModel(i, newSizes[i], tab);
                vm.ApplyZoom(tab.Zoom);
            }

            target[i] = vm;
            keep.Add(vm);
        }

        for (var i = pages.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(pages[i]))
            {
                pages[i].Shutdown();
                pages.RemoveAt(i);
            }
        }

        for (var i = 0; i < target.Length; i++)
        {
            if (i < pages.Count && ReferenceEquals(pages[i], target[i]))
                continue;

            var existingIndex = -1;
            if (change.NewToOldPageMap[i] >= 0)
            {
                for (var j = i + 1; j < pages.Count; j++)
                {
                    if (ReferenceEquals(pages[j], target[i]))
                    {
                        existingIndex = j;
                        break;
                    }
                }
            }

            if (existingIndex >= 0)
                pages.Move(existingIndex, i);
            else
                pages.Insert(i, target[i]);
        }
    }

    // ---- Área visível ----

    /// <summary>A janela chama quando a rolagem ou o tamanho da área das páginas muda.</summary>
    public void SetViewport(double verticalOffset, double viewportWidth, double viewportHeight)
    {
        _viewportWidth = viewportWidth;
        _viewportHeight = viewportHeight;

        if (_activeTab is not { } tab) return;

        tab.ScrollOffset = verticalOffset;

        if (tab.PendingInitialFit && _viewportWidth > 0 && tab.Pages.Count > 0)
        {
            tab.PendingInitialFit = false;
            SetZoom(PageLayout.InitialZoom(_viewportWidth, tab.Pages[0].WidthPoints), keepAnchor: false);
        }

        SyncVisiblePages(tab, force: false);

        if (_skipNextCurrentPageUpdate)
            _skipNextCurrentPageUpdate = false; // acabamos de rolar a pedido do usuário: mantém a página escolhida
        else
            UpdateCurrentPageFromScroll(tab);

        SyncAreaSelectionViewport(tab);
    }

    private void SyncVisiblePages(DocumentTabViewModel tab, bool force)
    {
        if (tab.Pages.Count == 0)
        {
            tab.ActiveFirst = -1;
            tab.ActiveLast = -2;
            return;
        }

        var (first, last) = tab.Layout.ActiveRange(tab.ScrollOffset, _viewportHeight);

        if (force)
        {
            for (var i = 0; i < tab.Pages.Count; i++)
            {
                if (i >= first && i <= last)
                    tab.Pages[i].ActivatePage();
                else
                    tab.Pages[i].DeactivatePage();
            }

            tab.ActiveFirst = first;
            tab.ActiveLast = last;
            return;
        }

        if (first == tab.ActiveFirst && last == tab.ActiveLast) return;

        for (var i = tab.ActiveFirst; i <= tab.ActiveLast; i++)
            if ((i < first || i > last) && i >= 0 && i < tab.Pages.Count)
                tab.Pages[i].DeactivatePage();

        for (var i = first; i <= last; i++)
            if (i < tab.ActiveFirst || i > tab.ActiveLast)
                tab.Pages[i].ActivatePage();

        tab.ActiveFirst = first;
        tab.ActiveLast = last;
    }

    private void UpdateCurrentPageFromScroll(DocumentTabViewModel tab)
    {
        if (tab.Pages.Count == 0) return;

        var index = tab.Layout.PageAtAnchor(tab.ScrollOffset, _viewportHeight);
        _updatingCurrentFromScroll = true;
        try { CurrentPageIndex = index; }
        finally { _updatingCurrentFromScroll = false; }
    }

    // ---- Seleção de área ----

    /// <summary>
    /// Define ou atualiza o retângulo de seleção de área (coordenadas em pontos do PDF) na página indicada.
    /// Garante que apenas uma página do documento ativo tenha seleção por vez.
    /// </summary>
    public void UpdateAreaSelection(
        int pageIndex,
        double leftPoints,
        double topPoints,
        double widthPoints,
        double heightPoints,
        bool isDragging = true,
        bool isResizing = false)
    {
        if (_activeTab is not { } tab || pageIndex < 0 || pageIndex >= tab.Pages.Count) return;

        var page = tab.Pages[pageIndex];
        var left = Math.Clamp(leftPoints, 0, page.WidthPoints);
        var top = Math.Clamp(topPoints, 0, page.HeightPoints);
        var right = Math.Clamp(leftPoints + Math.Max(0, widthPoints), left, page.WidthPoints);
        var bottom = Math.Clamp(topPoints + Math.Max(0, heightPoints), top, page.HeightPoints);
        var width = right - left;
        var height = bottom - top;

        if (tab.AreaSelection is { } current && current.PageIndex == pageIndex)
        {
            current.UpdateBounds(left, top, width, height, page.WidthPoints, page.HeightPoints, isDragging, isResizing);
            current.UpdateViewport(tab.ScrollOffset, _viewportHeight, page.Top);
            return;
        }

        if (tab.AreaSelection is { } previous && previous.PageIndex >= 0 && previous.PageIndex < tab.Pages.Count)
            tab.Pages[previous.PageIndex].AreaSelection = null;

        var selection = new PageAreaSelectionViewModel(
            pageIndex,
            left,
            top,
            width,
            height,
            page.WidthPoints,
            page.HeightPoints,
            tab.Zoom,
            tab.ScrollOffset,
            _viewportHeight,
            page.Top,
            isDragging,
            isResizing);
        tab.AreaSelection = selection;
        page.AreaSelection = selection;

        Raise(nameof(AreaSelection));
        Raise(nameof(HasAreaSelection));
        Raise(nameof(IsAreaSelectionActive));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Devolve o canto oposto (âncora fixa durante o redimensionamento) em pontos do PDF.</summary>
    public static (double X, double Y) GetOppositeCorner(PageAreaSelectionViewModel selection, AreaResizeCorner corner)
        => corner switch
        {
            AreaResizeCorner.TopLeft => (selection.Left + selection.Width, selection.Top + selection.Height),
            AreaResizeCorner.TopRight => (selection.Left, selection.Top + selection.Height),
            AreaResizeCorner.BottomLeft => (selection.Left + selection.Width, selection.Top),
            AreaResizeCorner.BottomRight => (selection.Left, selection.Top),
            _ => throw new ArgumentOutOfRangeException(nameof(corner)),
        };

    /// <summary>Redimensiona a seleção de área mantendo o canto oposto fixo.</summary>
    public void ResizeAreaSelection(
        int pageIndex,
        double anchorXPoints,
        double anchorYPoints,
        double currentXPoints,
        double currentYPoints,
        bool isDragging = true)
    {
        if (_activeTab is not { } tab || pageIndex < 0 || pageIndex >= tab.Pages.Count) return;

        var page = tab.Pages[pageIndex];
        var anchorX = Math.Clamp(anchorXPoints, 0, page.WidthPoints);
        var anchorY = Math.Clamp(anchorYPoints, 0, page.HeightPoints);
        var currentX = Math.Clamp(currentXPoints, 0, page.WidthPoints);
        var currentY = Math.Clamp(currentYPoints, 0, page.HeightPoints);

        var left = Math.Min(anchorX, currentX);
        var top = Math.Min(anchorY, currentY);
        var width = Math.Abs(currentX - anchorX);
        var height = Math.Abs(currentY - anchorY);

        UpdateAreaSelection(pageIndex, left, top, width, height, isDragging, isResizing: isDragging);
    }

    private void SyncAreaSelectionViewport(DocumentTabViewModel tab)
    {
        if (tab.AreaSelection is { } area && area.PageIndex >= 0 && area.PageIndex < tab.Pages.Count)
            area.UpdateViewport(tab.ScrollOffset, _viewportHeight, tab.Pages[area.PageIndex].Top);
        if (tab.PendingImage is { } pending && pending.PageIndex >= 0 && pending.PageIndex < tab.Pages.Count)
            pending.UpdateViewport(tab.ScrollOffset, _viewportHeight, tab.Pages[pending.PageIndex].Top);
    }

    /// <summary>Conclui o arrasto da seleção de área, descartando cliques acidentais muito pequenos.</summary>
    public void FinishAreaSelection(double minDisplaySize = 4.0)
    {
        if (_activeTab?.AreaSelection is not { } area) return;

        if (area.DisplayWidth < minDisplaySize || area.DisplayHeight < minDisplaySize)
        {
            ClearAreaSelection();
            return;
        }

        area.IsDragging = false;
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Remove a seleção de área atual da aba ativa.</summary>
    public void ClearAreaSelection()
    {
        if (_activeTab is not { } tab) return;
        ClearAreaSelection(tab);
    }

    private void ClearAreaSelection(DocumentTabViewModel tab)
    {
        if (tab.AreaSelection is not { } area) return;

        if (area.PageIndex >= 0 && area.PageIndex < tab.Pages.Count)
            tab.Pages[area.PageIndex].AreaSelection = null;
        tab.AreaSelection = null;

        if (ReferenceEquals(tab, _activeTab))
        {
            Raise(nameof(AreaSelection));
            Raise(nameof(HasAreaSelection));
            Raise(nameof(IsAreaSelectionActive));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>
    /// Renderiza a área selecionada em alta resolução e envia a imagem para a área de transferência
    /// através de <see cref="CopyImageToClipboard"/>.
    /// </summary>
    public async Task<bool> CopySelectedAreaAsync()
    {
        if (_activeTab is not { } tab || tab.AreaSelection is not { } area || _isBusy)
            return false;
        if (area.Width <= 0 || area.Height <= 0)
            return false;

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var displayScale = tab.Zoom * PageViewModel.DipPerPoint * _dpiScale;
            var scale = Math.Max(displayScale, AreaCopyMinDpi / 72.0);
            var bitmap = await tab.Images.RenderAreaAsync(
                area.PageIndex, area.Left, area.Top, area.Width, area.Height, scale);

            CopyImageToClipboard?.Invoke(bitmap);
            ClearAreaSelection(tab);
            StatusNotificationRequested?.Invoke("Área copiada como imagem para a área de transferência.");
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ErrorOccurred?.Invoke($"Não foi possível copiar a área selecionada.\n\n{ex.Message}");
            return false;
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    // ---- Inserção de imagem na página atual ----

    /// <summary>Pede ao usuário um arquivo de imagem e inicia o posicionamento sobre a página atual.</summary>
    public async Task<bool> BeginInsertImageFromFileAsync()
    {
        if (_activeTab is null || _isBusy || PickImageFromFile is null) return false;

        try
        {
            var data = PickImageFromFile();
            if (data is null) return false;
            return await BeginPlaceImageAsync(data);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ErrorOccurred?.Invoke($"Não foi possível carregar a imagem.\n\n{ex.Message}");
            return false;
        }
    }

    /// <summary>Lê uma imagem da área de transferência e inicia o posicionamento sobre a página atual.</summary>
    public async Task<bool> BeginInsertImageFromClipboardAsync()
    {
        if (_activeTab is null || _isBusy || ReadImageFromClipboard is null) return false;

        try
        {
            var data = ReadImageFromClipboard();
            if (data is null)
            {
                StatusNotificationRequested?.Invoke("Nenhuma imagem na área de transferência.");
                return false;
            }

            return await BeginPlaceImageAsync(data);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ErrorOccurred?.Invoke($"Não foi possível ler a imagem da área de transferência.\n\n{ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Coloca <paramref name="data"/> sobre a página atual para o usuário mover e redimensionar antes de gravar.
    /// Se já houver uma imagem pendente, conclui a inserção dela antes de posicionar a nova.
    /// </summary>
    public async Task<bool> BeginPlaceImageAsync(PendingImageData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (_activeTab is not { } tab || _isBusy || tab.Pages.Count == 0) return false;

        if (tab.PendingImage is not null)
        {
            _isBusy = true;
            CommandManager.InvalidateRequerySuggested();
            try
            {
                if (!await CommitPendingImageCoreAsync(tab))
                    return false;
            }
            finally
            {
                _isBusy = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        if (tab.ActiveEditor is not null)
            CancelActiveEditor(tab);
        if (_isAnnotationMode)
            IsAnnotationMode = false;
        if (_isAreaSelectionMode)
            IsAreaSelectionMode = false;
        ClearAreaSelection(tab);

        var pageIndex = Math.Clamp(tab.CurrentPageIndex, 0, tab.Pages.Count - 1);
        var page = tab.Pages[pageIndex];

        var naturalWidth = data.PixelWidth > 0 ? data.PixelWidth * 72.0 / 96.0 : 200.0;
        var naturalHeight = data.PixelHeight > 0 ? data.PixelHeight * 72.0 / 96.0 : 200.0;

        var maxWidth = page.WidthPoints * 0.6;
        var maxHeight = page.HeightPoints * 0.6;
        var fitScale = Math.Min(1.0, Math.Min(maxWidth / naturalWidth, maxHeight / naturalHeight));
        var width = Math.Max(Math.Min(24.0, page.WidthPoints), naturalWidth * fitScale);
        var height = Math.Max(Math.Min(24.0, page.HeightPoints), naturalHeight * fitScale);
        if (width > page.WidthPoints || height > page.HeightPoints)
        {
            var clampScale = Math.Min(page.WidthPoints / width, page.HeightPoints / height);
            width *= clampScale;
            height *= clampScale;
        }

        var left = Math.Max(0, (page.WidthPoints - width) / 2.0);

        var displayScale = tab.Zoom * PageViewModel.DipPerPoint;
        var visibleTop = _viewportHeight > 0 && displayScale > 0
            ? Math.Clamp((tab.ScrollOffset - page.Top) / displayScale, 0, page.HeightPoints)
            : 0;
        var visibleBottom = _viewportHeight > 0 && displayScale > 0
            ? Math.Clamp((tab.ScrollOffset + _viewportHeight - page.Top) / displayScale, 0, page.HeightPoints)
            : page.HeightPoints;
        var centerY = visibleBottom > visibleTop + height
            ? (visibleTop + visibleBottom) / 2.0
            : page.HeightPoints / 2.0;
        var top = Math.Clamp(centerY - height / 2.0, 0, Math.Max(0, page.HeightPoints - height));

        var placement = new PageImagePlacementViewModel(
            pageIndex,
            data.PdfImageBytes,
            data.PreviewImage,
            left,
            top,
            width,
            height,
            page.WidthPoints,
            page.HeightPoints,
            tab.Zoom,
            tab.ScrollOffset,
            _viewportHeight,
            page.Top);

        tab.PendingImage = placement;
        page.PendingImage = placement;
        tab.NotifyUnsavedChangesChanged();

        Raise(nameof(PendingImage));
        Raise(nameof(HasPendingImage));
        Raise(nameof(HasUnsavedChanges));
        Raise(nameof(Title));
        CommandManager.InvalidateRequerySuggested();
        StatusNotificationRequested?.Invoke("Posicione a imagem e clique em \"Inserir imagem\" (Enter) para concluir.");
        return true;
    }

    /// <summary>Move a imagem pendente dentro dos limites da página.</summary>
    public void MovePendingImage(double newLeftPoints, double newTopPoints, bool isDragging)
    {
        if (_activeTab?.PendingImage is not { } pending) return;
        if (pending.PageIndex < 0 || pending.PageIndex >= _activeTab.Pages.Count) return;

        var page = _activeTab.Pages[pending.PageIndex];
        var left = Math.Clamp(newLeftPoints, 0, Math.Max(0, page.WidthPoints - pending.Width));
        var top = Math.Clamp(newTopPoints, 0, Math.Max(0, page.HeightPoints - pending.Height));
        pending.UpdateBounds(left, top, pending.Width, pending.Height, isDragging);
    }

    /// <summary>Redimensiona a imagem pendente a partir de um canto mantendo a proporção.</summary>
    public void ResizePendingImage(AreaResizeCorner corner, double currentXPoints, double currentYPoints, bool isDragging)
    {
        if (_activeTab?.PendingImage is not { } pending) return;
        pending.ResizeFromCorner(corner, currentXPoints, currentYPoints, isDragging);
    }

    /// <summary>Conclui o arrasto ou redimensionamento da imagem pendente.</summary>
    public void FinishPendingImageGesture()
    {
        if (_activeTab?.PendingImage is not { } pending) return;
        pending.IsDragging = false;
    }

    /// <summary>Grava a imagem pendente na página atual do PDF e fecha a camada de posicionamento.</summary>
    public async Task<bool> CommitPendingImageAsync()
    {
        if (_activeTab is not { } tab || tab.PendingImage is null || _isBusy)
            return false;

        _isBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            return await CommitPendingImageCoreAsync(tab);
        }
        finally
        {
            _isBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task<bool> CommitPendingImageCoreAsync(DocumentTabViewModel tab)
    {
        if (tab.PendingImage is not { } pending)
            return true;

        try
        {
            var pageIndex = pending.PageIndex;
            var imageBytes = pending.PdfImageBytes;
            var left = pending.Left;
            var top = pending.Top;
            var width = pending.Width;
            var height = pending.Height;

            await tab.Document.InsertImageAsync(pageIndex, imageBytes, left, top, width, height);
            ClearPendingImage(tab);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var reason = ex is PdfEditException ? ex.Message : $"Erro inesperado: {ex.Message}";
            ErrorOccurred?.Invoke($"Não foi possível inserir a imagem.\n\n{reason}");
            return false;
        }
    }

    /// <summary>Cancela a inserção da imagem pendente sem alterar o PDF.</summary>
    public void CancelPendingImage()
    {
        if (_activeTab is not { } tab) return;
        ClearPendingImage(tab);
    }

    private void ClearPendingImage(DocumentTabViewModel tab)
    {
        if (tab.PendingImage is not { } pending) return;

        if (pending.PageIndex >= 0 && pending.PageIndex < tab.Pages.Count)
            tab.Pages[pending.PageIndex].PendingImage = null;
        tab.PendingImage = null;
        tab.NotifyUnsavedChangesChanged();

        if (ReferenceEquals(tab, _activeTab))
        {
            Raise(nameof(PendingImage));
            Raise(nameof(HasPendingImage));
            Raise(nameof(HasUnsavedChanges));
            Raise(nameof(Title));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    // ---- Zoom ----

    public void ZoomIn() => SetZoom(PageLayout.NextZoomStep(Zoom));

    public void ZoomOut() => SetZoom(PageLayout.PreviousZoomStep(Zoom));

    /// <summary>Ajusta o zoom para a largura da página atual caber na área visível.</summary>
    public void FitWidth()
    {
        if (_activeTab is not { } tab || tab.Pages.Count == 0 || _viewportWidth <= 0) return;
        SetZoom(PageLayout.FitWidthZoom(_viewportWidth, tab.Pages[tab.CurrentPageIndex].WidthPoints));
    }

    /// <summary>Muda o zoom mantendo, se possível, o mesmo ponto do documento na área visível.</summary>
    public void SetZoom(double zoom, bool keepAnchor = true)
    {
        if (_activeTab is not { } tab || tab.Pages.Count == 0) return;

        zoom = Math.Clamp(zoom, PageLayout.MinZoom, PageLayout.MaxZoom);
        if (Math.Abs(zoom - tab.Zoom) < 0.0001) return;

        var anchor = tab.Layout.AnchorAt(tab.ScrollOffset, _viewportHeight);

        tab.Zoom = zoom;
        foreach (var page in tab.Pages)
            page.ApplyZoom(zoom);
        Relayout(tab);

        Raise(nameof(Zoom));
        Raise(nameof(ZoomText));

        tab.ScrollOffset = keepAnchor ? tab.Layout.ScrollOffsetForAnchor(anchor, _viewportHeight) : 0;

        SyncAreaSelectionViewport(tab);
        SyncVisiblePages(tab, force: false);
        ScrollToOffsetRequested?.Invoke(tab.ScrollOffset, CenteredHorizontalOffset(tab));
    }

    private static void Relayout(DocumentTabViewModel tab)
    {
        tab.Layout.Arrange(tab.Pages.Select(page => (page.DisplayWidth, page.DisplayHeight)).ToArray());
        for (var i = 0; i < tab.Pages.Count; i++)
            tab.Pages[i].Top = tab.Layout.Tops[i];
    }

    private double CenteredHorizontalOffset(DocumentTabViewModel tab)
        => tab.Layout.CenteredHorizontalOffset(_viewportWidth);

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

    private void DisposeTab(DocumentTabViewModel tab)
    {
        tab.Document.Changed -= OnDocumentChanged;
        tab.Document.Saved -= OnDocumentSaved;
        tab.Dispose();
    }

    public void Dispose()
    {
        CancelRecentThumbnails();
        _activeTab = null;
        var tabs = _tabs.ToArray();
        _tabs.Clear();
        foreach (var tab in tabs)
            DisposeTab(tab);
    }
}
