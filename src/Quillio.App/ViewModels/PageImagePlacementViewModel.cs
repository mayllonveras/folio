using System.Windows.Media;
using Quillio.App.Infrastructure;

namespace Quillio.App.ViewModels;

/// <summary>Dados de uma imagem carregada de arquivo ou da área de transferência, pronta para ser posicionada.</summary>
public sealed record PendingImageData(
    byte[] PdfImageBytes,
    ImageSource? PreviewImage,
    double PixelWidth,
    double PixelHeight);

/// <summary>
/// Imagem pendente de inserção posicionada sobre uma página antes de ser gravada no PDF.
/// As coordenadas ficam em pontos do PDF (origem no canto superior esquerdo), independentes do zoom.
/// </summary>
public sealed class PageImagePlacementViewModel : ObservableObject
{
    public const double HandleSize = 10;
    private const double HandleHalfSize = HandleSize / 2.0;
    private const double MinSizePoints = 16.0;
    private const double ActionBarWidth = 216;
    private const double ActionBarHeight = 36;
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

    public PageImagePlacementViewModel(
        int pageIndex,
        byte[] pdfImageBytes,
        ImageSource? previewImage,
        double left,
        double top,
        double width,
        double height,
        double pageWidthPoints,
        double pageHeightPoints,
        double zoom,
        double scrollOffset,
        double viewportHeight,
        double pageTop)
    {
        ArgumentNullException.ThrowIfNull(pdfImageBytes);

        _pageIndex = pageIndex;
        PdfImageBytes = pdfImageBytes;
        PreviewImage = previewImage;
        _left = left;
        _top = top;
        _width = width;
        _height = height;
        AspectRatio = height > 0 ? width / height : 1.0;
        _pageWidthPoints = pageWidthPoints;
        _pageHeightPoints = pageHeightPoints;
        _zoom = zoom;
        _scrollOffset = scrollOffset;
        _viewportHeight = viewportHeight;
        _pageTop = pageTop;
    }

    public byte[] PdfImageBytes { get; }
    public ImageSource? PreviewImage { get; }
    public double AspectRatio { get; }

    public int PageIndex
    {
        get => _pageIndex;
        internal set => Set(ref _pageIndex, value);
    }

    /// <summary>Coordenadas da imagem em pontos do PDF (origem no canto superior esquerdo da página).</summary>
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

    public bool ShowActionBar => !_isDragging;
    public bool ShowHandles => _isResizing || !_isDragging;

    public double DisplayLeft => _left * _zoom * PageViewModel.DipPerPoint;
    public double DisplayTop => _top * _zoom * PageViewModel.DipPerPoint;
    public double DisplayWidth => Math.Max(4, _width * _zoom * PageViewModel.DipPerPoint);
    public double DisplayHeight => Math.Max(4, _height * _zoom * PageViewModel.DipPerPoint);

    public double HandleLeft => DisplayLeft - HandleHalfSize;
    public double HandleRight => DisplayLeft + DisplayWidth - HandleHalfSize;
    public double HandleTop => DisplayTop - HandleHalfSize;
    public double HandleBottom => DisplayTop + DisplayHeight - HandleHalfSize;

    public double ActionBarLeft => ComputeActionBarPosition().Left;
    public double ActionBarTop => ComputeActionBarPosition().Top;

    public void UpdateBounds(
        double left,
        double top,
        double width,
        double height,
        bool isDragging,
        bool isResizing = false)
    {
        _left = left;
        _top = top;
        _width = width;
        _height = height;
        _isDragging = isDragging;
        _isResizing = isResizing;
        RaiseGeometry();
    }

    public void ResizeFromCorner(AreaResizeCorner corner, double currentXPoints, double currentYPoints, bool isDragging)
    {
        var isLeft = corner is AreaResizeCorner.TopLeft or AreaResizeCorner.BottomLeft;
        var isTop = corner is AreaResizeCorner.TopLeft or AreaResizeCorner.TopRight;
        var anchorX = isLeft ? _left + _width : _left;
        var anchorY = isTop ? _top + _height : _top;

        var rawW = Math.Abs(currentXPoints - anchorX);
        var rawH = Math.Abs(currentYPoints - anchorY);
        var candidateW = Math.Max(rawW, rawH * AspectRatio);

        var maxW = isLeft ? anchorX : _pageWidthPoints - anchorX;
        var maxH = isTop ? anchorY : _pageHeightPoints - anchorY;
        var maxAllowedW = Math.Max(0, Math.Min(maxW, maxH * AspectRatio));
        var minW = Math.Min(MinSizePoints, maxAllowedW);

        var newW = Math.Clamp(candidateW, minW, maxAllowedW);
        var newH = AspectRatio > 0 ? newW / AspectRatio : newW;
        var newLeft = isLeft ? anchorX - newW : anchorX;
        var newTop = isTop ? anchorY - newH : anchorY;

        UpdateBounds(newLeft, newTop, newW, newH, isDragging, isResizing: isDragging);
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

        var belowTop = DisplayTop + DisplayHeight + ActionBarGap;
        if (belowTop + ActionBarHeight <= effectiveBottom - ActionBarMargin)
            return (clampedHorizontalLeft, belowTop);

        var aboveTop = DisplayTop - ActionBarHeight - ActionBarGap;
        if (aboveTop >= effectiveTop + ActionBarMargin)
            return (clampedHorizontalLeft, aboveTop);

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

        return (clampedHorizontalLeft, Math.Clamp(belowTop, ActionBarMargin, Math.Max(ActionBarMargin, pageDisplayHeight - ActionBarHeight - ActionBarMargin)));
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
        Raise(nameof(ShowActionBar));
        Raise(nameof(ShowHandles));
    }
}
