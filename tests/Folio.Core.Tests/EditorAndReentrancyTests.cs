using Folio.Core;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Folio.Core.Tests;

public sealed class EditorAndReentrancyTests
{
    private static byte[] CreatePdf(int pageCount)
    {
        var document = new PdfDocument();
        for (var i = 0; i < pageCount; i++)
        {
            var page = document.AddPage();
            page.Width = XUnit.FromPoint(100 + i * 10);
            page.Height = XUnit.FromPoint(200);
            using var graphics = XGraphics.FromPdfPage(page);
            graphics.DrawRectangle(XBrushes.Red, new XRect(0, 0, 50, 50));
        }

        using var buffer = new MemoryStream();
        document.Save(buffer, closeStream: false);
        return buffer.ToArray();
    }

    /// <summary>Editor que registra as chamadas e delega ao PDFsharp.</summary>
    private sealed class RecordingEditor : IPdfEditor
    {
        public List<string> Calls { get; } = new();

        public byte[] RemovePages(ReadOnlyMemory<byte> pdf, IEnumerable<int> pageIndexes)
        {
            Calls.Add("RemovePages");
            return PdfSharpEditor.Instance.RemovePages(pdf, pageIndexes);
        }

        public byte[] InsertBlankPage(ReadOnlyMemory<byte> pdf, int atIndex)
        {
            Calls.Add("InsertBlankPage");
            return PdfSharpEditor.Instance.InsertBlankPage(pdf, atIndex);
        }

        public byte[] InsertPagesFrom(
            ReadOnlyMemory<byte> target, ReadOnlyMemory<byte> source, IEnumerable<int> sourcePageIndexes, int atIndex)
        {
            Calls.Add("InsertPagesFrom");
            return PdfSharpEditor.Instance.InsertPagesFrom(target, source, sourcePageIndexes, atIndex);
        }
    }

    /// <summary>Editor defeituoso: devolve bytes que não são um PDF.</summary>
    private sealed class BrokenEditor : IPdfEditor
    {
        private static readonly byte[] Garbage = "isto não é um PDF"u8.ToArray();

        public byte[] RemovePages(ReadOnlyMemory<byte> pdf, IEnumerable<int> pageIndexes) => Garbage;
        public byte[] InsertBlankPage(ReadOnlyMemory<byte> pdf, int atIndex) => Garbage;

        public byte[] InsertPagesFrom(
            ReadOnlyMemory<byte> target, ReadOnlyMemory<byte> source, IEnumerable<int> sourcePageIndexes, int atIndex)
            => Garbage;
    }

    [Fact]
    public void Open_WithoutAnEditor_UsesPdfSharpWithPdfiumAsTheFallback()
    {
        using var document = EditableDocument.Open(CreatePdf(2));

        Assert.Same(EditableDocument.DefaultEditor, document.Editor);
        var fallback = Assert.IsType<FallbackPdfEditor>(document.Editor);
        Assert.Same(PdfSharpEditor.Instance, fallback.Primary);
        Assert.Same(PdfiumEditor.Instance, fallback.Secondary);
    }

    [Fact]
    public void AllPageEdits_GoThroughTheInjectedEditor()
    {
        var editor = new RecordingEditor();
        var source = CreatePdf(2);
        using var document = EditableDocument.Open(CreatePdf(3), editor: editor);

        document.RemovePages(new[] { 0 });
        document.InsertBlankPage(1);
        document.InsertPagesFrom(source, new[] { 0, 1 }, 0);

        Assert.Same(editor, document.Editor);
        Assert.Equal(new[] { "RemovePages", "InsertBlankPage", "InsertPagesFrom" }, editor.Calls);
        Assert.Equal(2 + 1 + 2, document.PageCount);
    }

    [Fact]
    public async Task AsyncEdits_AlsoGoThroughTheInjectedEditor()
    {
        var editor = new RecordingEditor();
        using var document = EditableDocument.Open(CreatePdf(3), editor: editor);

        await document.RemovePagesAsync(new[] { 2 });
        await document.InsertBlankPageAsync(0);

        Assert.Equal(new[] { "RemovePages", "InsertBlankPage" }, editor.Calls);
        Assert.Equal(3, document.PageCount);
    }

    [Fact]
    public void AnEditorThatReturnsAnInvalidPdf_LeavesTheDocumentIntact()
    {
        using var document = EditableDocument.Open(CreatePdf(3), editor: new BrokenEditor());
        var raised = 0;
        document.Changed += (_, _) => raised++;
        var before = document.CurrentBytes.ToArray();

        Assert.Throws<PdfOpenException>(() => document.RemovePages(new[] { 0 }));

        Assert.Equal(0, raised);
        Assert.False(document.HasUnsavedChanges);
        Assert.Equal(3, document.PageCount);
        Assert.Equal(before, document.CurrentBytes.ToArray());
        Assert.Equal(100, document.RenderPage(0, 1.0).PixelWidth); // o renderizador anterior continua funcionando
    }

    [Fact]
    public async Task SynchronousEditInsideChanged_ThrowsInsteadOfDeadlocking()
    {
        using var document = EditableDocument.Open(CreatePdf(2));
        Exception? fromHandler = null;
        document.Changed += (_, _) =>
        {
            try { document.InsertBlankPage(0); }
            catch (Exception ex) { fromHandler = ex; }
        };

        var outer = Task.Run(() => document.InsertBlankPage(2));

        var finished = await Task.WhenAny(outer, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.True(ReferenceEquals(outer, finished), "a edição travou: o tratador de Changed bloqueou o documento");
        Assert.IsType<InvalidOperationException>(fromHandler);
        Assert.Equal(3, document.PageCount); // só a edição de fora valeu
    }

    [Fact]
    public async Task AsynchronousEditStartedInsideChanged_RunsAfterTheEventEnds()
    {
        using var document = EditableDocument.Open(CreatePdf(2));
        Task<DocumentChange>? chained = null;
        var started = 0;
        document.Changed += (_, _) =>
        {
            if (Interlocked.Increment(ref started) == 1)
                chained = document.InsertBlankPageAsync(0); // não espera: só agenda
        };

        await document.InsertBlankPageAsync(2);
        Assert.NotNull(chained);
        var finished = await Task.WhenAny(chained!, Task.Delay(TimeSpan.FromSeconds(10)));

        Assert.Same(chained, finished);
        Assert.Equal(4, document.PageCount);
    }

    [Fact]
    public async Task SynchronousEditAfterTheEventEnded_StillWorks()
    {
        using var document = EditableDocument.Open(CreatePdf(2));
        document.Changed += (_, _) => { };

        await document.InsertBlankPageAsync(0);
        document.InsertBlankPage(0); // o contador do tratador voltou a zero

        Assert.Equal(4, document.PageCount);
    }
}
