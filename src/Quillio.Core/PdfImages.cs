using System.Runtime.InteropServices;
using PdfSharp.Drawing;

namespace Quillio.Core;

/// <summary>
/// Insere imagens diretamente no fluxo de conteúdo de uma página do PDF usando o PDFsharp,
/// respeitando <c>/CropBox</c>, <c>/MediaBox</c> e <c>/Rotate</c>.
/// Todos os índices de página são baseados em zero. Os bytes recebidos não são alterados.
/// </summary>
public static class PdfImages
{
    /// <summary>
    /// Desenha uma imagem (PNG, JPEG, BMP ou GIF) na página <paramref name="pageIndex"/> usando coordenadas
    /// <b>visuais</b> (pontos a partir do canto superior esquerdo, já considerando <c>/CropBox</c>,
    /// <c>/MediaBox</c> e <c>/Rotate</c>).
    /// </summary>
    public static byte[] InsertImageVisual(
        ReadOnlyMemory<byte> pdf,
        int pageIndex,
        ReadOnlyMemory<byte> imageBytes,
        double left,
        double top,
        double width,
        double height)
    {
        if (imageBytes.IsEmpty)
            throw new ArgumentException("A imagem está vazia.", nameof(imageBytes));
        if (double.IsNaN(left) || double.IsInfinity(left))
            throw new ArgumentOutOfRangeException(nameof(left), left, "A posição horizontal deve ser finita.");
        if (double.IsNaN(top) || double.IsInfinity(top))
            throw new ArgumentOutOfRangeException(nameof(top), top, "A posição vertical deve ser finita.");
        if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), width, "A largura deve ser positiva.");
        if (double.IsNaN(height) || double.IsInfinity(height) || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height), height, "A altura deve ser positiva.");

        return PdfAnnotations.Edit(pdf, pageIndex, (_, page) =>
        {
            var geom = PdfAnnotations.PageGeometry.From(page);
            var pdfRect = geom.VisualToPdfRect(left, top, width, height);

            using var stream = CreateReadOnlyStream(imageBytes);
            using var image = XImage.FromStream(stream);
            using var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);

            var pageHeight = page.Height.Point;
            var centerX = (pdfRect.Left + pdfRect.Right) / 2.0;
            var centerY = pageHeight - (pdfRect.Bottom + pdfRect.Top) / 2.0;

            var state = gfx.Save();
            gfx.TranslateTransform(centerX, centerY);
            var angle = geom.Rotate switch
            {
                90 => -90.0,
                180 => 180.0,
                270 => 90.0,
                _ => 0.0,
            };
            if (angle != 0.0)
                gfx.RotateTransform(angle);

            gfx.DrawImage(image, -width / 2.0, -height / 2.0, width, height);
            gfx.Restore(state);
        });
    }

    private static MemoryStream CreateReadOnlyStream(ReadOnlyMemory<byte> bytes)
        => MemoryMarshal.TryGetArray(bytes, out var segment) && segment.Array is not null
            ? new MemoryStream(segment.Array, segment.Offset, segment.Count, writable: false)
            : new MemoryStream(bytes.ToArray(), writable: false);
}
