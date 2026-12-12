using Quillio.Core;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Quillio.Core.Tests;

public sealed class UndoRedoTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "quillio-undo-tests-" + Guid.NewGuid().ToString("N"));

    public UndoRedoTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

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

    [Fact]
    public void DocumentChangeInvert_ReversesRemovedInsertedModifiedAndReordered()
    {
        var removedInv = DocumentChange.ForRemovedPages(4, new[] { 1, 3 }).Invert();
        Assert.Equal(2, removedInv.OldPageCount);
        Assert.Equal(4, removedInv.NewPageCount);
        Assert.Equal(new[] { 0, -1, 1, -1 }, removedInv.NewToOldPageMap);
        Assert.Equal(new[] { 1, 3 }, removedInv.InsertedIndexes);
        Assert.Empty(removedInv.RemovedIndexes);

        var insertedInv = DocumentChange.ForInsertedPages(3, insertIndex: 1, insertedCount: 2).Invert();
        Assert.Equal(5, insertedInv.OldPageCount);
        Assert.Equal(3, insertedInv.NewPageCount);
        Assert.Equal(new[] { 0, 3, 4 }, insertedInv.NewToOldPageMap);
        Assert.Equal(new[] { 1, 2 }, insertedInv.RemovedIndexes);
        Assert.Empty(insertedInv.InsertedIndexes);

        var modifiedInv = DocumentChange.ForModifiedPages(3, new[] { 0, 2 }).Invert();
        Assert.Equal(3, modifiedInv.OldPageCount);
        Assert.Equal(3, modifiedInv.NewPageCount);
        Assert.Equal(new[] { 0, 1, 2 }, modifiedInv.NewToOldPageMap);
        Assert.Equal(new[] { 0, 2 }, modifiedInv.ModifiedIndexes);

        var reorderedInv = DocumentChange.ForReorderedPages(3, new[] { 2, 0, 1 }).Invert();
        Assert.Equal(new[] { 1, 2, 0 }, reorderedInv.NewToOldPageMap);
        Assert.Empty(reorderedInv.PagesToRender);
    }

    [Fact]
    public async Task InitialDocument_HasEmptyHistoryAndUndoRedoReturnNull()
    {
        using var doc = EditableDocument.Open(CreateColoredPdfBytes((100, 100, XBrushes.Red)));

        Assert.False(doc.CanUndo);
        Assert.False(doc.CanRedo);
        Assert.Equal(0, doc.UndoCount);
        Assert.Equal(0, doc.RedoCount);
        Assert.Equal(0, doc.HistoryBytes);
        Assert.Null(await doc.UndoAsync());
        Assert.Null(await doc.RedoAsync());
    }

    [Fact]
    public async Task UndoAndRedo_RestorePageOperationsAndEmitInverseChanges()
    {
        var bytes = CreateColoredPdfBytes(
            (100, 100, XBrushes.Red),
            (150, 150, XBrushes.Green),
            (200, 200, XBrushes.Blue));
        var extraBytes = CreateColoredPdfBytes((250, 250, XBrushes.Yellow));

        using var doc = EditableDocument.Open(bytes);
        var observed = new List<DocumentChange>();
        doc.Changed += (_, e) => observed.Add(e.Change);

        await doc.RemovePagesAsync(new[] { 1 });
        await doc.InsertBlankPageAsync(1);
        await doc.InsertPagesFromAsync(extraBytes, new[] { 0 }, atIndex: 3);

        Assert.Equal(4, doc.PageCount);
        Assert.Equal(3, doc.UndoCount);
        Assert.True(doc.CanUndo);
        Assert.False(doc.CanRedo);

        var undoInsertFrom = await doc.UndoAsync();
        Assert.NotNull(undoInsertFrom);
        Assert.Equal(new[] { 3 }, undoInsertFrom!.RemovedIndexes);
        Assert.Equal(3, doc.PageCount);

        var undoBlank = await doc.UndoAsync();
        Assert.NotNull(undoBlank);
        Assert.Equal(new[] { 1 }, undoBlank!.RemovedIndexes);
        Assert.Equal(2, doc.PageCount);

        var undoRemove = await doc.UndoAsync();
        Assert.NotNull(undoRemove);
        Assert.Equal(new[] { 1 }, undoRemove!.InsertedIndexes);
        Assert.Equal(3, doc.PageCount);
        Assert.Equal(new PdfPageSize(150, 150), doc.PageSizes[1]);
        Assert.False(doc.CanUndo);
        Assert.True(doc.CanRedo);
        Assert.Equal(3, doc.RedoCount);

        var redoRemove = await doc.RedoAsync();
        Assert.NotNull(redoRemove);
        Assert.Equal(new[] { 1 }, redoRemove!.RemovedIndexes);
        Assert.Equal(2, doc.PageCount);

        await doc.RedoAsync();
        await doc.RedoAsync();
        Assert.Equal(4, doc.PageCount);
        Assert.Equal(new PdfPageSize(250, 250), doc.PageSizes[3]);
        Assert.False(doc.CanRedo);
        Assert.Equal(9, observed.Count);
    }

    [Fact]
    public async Task UndoAndRedo_RestoreAnnotationOperations()
    {
        using var doc = EditableDocument.Open(CreateColoredPdfBytes((400, 300, XBrushes.White)));

        var (_, added) = await doc.AddFreeTextAsync(0, 20, 30, 150, "Original", 14, PdfColor.Black);
        await doc.UpdateFreeTextAsync(0, added.Id, 40, 60, 180, "Editado", 16, new PdfColor(29, 78, 216));
        await doc.RemoveAnnotationAsync(0, added.Id);
        Assert.Empty(doc.GetFreeTextAnnotations(0));

        await doc.UndoAsync();
        var afterUndoDelete = Assert.Single(doc.GetFreeTextAnnotations(0));
        Assert.Equal("Editado", afterUndoDelete.Text);

        await doc.UndoAsync();
        var afterUndoUpdate = Assert.Single(doc.GetFreeTextAnnotations(0));
        Assert.Equal("Original", afterUndoUpdate.Text);

        await doc.UndoAsync();
        Assert.Empty(doc.GetFreeTextAnnotations(0));

        await doc.RedoAsync();
        Assert.Equal("Original", Assert.Single(doc.GetFreeTextAnnotations(0)).Text);
    }

    [Fact]
    public async Task HasUnsavedChanges_BecomesCleanWhenUndoneToSavedPoint()
    {
        var path = SavePdf("saved-state.pdf", CreateColoredPdfBytes(
            (100, 100, XBrushes.Red),
            (150, 150, XBrushes.Blue)));
        using var doc = EditableDocument.Open(path);

        await doc.InsertBlankPageAsync(1);
        Assert.True(doc.HasUnsavedChanges);

        await doc.UndoAsync();
        Assert.False(doc.HasUnsavedChanges);

        await doc.RedoAsync();
        Assert.True(doc.HasUnsavedChanges);

        await doc.InsertBlankPageAsync(2);
        await doc.SaveAsync();
        Assert.False(doc.HasUnsavedChanges);

        await doc.UndoAsync();
        Assert.True(doc.HasUnsavedChanges);

        await doc.RedoAsync();
        Assert.False(doc.HasUnsavedChanges);

        // Desfaz além do ponto salvo e faz outra edição: o ponto salvo saiu do histórico.
        await doc.UndoAsync();
        await doc.UndoAsync();
        await doc.InsertBlankPageAsync(0);
        Assert.True(doc.HasUnsavedChanges);
        await doc.UndoAsync();
        Assert.True(doc.HasUnsavedChanges);
    }

    [Fact]
    public async Task NewEditAfterUndo_ClearsRedoStack()
    {
        using var doc = EditableDocument.Open(CreateColoredPdfBytes((100, 100, XBrushes.Red)));

        await doc.InsertBlankPageAsync(1);
        await doc.UndoAsync();
        Assert.True(doc.CanRedo);

        await doc.InsertBlankPageAsync(0);
        Assert.False(doc.CanRedo);
        Assert.Equal(0, doc.RedoCount);
    }

    [Fact]
    public async Task HistoryLimits_EvictOldestStepsByCountAndMemoryBudget()
    {
        var bytes = CreateColoredPdfBytes((100, 100, XBrushes.Red));

        using var bySteps = EditableDocument.Open(bytes, maxUndoSteps: 2);
        await bySteps.InsertBlankPageAsync(1);
        await bySteps.InsertBlankPageAsync(2);
        await bySteps.InsertBlankPageAsync(3);
        Assert.Equal(2, bySteps.UndoCount);
        Assert.Equal(4, bySteps.PageCount);

        await bySteps.UndoAsync();
        await bySteps.UndoAsync();
        Assert.False(bySteps.CanUndo);
        Assert.Equal(2, bySteps.PageCount);

        // Limite de bytes: comporta apenas o último snapshot após duas edições.
        using var probe = EditableDocument.Open(bytes, maxUndoSteps: 50, maxHistoryBytes: 1024 * 1024);
        await probe.InsertBlankPageAsync(1);
        var maxBytes = probe.CurrentBytes.Length + 512;

        using var byMemory = EditableDocument.Open(bytes, maxUndoSteps: 50, maxHistoryBytes: maxBytes);
        await byMemory.InsertBlankPageAsync(1);
        await byMemory.InsertBlankPageAsync(2);
        Assert.True(byMemory.HistoryBytes <= maxBytes);
        Assert.Equal(1, byMemory.UndoCount);

        // Snapshot único maior que o orçamento não é retido.
        using var tooSmall = EditableDocument.Open(bytes, maxUndoSteps: 50, maxHistoryBytes: 16);
        await tooSmall.InsertBlankPageAsync(1);
        Assert.Equal(0, tooSmall.UndoCount);
        Assert.Equal(0, tooSmall.HistoryBytes);
    }

    [Fact]
    public async Task Dispose_ClearsHistoryMemory()
    {
        var doc = EditableDocument.Open(CreateColoredPdfBytes((100, 100, XBrushes.Red)));
        await doc.InsertBlankPageAsync(1);
        Assert.True(doc.HistoryBytes > 0);

        doc.Dispose();

        Assert.Equal(0, doc.HistoryBytes);
        Assert.False(doc.CanUndo);
        Assert.False(doc.CanRedo);
    }
}
