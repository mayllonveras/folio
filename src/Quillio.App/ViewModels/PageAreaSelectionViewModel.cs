using Quillio.App.Infrastructure;

namespace Quillio.App.ViewModels;

/// <summary>Canto da seleção de área usado para redimensionar.</summary>
public enum AreaResizeCorner
{
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
}

/// <summary>
/// Área retangular selecionada sobre uma página para copiar como imagem.
/// As coordenadas ficam em pontos do PDF (origem no canto superior esquerdo), independentes do zoom.
/// </summary>
public sealed class PageAreaSelectionViewModel : ObservableObject
{
    public const double HandleSize = 10;
    private const double HandleHalfSize = HandleSize / 2.0;
    private const double ActionBarWidth = 128;
    private const double ActionBarHeight = 32;
    private const double ActionBarGap = 6;
    private const double ActionBarMargin = 4;

    private int _pageIndex;
    private double _left;
    private double _top;
    private double _width;
    private double _height;
    private double _pageWidthPoints;
    private double _pageHeightPoints;
    private double _zoom;
    private double _scrollOffset;
    private double _viewportHeight;
    private double _pageTop;
    private bool _isDragging;
    private bool _isResizing;

    public PageAreaSelectionViewModel(
        int pageIndex,
        double left,
        double top,
        double width,
        double height,
        double pageWidthPoints,
        double pageHeightPoints,
        double zoom,
        double scrollOffset,
        double viewportHeight,
        double pageTop,
        bool isDragging,
        bool isResizing = false)
    {
        _pageIndex = pageIndex;
        _left = left;
        _top = top;
        _width = width;
        _height = height;
        _pageWidthPoints = pageWidthPoints;
        _pageHeightPoints = pageHeightPoints;
        _zoom = zoom;
        _scrollOffset = scrollOffset;
        _viewportHeight = viewportHeight;
        _pageTop = pageTop;
        _isDragging = isDragging;
        _isResizing = isResizing;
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
            {
                if (!value)
                    _isResizing = false;
                Raise(nameof(ShowActionBar));
                Raise(nameof(ShowHandles));
            }
        }
    }

    public bool ShowActionBar => !_isDragging && DisplayWidth >= 4 && DisplayHeight >= 4;

    /// <summary>Mantém as alças visíveis durante o redimensionamento para não perder a captura do mouse.</summary>
    public bool ShowHandles => _isResizing || (!_isDragging && DisplayWidth >= 4 && DisplayHeight >= 4);

    public double DisplayLeft => _left * _zoom * PageViewModel.DipPerPoint;
    public double DisplayTop => _top * _zoom * PageViewModel.DipPerPoint;
    public double DisplayWidth => _width * _zoom * PageViewModel.DipPerPoint;
    public double DisplayHeight => _height * _zoom * PageViewModel.DipPerPoint;

    public double HandleLeft => DisplayLeft - HandleHalfSize;
    public double HandleRight => DisplayLeft + DisplayWidth - HandleHalfSize;
    public double HandleTop => DisplayTop - HandleHalfSize;
    public double HandleBottom => DisplayTop + DisplayHeight - HandleHalfSize;

    /// <summary>Posição horizontal da barra flutuante ("Copiar imagem").</summary>
    public double ActionBarLeft => ComputeActionBarPosition().Left;

    /// <summary>Posição vertical da barra flutuante ("Copiar imagem") abaixo, acima ou ao lado da seleção.</summary>
    public double ActionBarTop => ComputeActionBarPosition().Top;

    public void UpdateBounds(
        double left,
        double top,
        double width,
        double height,
        double pageWidthPoints,
        double pageHeightPoints,
        bool isDragging,
        bool isResizing = false)
    {
        _left = left;
        _top = top;
        _width = width;
        _height = height;
        _pageWidthPoints = pageWidthPoints;
        _pageHeightPoints = pageHeightPoints;
        _isDragging = isDragging;
        _isResizing = isResizing;
        RaiseGeometry();
    }

    public void UpdateViewport(double scrollOffset, double viewportHeight, double pageTop)
    {
        _scrollOffset = scrollOffset;
        _viewportHeight = viewportHeight;
        _pageTop = pageTop;
        Raise(nameof(ActionBarLeft));
        Raise(nameof(ActionBarTop));
    }

    public void UpdatePageSize(double pageWidthPoints, double pageHeightPoints)
    {
        _pageWidthPoints = pageWidthPoints;
        _pageHeightPoints = pageHeightPoints;
        RaiseGeometry();
    }

    public void ApplyZoom(double zoom)
    {
        _zoom = zoom;
        RaiseGeometry();
    }

    private (double Left, double Top) ComputeActionBarPosition()
    {
        var scale = _zoom * PageViewModel.DipPerPoint;
        var pageDisplayWidth = _pageWidthPoints * scale;
        var pageDisplayHeight = _pageHeightPoints * scale;

        var effectiveTop = _viewportHeight > 0
            ? Math.Max(0, _scrollOffset - _pageTop)
            : 0;
        var effectiveBottom = _viewportHeight > 0
            ? Math.Min(pageDisplayHeight, _scrollOffset + _viewportHeight - _pageTop)
            : pageDisplayHeight;

        if (effectiveBottom <= effectiveTop)
        {
            effectiveTop = 0;
            effectiveBottom = pageDisplayHeight;
        }

        var clampedHorizontalLeft = Math.Clamp(
            DisplayLeft,
            ActionBarMargin,
            Math.Max(ActionBarMargin, pageDisplayWidth - ActionBarWidth - ActionBarMargin));

        // 1. Abaixo da seleção (padrão), se couber na parte visível da janela e da página.
        var belowTop = DisplayTop + DisplayHeight + ActionBarGap;
        if (belowTop + ActionBarHeight <= effectiveBottom - ActionBarMargin)
            return (clampedHorizontalLeft, belowTop);

        // 2. Acima da seleção, se estiver perto da base da janela ou da página.
        var aboveTop = DisplayTop - ActionBarHeight - ActionBarGap;
        if (aboveTop >= effectiveTop + ActionBarMargin)
            return (clampedHorizontalLeft, aboveTop);

        // 3. Na lateral direita ou esquerda, se não couber nem abaixo nem acima.
        var clampedVerticalTop = Math.Clamp(
            DisplayTop,
            effectiveTop + ActionBarMargin,
            Math.Max(effectiveTop + ActionBarMargin, effectiveBottom - ActionBarHeight - ActionBarMargin));

        var rightLeft = DisplayLeft + DisplayWidth + ActionBarGap;
        if (rightLeft + ActionBarWidth <= pageDisplayWidth - ActionBarMargin)
            return (rightLeft, clampedVerticalTop);

        var leftLeft = DisplayLeft - ActionBarWidth - ActionBarGap;
        if (leftLeft >= ActionBarMargin)
            return (leftLeft, clampedVerticalTop);

        // 4. Fallback: dentro do canto superior esquerdo visível da seleção.
        var fallbackLeft = Math.Clamp(
            DisplayLeft + ActionBarMargin,
            ActionBarMargin,
            Math.Max(ActionBarMargin, pageDisplayWidth - ActionBarWidth - ActionBarMargin));
        var fallbackTop = Math.Clamp(
            DisplayTop + ActionBarMargin,
            effectiveTop + ActionBarMargin,
            Math.Max(effectiveTop + ActionBarMargin, effectiveBottom - ActionBarHeight - ActionBarMargin));
        return (fallbackLeft, fallbackTop);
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
        Raise(nameof(HandleLeft));
        Raise(nameof(HandleRight));
        Raise(nameof(HandleTop));
        Raise(nameof(HandleBottom));
        Raise(nameof(ActionBarLeft));
        Raise(nameof(ActionBarTop));
        Raise(nameof(IsDragging));
        Raise(nameof(ShowActionBar));
        Raise(nameof(ShowHandles));
    }
}
