using System.Text;
using Quillio.Core;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Annotations;
using PdfSharp.Pdf.IO;
using Xunit.Abstractions;

namespace Quillio.Core.Tests;

/// <summary>
/// "Ida e volta": abrir um PDF de tipo variado, editar páginas, reabrir e conferir que o resto continua igual.
/// Valida a ressalva da issue #1 (o PDFsharp reescreve o arquivo inteiro e poderia perder recursos).
/// Os PDFs são gerados aqui; a validação com PDFs reais de uso diário foi feita à parte, fora do repositório.
/// </summary>
public sealed class RoundTripTests
{
    private readonly ITestOutputHelper _output;

    static RoundTripTests() => GlobalFontSettings.UseWindowsFontsUnderWindows = true;

    public RoundTripTests(ITestOutputHelper output) => _output = output;

    // ---- construção dos PDFs de teste ----

    private static byte[] Save(PdfDocument document)
    {
        using var buffer = new MemoryStream();
        document.Save(buffer, closeStream: false);
        return buffer.ToArray();
    }

    private static PdfPage AddPage(PdfDocument document, double width, double height)
    {
        var page = document.AddPage();
        page.Width = XUnit.FromPoint(width);
        page.Height = XUnit.FromPoint(height);
        return page;
    }

    private static byte[] MixedSizes()
    {
        var document = new PdfDocument();
        foreach (var (w, h) in new[] { (595.0, 842.0), (842.0, 595.0), (420.0, 595.0), (612.0, 792.0) })
        {
            var page = AddPage(document, w, h);
            using var g = XGraphics.FromPdfPage(page);
            g.DrawRectangle(XBrushes.SteelBlue, new XRect(20, 20, w / 2, h / 4));
        }

        return Save(document);
    }

    private static byte[] WithText()
    {
        var document = new PdfDocument();
        var font = new XFont("Arial", 20, XFontStyleEx.Regular);
        for (var i = 1; i <= 3; i++)
        {
            var page = AddPage(document, 400, 300);
            using var g = XGraphics.FromPdfPage(page);
            g.DrawString($"Página {i}: ação, coração, órgão, ü", font, XBrushes.Black, 20, 60);
        }

        return Save(document);
    }

    private static byte[] WithImage()
    {
        // PNG de 1x1 pixel (vermelho)
        var png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        var document = new PdfDocument();
        for (var i = 0; i < 2; i++)
        {
            var page = AddPage(document, 300, 300);
            using var g = XGraphics.FromPdfPage(page);
            using var image = XImage.FromStream(new MemoryStream(png));
            g.DrawImage(image, 50, 50, 200, 200);
        }

        return Save(document);
    }

    private static byte[] WithMetadata()
    {
        var document = new PdfDocument();
        document.Info.Title = "Título com acentuação";
        document.Info.Author = "Autora Teste";
        document.Info.Subject = "Assunto";
        document.Info.Keywords = "um, dois";
        for (var i = 0; i < 3; i++) AddPage(document, 300, 300);
        return Save(document);
    }

    private static byte[] WithBookmarksAndLinks()
    {
        var document = new PdfDocument();
        var pages = new[] { AddPage(document, 300, 300), AddPage(document, 300, 300), AddPage(document, 300, 300) };
        document.Outlines.Add("Capítulo 1", pages[0], true);
        document.Outlines.Add("Capítulo 2", pages[1], true);
        pages[0].AddDocumentLink(new PdfRectangle(new XRect(10, 10, 100, 30)), 2);
        pages[0].AddWebLink(new PdfRectangle(new XRect(10, 50, 100, 30)), "https://example.com");
        return Save(document);
    }

    private static byte[] WithAnnotations()
    {
        var document = new PdfDocument();
        for (var i = 0; i < 3; i++)
        {
            var page = AddPage(document, 300, 300);
            var note = new PdfTextAnnotation { Contents = $"nota {i}", Icon = PdfTextAnnotationIcon.Note };
            note.Rectangle = new PdfRectangle(new XRect(20, 20, 20, 20));
            page.Annotations.Add(note);
        }

        return Save(document);
    }

    private static byte[] WithRotation()
    {
        var document = new PdfDocument();
        var first = AddPage(document, 300, 500);
        first.Rotate = 90;
        AddPage(document, 300, 500);
        var third = AddPage(document, 300, 500);
        third.Rotate = 270;
        return Save(document);
    }

    /// <summary>PDF escrito à mão, com os offsets calculados, para casos que o PDFsharp não gera.</summary>
    private static byte[] RawPdf(params string[] objectBodies)
    {
        var text = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objectBodies.Length; i++)
        {
            offsets.Add(text.Length);
            text.Append($"{i + 1} 0 obj\n{objectBodies[i]}\nendobj\n");
        }

        var xref = text.Length;
        text.Append($"xref\n0 {objectBodies.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) text.Append($"{offset:D10} 00000 n \n");
        text.Append($"trailer\n<< /Size {objectBodies.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(text.ToString());
    }

    private static byte[] WithForm() => RawPdf(
        "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R] /DA (/Helv 0 Tf 0 g) /DR << /Font << /Helv 6 0 R >> >> >> >>",
        "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots [5 0 R] /Resources << /Font << /Helv 6 0 R >> >> >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>",
        "<< /Type /Annot /Subtype /Widget /FT /Tx /T (campo_nome) /V (Mayllon) /Rect [20 100 180 120] /P 3 0 R /DA (/Helv 12 Tf 0 g) >>",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");

    // ---- verificação de fidelidade visual ----

    /// <summary>Fração de pixels que diferem de verdade (algum canal com diferença maior que 8).</summary>
    private static double Diff(RenderedPage a, RenderedPage b)
    {
        if (a.PixelWidth != b.PixelWidth || a.PixelHeight != b.PixelHeight) return 1.0;
        long different = 0;
        for (var i = 0; i < a.Bgra.Length; i += 4)
        {
            if (Math.Abs(a.Bgra[i] - b.Bgra[i]) > 8 || Math.Abs(a.Bgra[i + 1] - b.Bgra[i + 1]) > 8
                || Math.Abs(a.Bgra[i + 2] - b.Bgra[i + 2]) > 8)
                different++;
        }

        return (double)different / ((long)a.PixelWidth * a.PixelHeight);
    }

    /// <summary>Os dois motores de edição, para rodar as mesmas verificações em cada um.</summary>
    public static IEnumerable<object[]> Editors()
    {
        yield return new object[] { "PDFsharp" };
        yield return new object[] { "PDFium" };
        yield return new object[] { "Padrão" }; // PDFsharp com PDFium como alternativa
    }

    private static IPdfEditor Editor(string name) => name switch
    {
        "PDFium" => PdfiumEditor.Instance,
        "Padrão" => EditableDocument.DefaultEditor,
        _ => PdfSharpEditor.Instance,
    };

    public static IEnumerable<object[]> Documents()
    {
        foreach (var editor in new[] { "PDFsharp", "PDFium", "Padrão" })
        {
            yield return new object[] { "tamanhos mistos", (Func<byte[]>)MixedSizes, editor };
            yield return new object[] { "texto com fontes e acentos", (Func<byte[]>)WithText, editor };
            yield return new object[] { "imagem", (Func<byte[]>)WithImage, editor };
            yield return new object[] { "metadados", (Func<byte[]>)WithMetadata, editor };
            yield return new object[] { "marcadores e links", (Func<byte[]>)WithBookmarksAndLinks, editor };
            yield return new object[] { "anotações", (Func<byte[]>)WithAnnotations, editor };
            yield return new object[] { "páginas giradas", (Func<byte[]>)WithRotation, editor };

            // O PDFium sozinho não copia páginas com formulário (limitação conhecida, testada à parte abaixo).
            if (editor != "PDFium")
                yield return new object[] { "formulário", (Func<byte[]>)WithForm, editor };
        }
    }

    [Theory]
    [MemberData(nameof(Documents))]
    public async Task EditingPages_KeepsTheOtherPagesVisuallyIdentical(string description, Func<byte[]> create, string editor)
    {
        var original = create();
        using var reference = EditableDocument.Open(original);
        var pages = reference.PageCount;
        Assert.True(pages >= 2, $"o PDF de teste '{description}' precisa de pelo menos 2 páginas");

        var before = Enumerable.Range(0, pages).Select(i => reference.RenderPage(i, 0.75)).ToArray();
        var worst = 0.0;

        // Acrescentar uma página em branco no fim não pode mudar as páginas existentes.
        using (var document = EditableDocument.Open(original, editor: Editor(editor)))
        {
            await document.InsertBlankPageAsync(pages);
            Assert.Equal(pages + 1, document.PageCount);
            for (var i = 0; i < pages; i++)
            {
                var diff = Diff(before[i], document.RenderPage(i, 0.75));
                worst = Math.Max(worst, diff);
                Assert.True(diff < Tolerance, $"{description}: a página {i + 1} mudou ao acrescentar uma página ({diff:P2} dos pixels)");
            }
        }

        // Remover a primeira página: as demais passam a ser as anteriores deslocadas.
        using (var document = EditableDocument.Open(original, editor: Editor(editor)))
        {
            await document.RemovePagesAsync(new[] { 0 });
            Assert.Equal(pages - 1, document.PageCount);
            for (var i = 1; i < pages; i++)
            {
                var diff = Diff(before[i], document.RenderPage(i - 1, 0.75));
                worst = Math.Max(worst, diff);
                Assert.True(diff < Tolerance, $"{description}: a página {i + 1} mudou ao remover a primeira ({diff:P2} dos pixels)");
            }
        }

        // Inserir a primeira página (copiada) no começo.
        using (var document = EditableDocument.Open(original, editor: Editor(editor)))
        {
            await document.InsertPagesFromAsync(original, new[] { 0 }, 0);
            Assert.Equal(pages + 1, document.PageCount);
            foreach (var index in new[] { 0, 1 })
            {
                var diff = Diff(before[0], document.RenderPage(index, 0.75));
                worst = Math.Max(worst, diff);
                Assert.True(diff < Tolerance, $"{description}: a página 1 ficou diferente na posição {index + 1} ({diff:P2} dos pixels)");
            }
        }

        _output.WriteLine($"[{editor}] {description}: {pages} páginas, maior diferença visual nas 3 edições: {worst:P3}");
    }

    /// <summary>Até 0,1% dos pixels podem diferir (suavização de bordas); o esperado é zero.</summary>
    private const double Tolerance = 0.001;

    [Theory]
    [InlineData("texto")]
    [InlineData("imagem")]
    [InlineData("figuras")]
    public void TheVisualMeasure_NoticesMissingContent(string kind)
    {
        // Prova de que a comparação acima não é inócua: a mesma página, sem o conteúdo, é detectada como diferente.
        var (original, width, height) = kind switch
        {
            "texto" => (WithText(), 400.0, 300.0),
            "imagem" => (WithImage(), 300.0, 300.0),
            _ => (MixedSizes(), 595.0, 842.0),
        };
        var blank = new PdfDocument();
        AddPage(blank, width, height);

        using var withContent = EditableDocument.Open(original);
        using var withoutContent = EditableDocument.Open(Save(blank));

        var diff = Diff(withContent.RenderPage(0, 0.75), withoutContent.RenderPage(0, 0.75));

        _output.WriteLine($"{kind}: página com conteúdo vs. página em branco = {diff:P2} dos pixels");
        Assert.True(diff > Tolerance * 5, $"a medida não percebeu a falta de {kind} ({diff:P3})");
    }

    // ---- recursos que não aparecem na imagem ----

    [Theory]
    [MemberData(nameof(Editors))]
    public async Task Metadata_SurvivesPageEdits(string editor)
    {
        using var document = EditableDocument.Open(WithMetadata(), editor: Editor(editor));

        await document.InsertBlankPageAsync(3);
        await document.RemovePagesAsync(new[] { 0 });

        using var result = PdfReader.Open(new MemoryStream(document.CurrentBytes.ToArray()), PdfDocumentOpenMode.Import);
        Assert.Equal("Título com acentuação", result.Info.Title);
        Assert.Equal("Autora Teste", result.Info.Author);
        Assert.Equal("Assunto", result.Info.Subject);
        Assert.Equal("um, dois", result.Info.Keywords);
    }

    [Theory]
    [MemberData(nameof(Editors))]
    public async Task Bookmarks_SurviveEditsThatDoNotRemoveTheirPages(string editor)
    {
        using var document = EditableDocument.Open(WithBookmarksAndLinks(), editor: Editor(editor));

        await document.InsertBlankPageAsync(3); // no fim: não mexe nas páginas dos marcadores

        using var result = PdfReader.Open(new MemoryStream(document.CurrentBytes.ToArray()), PdfDocumentOpenMode.Import);
        Assert.Equal(2, result.Outlines.Count);
        Assert.Equal("Capítulo 1", result.Outlines[0].Title);
        Assert.Equal("Capítulo 2", result.Outlines[1].Title);
    }

    [Theory]
    [MemberData(nameof(Editors))]
    public async Task LinksAndAnnotations_SurviveEditsOnOtherPages(string editor)
    {
        using var linked = EditableDocument.Open(WithBookmarksAndLinks(), editor: Editor(editor));
        await linked.RemovePagesAsync(new[] { 2 }); // a página 3 não tem links
        using var annotated = EditableDocument.Open(WithAnnotations(), editor: Editor(editor));
        await annotated.RemovePagesAsync(new[] { 2 });

        using var linkedResult = PdfReader.Open(new MemoryStream(linked.CurrentBytes.ToArray()), PdfDocumentOpenMode.Import);
        using var annotatedResult = PdfReader.Open(new MemoryStream(annotated.CurrentBytes.ToArray()), PdfDocumentOpenMode.Import);
        Assert.Equal(2, linkedResult.Pages[0].Annotations.Count);
        Assert.Equal(1, annotatedResult.Pages[0].Annotations.Count);
        Assert.Equal(1, annotatedResult.Pages[1].Annotations.Count);
    }

    [Theory]
    [MemberData(nameof(Editors))]
    public async Task Rotation_IsKeptAndPageSizesStayRotated(string editor)
    {
        using var document = EditableDocument.Open(WithRotation(), editor: Editor(editor));
        var rotatedBefore = document.PageSizes.ToArray();

        await document.InsertBlankPageAsync(0);

        // A página 1 original (girada 90°) é a 2 agora: o tamanho já considera a rotação (largura e altura trocadas).
        Assert.Equal(rotatedBefore[0], document.PageSizes[1]);
        Assert.Equal(rotatedBefore[1], document.PageSizes[2]);
        Assert.Equal(rotatedBefore[2], document.PageSizes[3]);
        Assert.NotEqual(document.PageSizes[2].Width, document.PageSizes[1].Width);
    }

    [Theory]
    [MemberData(nameof(Editors))]
    public async Task FormFields_SurvivePageEditsThatKeepTheFormPage(string editor)
    {
        using var document = EditableDocument.Open(WithForm(), editor: Editor(editor));

        await document.InsertBlankPageAsync(2);

        var text = Encoding.Latin1.GetString(document.CurrentBytes.ToArray());
        Assert.Contains("/AcroForm", text);
        Assert.Contains("campo_nome", text);
        Assert.Contains("Mayllon", text);
    }

    // ---- arquivos com problema ----

    [Fact]
    public async Task ATruncatedPdf_FailsWithAClearErrorOrEditsCorrectly()
    {
        var valid = MixedSizes();
        var truncated = valid[..(valid.Length - 300)]; // sem tabela xref nem trailer

        EditableDocument document;
        try
        {
            document = EditableDocument.Open(truncated);
        }
        catch (PdfOpenException ex)
        {
            _output.WriteLine($"truncado: recusado com mensagem clara: {ex.Message}");
            return;
        }

        using (document)
        {
            var pages = document.PageCount;
            try
            {
                await document.InsertBlankPageAsync(pages);
                Assert.Equal(pages + 1, document.PageCount);
                _output.WriteLine("truncado: o PDFium recuperou o arquivo e a edição funcionou");
            }
            catch (Exception ex) when (ex is not Xunit.Sdk.XunitException)
            {
                // Aceitável DESDE QUE o documento continue intacto e a falha seja do tipo esperado pela interface.
                _output.WriteLine($"truncado: edição recusada ({ex.GetType().Name}: {ex.Message})");
                Assert.Equal(pages, document.PageCount);
                Assert.False(document.HasUnsavedChanges);
            }
        }
    }

    /// <summary>
    /// PDF que o PDFium abre mas o PDFsharp não processa: o conteúdo da página é um fluxo em arquivo externo
    /// ("/F"), recurso raro que o PDFsharp 6.2.4 não implementa (apareceu num PDF real do corpus de teste).
    /// </summary>
    private static byte[] WithExternalFileStream() => RawPdf(
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>",
        "<< /Length 0 /F (dados-externos.bin) >>\nstream\n\nendstream");

    [Fact]
    public async Task APdfTheEditorCannotProcess_FailsWithAPortugueseEditErrorAndLeavesTheDocumentIntact()
    {
        // Só o PDFsharp, sem alternativa: mostra o erro que a interface receberia se nenhum motor desse conta.
        using var document = EditableDocument.Open(WithExternalFileStream(), editor: PdfSharpEditor.Instance); // o PDFium abre normalmente
        var pagesBefore = document.PageCount;
        var bytesBefore = document.CurrentBytes.ToArray();
        var raised = 0;
        document.Changed += (_, _) => raised++;

        var ex = await Assert.ThrowsAsync<PdfEditException>(() => document.InsertBlankPageAsync(1));

        Assert.StartsWith("Não foi possível editar este PDF", ex.Message);
        Assert.NotNull(ex.InnerException); // a causa original fica disponível para diagnóstico
        Assert.Equal(0, raised);
        Assert.False(document.HasUnsavedChanges);
        Assert.Equal(pagesBefore, document.PageCount);
        Assert.Equal(bytesBefore, document.CurrentBytes.ToArray());
        Assert.Equal(200, document.RenderPage(0, 1.0).PixelWidth); // e a visualização continua funcionando
    }

    [Fact]
    public async Task APdfTheEditorCannotProcess_IsReportedByEveryOperation()
    {
        var source = MixedSizes();
        using var document = EditableDocument.Open(WithExternalFileStream(), editor: PdfSharpEditor.Instance);
        using var healthy = EditableDocument.Open(source, editor: PdfSharpEditor.Instance);

        await Assert.ThrowsAsync<PdfEditException>(() => document.InsertBlankPageAsync(0));
        await Assert.ThrowsAsync<PdfEditException>(() => document.InsertPagesFromAsync(source, new[] { 0 }, 0));
        await Assert.ThrowsAsync<PdfEditException>(() => healthy.InsertPagesFromAsync(WithExternalFileStream(), new[] { 0 }, 0));
        Assert.Equal(4, healthy.PageCount); // o documento saudável também não foi alterado pela tentativa
    }

    [Fact]
    public async Task WithTheDefaultEditor_APdfThatPdfSharpRefusesIsEditedByPdfium()
    {
        using var document = EditableDocument.Open(WithExternalFileStream()); // motor padrão: PDFsharp, depois PDFium
        var raised = 0;
        document.Changed += (_, _) => raised++;

        await document.InsertBlankPageAsync(1); // o PDFsharp recusa; o PDFium faz
        await document.InsertBlankPageAsync(0);
        await document.RemovePagesAsync(new[] { 1 });

        Assert.Equal(2, document.PageCount);
        Assert.Equal(3, raised);
        Assert.True(document.HasUnsavedChanges);
        Assert.Equal(200, document.RenderPage(0, 1.0).PixelWidth);
        Assert.Equal(200, document.RenderPage(1, 1.0).PixelWidth);
    }

    [Fact]
    public async Task PdfiumAlone_CannotCopyPagesThatHaveFormFields_ButTheDefaultEditorCan()
    {
        // O PDFium sozinho também não copia a página com formulário deste PDF de teste. (As 21 falhas de cópia em
        // PDFs reais têm outra causa, não identificada: nenhuma delas tem formulário.) É por isso que ele é o
        // motor secundário e não o principal.
        var form = WithForm();
        using var pdfiumOnly = EditableDocument.Open(form, editor: PdfiumEditor.Instance);
        using var byDefault = EditableDocument.Open(form);

        await Assert.ThrowsAsync<PdfEditException>(() => pdfiumOnly.InsertPagesFromAsync(form, new[] { 0 }, 0));
        Assert.Equal(2, pdfiumOnly.PageCount); // e o documento ficou intacto

        await byDefault.InsertPagesFromAsync(form, new[] { 0 }, 0); // o PDFsharp, que vem primeiro, copia sem problema
        Assert.Equal(3, byDefault.PageCount);
    }

    [Fact]
    public void AFileThatIsNotAPdf_IsRefusedBeforeAnyEdit()
    {
        Assert.Throws<PdfOpenException>(() => EditableDocument.Open("não é um PDF"u8));
    }
}
