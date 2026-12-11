using Folio.App.Infrastructure;

namespace Folio.App.ViewModels;

/// <summary>
/// Área retangular selecionada sobre uma página para copiar como imagem.
/// As coordenadas ficam em pontos do PDF (origem no canto superior esquerdo), independentes do zoom.
/// </summary>
public sealed class PageAreaSelectionViewModel : ObservableObject
{
    private int _pageIndex;
    private double _left;
    private double _top;
    private double _width;
    private double _height;
    private double _pageHeightPoints;
    private double _zoom;
    private bool _isDragging;

    public PageAreaSelectionViewModel(
        int pageIndex,
        double left,
        double top,
        double width,
        double height,
        double pageHeightPoints,
        double zoom,
        bool isDragging)
    {
        _pageIndex = pageIndex;
        _left = left;
        _top = top;
        _width = width;
        _height = height;
        _pageHeightPoints = pageHeightPoints;
        _zoom = zoom;
        _isDragging = isDragging;
    }

    public int PageIndex
    {
        get => _pageIndex;
        internal set => Set(ref _pageIndex, value);
    }

    /// <summary>Coordenadas da seleção em pontos do PDF (origem no canto superior esquerdo da página).</summary>
    public double Left => _left;
    public double Top => _top;
    public double Width => _width;
    public double Height => _height;

    public bool IsDragging
    {
        get => _isDragging;
        internal set
        {
            if (Set(ref _isDragging, value))
                Raise(nameof(ShowActionBar));
        }
    }

    public bool ShowActionBar => !_isDragging && DisplayWidth >= 4 && DisplayHeight >= 4;

    public double DisplayLeft => _left * _zoom * PageViewModel.DipPerPoint;
    public double DisplayTop => _top * _zoom * PageViewModel.DipPerPoint;
    public double DisplayWidth => _width * _zoom * PageViewModel.DipPerPoint;
    public double DisplayHeight => _height * _zoom * PageViewModel.DipPerPoint;

    /// <summary>Posição vertical da barra flutuante ("Copiar imagem") abaixo ou acima da seleção.</summary>
    public double ActionBarTop
    {
        get
        {
            const double barHeight = 32;
            const double gap = 6;
            var pageDisplayHeight = _pageHeightPoints * _zoom * PageViewModel.DipPerPoint;
            var below = DisplayTop + DisplayHeight + gap;
            if (below + barHeight <= pageDisplayHeight - 4)
                return below;

            var above = DisplayTop - barHeight - gap;
            return Math.Max(4, above);
        }
    }

    public void UpdateBounds(double left, double top, double width, double height, double pageHeightPoints, bool isDragging)
    {
        _left = left;
        _top = top;
        _width = width;
        _height = height;
        _pageHeightPoints = pageHeightPoints;
        _isDragging = isDragging;
        RaiseGeometry();
    }

    public void ApplyZoom(double zoom)
    {
        _zoom = zoom;
        RaiseGeometry();
    }

    private void RaiseGeometry()
    {
        Raise(nameof(Left));
        Raise(nameof(Top));
        Raise(nameof(Width));
        Raise(nameof(Height));
        Raise(nameof(DisplayLeft));
        Raise(nameof(DisplayTop));
        Raise(nameof(DisplayWidth));
        Raise(nameof(DisplayHeight));
        Raise(nameof(ActionBarTop));
        Raise(nameof(IsDragging));
        Raise(nameof(ShowActionBar));
    }
}
