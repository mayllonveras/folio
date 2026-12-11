using Folio.Core;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace Folio.Core.Tests;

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
        Assert.Equal(2, PdfOperations.GetPageCount(pdf));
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
    /// variável de ambiente FOLIO_POC_OUTPUT aponta para uma pasta.
    /// </summary>
    [Fact]
    public void WritesSampleForManualCheck_WhenRequested()
    {
        var folder = Environment.GetEnvironmentVariable("FOLIO_POC_OUTPUT");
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
        File.WriteAllBytes(Path.Combine(folder, "folio-anotacoes-poc.pdf"), pdf);
    }
}
