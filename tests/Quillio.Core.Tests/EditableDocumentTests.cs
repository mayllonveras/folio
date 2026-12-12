using Quillio.Core;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Quillio.Core.Tests;

public sealed class EditableDocumentTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "quillio-editable-tests-" + Guid.NewGuid().ToString("N"));

    public EditableDocumentTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>Cria um PDF em que cada página é totalmente preenchida com uma cor distinta.</summary>
    private static byte[] CreateColoredPdfBytes(params (double Width, double Height, XBrush Brush)[] pages)
    {
        var document = new PdfDocument();
        foreach (var (width, height, brush) in pages)
        {
            var page = document.AddPage();
            page.Width = XUnit.FromPoint(width);
            page.Height = XUnit.FromPoint(height);
            using var graphics = XGraphics.FromPdfPage(page);
            graphics.DrawRectangle(brush, new XRect(0, 0, width, height));
        }

        using var buffer = new MemoryStream();
        document.Save(buffer, closeStream: false);
        return buffer.ToArray();
    }

    private string SavePdf(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static (byte B, byte G, byte R, byte A) CenterPixel(RenderedPage page)
    {
        var x = page.PixelWidth / 2;
        var y = page.PixelHeight / 2;
        var i = y * page.Stride + x * 4;
        return (page.Bgra[i], page.Bgra[i + 1], page.Bgra[i + 2], page.Bgra[i + 3]);
    }

    [Fact]
    public void Open_InitializesStateWithoutUnsavedChangesAndDoesNotLockFile()
    {
        var path = SavePdf("doc.pdf", CreateColoredPdfBytes((100, 120, XBrushes.Red), (200, 240, XBrushes.Blue)));

        using var doc = EditableDocument.Open(path);

        Assert.Equal(path, doc.FilePath);
        Assert.False(doc.HasUnsavedChanges);
        Assert.Equal(2, doc.PageCount);
        Assert.Equal(new PdfPageSize(100, 120), doc.PageSizes[0]);
        Assert.Equal(new PdfPageSize(200, 240), doc.PageSizes[1]);
        Assert.False(doc.CurrentBytes.IsEmpty);

        File.Delete(path);
        Assert.False(File.Exists(path));
        Assert.Equal(100, doc.RenderPage(0, 1.0).PixelWidth);
    }

    [Fact]
    public async Task RemovePages_UpdatesBytesReopensRendererAndReportsChangedMapping()
    {
        var bytes = CreateColoredPdfBytes(
            (100, 100, XBrushes.Red),
            (150, 150, XBrushes.Green),
            (200, 200, XBrushes.Blue));

        using var doc = EditableDocument.Open(bytes);
        DocumentChange? notified = null;
        doc.Changed += (_, e) => notified = e.Change;

        var change = await doc.RemovePagesAsync(new[] { 1 });

        Assert.True(doc.HasUnsavedChanges);
        Assert.Same(change, notified);
        Assert.Equal(3, change.OldPageCount);
        Assert.Equal(2, change.NewPageCount);
        Assert.Equal(new[] { 1 }, change.RemovedIndexes);
        Assert.Empty(change.InsertedIndexes);
        Assert.Empty(change.ModifiedIndexes);
        Assert.Empty(change.PagesToRender);
        Assert.Equal(new[] { 0, 2 }, change.NewToOldPageMap);

        Assert.Equal(2, doc.PageCount);
        Assert.Equal(new PdfPageSize(100, 100), doc.PageSizes[0]);
        Assert.Equal(new PdfPageSize(200, 200), doc.PageSizes[1]);

        var p0 = CenterPixel(doc.RenderPage(0, 1.0));
        var p1 = CenterPixel(doc.RenderPage(1, 1.0));
        Assert.True(p0.R > 200 && p0.G < 60 && p0.B < 60, $"esperava vermelho, veio {p0}");
        Assert.True(p1.B > 200 && p1.R < 60 && p1.G < 60, $"esperava azul, veio {p1}");

        // Conferência reabrindo do zero a partir dos bytes atuais.
        using var reopened = PdfRenderer.Open(doc.CurrentBytes.Span);
        Assert.Equal(2, reopened.PageCount);
        Assert.Equal(new PdfPageSize(200, 200), reopened.PageSizes[1]);
    }

    [Fact]
    public async Task InsertBlankPage_InsertsWhitePageWithNeighborSizeAndMarksOnlyItToRender()
    {
        var bytes = CreateColoredPdfBytes((120, 180, XBrushes.Red), (200, 260, XBrushes.Blue));
        using var doc = EditableDocument.Open(bytes);

        var change = await doc.InsertBlankPageAsync(1);

        Assert.True(doc.HasUnsavedChanges);
        Assert.Equal(3, doc.PageCount);
        Assert.Equal(new PdfPageSize(120, 180), doc.PageSizes[1]);
        Assert.Equal(new[] { 1 }, change.InsertedIndexes);
        Assert.Equal(new[] { 1 }, change.PagesToRender);
        Assert.Equal(new[] { 0, -1, 1 }, change.NewToOldPageMap);

        var blank = CenterPixel(doc.RenderPage(1, 1.0));
        Assert.Equal((255, 255, 255, 255), ((int)blank.B, (int)blank.G, (int)blank.R, (int)blank.A));

        var blue = CenterPixel(doc.RenderPage(2, 1.0));
        Assert.True(blue.B > 200 && blue.R < 60);
    }

    [Fact]
    public async Task InsertPagesFrom_BytesAndFile_InsertsPagesAndAllowsReopening()
    {
        var target = CreateColoredPdfBytes((100, 100, XBrushes.Red));
        var sourceBytes = CreateColoredPdfBytes((120, 120, XBrushes.Green), (140, 140, XBrushes.Blue));
        var sourcePath = SavePdf("source.pdf", sourceBytes);

        using var doc = EditableDocument.Open(target);
        var change = await doc.InsertPagesFromAsync(sourcePath, new[] { 1, 0 }, 1);

        Assert.Equal(3, doc.PageCount);
        Assert.Equal(new[] { 1, 2 }, change.InsertedIndexes);
        Assert.Equal(new[] { 1, 2 }, change.PagesToRender);
        Assert.Equal(new[] { 0, -1, -1 }, change.NewToOldPageMap);

        using var reopened = doc.OpenRenderer();
        Assert.Equal(3, reopened.PageCount);
        Assert.Equal(new PdfPageSize(100, 100), reopened.PageSizes[0]);
        Assert.Equal(new PdfPageSize(140, 140), reopened.PageSizes[1]);
        Assert.Equal(new PdfPageSize(120, 120), reopened.PageSizes[2]);

        var p1 = CenterPixel(reopened.Render(1, 1.0));
        var p2 = CenterPixel(reopened.Render(2, 1.0));
        Assert.True(p1.B > 200 && p1.R < 60, $"esperava azul, veio {p1}");
        Assert.True(p2.G > 100 && p2.R < 60 && p2.B < 60, $"esperava verde, veio {p2}");
    }

    [Fact]
    public async Task Apply_InPlaceModification_ReportsOnlyModifiedPagesAndUpdatesRenderedSize()
    {
        var bytes = CreateColoredPdfBytes((100, 200, XBrushes.Red), (120, 240, XBrushes.Blue));
        using var doc = EditableDocument.Open(bytes);

        // Simula uma rotação de 90 graus na página 1 (futura issue #8).
        var change = await doc.ApplyAsync((currentBytes, oldCount) =>
        {
            using var pdf = PdfReader.Open(new MemoryStream(currentBytes.ToArray(), writable: false), PdfDocumentOpenMode.Modify);
            pdf.Pages[1].Rotate = (pdf.Pages[1].Rotate + 90) % 360;
            using var outStream = new MemoryStream();
            pdf.Save(outStream, closeStream: false);
            return (outStream.ToArray(), DocumentChange.ForModifiedPages(oldCount, new[] { 1 }));
        });

        Assert.Equal(new[] { 1 }, change.ModifiedIndexes);
        Assert.Equal(new[] { 1 }, change.PagesToRender);
        Assert.Equal(new[] { 0, 1 }, change.NewToOldPageMap);

        // PDFium já devolve o tamanho considerando /Rotate: 120x240 vira 240x120.
        Assert.Equal(new PdfPageSize(100, 200), doc.PageSizes[0]);
        Assert.Equal(new PdfPageSize(240, 120), doc.PageSizes[1]);

        var rendered = doc.RenderPage(1, 1.0);
        Assert.Equal((240, 120), (rendered.PixelWidth, rendered.PixelHeight));
    }

    [Fact]
    public async Task FailedEdit_LeavesDocumentIntactAndDoesNotRaiseChanged()
    {
        var bytes = CreateColoredPdfBytes((100, 100, XBrushes.Red), (200, 200, XBrushes.Blue));
        using var doc = EditableDocument.Open(bytes);
        var originalBytes = doc.CurrentBytes.ToArray();
        var changedCount = 0;
        doc.Changed += (_, _) => changedCount++;

        // Remoção inválida (todas as páginas).
        await Assert.ThrowsAsync<InvalidOperationException>(() => doc.RemovePagesAsync(new[] { 0, 1 }));

        // Operação personalizada que devolve bytes corrompidos.
        await Assert.ThrowsAsync<PdfOpenException>(() => doc.ApplyAsync((_, oldCount) =>
            ("corrompido"u8.ToArray(), DocumentChange.ForModifiedPages(oldCount, new[] { 0 }))));

        // Operação personalizada com DocumentChange inconsistente.
        await Assert.ThrowsAsync<InvalidOperationException>(() => doc.ApplyAsync((current, oldCount) =>
            (current.ToArray(), DocumentChange.ForInsertedPages(oldCount, 0, 1))));

        Assert.Equal(0, changedCount);
        Assert.False(doc.HasUnsavedChanges);
        Assert.Equal(2, doc.PageCount);
        Assert.Equal(originalBytes, doc.CurrentBytes.ToArray());
        Assert.Equal(100, doc.RenderPage(0, 1.0).PixelWidth);
    }

    [Fact]
    public async Task MarkSaved_ClearsUnsavedFlagAndUpdatesFilePath()
    {
        var bytes = CreateColoredPdfBytes((100, 100, XBrushes.Red));
        using var doc = EditableDocument.Open(bytes);

        await doc.InsertBlankPageAsync(1);
        Assert.True(doc.HasUnsavedChanges);

        var newPath = Path.Combine(_dir, "salvo.pdf");
        doc.MarkSaved(newPath);

        Assert.False(doc.HasUnsavedChanges);
        Assert.Equal(newPath, doc.FilePath);
    }

    [Fact]
    public async Task AsyncEdits_ApplyChainedOperationsAndFireChanged()
    {
        var target = CreateColoredPdfBytes((100, 100, XBrushes.Red), (200, 200, XBrushes.Blue));
        var extra = CreateColoredPdfBytes((150, 150, XBrushes.Green));
        using var doc = EditableDocument.Open(target);

        var changes = new List<DocumentChange>();
        doc.Changed += (_, e) => changes.Add(e.Change);

        await doc.InsertBlankPageAsync(1);
        await doc.InsertPagesFromAsync(extra, new[] { 0 }, 3);
        await doc.RemovePagesAsync(new[] { 0 });

        Assert.Equal(3, changes.Count);
        Assert.True(doc.HasUnsavedChanges);
        Assert.Equal(3, doc.PageCount);
        Assert.Equal(new PdfPageSize(100, 100), doc.PageSizes[0]); // página em branco herdada da antiga página 0
        Assert.Equal(new PdfPageSize(200, 200), doc.PageSizes[1]); // antiga página 1 (azul)
        Assert.Equal(new PdfPageSize(150, 150), doc.PageSizes[2]); // página importada (verde)
    }

    [Fact]
    public async Task RepeatedEditsAndRendersWithGarbageCollection_DoNotCrash()
    {
        var bytes = CreateColoredPdfBytes((100, 100, XBrushes.Red), (200, 200, XBrushes.Blue));
        using var doc = EditableDocument.Open(bytes);

        for (var i = 0; i < 40; i++)
        {
            await doc.InsertBlankPageAsync(1);
            Assert.Equal(3, doc.PageCount);
            Assert.Equal(100, doc.RenderPage(1, 1.0).PixelWidth);

            await doc.RemovePagesAsync(new[] { 1 });
            Assert.Equal(2, doc.PageCount);
            Assert.Equal(200, doc.RenderPage(1, 1.0).PixelWidth);

            if (i % 10 == 0)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
    }

    [Fact]
    public void DocumentChange_Factories_BuildExpectedMappings()
    {
        var reordered = DocumentChange.ForReorderedPages(3, new[] { 2, 0, 1 });
        Assert.Equal(new[] { 2, 0, 1 }, reordered.NewToOldPageMap);
        Assert.Empty(reordered.PagesToRender);
        Assert.Empty(reordered.RemovedIndexes);
        Assert.Empty(reordered.InsertedIndexes);

        var replaced = DocumentChange.ForFullReplacement(2, 3);
        Assert.Equal(new[] { -1, -1, -1 }, replaced.NewToOldPageMap);
        Assert.Equal(new[] { 0, 1 }, replaced.RemovedIndexes);
        Assert.Equal(new[] { 0, 1, 2 }, replaced.InsertedIndexes);
        Assert.Equal(new[] { 0, 1, 2 }, replaced.PagesToRender);

        Assert.Throws<ArgumentException>(() => DocumentChange.ForReorderedPages(3, new[] { 0, 0, 1 }));
    }
}
