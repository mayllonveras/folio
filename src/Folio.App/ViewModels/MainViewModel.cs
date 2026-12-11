using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Folio.App.Infrastructure;
using Folio.App.Services;
using Folio.Core;

namespace Folio.App.ViewModels;

/// <summary>Escolha do usuário ao fechar ou trocar um documento com alterações pendentes.</summary>
public enum UnsavedChangesChoice
{
    Save,
    Discard,
    Cancel,
}

/// <summary>
/// Estado da janela principal: documento aberto, lista de páginas, zoom e página atual.
/// Não conhece controles WPF: a janela informa o tamanho da área visível e a rolagem
/// (<see cref="SetViewport"/>) e executa os pedidos de rolagem (<see cref="ScrollToOffsetRequested"/>).
/// </summary>
public sealed class MainViewModel : ObservableObject, IPageImageProvider, IDisposable
{
    /// <summary>Espaço entre páginas e acima da primeira, em unidades independentes de dispositivo.</summary>
    public const double PageGap = 16;

    /// <summary>Margem à esquerda e à direita das páginas.</summary>
    public const double HorizontalMargin = 16;

    public const double MinZoom = 0.1;
    public const double MaxZoom = 8.0;

    /// <summary>Limite do zoom aplicado automaticamente ao abrir, para páginas pequenas não ficarem gigantes.</summary>
    private const double MaxInitialZoom = 1.5;

    private static readonly double[] ZoomSteps = { 0.1, 0.25, 0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 3.0, 4.0, 6.0, 8.0 };

    private EditableDocument? _document;
    private PageImageRenderer? _images;
    private ObservableCollection<PageViewModel> _pages = new();
    private double[] _tops = Array.Empty<double>();
    private double _widestPage;
    private double _contentHeight;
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
    private int _activeFirst = -1;
    private int _activeLast = -2;

    public MainViewModel()
    {
        OpenCommand = new RelayCommand(() => _ = OpenFromPickerAsync(), () => !_isBusy);
        SaveCommand = new RelayCommand(() => _ = SaveAsync(), () => HasDocument && !_isBusy);
        SaveAsCommand = new RelayCommand(() => _ = SaveAsAsync(), () => HasDocument && !_isBusy);
        ZoomInCommand = new RelayCommand(ZoomIn, () => HasDocument);
        ZoomOutCommand = new RelayCommand(ZoomOut, () => HasDocument);
        ActualSizeCommand = new RelayCommand(() => SetZoom(1.0), () => HasDocument);
        FitWidthCommand = new RelayCommand(FitWidth, () => HasDocument);
    }

    // ---- Comandos e ganchos da janela ----

    public ICommand OpenCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand SaveAsCommand { get; }
    public ICommand ZoomInCommand { get; }
    public ICommand ZoomOutCommand { get; }
    public ICommand ActualSizeCommand { get; }
    public ICommand FitWidthCommand { get; }

    /// <summary>Mostra o diálogo de abrir arquivo e devolve o caminho escolhido (ou null se cancelou).</summary>
    public Func<string?>? FilePicker { get; set; }

    /// <summary>Mostra o diálogo "Salvar como…" sugerindo o caminho atual e devolve o caminho escolhido (ou null se cancelou).</summary>
    public Func<string?, string?>? SaveFilePicker { get; set; }

    /// <summary>Pergunta ao usuário o que fazer com alterações pendentes (recebe o nome exibido do documento).</summary>
    public Func<string, UnsavedChangesChoice>? UnsavedChangesPrompt { get; set; }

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

    public bool HasUnsavedChanges => _document?.HasUnsavedChanges ?? false;

    public bool IsBusy => _isBusy;

    public string Title
    {
        get
        {
            if (_document is null) return "Folio";
            return HasUnsavedChanges ? $"• {DocumentDisplayName} — Folio" : $"{DocumentDisplayName} — Folio";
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
                ScrollToOffsetRequested?.Invoke(Math.Max(0, _tops[value] - PageGap), CenteredHorizontalOffset());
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
        ScrollToOffsetRequested?.Invoke(Math.Max(0, _tops[index] - PageGap), CenteredHorizontalOffset());
    }

    public void GoToFirstPage() => GoToPage(0);

    public void GoToLastPage() => GoToPage(_pages.Count - 1);

    public string PageIndicator => HasDocument ? $"Página {_currentPageIndex + 1} de {_pages.Count}" : "";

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

    private async Task<bool> SaveCoreAsync()
    {
        if (_document is null) return false;
        if (string.IsNullOrWhiteSpace(_document.FilePath))
            return await SaveAsCoreAsync();

        return await TryWriteAsync(_document.FilePath, () => _document.SaveAsync());
    }

    private async Task<bool> SaveAsCoreAsync()
    {
        if (_document is null) return false;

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
        return choice switch
        {
            UnsavedChangesChoice.Save => await SaveCoreAsync(),
            UnsavedChangesChoice.Discard => true,
            _ => false,
        };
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
            _zoom = Math.Clamp(FitWidthZoom(pages[0]), MinZoom, MaxInitialZoom);

        foreach (var page in pages)
            page.ApplyZoom(_zoom);
        Relayout();

        Raise(nameof(Document));
        Raise(nameof(HasDocument));
        Raise(nameof(HasUnsavedChanges));
        Raise(nameof(IsSidebarShown));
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
            if (change.InsertedIndexes.Count == 0
                && change.ModifiedIndexes.Count == 0
                && change.RemovedIndexes.Count > 0
                && IsOrderPreserving(change.NewToOldPageMap))
            {
                for (var i = change.RemovedIndexes.Count - 1; i >= 0; i--)
                {
                    var oldIndex = change.RemovedIndexes[i];
                    _pages[oldIndex].Shutdown();
                    _pages.RemoveAt(oldIndex);
                }

                for (var i = 0; i < _pages.Count; i++)
                    _pages[i].SetIndex(i);
            }
            else if (change.RemovedIndexes.Count == 0
                     && change.ModifiedIndexes.Count == 0
                     && change.InsertedIndexes.Count > 0
                     && IsOrderPreserving(change.NewToOldPageMap))
            {
                foreach (var insertIndex in change.InsertedIndexes)
                {
                    var page = new PageViewModel(insertIndex, newSizes[insertIndex], this);
                    page.ApplyZoom(_zoom);
                    _pages.Insert(insertIndex, page);
                }

                for (var i = 0; i < _pages.Count; i++)
                    _pages[i].SetIndex(i);
            }
            else if (change.RemovedIndexes.Count == 0
                     && change.InsertedIndexes.Count == 0
                     && IsIdentityMap(change.NewToOldPageMap))
            {
                foreach (var modifiedIndex in change.ModifiedIndexes)
                    _pages[modifiedIndex].UpdatePage(modifiedIndex, newSizes[modifiedIndex], _zoom);
            }
            else
            {
                ReconcilePages(change, newSizes, modifiedSet);
            }

            Relayout();

            if (_viewportHeight > 0)
            {
                var maxScroll = Math.Max(0, _contentHeight - _viewportHeight);
                _scrollOffset = Math.Clamp(_scrollOffset, 0, maxScroll);
                _currentPageIndex = PageAt(_scrollOffset + _viewportHeight * 0.4);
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

        Raise(nameof(HasUnsavedChanges));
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
        foreach (var oldIndex in change.RemovedIndexes)
            oldPages[oldIndex].Shutdown();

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
                _pages.RemoveAt(i);
        }

        for (var i = 0; i < target.Length; i++)
        {
            if (i < _pages.Count && ReferenceEquals(_pages[i], target[i]))
                continue;

            var existingIndex = _pages.IndexOf(target[i]);
            if (existingIndex >= 0)
                _pages.Move(existingIndex, i);
            else
                _pages.Insert(i, target[i]);
        }
    }

    private static bool IsOrderPreserving(IReadOnlyList<int> map)
    {
        var previous = -1;
        for (var i = 0; i < map.Count; i++)
        {
            var oldIndex = map[i];
            if (oldIndex < 0) continue;
            if (oldIndex <= previous) return false;
            previous = oldIndex;
        }

        return true;
    }

    private static bool IsIdentityMap(IReadOnlyList<int> map)
    {
        for (var i = 0; i < map.Count; i++)
        {
            if (map[i] != i)
                return false;
        }

        return true;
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
            SetZoom(Math.Clamp(FitWidthZoom(_pages[0]), MinZoom, MaxInitialZoom), keepAnchor: false);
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

        var overscan = _viewportHeight * 0.5;
        var first = PageAt(_scrollOffset - overscan);
        var last = PageAt(_scrollOffset + _viewportHeight + overscan);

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

        var index = PageAt(_scrollOffset + _viewportHeight * 0.4);
        _updatingCurrentFromScroll = true;
        try { CurrentPageIndex = index; }
        finally { _updatingCurrentFromScroll = false; }
    }

    /// <summary>Índice da página que contém a posição vertical <paramref name="y"/> (ou a mais próxima).</summary>
    private int PageAt(double y)
    {
        int lo = 0, hi = _tops.Length - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (_tops[mid] <= y) lo = mid;
            else hi = mid - 1;
        }

        return lo;
    }

    // ---- Zoom ----

    public void ZoomIn()
    {
        var next = ZoomSteps.FirstOrDefault(step => step > _zoom + 0.001, MaxZoom);
        SetZoom(next);
    }

    public void ZoomOut()
    {
        var previous = ZoomSteps.LastOrDefault(step => step < _zoom - 0.001, MinZoom);
        SetZoom(previous);
    }

    /// <summary>Ajusta o zoom para a largura da página atual caber na área visível.</summary>
    public void FitWidth()
    {
        if (_pages.Count == 0 || _viewportWidth <= 0) return;
        SetZoom(FitWidthZoom(_pages[_currentPageIndex]));
    }

    private double FitWidthZoom(PageViewModel page)
        => (_viewportWidth - 2 * HorizontalMargin) / (page.WidthPoints * PageViewModel.DipPerPoint);

    /// <summary>Muda o zoom mantendo, se possível, o mesmo ponto do documento na área visível.</summary>
    public void SetZoom(double zoom, bool keepAnchor = true)
    {
        if (_pages.Count == 0) return;

        zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        if (Math.Abs(zoom - _zoom) < 0.0001) return;

        // Ponto do documento que fica a 40% da altura da área visível: página + fração dentro dela.
        var probe = _scrollOffset + _viewportHeight * 0.4;
        var anchor = PageAt(probe);
        var fraction = (probe - _tops[anchor]) / _pages[anchor].DisplayHeight;

        _zoom = zoom;
        foreach (var page in _pages)
            page.ApplyZoom(zoom);
        Relayout();

        Raise(nameof(Zoom));
        Raise(nameof(ZoomText));

        var newOffset = keepAnchor
            ? _tops[anchor] + fraction * _pages[anchor].DisplayHeight - _viewportHeight * 0.4
            : 0;
        _scrollOffset = Math.Max(0, newOffset);

        SyncVisiblePages(force: false);
        ScrollToOffsetRequested?.Invoke(_scrollOffset, CenteredHorizontalOffset());
    }

    private void Relayout()
    {
        var tops = new double[_pages.Count];
        var y = PageGap;
        var widest = 0.0;
        for (var i = 0; i < _pages.Count; i++)
        {
            tops[i] = y;
            _pages[i].Top = y;
            y += _pages[i].DisplayHeight + PageGap;
            widest = Math.Max(widest, _pages[i].DisplayWidth);
        }

        _tops = tops;
        _widestPage = widest;
        _contentHeight = y;
    }

    /// <summary>
    /// As páginas ficam centralizadas na área rolável, cuja largura é a da página mais larga. Quando ela é
    /// maior que a área visível, o deslocamento que deixa o centro do conteúdo no centro da janela.
    /// </summary>
    private double CenteredHorizontalOffset()
        => Math.Max(0, (_widestPage + 2 * HorizontalMargin - _viewportWidth) / 2);

    // ---- Encerramento ----

    private void CloseDocument()
    {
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
    }

    public void Dispose() => CloseDocument();
}
