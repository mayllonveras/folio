using Quillio.Core;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Quillio.Core.Tests;

public sealed class PdfSharpEditorTests
{
    private static readonly PdfSharpEditor Editor = PdfSharpEditor.Instance;

    private static byte[] CreatePdfBytes(params (double Width, double Height)[] pages)
    {
        var document = new PdfDocument();
        foreach (var (width, height) in pages)
        {
            var page = document.AddPage();
            page.Width = XUnit.FromPoint(width);
            page.Height = XUnit.FromPoint(height);
        }

        using var buffer = new MemoryStream();
        document.Save(buffer, closeStream: false);
        return buffer.ToArray();
    }

    private static (double Width, double Height)[] PageSizes(byte[] bytes)
    {
        using var document = PdfReader.Open(new MemoryStream(bytes, writable: false), PdfDocumentOpenMode.Import);
        return document.Pages.Cast<PdfPage>()
            .Select(p => (p.Width.Point, p.Height.Point))
            .ToArray();
    }

    [Fact]
    public void RemovePages_RemovesOnlyTheRequestedPagesWithoutMutatingInput()
    {
        var input = CreatePdfBytes((100, 100), (200, 200), (300, 300), (400, 400));

        var result = Editor.RemovePages(input, new[] { 1, 3 });

        Assert.Equal(new[] { (100d, 100d), (300d, 300d) }, PageSizes(result));
        Assert.Equal(4, PageSizes(input).Length); // buffer original permanece intacto
    }

    [Fact]
    public void RemovePages_RefusesToRemoveEveryPage()
    {
        var input = CreatePdfBytes((100, 100), (200, 200));

        Assert.Throws<InvalidOperationException>(() => Editor.RemovePages(input, new[] { 0, 1 }));
    }

    [Fact]
    public void RemovePages_RejectsIndexOutOfRange()
    {
        var input = CreatePdfBytes((100, 100), (200, 200));

        Assert.Throws<ArgumentOutOfRangeException>(() => Editor.RemovePages(input, new[] { 5 }));
    }

    [Fact]
    public void RemovePages_RejectsEmptySelection()
    {
        var input = CreatePdfBytes((100, 100), (200, 200));

        Assert.Throws<ArgumentException>(() => Editor.RemovePages(input, Array.Empty<int>()));
    }

    [Fact]
    public void InsertBlankPage_UsesTheNeighborPageSize()
    {
        var input = CreatePdfBytes((100, 150), (200, 250));

        var result = Editor.InsertBlankPage(input, 1);

        Assert.Equal(new[] { (100d, 150d), (100d, 150d), (200d, 250d) }, PageSizes(result));
    }

    [Fact]
    public void InsertBlankPage_AtTheStart_UsesTheFirstPageSize()
    {
        var input = CreatePdfBytes((100, 150), (200, 250));

        var result = Editor.InsertBlankPage(input, 0);

        Assert.Equal(new[] { (100d, 150d), (100d, 150d), (200d, 250d) }, PageSizes(result));
    }

    [Fact]
    public void InsertBlankPage_RejectsInvalidPosition()
    {
        var input = CreatePdfBytes((100, 100));

        Assert.Throws<ArgumentOutOfRangeException>(() => Editor.InsertBlankPage(input, 2));
    }

    [Fact]
    public void InsertPagesFrom_PlacesSourcePagesAtThePositionWithoutMutatingSource()
    {
        var target = CreatePdfBytes((100, 100), (200, 200));
        var source = CreatePdfBytes((10, 10), (20, 20), (30, 30));

        var result = Editor.InsertPagesFrom(target, source, new[] { 2, 0 }, 1);

        Assert.Equal(new[] { (100d, 100d), (30d, 30d), (10d, 10d), (200d, 200d) }, PageSizes(result));
        Assert.Equal(3, PageSizes(source).Length);
    }

    [Fact]
    public void InsertPagesFrom_CanAppendAtTheEnd()
    {
        var target = CreatePdfBytes((100, 100));
        var source = CreatePdfBytes((10, 10), (20, 20));

        var result = Editor.InsertPagesFrom(target, source, new[] { 0, 1 }, 1);

        Assert.Equal(new[] { (100d, 100d), (10d, 10d), (20d, 20d) }, PageSizes(result));
    }

    [Fact]
    public void InsertPagesFrom_RejectsEmptySelection()
    {
        var target = CreatePdfBytes((100, 100));
        var source = CreatePdfBytes((10, 10));

        Assert.Throws<ArgumentException>(() => Editor.InsertPagesFrom(target, source, Array.Empty<int>(), 0));
    }
}
