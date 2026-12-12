using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Quillio.Core;

namespace Quillio.App.Services;

/// <summary>
/// Entrega ao spooler do Windows uma página por vez, renderizada pelo PDFium na resolução da impressora.
/// Renderizar sob demanda mantém na memória só a página que está sendo impressa (até ~140 MB numa página grande),
/// em vez do documento inteiro. Os cálculos de encaixe e resolução ficam no <see cref="PrintLayout"/>, com testes.
/// </summary>
public sealed class PdfPrintPaginator : DocumentPaginator
{
    private readonly PdfRenderer _renderer;
    private readonly IReadOnlyList<int> _pages;
    private readonly Rect _printableArea;
    private readonly double _dpi;
    private Size _pageSize;

    /// <param name="renderer">Uma cópia do documento só para a impressão: edições feitas durante a impressão não a afetam.</param>
    /// <param name="pages">Índices das páginas, na ordem de impressão.</param>
    /// <param name="paperSize">Tamanho do papel, em 1/96 de polegada.</param>
    /// <param name="printableArea">Área em que a impressora consegue imprimir, nas mesmas unidades.</param>
    /// <param name="dpi">Resolução da impressora.</param>
    public PdfPrintPaginator(PdfRenderer renderer, IReadOnlyList<int> pages, Size paperSize, Rect printableArea, double dpi)
    {
        _renderer = renderer;
        _pages = pages;
        _pageSize = paperSize;
        _printableArea = printableArea.IsEmpty || printableArea.Width <= 0 || printableArea.Height <= 0
            ? new Rect(paperSize)
            : printableArea;
        _dpi = dpi;
    }

    public override bool IsPageCountValid => true;

    public override int PageCount => _pages.Count;

    public override Size PageSize
    {
        get => _pageSize;
        set => _pageSize = value;
    }

    public override IDocumentPaginatorSource? Source => null;

    public override DocumentPage GetPage(int pageNumber)
    {
        if (pageNumber < 0 || pageNumber >= _pages.Count)
            return DocumentPage.Missing;

        var index = _pages[pageNumber];
        var size = _renderer.PageSizes[index];
        var placement = PrintLayout.Fit(size, _printableArea.X, _printableArea.Y, _printableArea.Width, _printableArea.Height);
        var rendered = _renderer.Render(index, PrintLayout.RenderScale(size, placement, _dpi), forPrinting: true);

        var image = BitmapSource.Create(
            rendered.PixelWidth, rendered.PixelHeight, 96, 96, PixelFormats.Bgr32, null, rendered.Bgra, rendered.Stride);
        image.Freeze();

        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            if (!placement.Rotate)
            {
                context.DrawImage(image, new Rect(placement.X, placement.Y, placement.Width, placement.Height));
            }
            else
            {
                // Gira 90° no sentido horário: a imagem, desenhada em pé na origem com a largura da página como altura no
                // papel, é girada e depois levada para o canto do retângulo calculado.
                context.PushTransform(new TranslateTransform(placement.X + placement.Width, placement.Y));
                context.PushTransform(new RotateTransform(90));
                context.DrawImage(image, new Rect(0, 0, placement.Height, placement.Width));
                context.Pop();
                context.Pop();
            }
        }

        var whole = new Rect(_pageSize);
        return new DocumentPage(visual, _pageSize, whole, whole);
    }
}
