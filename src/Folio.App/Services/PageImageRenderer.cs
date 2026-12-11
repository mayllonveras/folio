using System.Windows.Media;
using System.Windows.Media.Imaging;
using Folio.Core;

namespace Folio.App.Services;

/// <summary>
/// Renderiza páginas fora da thread da interface e devolve imagens WPF congeladas.
/// As requisições entram numa fila de uma de cada vez; requisições canceladas enquanto
/// esperam na fila são descartadas sem tocar no PDFium.
/// </summary>
public sealed class PageImageRenderer : IDisposable
{
    private readonly PdfRenderer _renderer;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PageImageRenderer(PdfRenderer renderer) => _renderer = renderer;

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
                var page = _renderer.Render(pageIndex, scale);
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

    public void Dispose() => _renderer.Dispose();
}
