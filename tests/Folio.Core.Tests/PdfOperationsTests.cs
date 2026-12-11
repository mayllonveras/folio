using Folio.Core;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Folio.Core.Tests;

public sealed class PdfOperationsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "folio-tests-" + Guid.NewGuid().ToString("N"));

    public PdfOperationsTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string CreatePdf(string name, params (double Width, double Height)[] pages)
    {
        var document = new PdfDocument();
        foreach (var (width, height) in pages)
        {
            var page = document.AddPage();
            page.Width = XUnit.FromPoint(width);
            page.Height = XUnit.FromPoint(height);
        }

        var path = Path.Combine(_dir, name);
        document.Save(path);
        return path;
    }

    private static (double Width, double Height)[] PageSizes(string path)
    {
        using var document = PdfReader.Open(path, PdfDocumentOpenMode.Import);
        return document.Pages.Cast<PdfPage>()
            .Select(p => (p.Width.Point, p.Height.Point))
            .ToArray();
    }

    [Fact]
    public void RemovePages_RemovesOnlyTheRequestedPages()
    {
        var input = CreatePdf("in.pdf", (100, 100), (200, 200), (300, 300), (400, 400));
        var output = Path.Combine(_dir, "out.pdf");

        PdfOperations.RemovePages(input, output, new[] { 1, 3 });

        Assert.Equal(new[] { (100d, 100d), (300d, 300d) }, PageSizes(output));
    }

    [Fact]
    public void RemovePages_RefusesToRemoveEveryPage()
    {
        var input = CreatePdf("in.pdf", (100, 100), (200, 200));

        Assert.Throws<InvalidOperationException>(
            () => PdfOperations.RemovePages(input, Path.Combine(_dir, "out.pdf"), new[] { 0, 1 }));
    }

    [Fact]
    public void RemovePages_RejectsIndexOutOfRange()
    {
        var input = CreatePdf("in.pdf", (100, 100), (200, 200));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => PdfOperations.RemovePages(input, Path.Combine(_dir, "out.pdf"), new[] { 5 }));
    }

    [Fact]
    public void RemovePages_CanOverwriteTheInputFile()
    {
        var input = CreatePdf("in.pdf", (100, 100), (200, 200), (300, 300));

        PdfOperations.RemovePages(input, input, new[] { 0 });

        Assert.Equal(2, PdfOperations.GetPageCount(input));
    }

    [Fact]
    public void InsertBlankPage_UsesTheNeighborPageSize()
    {
        var input = CreatePdf("in.pdf", (100, 150), (200, 250));
        var output = Path.Combine(_dir, "out.pdf");

        PdfOperations.InsertBlankPage(input, output, 1);

        Assert.Equal(new[] { (100d, 150d), (100d, 150d), (200d, 250d) }, PageSizes(output));
    }

    [Fact]
    public void InsertBlankPage_AtTheStart_UsesTheFirstPageSize()
    {
        var input = CreatePdf("in.pdf", (100, 150), (200, 250));
        var output = Path.Combine(_dir, "out.pdf");

        PdfOperations.InsertBlankPage(input, output, 0);

        Assert.Equal(new[] { (100d, 150d), (100d, 150d), (200d, 250d) }, PageSizes(output));
    }

    [Fact]
    public void InsertBlankPage_RejectsInvalidPosition()
    {
        var input = CreatePdf("in.pdf", (100, 100));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => PdfOperations.InsertBlankPage(input, Path.Combine(_dir, "out.pdf"), 2));
    }

    [Fact]
    public void InsertPagesFrom_PlacesSourcePagesAtThePosition()
    {
        var target = CreatePdf("target.pdf", (100, 100), (200, 200));
        var source = CreatePdf("source.pdf", (10, 10), (20, 20), (30, 30));
        var output = Path.Combine(_dir, "out.pdf");

        PdfOperations.InsertPagesFrom(target, source, new[] { 2, 0 }, 1, output);

        Assert.Equal(new[] { (100d, 100d), (30d, 30d), (10d, 10d), (200d, 200d) }, PageSizes(output));
    }

    [Fact]
    public void InsertPagesFrom_CanAppendAtTheEnd()
    {
        var target = CreatePdf("target.pdf", (100, 100));
        var source = CreatePdf("source.pdf", (10, 10), (20, 20));
        var output = Path.Combine(_dir, "out.pdf");

        PdfOperations.InsertPagesFrom(target, source, new[] { 0, 1 }, 1, output);

        Assert.Equal(new[] { (100d, 100d), (10d, 10d), (20d, 20d) }, PageSizes(output));
    }

    [Fact]
    public void InsertPagesFrom_RejectsEmptySelection()
    {
        var target = CreatePdf("target.pdf", (100, 100));
        var source = CreatePdf("source.pdf", (10, 10));

        Assert.Throws<ArgumentException>(
            () => PdfOperations.InsertPagesFrom(target, source, Array.Empty<int>(), 0, Path.Combine(_dir, "out.pdf")));
    }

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

    private static (double Width, double Height)[] PageSizesFromBytes(byte[] bytes)
    {
        using var document = PdfReader.Open(new MemoryStream(bytes, writable: false), PdfDocumentOpenMode.Import);
        return document.Pages.Cast<PdfPage>()
            .Select(p => (p.Width.Point, p.Height.Point))
            .ToArray();
    }

    [Fact]
    public void RemovePages_InMemory_RemovesRequestedPagesWithoutTempFiles()
    {
        var input = CreatePdfBytes((100, 100), (200, 200), (300, 300), (400, 400));

        var result = PdfOperations.RemovePages(input, new[] { 1, 3 });

        Assert.Equal(new[] { (100d, 100d), (300d, 300d) }, PageSizesFromBytes(result));
        Assert.Equal(4, PdfOperations.GetPageCount(input)); // buffer original permanece intacto
    }

    [Fact]
    public void RemovePages_InMemory_RejectsEmptySelection()
    {
        var input = CreatePdfBytes((100, 100), (200, 200));

        Assert.Throws<ArgumentException>(() => PdfOperations.RemovePages(input, Array.Empty<int>()));
    }

    [Fact]
    public void InsertBlankPage_InMemory_UsesNeighborSize()
    {
        var input = CreatePdfBytes((100, 150), (200, 250));

        var result = PdfOperations.InsertBlankPage(input, 1);

        Assert.Equal(new[] { (100d, 150d), (100d, 150d), (200d, 250d) }, PageSizesFromBytes(result));
    }

    [Fact]
    public void InsertPagesFrom_InMemory_CopiesRequestedPagesWithoutMutatingSource()
    {
        var target = CreatePdfBytes((100, 100), (200, 200));
        var source = CreatePdfBytes((10, 10), (20, 20), (30, 30));

        var result = PdfOperations.InsertPagesFrom(target, source, new[] { 2, 0 }, 1);

        Assert.Equal(new[] { (100d, 100d), (30d, 30d), (10d, 10d), (200d, 200d) }, PageSizesFromBytes(result));
        Assert.Equal(3, PdfOperations.GetPageCount(source));
    }
}
