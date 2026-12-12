using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Quillio.App.Infrastructure;
using Quillio.Core;

namespace Quillio.App.ViewModels;

/// <summary>Quem fornece as imagens das páginas (implementado pelo <see cref="MainViewModel"/>).</summary>
public interface IPageImageProvider
{
    /// <summary>Fator de escala do monitor (1.0 = 96 dpi, 2.0 = 192 dpi).</summary>
    double DpiScale { get; }

    Task<BitmapSource> RenderAsync(int pageIndex, double scale, CancellationToken cancellationToken);
}

/// <summary>
/// Uma página do documento. A imagem da página e a miniatura só são renderizadas enquanto
/// "ativas" (visíveis ou perto do que está visível) e são descartadas ao desativar.
/// </summary>
public sealed class PageViewModel : ObservableObject
{
    /// <summary>Largura das miniaturas, em unidades independentes de dispositivo (1/96").</summary>
    public const double ThumbnailWidth = 120;

    /// <summary>Unidades independentes de dispositivo por ponto de PDF: 100% = tamanho real na tela.</summary>
    public const double DipPerPoint = 96.0 / 72.0;

    private readonly IPageImageProvider _provider;
    private readonly ImageSlot _pageSlot;
    private readonly ImageSlot _thumbnailSlot;
    private int _index;
    private double _widthPoints;
    private double _heightPoints;
    private double _thumbnailHeight;
    private double _zoom = 1.0;
    private double _displayWidth;
    private double _displayHeight;
    private ImageSource? _image;
    private ImageSource? _thumbnail;
    private bool _isSelected;
    private ActiveTextEditorViewModel? _activeEditor;
    private PageAreaSelectionViewModel? _areaSelection;
    private NormalTextActionViewModel? _normalTextAction;
    private PageImagePlacementViewModel? _pendingImage;

    public PageViewModel(int index, PdfPageSize size, IPageImageProvider provider)
    {
        _index = index;
        _widthPoints = size.Width;
        _heightPoints = size.Height;
        _provider = provider;
        _thumbnailHeight = ThumbnailWidth * size.Height / size.Width;

        _pageSlot = new ImageSlot(this,
            () => _zoom * DipPerPoint * _provider.DpiScale,
            image => Image = image);
        _thumbnailSlot = new ImageSlot(this,
            () => ThumbnailWidth / WidthPoints * _provider.DpiScale,
            image => Thumbnail = image);

        ApplyZoom(_zoom);
    }

    /// <summary>Posição da página (a partir de zero).</summary>
    public int Index => _index;

    /// <summary>Número exibido ao usuário (a partir de 1).</summary>
    public int Number => _index + 1;

    public double WidthPoints { get => _widthPoints; private set => Set(ref _widthPoints, value); }
    public double HeightPoints { get => _heightPoints; private set => Set(ref _heightPoints, value); }

    /// <summary>Largura da miniatura (propriedade de instância, para poder ser usada em bindings).</summary>
    public double ThumbnailWidthDip => ThumbnailWidth;

    public double ThumbnailHeight { get => _thumbnailHeight; private set => Set(ref _thumbnailHeight, value); }

    /// <summary>Largura da página na tela com o zoom atual, em unidades independentes de dispositivo.</summary>
    public double DisplayWidth { get => _displayWidth; private set => Set(ref _displayWidth, value); }

    public double DisplayHeight { get => _displayHeight; private set => Set(ref _displayHeight, value); }

    /// <summary>Distância do topo do conteúdo até o topo desta página. Definida pelo <see cref="MainViewModel"/>.</summary>
    public double Top { get; set; }

    public ImageSource? Image { get => _image; private set => Set(ref _image, value); }

    public ImageSource? Thumbnail { get => _thumbnail; private set => Set(ref _thumbnail, value); }

    /// <summary>Indica se a página está selecionada na barra de miniaturas (independente da página atual).</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    /// <summary>Anotações de texto livre desta página, posicionadas em coordenadas visuais.</summary>
    public ObservableCollection<TextAnnotationViewModel> Annotations { get; } = new();

    /// <summary>Destaques (<c>/Highlight</c>) desta página, posicionados em coordenadas visuais.</summary>
    public ObservableCollection<HighlightAnnotationViewModel> Highlights { get; } = new();

    /// <summary>Pré-visualização ao vivo do marca-texto enquanto o usuário arrasta sobre a página.</summary>
    public ObservableCollection<HighlightQuadViewModel> HighlightPreview { get; } = new();

    /// <summary>Editor de texto inline aberto sobre esta página, ou <c>null</c>.</summary>
    public ActiveTextEditorViewModel? ActiveEditor
    {
        get => _activeEditor;
        internal set
        {
            if (!Set(ref _activeEditor, value)) return;
            Raise(nameof(HasActiveEditor));
        }
    }

    public bool HasActiveEditor => _activeEditor is not null;

    /// <summary>Área retangular selecionada sobre esta página, ou <c>null</c>.</summary>
    public PageAreaSelectionViewModel? AreaSelection
    {
        get => _areaSelection;
        internal set
        {
            if (!Set(ref _areaSelection, value)) return;
            Raise(nameof(HasAreaSelection));
        }
    }

    public bool HasAreaSelection => _areaSelection is not null;

    /// <summary>Barra flutuante Marcar/Comentar no modo normal sobre esta página, ou <c>null</c>.</summary>
    public NormalTextActionViewModel? NormalTextAction
    {
        get => _normalTextAction;
        internal set
        {
            if (!Set(ref _normalTextAction, value)) return;
            Raise(nameof(HasNormalTextAction));
        }
    }

    public bool HasNormalTextAction => _normalTextAction is not null;

    /// <summary>Imagem pendente de inserção posicionada sobre esta página, ou <c>null</c>.</summary>
    public PageImagePlacementViewModel? PendingImage
    {
        get => _pendingImage;
        internal set
        {
            if (!Set(ref _pendingImage, value)) return;
            Raise(nameof(HasPendingImage));
        }
    }

    public bool HasPendingImage => _pendingImage is not null;

    /// <summary>Substitui as anotações de texto exibidas sobre esta página.</summary>
    public void SetAnnotations(IReadOnlyList<FreeTextAnnotation> items)
    {
        Annotations.Clear();
        foreach (var item in items)
            Annotations.Add(new TextAnnotationViewModel(_index, item, _zoom));
    }

    /// <summary>Substitui os destaques exibidos sobre esta página.</summary>
    public void SetHighlights(IReadOnlyList<HighlightAnnotation> items)
    {
        Highlights.Clear();
        foreach (var item in items)
            Highlights.Add(new HighlightAnnotationViewModel(_index, item, _zoom));
    }

    /// <summary>Atualiza a pré-visualização ao vivo do marca-texto durante o arraste.</summary>
    public void SetHighlightPreview(IReadOnlyList<VisualRect> rects, PdfColor color)
    {
        HighlightPreview.Clear();
        foreach (var rect in rects)
            HighlightPreview.Add(new HighlightQuadViewModel(rect, color, _zoom));
    }

    public void ClearHighlightPreview() => HighlightPreview.Clear();

    /// <summary>Muda o zoom (1.0 = 100%). Se a página estiver ativa, renderiza de novo após uma pequena pausa.</summary>
    public void ApplyZoom(double zoom)
    {
        _zoom = zoom;
        DisplayWidth = WidthPoints * zoom * DipPerPoint;
        DisplayHeight = HeightPoints * zoom * DipPerPoint;
        foreach (var annotation in Annotations)
            annotation.ApplyZoom(zoom);
        foreach (var highlight in Highlights)
            highlight.ApplyZoom(zoom);
        foreach (var preview in HighlightPreview)
            preview.ApplyZoom(zoom);
        _activeEditor?.ApplyZoom(zoom);
        _areaSelection?.ApplyZoom(zoom);
        _normalTextAction?.ApplyZoom(zoom);
        _pendingImage?.ApplyZoom(zoom);
        _pageSlot.Refresh(delayMilliseconds: 150);
    }

    /// <summary>
    /// Atualiza apenas a posição da página após inserções, remoções ou reordenação.
    /// Imagens já renderizadas são preservadas sem re-renderizar.
    /// </summary>
    public void SetIndex(int newIndex)
    {
        if (newIndex == _index) return;

        _index = newIndex;
        Raise(nameof(Index));
        Raise(nameof(Number));

        foreach (var annotation in Annotations)
            annotation.PageIndex = newIndex;
        foreach (var highlight in Highlights)
            highlight.PageIndex = newIndex;
        if (_activeEditor is not null)
            _activeEditor.PageIndex = newIndex;
        if (_areaSelection is not null)
            _areaSelection.PageIndex = newIndex;
        if (_pendingImage is not null)
            _pendingImage.PageIndex = newIndex;

        _pageSlot.OnIndexChanged();
        _thumbnailSlot.OnIndexChanged();
    }

    /// <summary>Atualiza posição, dimensões e força a re-renderização quando o conteúdo ou a rotação da página mudou.</summary>
    public void UpdatePage(int newIndex, PdfPageSize size, double zoom)
    {
        if (newIndex != _index)
        {
            _index = newIndex;
            Raise(nameof(Index));
            Raise(nameof(Number));
        }

        WidthPoints = size.Width;
        HeightPoints = size.Height;
        ThumbnailHeight = ThumbnailWidth * size.Height / size.Width;
        _zoom = zoom;
        DisplayWidth = WidthPoints * zoom * DipPerPoint;
        DisplayHeight = HeightPoints * zoom * DipPerPoint;

        foreach (var annotation in Annotations)
        {
            annotation.PageIndex = newIndex;
            annotation.ApplyZoom(zoom);
        }
        if (_activeEditor is not null)
        {
            _activeEditor.PageIndex = newIndex;
            _activeEditor.ApplyZoom(zoom);
        }
        if (_areaSelection is not null)
        {
            _areaSelection.PageIndex = newIndex;
            _areaSelection.ApplyZoom(zoom);
        }
        if (_pendingImage is not null)
        {
            _pendingImage.PageIndex = newIndex;
            _pendingImage.ApplyZoom(zoom);
        }

        InvalidateImages();
    }

    public void ActivatePage() => _pageSlot.Activate();
    public void DeactivatePage() => _pageSlot.Deactivate();
    public void ActivateThumbnail() => _thumbnailSlot.Activate();
    public void DeactivateThumbnail() => _thumbnailSlot.Deactivate();

    /// <summary>Renderiza de novo o que estiver ativo (por exemplo, depois de mudar o DPI do monitor).</summary>
    public void RefreshImages()
    {
        _pageSlot.Refresh(0);
        _thumbnailSlot.Refresh(0);
    }

    /// <summary>Invalida as imagens em cache desta página e re-renderiza imediatamente o que estiver ativo.</summary>
    public void InvalidateImages()
    {
        _pageSlot.Invalidate();
        _thumbnailSlot.Invalidate();
    }

    /// <summary>Cancela tudo e libera as imagens. Chamado quando o documento é fechado ou a página é removida.</summary>
    public void Shutdown()
    {
        ActiveEditor = null;
        AreaSelection = null;
        PendingImage = null;
        Annotations.Clear();
        _pageSlot.Deactivate();
        _thumbnailSlot.Deactivate();
    }

    /// <summary>Uma imagem renderizada sob demanda, na escala que o dono pedir.</summary>
    private sealed class ImageSlot
    {
        private readonly PageViewModel _owner;
        private readonly Func<double> _wantedScale;
        private readonly Action<ImageSource?> _setImage;
        private CancellationTokenSource? _cts;
        private double _renderedScale;
        private bool _hasImage;
        private bool _active;

        public ImageSlot(PageViewModel owner, Func<double> wantedScale, Action<ImageSource?> setImage)
        {
            _owner = owner;
            _wantedScale = wantedScale;
            _setImage = setImage;
        }

        public void Activate()
        {
            if (_active)
            {
                if (!_hasImage && _cts is null)
                    Refresh(0);
                return;
            }

            _active = true;
            Refresh(0);
        }

        public void Deactivate()
        {
            if (!_active && _cts is null && !_hasImage)
                return;

            _active = false;
            _cts?.Cancel();
            _cts = null;
            _hasImage = false;
            _renderedScale = 0;
            _setImage(null);
        }

        public void Refresh(int delayMilliseconds)
        {
            if (_active)
                _ = RunAsync(delayMilliseconds);
        }

        public void Invalidate()
        {
            _cts?.Cancel();
            _cts = null;
            _hasImage = false;
            _renderedScale = 0;

            if (_active)
                Refresh(0);
        }

        public void OnIndexChanged()
        {
            // Se já temos o bitmap pronto e nada em andamento, o conteúdo da página não mudou e a imagem
            // continua valendo. Mas qualquer renderização em andamento (inclusive uma nova escala, mesmo com
            // imagem já pronta) foi pedida com o índice anterior e, ao terminar, mostraria outra página do
            // documento já editado: cancela e refaz com o índice novo. A imagem antiga segue na tela até lá.
            if (_active && _cts is not null)
            {
                _cts.Cancel();
                _cts = null;
                Refresh(0);
            }
        }

        private async Task RunAsync(int delayMilliseconds)
        {
            var scale = _wantedScale();
            if (_hasImage && Math.Abs(scale - _renderedScale) < 0.001)
                return;

            _cts?.Cancel();
            var cts = _cts = new CancellationTokenSource();
            var token = cts.Token;

            try
            {
                if (delayMilliseconds > 0)
                    await Task.Delay(delayMilliseconds, token);

                var image = await _owner._provider.RenderAsync(_owner.Index, scale, token);
                token.ThrowIfCancellationRequested();

                _renderedScale = scale;
                _hasImage = true;
                _setImage(image);
            }
            catch (OperationCanceledException)
            {
                // substituída por uma requisição mais nova, ou a página saiu da tela
            }
            catch (ObjectDisposedException)
            {
                // o documento foi fechado enquanto renderizava
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Falha ao renderizar a página {_owner.Number}: {ex}");
            }
            finally
            {
                if (ReferenceEquals(_cts, cts))
                    _cts = null;
            }
        }
    }
}
