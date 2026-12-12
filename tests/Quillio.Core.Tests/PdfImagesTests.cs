using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Quillio.Core.Tests;

public sealed class PdfImagesTests
{
    // PNG de 1x1 pixel vermelho
    private static readonly byte[] RedPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    [Fact]
    public void InsertImageVisual_DrawsImageAtVisualCoordinates()
    {
        var pdf = CreateBlankPdf(200, 200);

        var updated = PdfImages.InsertImageVisual(pdf, 0, RedPng, left: 40, top: 60, width: 80, height: 60);

        using var renderer = PdfRenderer.OpenPinned(PdfRenderer.PinCopy(updated));
        var rendered = renderer.Render(0, scale: 1.0);

        // Centro da imagem (80, 90) deve estar vermelho; canto superior esquerdo (10, 10) deve continuar branco.
        AssertPixelIsRed(rendered, x: 80, y: 90);
        AssertPixelIsWhite(rendered, x: 10, y: 10);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void InsertImageVisual_RespectsPageRotation(int rotate)
    {
        var pdf = CreateBlankPdf(200, 200, rotate: rotate);

        // Coloca a imagem no quadrante superior esquerdo visual (10, 10, 50, 50).
        var updated = PdfImages.InsertImageVisual(pdf, 0, RedPng, left: 10, top: 10, width: 50, height: 50);

        using var renderer = PdfRenderer.OpenPinned(PdfRenderer.PinCopy(updated));
        var rendered = renderer.Render(0, scale: 1.0);

        AssertPixelIsRed(rendered, x: 35, y: 35);
        AssertPixelIsWhite(rendered, x: 170, y: 170);
    }

    [Fact]
    public void InsertImageVisual_RespectsNonZeroCropBoxOrigin()
    {
        var document = new PdfDocument();
        var page = document.AddPage();
        page.MediaBox = new PdfRectangle(new XRect(0, 0, 300, 300));
        page.CropBox = new PdfRectangle(new XRect(50, 50, 200, 200));
        var pdf = Save(document);

        // (10, 10, 50, 50) no espaço visual da CropBox deve aparecer em (35, 35) na renderização.
        var updated = PdfImages.InsertImageVisual(pdf, 0, RedPng, left: 10, top: 10, width: 50, height: 50);

        using var renderer = PdfRenderer.OpenPinned(PdfRenderer.PinCopy(updated));
        var rendered = renderer.Render(0, scale: 1.0);

        AssertPixelIsRed(rendered, x: 35, y: 35);
        AssertPixelIsWhite(rendered, x: 170, y: 170);
    }

    [Fact]
    public void InsertImageVisual_ValidatesArguments()
    {
        var pdf = CreateBlankPdf(200, 200);

        Assert.Throws<ArgumentException>(() => PdfImages.InsertImageVisual(pdf, 0, Array.Empty<byte>(), 10, 10, 50, 50));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfImages.InsertImageVisual(pdf, 0, RedPng, 10, 10, 0, 50));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfImages.InsertImageVisual(pdf, 0, RedPng, 10, 10, 50, -5));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfImages.InsertImageVisual(pdf, 1, RedPng, 10, 10, 50, 50));
        Assert.Throws<PdfEditException>(() => PdfImages.InsertImageVisual(pdf, 0, new byte[] { 1, 2, 3, 4 }, 10, 10, 50, 50));
    }

    [Fact]
    public async Task EditableDocument_InsertImageAsync_SupportsUndoAndRedo()
    {
        var pdf = CreateBlankPdf(200, 200);
        using var doc = EditableDocument.Open(pdf);

        var change = await doc.InsertImageAsync(0, RedPng, left: 20, top: 20, width: 60, height: 60);
        Assert.Equal(new[] { 0 }, change.ModifiedIndexes);
        Assert.True(doc.HasUnsavedChanges);
        Assert.True(doc.CanUndo);

        var afterInsert = doc.RenderPage(0, scale: 1.0);
        AssertPixelIsRed(afterInsert, x: 50, y: 50);

        await doc.UndoAsync();
        Assert.False(doc.HasUnsavedChanges);
        var afterUndo = doc.RenderPage(0, scale: 1.0);
        AssertPixelIsWhite(afterUndo, x: 50, y: 50);

        await doc.RedoAsync();
        Assert.True(doc.HasUnsavedChanges);
        var afterRedo = doc.RenderPage(0, scale: 1.0);
        AssertPixelIsRed(afterRedo, x: 50, y: 50);
    }

    private static byte[] CreateBlankPdf(double width, double height, int rotate = 0)
    {
        var document = new PdfDocument();
        var page = document.AddPage();
        page.Width = XUnit.FromPoint(width);
        page.Height = XUnit.FromPoint(height);
        if (rotate != 0)
            page.Rotate = rotate;
        return Save(document);
    }

    private static byte[] Save(PdfDocument document)
    {
        using var ms = new MemoryStream();
        document.Save(ms, closeStream: false);
        return ms.ToArray();
    }

    private static void AssertPixelIsRed(RenderedPage page, int x, int y)
    {
        var (b, g, r) = PixelAt(page, x, y);
        Assert.True(r > 200 && g < 60 && b < 60, $"Esperado vermelho em ({x}, {y}), obtido RGB({r}, {g}, {b}).");
    }

    private static void AssertPixelIsWhite(RenderedPage page, int x, int y)
    {
        var (b, g, r) = PixelAt(page, x, y);
        Assert.True(r > 240 && g > 240 && b > 240, $"Esperado branco em ({x}, {y}), obtido RGB({r}, {g}, {b}).");
    }

    private static (byte B, byte G, byte R) PixelAt(RenderedPage page, int x, int y)
    {
        var offset = y * page.Stride + x * 4;
        return (page.BgraPixels[offset], page.BgraPixels[offset + 1], page.BgraPixels[offset + 2]);
    }
}
