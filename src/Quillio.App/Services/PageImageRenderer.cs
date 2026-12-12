using System.Windows.Media;
using System.Windows.Media.Imaging;
using Quillio.Core;

namespace Quillio.App.Services;

/// <summary>
/// Renderiza páginas fora da thread da interface e devolve imagens WPF congeladas.
/// As requisições entram numa fila de uma de cada vez; requisições canceladas enquanto
/// esperam na fila são descartadas sem tocar no PDFium.
/// </summary>
public sealed class PageImageRenderer
{
    private readonly EditableDocument _document;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PageImageRenderer(EditableDocument document) => _document = document;

    /// <summary>
    /// Lança <see cref="OperationCanceledException"/> se cancelado e
    /// <see cref="ObjectDisposedException"/> se o documento já foi fechado.
    /// </summary>
    public async Task<BitmapSource> RenderAsync(int pageIndex, double scale, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await Task.Run(() =>
            {
                var page = _document.RenderPage(pageIndex, scale);
                var bitmap = BitmapSource.Create(
                    page.PixelWidth, page.PixelHeight, 96, 96, PixelFormats.Bgr32, null, page.Bgra, page.Stride);
                bitmap.Freeze(); // permite usar a imagem na thread da interface
                return bitmap;
            }, CancellationToken.None);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Renderiza apenas uma área retangular da página (em pontos do PDF) como imagem WPF congelada.
    /// </summary>
    public async Task<BitmapSource> RenderAreaAsync(
        int pageIndex,
        double leftPoints,
        double topPoints,
        double widthPoints,
        double heightPoints,
        double scale,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await Task.Run(() =>
            {
                var cropped = _document.RenderPageArea(
                    pageIndex, leftPoints, topPoints, widthPoints, heightPoints, scale);
                var bitmap = BitmapSource.Create(
                    cropped.PixelWidth, cropped.PixelHeight, 96, 96, PixelFormats.Bgr32, null, cropped.Bgra, cropped.Stride);
                bitmap.Freeze();
                return bitmap;
            }, CancellationToken.None);
        }
        finally
        {
            _gate.Release();
        }
    }
}
