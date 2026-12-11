using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Folio.App.Infrastructure;
using Folio.App.Services;
using Folio.Core;

namespace Folio.App.ViewModels;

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

    private PageImageRenderer? _images;
    private ObservableCollection<PageViewModel> _pages = new();
    private double[] _tops = Array.Empty<double>();
    private double _widestPage;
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
    private bool _isOpening;
    private int _activeFirst = -1;
    private int _activeLast = -2;

    public MainViewModel()
    {
        OpenCommand = new RelayCommand(() => _ = OpenFromPickerAsync(), () => !_isOpening);
        ZoomInCommand = new RelayCommand(ZoomIn, () => HasDocument);
        ZoomOutCommand = new RelayCommand(ZoomOut, () => HasDocument);
        ActualSizeCommand = new RelayCommand(() => SetZoom(1.0), () => HasDocument);
        FitWidthCommand = new RelayCommand(FitWidth, () => HasDocument);
    }

    // ---- Comandos e ganchos da janela ----

    public ICommand OpenCommand { get; }
    public ICommand ZoomInCommand { get; }
    public ICommand ZoomOutCommand { get; }
    public ICommand ActualSizeCommand { get; }
    public ICommand FitWidthCommand { get; }

    /// <summary>Mostra o diálogo de abrir arquivo e devolve o caminho escolhido (ou null se cancelou).</summary>
    public Func<string?>? FilePicker { get; set; }

    /// <summary>Pede à janela para mostrar uma mensagem de erro.</summary>
    public event Action<string>? ErrorOccurred;

    /// <summary>
    /// Pede à janela para rolar a área das páginas até estes deslocamentos (vertical, horizontal).
    /// O horizontal é null quando deve ficar como está.
    /// </summary>
    public event Action<double, double?>? ScrollToOffsetRequested;

    // ---- Estado exposto à interface ----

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
            Raise(nameof(HasDocument));
            Raise(nameof(IsSidebarShown));
            Raise(nameof(PageIndicator));
        }
    }

    public bool HasDocument => _filePath is not null;

    public string Title => _filePath is null ? "Folio" : $"{Path.GetFileName(_filePath)} — Folio";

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

    // ---- Abrir ----

    private async Task OpenFromPickerAsync()
    {
        var path = FilePicker?.Invoke();
        if (path is not null)
            await OpenAsync(path);
    }

    /// <summary>Abre o PDF. Em caso de erro, mantém o documento atual e avisa via <see cref="ErrorOccurred"/>.</summary>
    public async Task OpenAsync(string path)
    {
        if (_isOpening) return;
        _isOpening = true;
        CommandManager.InvalidateRequerySuggested();

        try
        {
            PdfRenderer renderer;
            try
            {
                renderer = await Task.Run(() => PdfRenderer.Open(path));
            }
            catch (Exception ex)
            {
                // PdfOpenException já traz uma mensagem em português; qualquer outra coisa é inesperada.
                var reason = ex is PdfOpenException ? ex.Message : $"Erro inesperado: {ex.Message}";
                ErrorOccurred?.Invoke($"Não foi possível abrir \"{Path.GetFileName(path)}\".\n\n{reason}");
                return;
            }

            var wasEmpty = !HasDocument;
            CloseDocument();

            _images = new PageImageRenderer(renderer);
            var pages = renderer.PageSizes.Select((size, i) => new PageViewModel(i, size, this)).ToList();

            _zoom = 1.0;
            _scrollOffset = 0;
            _currentPageIndex = 0;
            _skipNextCurrentPageUpdate = false;
            Pages = new ObservableCollection<PageViewModel>(pages);
            FilePath = path;

            // Ao abrir o primeiro documento a barra de miniaturas aparece e estreita a área visível, então
            // o ajuste à largura espera a janela medir a área já com a barra (próximo SetViewport).
            // Também espera quando a janela ainda não mediu nada.
            _pendingInitialFit = wasEmpty || _viewportWidth <= 0;
            if (!_pendingInitialFit)
                _zoom = Math.Clamp(FitWidthZoom(pages[0]), MinZoom, MaxInitialZoom);

            foreach (var page in pages)
                page.ApplyZoom(_zoom);
            Relayout();

            Raise(nameof(Zoom));
            Raise(nameof(ZoomText));
            Raise(nameof(CurrentPageIndex));
            Raise(nameof(PageIndicator));

            ScrollToOffsetRequested?.Invoke(0, CenteredHorizontalOffset());
            if (!_pendingInitialFit)
                UpdateVisiblePages(); // com o ajuste pendente, as páginas visíveis são ativadas depois dele

        }
        finally
        {
            _isOpening = false;
            CommandManager.InvalidateRequerySuggested();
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
            SetZoom(Math.Clamp(FitWidthZoom(_pages[0]), MinZoom, MaxInitialZoom), keepAnchor: false);
        }

        UpdateVisiblePages();

        if (_skipNextCurrentPageUpdate)
            _skipNextCurrentPageUpdate = false; // acabamos de rolar a pedido do usuário: mantém a página escolhida
        else
            UpdateCurrentPageFromScroll();
    }

    private void UpdateVisiblePages()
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
        if (first == _activeFirst && last == _activeLast) return;

        for (var i = _activeFirst; i <= _activeLast; i++)
            if ((i < first || i > last) && i < _pages.Count)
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

        UpdateVisiblePages();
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
        foreach (var page in _pages)
            page.Shutdown();

        _activeFirst = -1;
        _activeLast = -2;
        _images?.Dispose();
        _images = null;
    }

    public void Dispose() => CloseDocument();
}
