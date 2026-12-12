using Quillio.Core;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace Quillio.Core.Tests;

/// <summary>
/// Prova de conceito da #10: anotações gravadas pelo <see cref="PdfAnnotations"/> ficam no arquivo como anotações
/// padrão, com aparência própria, e o PDFium (o motor do Chrome e do Edge) as desenha.
/// </summary>
public sealed class PdfAnnotationsTests
{
    private const double PageWidth = 400;
    private const double PageHeight = 300;

    private const string Accented = "Ação, coração, pão, avô, pinguim, ü — “Olá”, professor!";

    private static byte[] BlankPdf(int pages = 1)
    {
        var document = new PdfDocument();
        for (var i = 0; i < pages; i++)
        {
            var page = document.AddPage();
            page.Width = XUnit.FromPoint(PageWidth);
            page.Height = XUnit.FromPoint(PageHeight);
        }

        using var stream = new MemoryStream();
        document.Save(stream, closeStream: false);
        return stream.ToArray();
    }

    private static PdfDictionary[] Annotations(byte[] pdf, int pageIndex = 0)
    {
        using var stream = new MemoryStream(pdf);
        using var document = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        var annots = document.Pages[pageIndex].Elements.GetArray("/Annots");
        if (annots is null) return Array.Empty<PdfDictionary>();
        return annots.Elements.Select(item => (PdfDictionary)((PdfReference)item).Value).ToArray();
    }

    /// <summary>Quantos pixels dentro do retângulo (em pontos do PDF) não são brancos, renderizando a 1 pixel por ponto.</summary>
    private static int InkedPixels(byte[] pdf, PdfRect area, Func<(byte R, byte G, byte B), bool>? matches = null)
    {
        using var renderer = PdfRenderer.Open(pdf);
        var page = renderer.Render(0, 1);
        var count = 0;
        for (var y = (int)(PageHeight - area.Top); y < (int)(PageHeight - area.Bottom); y++)
            for (var x = (int)area.Left; x < (int)area.Right; x++)
            {
                var i = y * page.Stride + x * 4;
                var pixel = (R: page.Bgra[i + 2], G: page.Bgra[i + 1], B: page.Bgra[i]);
                if (pixel is not (255, 255, 255) && (matches is null || matches(pixel))) count++;
            }
        return count;
    }

    private static PdfRect RectOf(PdfDictionary annotation)
    {
        var r = annotation.Elements.GetArray("/Rect")!;
        double At(int i) => r.Elements.GetReal(i); // "20" volta como inteiro, "20.5" como real
        return new PdfRect(At(0), At(1), At(2), At(3));
    }

    [Fact]
    public void AddFreeText_StoresTheFullTextWithAccents()
    {
        var output = PdfAnnotations.AddFreeText(BlankPdf(), 0, left: 20, top: 280, width: 360, Accented);

        var annotation = Assert.Single(Annotations(output));
        Assert.Equal("/FreeText", annotation.Elements.GetName("/Subtype"));
        Assert.Equal(Accented, annotation.Elements.GetString("/Contents"));
        Assert.StartsWith("/Helv 12 Tf", annotation.Elements.GetString("/DA"));
    }

    [Fact]
    public void AddFreeText_AppearanceCarriesItsOwnFont()
    {
        var output = PdfAnnotations.AddFreeText(BlankPdf(), 0, 20, 280, 360, Accented);

        // Sem a fonte nos recursos da aparência, leitores como o Poppler não desenham o texto.
        var annotation = Assert.Single(Annotations(output));
        var form = (PdfDictionary)annotation.Elements.GetDictionary("/AP")!.Elements.GetReference("/N")!.Value;
        var font = form.Elements.GetDictionary("/Resources")!.Elements.GetDictionary("/Font")!.Elements.GetDictionary("/Helv")!;
        Assert.Equal("/Helvetica", font.Elements.GetName("/BaseFont"));
        Assert.Equal("/WinAnsiEncoding", font.Elements.GetName("/Encoding"));

        // "ç" e "ã" saem com os códigos da WinAnsiEncoding (0xE7 e 0xE3), não como "?".
        var content = form.Stream!.UnfilteredValue;
        Assert.Contains((byte)0xE7, content);
        Assert.Contains((byte)0xE3, content);
        Assert.DoesNotContain((byte)'?', content);
    }

    [Fact]
    public void AddFreeText_IsDrawnByPdfium()
    {
        var output = PdfAnnotations.AddFreeText(BlankPdf(), 0, 20, 280, 360, "Olá, mundo", color: new PdfColor(0, 0, 255));

        var rect = RectOf(Assert.Single(Annotations(output)));
        Assert.True(InkedPixels(output, rect, p => p.B > p.R + 60) > 20, "O texto azul deveria aparecer na caixa.");
        Assert.Equal(0, InkedPixels(output, new PdfRect(0, 0, PageWidth, rect.Bottom - 2)));
    }

    [Fact]
    public void AddFreeText_WrapsLongTextAndGrowsTheBox()
    {
        var oneLine = RectOf(Annotations(PdfAnnotations.AddFreeText(BlankPdf(), 0, 20, 280, 200, "curto")).Single());
        var longText = string.Join(' ', Enumerable.Repeat("palavra", 30));
        var wrapped = RectOf(Annotations(PdfAnnotations.AddFreeText(BlankPdf(), 0, 20, 280, 200, longText)).Single());

        Assert.Equal(280, wrapped.Top, 3);
        Assert.Equal(220, wrapped.Right, 3); // a largura pedida não muda
        Assert.True(wrapped.Height > 4 * oneLine.Height, $"Altura {wrapped.Height} para várias linhas.");
    }

    [Fact]
    public void AddFreeText_KeepsCharactersOutsideTheFontInTheContents()
    {
        const string text = "Grego: αβγ";
        var output = PdfAnnotations.AddFreeText(BlankPdf(), 0, 20, 280, 360, text);

        Assert.Equal(text, Annotations(output).Single().Elements.GetString("/Contents"));
    }

    [Fact]
    public void AddHighlight_IsStoredWithQuadPointsAndDrawnYellow()
    {
        var area = new PdfRect(50, 200, 250, 220);
        var output = PdfAnnotations.AddHighlight(BlankPdf(), 0, new[] { area });

        var annotation = Assert.Single(Annotations(output));
        Assert.Equal("/Highlight", annotation.Elements.GetName("/Subtype"));
        Assert.Equal(8, annotation.Elements.GetArray("/QuadPoints")!.Elements.Count);

        var yellow = InkedPixels(output, area, p => p.R > 230 && p.G > 200 && p.B < 80);
        Assert.True(yellow > 0.9 * area.Width * area.Height, $"Só {yellow} pixels amarelos.");
    }

    [Fact]
    public void Annotations_AccumulateAndKeepThePageContent()
    {
        var pdf = BlankPdf(pages: 2);
        pdf = PdfAnnotations.AddHighlight(pdf, 1, new[] { new PdfRect(10, 10, 100, 30) });
        pdf = PdfAnnotations.AddFreeText(pdf, 1, 10, 290, 200, "primeira");
        pdf = PdfAnnotations.AddFreeText(pdf, 1, 10, 200, 200, "segunda");

        Assert.Empty(Annotations(pdf, 0));
        Assert.Equal(
            new[] { "/Highlight", "/FreeText", "/FreeText" },
            Annotations(pdf, 1).Select(a => a.Elements.GetName("/Subtype")));
        using var renderer = PdfRenderer.Open(pdf);
        Assert.Equal(2, renderer.PageCount);
    }

    [Fact]
    public void Annotations_SurviveAPageOperation()
    {
        var pdf = PdfAnnotations.AddFreeText(BlankPdf(), 0, 20, 280, 360, Accented);

        pdf = EditableDocument.DefaultEditor.InsertBlankPage(pdf, 0);

        Assert.Equal(Accented, Annotations(pdf, 1).Single().Elements.GetString("/Contents"));
    }

    [Fact]
    public void InvalidArguments_AreRejected()
    {
        var pdf = BlankPdf();

        Assert.Throws<ArgumentOutOfRangeException>(() => PdfAnnotations.AddFreeText(pdf, 1, 0, 100, 100, "x"));
        Assert.Throws<ArgumentException>(() => PdfAnnotations.AddFreeText(pdf, 0, 0, 100, 100, "  "));
        Assert.Throws<ArgumentException>(() => PdfAnnotations.AddHighlight(pdf, 0, Array.Empty<PdfRect>()));
        Assert.Throws<ArgumentException>(() => PdfAnnotations.AddHighlight(pdf, 0, new[] { new PdfRect(10, 10, 5, 20) }));
    }

    /// <summary>
    /// Gera o PDF de amostra para conferir à mão em outros leitores (Acrobat, Chrome, Edge, Preview). Só roda quando a
    /// variável de ambiente QUILLIO_POC_OUTPUT aponta para uma pasta.
    /// </summary>
    [Fact]
    public void WritesSampleForManualCheck_WhenRequested()
    {
        var folder = Environment.GetEnvironmentVariable("QUILLIO_POC_OUTPUT");
        if (string.IsNullOrEmpty(folder)) return;

        // Texto preto de verdade no conteúdo da página, para ver que o destaque não o encobre. Escrito direto como
        // fluxo de conteúdo porque o XGraphics do PDFsharp exige configurar um resolvedor de fontes. Confira à mão
        // que o texto aparece: este teste não verifica a amostra.
        var document = new PdfDocument();
        var page = document.AddPage();
        var top = page.Height.Point;
        var font = new PdfDictionary(document);
        font.Elements.SetName("/Type", "/Font");
        font.Elements.SetName("/Subtype", "/Type1");
        font.Elements.SetName("/BaseFont", "/Helvetica");
        font.Elements.SetName("/Encoding", "/WinAnsiEncoding");
        document.Internals.AddObject(font);
        var fonts = new PdfDictionary(document);
        fonts.Elements.SetReference("/F1", font);
        page.Resources.Elements["/Font"] = fonts;
        // O fluxo é montado à mão e ligado direto em /Contents: o conteúdo criado por page.Contents.CreateSingleContent()
        // era descartado ao salvar (a página saía com /Contents vazio).
        var content = new PdfDictionary(document);
        content.CreateStream(System.Text.Encoding.ASCII.GetBytes(
            $"BT /F1 16 Tf 74 {(top - 78).ToString(System.Globalization.CultureInfo.InvariantCulture)} Td (Texto original da pagina, sob o destaque) Tj ET"));
        document.Internals.AddObject(content);
        page.Elements.SetReference("/Contents", content);
        using var stream = new MemoryStream();
        document.Save(stream, closeStream: false);

        var pdf = PdfAnnotations.AddHighlight(stream.ToArray(), 0, new[] { new PdfRect(72, top - 84, 420, top - 60) });
        pdf = PdfAnnotations.AddFreeText(pdf, 0, 72, top - 120, 300,
            Accented + "\nSegunda linha, com quebra automática quando o texto passa da largura da caixa.",
            fontSize: 14, color: new PdfColor(0, 0, 200));

        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "quillio-anotacoes-poc.pdf"), pdf);
    }

    private static int InkedVisualPixels(byte[] pdf, double left, double top, double width, double height, Func<(byte R, byte G, byte B), bool>? matches = null)
    {
        using var renderer = PdfRenderer.Open(pdf);
        var page = renderer.Render(0, 1);
        var x0 = Math.Clamp((int)Math.Floor(left), 0, page.PixelWidth);
        var x1 = Math.Clamp((int)Math.Ceiling(left + width), 0, page.PixelWidth);
        var y0 = Math.Clamp((int)Math.Floor(top), 0, page.PixelHeight);
        var y1 = Math.Clamp((int)Math.Ceiling(top + height), 0, page.PixelHeight);
        var count = 0;
        for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
            {
                var i = y * page.Stride + x * 4;
                var pixel = (R: page.Bgra[i + 2], G: page.Bgra[i + 1], B: page.Bgra[i]);
                if (pixel is not (255, 255, 255) && (matches is null || matches(pixel))) count++;
            }

        return count;
    }

    [Fact]
    public void VisualFreeText_AddReadUpdateRemove_RoundTripsCoordinatesStyleAndRenderedInk()
    {
        var color = new PdfColor(29, 78, 216);
        var (pdf, created) = PdfAnnotations.AddFreeTextVisual(
            BlankPdf(pages: 2), 0, left: 30, top: 40, width: 220, text: Accented, fontSize: 14, color: color);

        var list = PdfAnnotations.GetFreeTextAnnotations(pdf, 0);
        var loaded = Assert.Single(list);
        Assert.Equal(created.Id, loaded.Id);
        Assert.Equal(30, loaded.Left, 2);
        Assert.Equal(40, loaded.Top, 2);
        Assert.Equal(220, loaded.Width, 2);
        Assert.Equal(created.Height, loaded.Height, 2);
        Assert.Equal(Accented, loaded.Text);
        Assert.Equal(14, loaded.FontSize, 2);
        Assert.Equal(color, loaded.Color);

        // Confirma que a tinta azul aparece exatamente na região visual esperada.
        Assert.True(InkedVisualPixels(pdf, loaded.Left, loaded.Top, loaded.Width, loaded.Height, p => p.B > p.R + 60) > 40);

        // Atualiza posição, largura, texto, fonte e cor.
        var red = new PdfColor(220, 38, 38);
        var (updatedPdf, updated) = PdfAnnotations.UpdateFreeTextVisual(
            pdf, 0, loaded.Id, left: 100, top: 180, width: 180, text: "Texto editado!", fontSize: 18, color: red);

        var reloaded = Assert.Single(PdfAnnotations.GetFreeTextAnnotations(updatedPdf, 0));
        Assert.Equal(loaded.Id, reloaded.Id);
        Assert.Equal(100, reloaded.Left, 2);
        Assert.Equal(180, reloaded.Top, 2);
        Assert.Equal(180, reloaded.Width, 2);
        Assert.Equal("Texto editado!", reloaded.Text);
        Assert.Equal(18, reloaded.FontSize, 2);
        Assert.Equal(red, reloaded.Color);

        // A área antiga ficou branca e a nova tem tinta vermelha.
        Assert.Equal(0, InkedVisualPixels(updatedPdf, 30, 40, 220, 40));
        Assert.True(InkedVisualPixels(updatedPdf, reloaded.Left, reloaded.Top, reloaded.Width, reloaded.Height, p => p.R > p.B + 60) > 40);

        // Remove a anotação e confirma que a página voltou a ficar em branco.
        var removedPdf = PdfAnnotations.RemoveAnnotation(updatedPdf, 0, reloaded.Id);
        Assert.Empty(PdfAnnotations.GetFreeTextAnnotations(removedPdf, 0));
        Assert.Equal(0, InkedVisualPixels(removedPdf, 0, 0, PageWidth, PageHeight));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void AddFreeTextVisual_OnRotatedPages_DrawsAtExpectedVisualPosition(int rotate)
    {
        var document = new PdfDocument();
        var page = document.AddPage();
        page.Width = XUnit.FromPoint(400);
        page.Height = XUnit.FromPoint(300);
        page.Rotate = rotate;
        using var stream = new MemoryStream();
        document.Save(stream, closeStream: false);

        var (pdf, ann) = PdfAnnotations.AddFreeTextVisual(
            stream.ToArray(), 0, left: 25, top: 30, width: 160, text: "Teste rotacao", fontSize: 16,
            color: new PdfColor(0, 0, 220));

        // Leitura visual devolve a mesma caixa.
        var readBack = Assert.Single(PdfAnnotations.GetFreeTextAnnotations(pdf, 0));
        Assert.Equal(25, readBack.Left, 2);
        Assert.Equal(30, readBack.Top, 2);
        Assert.Equal(160, readBack.Width, 2);

        // Renderização pelo PDFium tem pixels azuis exatamente na caixa visual (25, 30) e nada no quadrante inferior direito.
        var inside = InkedVisualPixels(pdf, ann.Left, ann.Top, ann.Width, ann.Height, p => p.B > p.R + 60);
        var outside = InkedVisualPixels(pdf, 210, 150, 80, 80);
        Assert.True(inside > 30, $"Rotate={rotate}: esperava tinta na caixa visual, mas contou só {inside} pixels.");
        Assert.Equal(0, outside);
    }

    /// <summary>A caixa gravada no arquivo, ou null quando a chave não existe. Lida sem os getters do PDFsharp, que a criariam.</summary>
    private static PdfRectangle? RawBox(byte[] pdf, int pageIndex, string key)
    {
        using var stream = new MemoryStream(pdf);
        using var document = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        var elements = document.Pages[pageIndex].Elements;
        return elements.ContainsKey(key) ? elements.GetRectangle(key) : null;
    }

    private static byte[] PdfWithCropBoxes(params double[][] cropBoxes)
    {
        var document = new PdfDocument();
        foreach (var crop in cropBoxes)
        {
            var page = document.AddPage();
            page.Width = XUnit.FromPoint(PageWidth);
            page.Height = XUnit.FromPoint(PageHeight);
            page.Elements["/CropBox"] = new PdfArray(document, crop.Select(v => (PdfItem)new PdfReal(v)).ToArray());
        }

        using var stream = new MemoryStream();
        document.Save(stream, closeStream: false);
        return stream.ToArray();
    }

    [Fact]
    public void AddFreeTextVisual_DoesNotWriteAnEmptyCropBox()
    {
        // Regressão: o getter page.CropBox do PDFsharp criava /CropBox [0 0 0 0], e o Acrobat imprimia a página em
        // branco, só com a anotação.
        var pdf = BlankPdf();
        Assert.Null(RawBox(pdf, 0, "/CropBox"));

        var (output, _) = PdfAnnotations.AddFreeTextVisual(pdf, 0, left: 20, top: 25, width: 180, text: "nota");

        Assert.Null(RawBox(output, 0, "/CropBox"));
        Assert.Single(PdfAnnotations.GetFreeTextAnnotations(output, 0));
    }

    [Fact]
    public void Annotating_RemovesEmptyCropBoxesLeftByOlderVersions()
    {
        var pdf = PdfWithCropBoxes(new double[] { 0, 0, 0, 0 }, new double[] { 0, 0, 0, 0 });

        var (output, _) = PdfAnnotations.AddFreeTextVisual(pdf, 1, left: 20, top: 25, width: 180, text: "nota");

        Assert.Null(RawBox(output, 0, "/CropBox"));
        Assert.Null(RawBox(output, 1, "/CropBox"));
    }

    [Fact]
    public void Annotating_KeepsAValidCropBox()
    {
        var pdf = PdfWithCropBoxes(new double[] { 10, 20, 310, 220 });

        var (output, annotation) = PdfAnnotations.AddFreeTextVisual(pdf, 0, left: 5, top: 5, width: 100, text: "nota");

        var crop = RawBox(output, 0, "/CropBox");
        Assert.NotNull(crop);
        Assert.Equal((10d, 20d, 310d, 220d), (crop!.X1, crop.Y1, crop.X2, crop.Y2));
        Assert.Equal(5, annotation.Left, 2);
        Assert.Equal(5, annotation.Top, 2);
    }

    [Fact]
    public void AddFreeTextVisual_OnNonZeroMediaBoxOrigin_MapsToVisibleArea()
    {
        var document = new PdfDocument();
        var page = document.AddPage();
        page.Elements["/MediaBox"] = new PdfArray(document,
            new PdfReal(50), new PdfReal(100), new PdfReal(450), new PdfReal(400));
        using var stream = new MemoryStream();
        document.Save(stream, closeStream: false);

        var (pdf, ann) = PdfAnnotations.AddFreeTextVisual(
            stream.ToArray(), 0, left: 20, top: 25, width: 180, text: "Origem deslocada", fontSize: 14,
            color: new PdfColor(200, 0, 0));

        var readBack = Assert.Single(PdfAnnotations.GetFreeTextAnnotations(pdf, 0));
        Assert.Equal(20, readBack.Left, 2);
        Assert.Equal(25, readBack.Top, 2);
        Assert.True(InkedVisualPixels(pdf, ann.Left, ann.Top, ann.Width, ann.Height, p => p.R > p.B + 60) > 30);
    }

    [Fact]
    public async Task EditableDocument_FreeTextLifecycle_UpdatesDirtyFlagAndPersistsOnSave()
    {
        var dir = Path.Combine(Path.GetTempPath(), "quillio-annot-doc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "anotado.pdf");
            File.WriteAllBytes(path, BlankPdf(pages: 2));

            using var doc = EditableDocument.Open(path);
            var (addChange, created) = await doc.AddFreeTextAsync(1, 40, 50, 200, "Nota na página 2", 14, new PdfColor(0, 128, 0));

            Assert.True(doc.HasUnsavedChanges);
            Assert.Equal(new[] { 1 }, addChange.ModifiedIndexes);
            Assert.Empty(doc.GetFreeTextAnnotations(0));
            Assert.Single(doc.GetFreeTextAnnotations(1));

            var (updateChange, updated) = await doc.UpdateFreeTextAsync(1, created.Id, 60, 70, 240, "Nota atualizada", 16, PdfColor.Black);
            Assert.Equal(new[] { 1 }, updateChange.ModifiedIndexes);
            Assert.Equal("Nota atualizada", doc.GetFreeTextAnnotations(1).Single().Text);

            await doc.SaveAsync();
            Assert.False(doc.HasUnsavedChanges);

            using var reopened = EditableDocument.Open(path);
            var all = reopened.GetAllFreeTextAnnotations();
            Assert.Single(all);
            Assert.Equal("Nota atualizada", all[1].Single().Text);

            var removeChange = await reopened.RemoveAnnotationAsync(1, updated.Id);
            Assert.Equal(new[] { 1 }, removeChange.ModifiedIndexes);
            Assert.Empty(reopened.GetFreeTextAnnotations(1));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void VisualHighlight_AddReadUpdateColorAndRemove_RoundTrips()
    {
        var areas = new[]
        {
            new VisualRect(40, 60, 220, 76),
            new VisualRect(40, 80, 160, 96),
        };

        var (pdf, created) = PdfAnnotations.AddHighlightVisual(
            BlankPdf(pages: 2), 1, areas, PdfColor.HighlightYellow, "Trecho destacado");

        var list = PdfAnnotations.GetHighlightAnnotations(pdf, 1);
        var loaded = Assert.Single(list);
        Assert.Equal(created.Id, loaded.Id);
        Assert.Equal("Trecho destacado", loaded.Text);
        Assert.Equal(PdfColor.HighlightYellow, loaded.Color);
        Assert.Equal(2, loaded.Quads.Count);
        Assert.Equal(40, loaded.Left, 2);
        Assert.Equal(60, loaded.Top, 2);
        Assert.Equal(180, loaded.Width, 2);
        Assert.Equal(36, loaded.Height, 2);

        var newColor = new PdfColor(29, 78, 216);
        var recolored = PdfAnnotations.UpdateHighlightColor(pdf, 1, created.Id, newColor);
        var all = PdfAnnotations.GetAllHighlightAnnotations(recolored);
        Assert.Single(all);
        Assert.Equal(newColor, all[1].Single().Color);

        var removed = PdfAnnotations.RemoveAnnotation(recolored, 1, created.Id);
        Assert.Empty(PdfAnnotations.GetHighlightAnnotations(removed, 1));
    }

    [Fact]
    public void SelectText_OnBlankPage_ReportsNoTextLayer()
    {
        using var renderer = PdfRenderer.Open(BlankPdf(pages: 1));
        var selection = renderer.SelectText(0, 20, 20, 120, 40);

        Assert.False(selection.HasTextLayer);
        Assert.Empty(selection.Rects);
        Assert.Equal(string.Empty, selection.Text);
    }

    [Fact]
    public void SelectText_OnPageWithText_ReturnsLineRectsAndExtractedText()
    {
        var document = new PdfDocument();
        var page = document.AddPage();
        page.Width = 400;
        page.Height = 300;
        var stream = new PdfDictionary(document);
        stream.CreateStream(System.Text.Encoding.ASCII.GetBytes("BT /F1 14 Tf 40 240 Td (Quillio marca texto) Tj ET"));
        var font = new PdfDictionary(document);
        font.Elements.SetName("/Type", "/Font");
        font.Elements.SetName("/Subtype", "/Type1");
        font.Elements.SetName("/BaseFont", "/Helvetica");
        var fonts = new PdfDictionary(document);
        fonts.Elements["/F1"] = font;
        var resources = new PdfDictionary(document);
        resources.Elements["/Font"] = fonts;
        page.Elements["/Resources"] = resources;
        page.Elements.SetReference("/Contents", stream);
        using var ms = new MemoryStream();
        document.Save(ms, closeStream: false);

        using var renderer = PdfRenderer.Open(ms.ToArray());
        // y=240 em espaço PDF (altura 300) equivale a y visual ~60 (linha entre ~48 e ~62)
        var selection = renderer.SelectText(0, 42, 55, 160, 55);

        Assert.True(selection.HasTextLayer);
        Assert.NotEmpty(selection.Rects);
        Assert.Contains("Quillio", selection.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void MergeLineRects_UnifiesGlyphBoxesIntoContinuousLineAndKeepsSeparateLines()
    {
        var input = new[]
        {
            new VisualRect(40, 62, 50, 74),
            new VisualRect(52, 60, 64, 76), // altura ligeiramente maior + espaço de 2pt
            new VisualRect(69, 61, 95, 74), // espaço de palavra de 5pt
            new VisualRect(40, 88, 90, 102), // segunda linha
        };

        var merged = PdfAnnotations.MergeLineRects(input);

        Assert.Equal(2, merged.Count);
        Assert.Equal(new VisualRect(40, 60, 95, 76), merged[0]);
        Assert.Equal(new VisualRect(40, 88, 90, 102), merged[1]);
    }

    [Fact]
    public void AddHighlightVisual_SameOrOverlappingAreas_MergeIntoSingleHighlight()
    {
        var basePdf = BlankPdf(pages: 1);

        // 1. Primeira marcação
        var (pdf1, first) = PdfAnnotations.AddHighlightVisual(
            basePdf, 0, new[] { new VisualRect(40, 60, 150, 76) }, PdfColor.HighlightYellow, "Ensinar que assim");

        // 2. Seleciona o mesmo trecho novamente: não deve duplicar nem somar
        var (pdf2, repeated) = PdfAnnotations.AddHighlightVisual(
            pdf1, 0, new[] { new VisualRect(40, 60, 150, 76) }, PdfColor.HighlightYellow, "Ensinar que assim");
        var afterRepeat = Assert.Single(PdfAnnotations.GetHighlightAnnotations(pdf2, 0));
        Assert.Equal(repeated.Id, afterRepeat.Id);
        Assert.Equal(40, afterRepeat.Left, 2);
        Assert.Equal(110, afterRepeat.Width, 2);

        // 3. Seleciona área sobreposta estendendo à direita: deve juntar em uma só
        var (pdf3, extended) = PdfAnnotations.AddHighlightVisual(
            pdf2, 0, new[] { new VisualRect(120, 60, 260, 76) }, PdfColor.HighlightYellow, "assim como Jesus");
        var afterExtend = Assert.Single(PdfAnnotations.GetHighlightAnnotations(pdf3, 0));
        Assert.Equal(extended.Id, afterExtend.Id);
        var quad = Assert.Single(afterExtend.Quads);
        Assert.Equal(40, quad.Left, 2);
        Assert.Equal(260, quad.Right, 2);
        Assert.Equal("Ensinar que assim como Jesus", afterExtend.Text);

        // 4. Linha diferente sem sobreposição continua separada
        var (pdf4, _) = PdfAnnotations.AddHighlightVisual(
            pdf3, 0, new[] { new VisualRect(40, 90, 180, 106) }, PdfColor.HighlightYellow, "outra linha");
        Assert.Equal(2, PdfAnnotations.GetHighlightAnnotations(pdf4, 0).Count);
    }

    [Fact]
    public void HighlightComment_Reply_Resolve_And_Reactions_RoundTrip_InPdfStandardKeys()
    {
        var basePdf = BlankPdf(pages: 1);

        var (pdf1, created) = PdfAnnotations.AddHighlightVisual(
            basePdf,
            0,
            new[] { new VisualRect(40, 60, 200, 76) },
            PdfColor.HighlightYellow,
            text: string.Empty,
            author: "Mayllon",
            authorId: "user-1");

        var pdf2 = PdfAnnotations.UpdateHighlightComment(
            pdf1, 0, created.Id, "Revisar esse parágrafo.", "Mayllon", "user-1");

        var (pdf3, reply) = PdfAnnotations.AddHighlightReply(
            pdf2, 0, created.Id, "Concordo, vou ajustar.", "Maria", "user-2");

        var pdf4 = PdfAnnotations.SetHighlightResolved(
            pdf3, 0, created.Id, resolved: true, "Maria", "user-2");

        // Dois usuários com o mesmo nome mas AuthorId diferente reagem com o mesmo emoji.
        var pdf5 = PdfAnnotations.ToggleHighlightReaction(pdf4, 0, created.Id, "👍", "Lucas", "user-3");
        var pdf6 = PdfAnnotations.ToggleHighlightReaction(pdf5, 0, created.Id, "👍", "Lucas", "user-4");
        var pdf7 = PdfAnnotations.ToggleHighlightReaction(pdf6, 0, created.Id, "❤️", "Maria", "user-2");
        // Alterna para remover apenas a reação do user-3.
        var pdf8 = PdfAnnotations.ToggleHighlightReaction(pdf7, 0, created.Id, "👍", "Lucas", "user-3");

        var loaded = Assert.Single(PdfAnnotations.GetHighlightAnnotations(pdf8, 0));
        Assert.Equal("Revisar esse parágrafo.", loaded.Text);
        Assert.Equal("Mayllon", loaded.Author);
        Assert.Equal("user-1", loaded.AuthorId);
        Assert.True(loaded.IsResolved);
        Assert.Equal("Maria", loaded.ResolvedBy);

        var loadedReply = Assert.Single(loaded.Replies!);
        Assert.Equal(reply.Id, loadedReply.Id);
        Assert.Equal("Maria", loadedReply.Author);
        Assert.Equal("user-2", loadedReply.AuthorId);
        Assert.Equal("Concordo, vou ajustar.", loadedReply.Text);

        Assert.Equal(2, loaded.Reactions!.Count);
        Assert.Contains(loaded.Reactions, r => r.Emoji == "👍" && r.AuthorId == "user-4");
        Assert.Contains(loaded.Reactions, r => r.Emoji == "❤️" && r.AuthorId == "user-2");

        // Verifica chaves padrão ISO 32000 para compatibilidade com Acrobat Reader.
        using var doc = PdfReader.Open(new MemoryStream(pdf8), PdfDocumentOpenMode.Import);
        var annots = doc.Pages[0].Elements.GetArray("/Annots");
        Assert.NotNull(annots);
        Assert.Equal(3, annots!.Elements.Count); // 1 Highlight + 1 Reply (/Text) + 1 Status (/Text)

        var replyDict = ((PdfReference)annots.Elements[1]).Value as PdfDictionary;
        Assert.NotNull(replyDict);
        Assert.Equal("/Text", replyDict!.Elements.GetName("/Subtype"));
        Assert.Equal("/R", replyDict.Elements.GetName("/RT"));
        Assert.Equal(2, replyDict.Elements.GetInteger("/F"));
        Assert.True(replyDict.Elements.ContainsKey("/IRT"));
        Assert.Equal("Maria", replyDict.Elements.GetString("/T"));

        var statusDict = ((PdfReference)annots.Elements[2]).Value as PdfDictionary;
        Assert.NotNull(statusDict);
        Assert.Equal("/Marked", statusDict!.Elements.GetName("/StateModel"));
        Assert.Equal("/Marked", statusDict.Elements.GetName("/State"));
        Assert.Equal(2, statusDict.Elements.GetInteger("/F"));
        Assert.True(statusDict.Elements.ContainsKey("/IRT"));

        // Reabrir o comentário volta IsResolved para false.
        var pdf9 = PdfAnnotations.SetHighlightResolved(
            pdf8, 0, created.Id, resolved: false, "Mayllon", "user-1");
        var reopened = Assert.Single(PdfAnnotations.GetHighlightAnnotations(pdf9, 0));
        Assert.False(reopened.IsResolved);
        Assert.Null(reopened.ResolvedBy);

        // Excluir o destaque remove também as anotações filhas (/IRT) sem deixar órfãos.
        var pdf10 = PdfAnnotations.RemoveAnnotation(pdf9, 0, created.Id);
        using var docAfterDelete = PdfReader.Open(new MemoryStream(pdf10), PdfDocumentOpenMode.Import);
        var annotsAfterDelete = docAfterDelete.Pages[0].Elements.GetArray("/Annots");
        Assert.True(annotsAfterDelete is null || annotsAfterDelete.Elements.Count == 0);
    }
}
