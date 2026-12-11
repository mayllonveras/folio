using System.IO;
using Folio.App.ViewModels;
using Folio.Core;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Folio.App.Tests;

/// <summary>
/// A interface acompanha as edições do <see cref="EditableDocument"/>: só mexe no que mudou e reaproveita
/// os <see cref="PageViewModel"/> das páginas que continuam existindo.
/// </summary>
public sealed class MainViewModelEditingTests : IDisposable
{
    private readonly TempPdfs _pdfs = new();
    private readonly List<MainViewModel> _viewModels = new();

    public void Dispose()
    {
        foreach (var vm in _viewModels) vm.Dispose();
        _pdfs.Dispose();
    }

    /// <summary>Abre um documento de <paramref name="pages"/> páginas com larguras 100, 110, 120... pontos.</summary>
    private (MainViewModel Vm, EditableDocument Document) Open(int pages, bool withViewport = false)
    {
        var path = _pdfs.CreateDistinct($"doc-{Guid.NewGuid():N}.pdf", pages);
        var document = EditableDocument.Open(path);
        var vm = new MainViewModel();
        _viewModels.Add(vm);
        vm.AttachDocument(document);
        if (withViewport)
            vm.SetViewport(0, 900, 700);
        return (vm, document);
    }

    private static double[] Widths(MainViewModel vm) => vm.Pages.Select(p => p.WidthPoints).ToArray();

    private static int[] Indexes(MainViewModel vm) => vm.Pages.Select(p => p.Index).ToArray();

    /// <summary>Aplica uma alteração ao PDF com o PDFsharp e devolve os bytes novos.</summary>
    private static byte[] EditPdf(ReadOnlyMemory<byte> bytes, Action<PdfDocument> change)
    {
        using var document = PdfReader.Open(new MemoryStream(bytes.ToArray()), PdfDocumentOpenMode.Modify);
        change(document);
        using var buffer = new MemoryStream();
        document.Save(buffer, closeStream: false);
        return buffer.ToArray();
    }

    /// <summary>As posições das páginas seguem a regra: a primeira a 16 e cada uma logo depois da anterior + 16.</summary>
    private static void AssertConsistentLayout(MainViewModel vm)
    {
        var expectedTop = PageLayout.PageGap;
        foreach (var page in vm.Pages)
        {
            Assert.Equal(expectedTop, page.Top, 3);
            expectedTop += page.DisplayHeight + PageLayout.PageGap;
        }
    }

    // ---- remover ----

    [Fact]
    public async Task RemovingPages_KeepsTheSurvivorsAndRenumbersThem()
    {
        var (vm, document) = Open(5);
        var before = vm.Pages.ToArray();

        await document.RemovePagesAsync(new[] { 1, 3 });

        Assert.Equal(3, vm.Pages.Count);
        Assert.Same(before[0], vm.Pages[0]);
        Assert.Same(before[2], vm.Pages[1]);
        Assert.Same(before[4], vm.Pages[2]);
        Assert.Equal(new[] { 100d, 120d, 140d }, Widths(vm));
        Assert.Equal(new[] { 0, 1, 2 }, Indexes(vm));
        Assert.Equal(new[] { 1, 2, 3 }, vm.Pages.Select(p => p.Number).ToArray());
        AssertConsistentLayout(vm);
    }

    [Fact]
    public async Task RemovingPages_UpdatesTheUnsavedFlagAndThePageIndicator()
    {
        var (vm, document) = Open(5);
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        Assert.False(vm.HasUnsavedChanges);

        await document.RemovePagesAsync(new[] { 0, 1 });

        Assert.True(vm.HasUnsavedChanges);
        Assert.Contains(nameof(MainViewModel.HasUnsavedChanges), raised);
        Assert.Contains(nameof(MainViewModel.PageIndicator), raised);
        Assert.Equal("Página 1 de 3", vm.PageIndicator);
    }

    [Fact]
    public async Task RemovingTheLastPages_ClampsTheCurrentPage()
    {
        var (vm, document) = Open(5);
        vm.CurrentPageIndex = 4;

        await document.RemovePagesAsync(new[] { 3, 4 });

        Assert.Equal(3, vm.Pages.Count);
        Assert.InRange(vm.CurrentPageIndex, 0, 2);
        Assert.Equal($"Página {vm.CurrentPageIndex + 1} de 3", vm.PageIndicator);
    }

    [Fact]
    public async Task RemovingPages_PullsTheScrollBackInsideTheShorterContent()
    {
        var (vm, document) = Open(8, withViewport: true);
        double? requestedOffset = null;
        vm.ScrollToOffsetRequested += (vertical, _) => requestedOffset = vertical;
        vm.SetViewport(1_000_000, 900, 700); // rolado para o fim

        await document.RemovePagesAsync(new[] { 0, 1, 2, 3, 4, 5 });

        var contentHeight = vm.Pages.Sum(p => p.DisplayHeight + PageLayout.PageGap) + PageLayout.PageGap;
        Assert.NotNull(requestedOffset);
        Assert.InRange(requestedOffset!.Value, 0, Math.Max(0, contentHeight - 700) + 0.001);
    }

    // ---- inserir ----

    [Fact]
    public async Task InsertingABlankPage_AddsOnlyThatPageAndShiftsTheRest()
    {
        var (vm, document) = Open(4);
        var before = vm.Pages.ToArray();

        await document.InsertBlankPageAsync(2);

        Assert.Equal(5, vm.Pages.Count);
        Assert.Same(before[0], vm.Pages[0]);
        Assert.Same(before[1], vm.Pages[1]);
        Assert.DoesNotContain(vm.Pages[2], before);
        Assert.Same(before[2], vm.Pages[3]);
        Assert.Same(before[3], vm.Pages[4]);
        Assert.Equal(110, vm.Pages[2].WidthPoints); // a página em branco copia o tamanho da vizinha
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, Indexes(vm));
        AssertConsistentLayout(vm);
    }

    [Fact]
    public async Task InsertingPagesFromAnotherPdf_AddsAllOfThemInOrder()
    {
        var (vm, document) = Open(3);
        var before = vm.Pages.ToArray();
        var other = _pdfs.Create("other.pdf", (500, 300), (600, 300), (700, 300));

        await document.InsertPagesFromAsync(other, new[] { 2, 0 }, 1);

        Assert.Equal(5, vm.Pages.Count);
        Assert.Same(before[0], vm.Pages[0]);
        Assert.Equal(700, vm.Pages[1].WidthPoints);
        Assert.Equal(500, vm.Pages[2].WidthPoints);
        Assert.Same(before[1], vm.Pages[3]);
        Assert.Same(before[2], vm.Pages[4]);
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, Indexes(vm));
        AssertConsistentLayout(vm);
    }

    // ---- reordenar, modificar e o caso misto (caminho geral) ----

    [Fact]
    public async Task ReorderingPages_MovesTheSamePageViewModels()
    {
        var (vm, document) = Open(4);
        var before = vm.Pages.ToArray();

        await document.ApplyAsync((bytes, count) =>
        {
            var edited = EditPdf(bytes, pdf => pdf.Pages.MovePage(2, 0)); // ordem nova: 2, 0, 1, 3
            return (edited, DocumentChange.ForReorderedPages(count, new[] { 2, 0, 1, 3 }));
        });

        Assert.Same(before[2], vm.Pages[0]);
        Assert.Same(before[0], vm.Pages[1]);
        Assert.Same(before[1], vm.Pages[2]);
        Assert.Same(before[3], vm.Pages[3]);
        Assert.Equal(new[] { 120d, 100d, 110d, 130d }, Widths(vm));
        Assert.Equal(new[] { 0, 1, 2, 3 }, Indexes(vm));
        AssertConsistentLayout(vm);
    }

    [Fact]
    public async Task ModifyingAPageInPlace_KeepsTheViewModelAndUpdatesItsSize()
    {
        var (vm, document) = Open(4);
        var before = vm.Pages.ToArray();

        await document.ApplyAsync((bytes, count) =>
        {
            var edited = EditPdf(bytes, pdf =>
            {
                pdf.Pages[1].Width = XUnit.FromPoint(300);
                pdf.Pages[1].Height = XUnit.FromPoint(100);
            });
            return (edited, DocumentChange.ForModifiedPages(count, new[] { 1 }));
        });

        Assert.Equal(4, vm.Pages.Count);
        Assert.All(Enumerable.Range(0, 4), i => Assert.Same(before[i], vm.Pages[i]));
        Assert.Equal(300, vm.Pages[1].WidthPoints);
        Assert.Equal(100, vm.Pages[1].HeightPoints);
        Assert.Equal(300 * PageViewModel.DipPerPoint * vm.Zoom, vm.Pages[1].DisplayWidth, 3);
        AssertConsistentLayout(vm);
    }

    [Fact]
    public async Task RemovingAndInsertingInTheSameEdit_ReconcilesTheList()
    {
        var (vm, document) = Open(4);
        var before = vm.Pages.ToArray();

        await document.ApplyAsync((bytes, count) =>
        {
            var edited = EditPdf(bytes, pdf =>
            {
                pdf.Pages.RemoveAt(0);
                var added = pdf.AddPage();
                added.Width = XUnit.FromPoint(77);
                added.Height = XUnit.FromPoint(200);
            });
            var change = new DocumentChange(
                count, count, new[] { 1, 2, 3, -1 },
                removedIndexes: new[] { 0 }, insertedIndexes: new[] { 3 }, modifiedIndexes: Array.Empty<int>());
            return (edited, change);
        });

        Assert.Equal(4, vm.Pages.Count);
        Assert.Same(before[1], vm.Pages[0]);
        Assert.Same(before[2], vm.Pages[1]);
        Assert.Same(before[3], vm.Pages[2]);
        Assert.DoesNotContain(vm.Pages[3], before);
        Assert.Equal(77, vm.Pages[3].WidthPoints);
        Assert.DoesNotContain(before[0], vm.Pages);
        Assert.Equal(new[] { 0, 1, 2, 3 }, Indexes(vm));
        AssertConsistentLayout(vm);
    }

    [Fact]
    public async Task ReorderingAndInsertingInTheSameEdit_KeepsPositionsInSyncAndReusesViewModels()
    {
        var (vm, document) = Open(4);
        var before = vm.Pages.ToArray();

        await document.ApplyAsync((bytes, count) =>
        {
            // Move página 2 para o início, insere nova página na posição 1 e troca as duas últimas: [2, -1, 0, 3, 1].
            var edited = EditPdf(bytes, pdf =>
            {
                pdf.Pages.MovePage(2, 0);
                var inserted = new PdfPage();
                inserted.Width = XUnit.FromPoint(88);
                inserted.Height = XUnit.FromPoint(200);
                pdf.Pages.Insert(1, inserted);
                pdf.Pages.MovePage(4, 3);
            });
            var change = new DocumentChange(
                count, count + 1, new[] { 2, -1, 0, 3, 1 },
                removedIndexes: Array.Empty<int>(), insertedIndexes: new[] { 1 }, modifiedIndexes: Array.Empty<int>());
            return (edited, change);
        });

        Assert.Equal(5, vm.Pages.Count);
        Assert.Same(before[2], vm.Pages[0]);
        Assert.DoesNotContain(vm.Pages[1], before);
        Assert.Equal(88, vm.Pages[1].WidthPoints);
        Assert.Same(before[0], vm.Pages[2]);
        Assert.Same(before[3], vm.Pages[3]);
        Assert.Same(before[1], vm.Pages[4]);
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, Indexes(vm));
        AssertConsistentLayout(vm);
    }

    [Fact]
    public async Task ReplacingTheWholeDocument_BuildsANewListOfPages()
    {
        var (vm, document) = Open(3);
        var before = vm.Pages.ToArray();

        await document.ApplyAsync((bytes, count) =>
        {
            var replacement = File.ReadAllBytes(_pdfs.Create("replacement.pdf", (400, 400), (410, 400)));
            return (replacement, DocumentChange.ForFullReplacement(count, 2));
        });

        Assert.Equal(2, vm.Pages.Count);
        Assert.Equal(new[] { 400d, 410d }, Widths(vm));
        Assert.All(vm.Pages, page => Assert.DoesNotContain(page, before));
        AssertConsistentLayout(vm);
    }

    // ---- vida útil ----

    [Fact]
    public async Task AfterClosingTheDocument_EditsNoLongerReachTheViewModel()
    {
        var (vm, document) = Open(3);
        var other = _pdfs.CreateDistinct("second.pdf", 2);

        vm.AttachDocument(EditableDocument.Open(other)); // fecha e descarta o primeiro documento

        await Assert.ThrowsAsync<ObjectDisposedException>(() => document.RemovePagesAsync(new[] { 0 }));
        Assert.Equal(2, vm.Pages.Count);
        Assert.False(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task ManyEditsInARow_KeepTheListInSyncWithTheDocument()
    {
        var (vm, document) = Open(6, withViewport: true);

        for (var i = 0; i < 12; i++)
        {
            if (i % 3 == 0) await document.InsertBlankPageAsync(i % (document.PageCount + 1));
            else await document.RemovePagesAsync(new[] { i % document.PageCount });

            Assert.Equal(document.PageCount, vm.Pages.Count);
            Assert.Equal(Enumerable.Range(0, vm.Pages.Count), Indexes(vm));
            Assert.Equal(document.PageSizes.Select(s => s.Width), Widths(vm));
            AssertConsistentLayout(vm);
        }
    }
}
