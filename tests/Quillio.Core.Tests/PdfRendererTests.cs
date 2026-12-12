using Quillio.Core;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Quillio.Core.Tests;

public sealed class PdfRendererTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "quillio-render-tests-" + Guid.NewGuid().ToString("N"));

    public PdfRendererTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>Cria um PDF em que cada página tem um quadrado vermelho de 100x100 pt no canto superior esquerdo.</summary>
    private string CreatePdf(string name, params (double Width, double Height)[] pages)
    {
        var document = new PdfDocument();
        foreach (var (width, height) in pages)
        {
            var page = document.AddPage();
            page.Width = XUnit.FromPoint(width);
            page.Height = XUnit.FromPoint(height);
            using var graphics = XGraphics.FromPdfPage(page);
            graphics.DrawRectangle(XBrushes.Red, new XRect(0, 0, 100, 100));
        }

        var path = Path.Combine(_dir, name);
        document.Save(path);
        return path;
    }

    private static (byte B, byte G, byte R, byte A) Pixel(RenderedPage page, int x, int y)
    {
        var i = y * page.Stride + x * 4;
        return (page.Bgra[i], page.Bgra[i + 1], page.Bgra[i + 2], page.Bgra[i + 3]);
    }

    [Fact]
    public void Open_ReadsPageCountAndSizes()
    {
        var path = CreatePdf("a.pdf", (200, 300), (400, 150));

        using var renderer = PdfRenderer.Open(path);

        Assert.Equal(2, renderer.PageCount);
        Assert.Equal(new PdfPageSize(200, 300), renderer.PageSizes[0]);
        Assert.Equal(new PdfPageSize(400, 150), renderer.PageSizes[1]);
    }

    [Fact]
    public void Open_RejectsAFileThatIsNotAPdf()
    {
        var path = Path.Combine(_dir, "nao-e-pdf.pdf");
        File.WriteAllText(path, "isto não é um PDF");

        var ex = Assert.Throws<PdfOpenException>(() => PdfRenderer.Open(path));

        Assert.Equal(PdfOpenFailure.InvalidFormat, ex.Failure);
        Assert.DoesNotContain("ErrorCode", ex.Message); // sem o texto cru, em inglês, do PDFium
    }

    [Fact]
    public void Open_RejectsAMissingFile()
    {
        var ex = Assert.Throws<PdfOpenException>(() => PdfRenderer.Open(Path.Combine(_dir, "nao-existe.pdf")));

        Assert.Equal(PdfOpenFailure.Unreadable, ex.Failure);
    }

    [Fact]
    public void Open_RejectsAnEmptyFile()
    {
        var path = Path.Combine(_dir, "vazio.pdf");
        File.WriteAllBytes(path, Array.Empty<byte>());

        var ex = Assert.Throws<PdfOpenException>(() => PdfRenderer.Open(path));

        Assert.Equal(PdfOpenFailure.InvalidFormat, ex.Failure);
    }

    [Fact]
    public void Open_ReportsAPasswordProtectedPdf()
    {
        var document = new PdfDocument();
        document.AddPage();
        document.SecuritySettings.UserPassword = "segredo";
        document.SecuritySettings.OwnerPassword = "dono";
        var path = Path.Combine(_dir, "com-senha.pdf");
        document.Save(path);

        var ex = Assert.Throws<PdfOpenException>(() => PdfRenderer.Open(path));

        Assert.Equal(PdfOpenFailure.PasswordProtected, ex.Failure);
    }

    [Fact]
    public void Render_ProducesTheExpectedSizeAndPaintsContent()
    {
        var path = CreatePdf("a.pdf", (200, 300));
        using var renderer = PdfRenderer.Open(path);

        var page = renderer.Render(0, 2.0);

        Assert.Equal(400, page.PixelWidth);
        Assert.Equal(600, page.PixelHeight);
        Assert.Equal(page.PixelWidth * page.PixelHeight * 4, page.Bgra.Length);

        var red = Pixel(page, 50, 50);   // dentro do quadrado vermelho (0..200 px)
        Assert.True(red.R > 200 && red.G < 60 && red.B < 60, $"esperava vermelho, veio {red}");

        var background = Pixel(page, 350, 550);  // fora do quadrado
        Assert.Equal((255, 255, 255, 255), ((int)background.B, (int)background.G, (int)background.R, (int)background.A));
    }

    [Fact]
    public void Render_BackgroundIsOpaqueWhiteEverywhereOutsideTheContent()
    {
        var path = CreatePdf("a.pdf", (100, 100));
        using var renderer = PdfRenderer.Open(path);

        var page = renderer.Render(0, 1.0);

        for (var i = 0; i < page.Bgra.Length; i += 4)
            Assert.Equal(255, page.Bgra[i + 3]);
    }

    [Fact]
    public void Render_SupportsSeveralScalesOnTheSameDocument()
    {
        var path = CreatePdf("a.pdf", (100, 200));
        using var renderer = PdfRenderer.Open(path);

        var small = renderer.Render(0, 0.5);
        var large = renderer.Render(0, 3.0);
        var small2 = renderer.Render(0, 0.5);

        Assert.Equal((50, 100), (small.PixelWidth, small.PixelHeight));
        Assert.Equal((300, 600), (large.PixelWidth, large.PixelHeight));
        Assert.Equal(small.Bgra, small2.Bgra);
    }

    [Fact]
    public void Render_ReducesTheScaleWhenThePageWouldBeHuge()
    {
        var path = CreatePdf("a.pdf", (600, 800));
        using var renderer = PdfRenderer.Open(path);

        var page = renderer.Render(0, 100.0);

        Assert.True((long)page.PixelWidth * page.PixelHeight <= PdfRenderer.MaxPixels * 1.01);
    }

    [Fact]
    public void Render_RejectsInvalidArguments()
    {
        var path = CreatePdf("a.pdf", (100, 100));
        using var renderer = PdfRenderer.Open(path);

        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.Render(1, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.Render(-1, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.Render(0, 0));
    }

    [Fact]
    public void Render_AfterDispose_Throws()
    {
        var path = CreatePdf("a.pdf", (100, 100));
        var renderer = PdfRenderer.Open(path);
        renderer.Dispose();

        Assert.Throws<ObjectDisposedException>(() => renderer.Render(0, 1.0));
    }

    [Fact]
    public async Task Render_WorksFromManyThreadsAtOnce()
    {
        var path = CreatePdf("a.pdf", (100, 100), (200, 200), (300, 300));
        using var renderer = PdfRenderer.Open(path);

        var tasks = Enumerable.Range(0, 24)
            .Select(i => Task.Run(() => renderer.Render(i % 3, 0.5 + (i % 4) * 0.5)))
            .ToArray();
        var pages = await Task.WhenAll(tasks);

        Assert.All(pages, p => Assert.True(p.PixelWidth > 0 && p.PixelHeight > 0));
    }

    [Fact]
    public void OpenRenderDispose_ManyTimesWithGarbageCollection_DoesNotCrash()
    {
        // Regressão: com o leitor de alto nível do Docnet, fechar documentos derrubava o processo
        // (AccessViolationException em FPDF_ExitFormFillEnvironment), principalmente com coletas de lixo no meio.
        var path = CreatePdf("a.pdf", (100, 100), (200, 200), (300, 300));

        for (var i = 0; i < 150; i++)
        {
            using var renderer = PdfRenderer.Open(path);
            var page = renderer.Render(i % 3, 0.5 + (i % 4) * 0.5);
            Assert.True(page.PixelWidth > 0);

            if (i % 25 == 0)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
    }

    [Fact]
    public async Task OpenAndDispose_FromManyThreadsAtOnce_Works()
    {
        var path = CreatePdf("a.pdf", (100, 100), (200, 200));

        var tasks = Enumerable.Range(0, 16).Select(_ => Task.Run(() =>
        {
            using var renderer = PdfRenderer.Open(path);
            return renderer.Render(1, 1.0).PixelWidth;
        })).ToArray();

        Assert.All(await Task.WhenAll(tasks), width => Assert.Equal(200, width));
    }

    [Fact]
    public void Open_DoesNotKeepTheFileLocked()
    {
        var path = CreatePdf("a.pdf", (100, 100));
        using var renderer = PdfRenderer.Open(path);

        File.Delete(path); // falharia com IOException se o arquivo ainda estivesse aberto

        Assert.False(File.Exists(path));
        Assert.Equal(100, renderer.Render(0, 1.0).PixelWidth);
    }

    [Fact]
    public void OpenFromBytes_ReadsSizesRendersAndIsolatesCallerBuffer()
    {
        var path = CreatePdf("a.pdf", (200, 300), (400, 150));
        var bytes = File.ReadAllBytes(path);

        using var renderer = PdfRenderer.Open(bytes);
        Array.Clear(bytes); // o renderizador mantém sua própria cópia fixa

        Assert.Equal(2, renderer.PageCount);
        Assert.Equal(new PdfPageSize(200, 300), renderer.PageSizes[0]);
        Assert.Equal(new PdfPageSize(400, 150), renderer.PageSizes[1]);

        var rendered = renderer.Render(0, 1.0);
        var red = Pixel(rendered, 25, 25);
        Assert.True(red.R > 200 && red.G < 60 && red.B < 60);
    }

    [Fact]
    public void OpenFromBytes_RejectsEmptyAndInvalidData()
    {
        var emptyEx = Assert.Throws<PdfOpenException>(() => PdfRenderer.Open(ReadOnlySpan<byte>.Empty));
        Assert.Equal(PdfOpenFailure.InvalidFormat, emptyEx.Failure);

        var invalidEx = Assert.Throws<PdfOpenException>(() => PdfRenderer.Open("não é pdf"u8));
        Assert.Equal(PdfOpenFailure.InvalidFormat, invalidEx.Failure);
    }

    [Fact]
    public void Crop_ExtractsExactPixelSubregion()
    {
        // Imagem 4x4 com um pixel azul em (2, 1).
        var bgra = new byte[4 * 4 * 4];
        var blueIndex = (1 * 4 + 2) * 4;
        bgra[blueIndex] = 255;
        bgra[blueIndex + 3] = 255;
        var page = new RenderedPage(4, 4, bgra);

        var cropped = page.Crop(1, 1, 2, 2);

        Assert.Equal(2, cropped.PixelWidth);
        Assert.Equal(2, cropped.PixelHeight);
        Assert.Equal((255, 0, 0, 255), Pixel(cropped, 1, 0));
    }

    [Fact]
    public void RenderArea_RendersSelectedRegionInPdfPoints()
    {
        // CreatePdf desenha um quadrado vermelho de 100x100 pt em (0,0) e deixa o resto branco.
        var path = CreatePdf("area.pdf", (200, 200));
        using var renderer = PdfRenderer.Open(path);

        var redArea = renderer.RenderArea(0, 10, 10, 40, 30, scale: 2.0);
        Assert.Equal(80, redArea.PixelWidth);
        Assert.Equal(60, redArea.PixelHeight);
        var redPixel = Pixel(redArea, 40, 30);
        Assert.True(redPixel.R > 200 && redPixel.G < 60 && redPixel.B < 60);

        var whiteArea = renderer.RenderArea(0, 120, 120, 50, 50, scale: 2.0);
        Assert.Equal(100, whiteArea.PixelWidth);
        Assert.Equal(100, whiteArea.PixelHeight);
        var whitePixel = Pixel(whiteArea, 50, 50);
        Assert.True(whitePixel.R > 240 && whitePixel.G > 240 && whitePixel.B > 240);
    }

    [Fact]
    public void RenderArea_ClampsToPageBoundsAndRejectsInvalidSize()
    {
        var path = CreatePdf("clamp.pdf", (200, 200));
        using var renderer = PdfRenderer.Open(path);

        var clamped = renderer.RenderArea(0, 150, 150, 100, 100, scale: 1.0);
        Assert.Equal(50, clamped.PixelWidth);
        Assert.Equal(50, clamped.PixelHeight);

        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.RenderArea(0, 0, 0, 0, 10, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.RenderArea(0, 0, 0, 10, -5, 1.0));
    }
}
