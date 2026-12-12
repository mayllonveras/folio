using Quillio.Core;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Quillio.Core.Tests;

public sealed class PrintLayoutTests
{
    // A4 em unidades do WPF (1/96 pol): 793,7 x 1122,5.
    private const double PaperWidth = 793.7;
    private const double PaperHeight = 1122.5;

    [Fact]
    public void Pages_All_ListsEveryPage()
        => Assert.Equal(new[] { 0, 1, 2, 3 }, PrintLayout.Pages(PrintScope.All, 4, currentPageIndex: 2));

    [Fact]
    public void Pages_CurrentPage_UsesTheCurrentIndex()
        => Assert.Equal(new[] { 2 }, PrintLayout.Pages(PrintScope.CurrentPage, 4, currentPageIndex: 2));

    [Fact]
    public void Pages_Range_IsOneBasedAndInclusive()
        => Assert.Equal(new[] { 1, 2 }, PrintLayout.Pages(PrintScope.Range, 4, 0, fromPage: 2, toPage: 3));

    [Fact]
    public void Pages_Range_AcceptsReversedAndClipsBeyondTheDocument()
    {
        Assert.Equal(new[] { 1, 2 }, PrintLayout.Pages(PrintScope.Range, 4, 0, fromPage: 3, toPage: 2));
        Assert.Equal(new[] { 2, 3 }, PrintLayout.Pages(PrintScope.Range, 4, 0, fromPage: 3, toPage: 99));
    }

    [Fact]
    public void Pages_Range_OutsideTheDocumentIsRejected()
        => Assert.Throws<ArgumentOutOfRangeException>(() => PrintLayout.Pages(PrintScope.Range, 4, 0, fromPage: 5, toPage: 9));

    [Fact]
    public void Fit_PortraitPageOnPortraitPaper_FillsTheWidthAndCentersVertically()
    {
        // Carta (612 x 792 pt) é mais "larga" que o A4: encosta nas laterais e sobra em cima e embaixo.
        var placement = PrintLayout.Fit(new PdfPageSize(612, 792), 0, 0, PaperWidth, PaperHeight);

        Assert.False(placement.Rotate);
        Assert.Equal(0, placement.X, 3);
        Assert.Equal(PaperWidth, placement.Width, 3);
        Assert.Equal(PaperWidth * 792 / 612, placement.Height, 3);
        Assert.Equal((PaperHeight - placement.Height) / 2, placement.Y, 3);
    }

    [Fact]
    public void Fit_LandscapePageOnPortraitPaper_IsRotated()
    {
        var placement = PrintLayout.Fit(new PdfPageSize(842, 595), 0, 0, PaperWidth, PaperHeight);

        Assert.True(placement.Rotate);
        // Girada, a página ocupa o papel em pé, com a mesma proporção.
        Assert.True(placement.Height > placement.Width);
        Assert.Equal(842.0 / 595, placement.Height / placement.Width, 3);
    }

    [Fact]
    public void Fit_StaysInsideThePrintableArea()
    {
        var placement = PrintLayout.Fit(new PdfPageSize(595, 842), 20, 30, 700, 1000);

        Assert.True(placement.X >= 20 - 1e-9 && placement.Y >= 30 - 1e-9);
        Assert.True(placement.X + placement.Width <= 720 + 1e-9);
        Assert.True(placement.Y + placement.Height <= 1030 + 1e-9);
    }

    [Fact]
    public void Fit_SmallPageIsEnlargedToTheArea()
    {
        var placement = PrintLayout.Fit(new PdfPageSize(100, 100), 0, 0, 400, 400);

        Assert.Equal(400, placement.Width, 3);
        Assert.Equal(400, placement.Height, 3);
    }

    [Fact]
    public void RenderScale_MatchesThePrinterResolution()
    {
        // Uma página A4 ocupando 8,27 pol de largura a 300 dpi precisa de ~2480 pixels: 2480 / 595 pt ≈ 4,17.
        var page = new PdfPageSize(595, 842);
        var placement = new PrintPlacement(false, 0, 0, 595 / 72.0 * 96, 842 / 72.0 * 96);

        Assert.Equal(300 / 72.0, PrintLayout.RenderScale(page, placement, 300), 6);
    }

    [Fact]
    public void RenderScale_UsesTheRotatedSideAndCapsTheResolution()
    {
        var page = new PdfPageSize(842, 595);
        var placement = new PrintPlacement(true, 0, 0, 595 / 72.0 * 96, 842 / 72.0 * 96);

        Assert.Equal(300 / 72.0, PrintLayout.RenderScale(page, placement, 300), 6);
        Assert.Equal(PrintLayout.MaxDpi / 72.0, PrintLayout.RenderScale(page, placement, 2400), 6);
        Assert.Equal(PrintLayout.DefaultDpi / 72.0, PrintLayout.RenderScale(page, placement, 0), 6);
    }

    [Fact]
    public void RenderForPrinting_DrawsPageContentAndAnnotations()
    {
        var document = new PdfDocument();
        var page = document.AddPage();
        page.Width = XUnit.FromPoint(200);
        page.Height = XUnit.FromPoint(200);
        using (var graphics = XGraphics.FromPdfPage(page))
            graphics.DrawRectangle(XBrushes.Red, new XRect(0, 0, 50, 50));
        using var stream = new MemoryStream();
        document.Save(stream, closeStream: false);
        var pdf = PdfAnnotations.AddHighlight(stream.ToArray(), 0, new[] { new PdfRect(100, 20, 180, 40) });

        using var renderer = PdfRenderer.Open(pdf);
        var printed = renderer.Render(0, 1, forPrinting: true);

        (byte R, byte G, byte B) At(int x, int y)
        {
            var i = y * printed.Stride + x * 4;
            return (printed.Bgra[i + 2], printed.Bgra[i + 1], printed.Bgra[i]);
        }

        var red = At(25, 25);
        Assert.True(red.R > 200 && red.G < 60, $"Conteúdo da página: {red}");
        var yellow = At(140, 200 - 30);
        Assert.True(yellow.R > 200 && yellow.G > 180 && yellow.B < 80, $"Destaque: {yellow}");
    }
}
