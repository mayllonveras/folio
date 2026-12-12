using Quillio.App.ViewModels;
using Quillio.Core;

namespace Quillio.App.Tests;

/// <summary>
/// O que o <see cref="MainViewModel"/> entrega à janela para imprimir. O diálogo e o spooler do Windows ficam na janela
/// (verificação visual); os cálculos de páginas e encaixe estão em <c>PrintLayoutTests</c>.
/// </summary>
public sealed class MainViewModelPrintingTests : IDisposable
{
    private readonly TempPdfs _pdfs = new();
    private readonly List<MainViewModel> _viewModels = new();

    public void Dispose()
    {
        foreach (var vm in _viewModels) vm.Dispose();
        _pdfs.Dispose();
    }

    private (MainViewModel Vm, EditableDocument Document) Open(int pages = 3)
    {
        var path = _pdfs.Create("imprimir.pdf", Enumerable.Repeat((400.0, 300.0), pages).ToArray());
        var document = EditableDocument.Open(path);
        var vm = new MainViewModel();
        _viewModels.Add(vm);
        vm.AttachDocument(document);
        return (vm, document);
    }

    [Fact]
    public void WithoutDocument_PrintIsDisabled()
    {
        using var vm = new MainViewModel();

        Assert.False(vm.PrintCommand.CanExecute(null));
    }

    [Fact]
    public async Task Print_HandsTheCurrentPageAndAnIndependentCopyOfTheDocument()
    {
        var (vm, _) = Open(pages: 3);
        vm.GoToPage(2);
        PrintJob? received = null;
        int pagesSeenByPrinter = 0;
        vm.PrintHandler = job =>
        {
            received = job;
            using (job.Renderer) pagesSeenByPrinter = job.Renderer.PageCount;
            return Task.CompletedTask;
        };
        Assert.True(vm.PrintCommand.CanExecute(null));

        await vm.PrintAsync();

        Assert.NotNull(received);
        Assert.Equal(2, received!.CurrentPageIndex);
        Assert.Equal("imprimir.pdf", received.DocumentName);
        Assert.Equal(3, pagesSeenByPrinter);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Print_IncludesTheTextStillBeingTyped()
    {
        var (vm, document) = Open();
        vm.IsAnnotationMode = true;
        vm.BeginNewTextAt(0, 40, 50);
        vm.ActiveEditor!.Text = "Digitado e impresso";
        var annotationsSeenByPrinter = -1;
        vm.PrintHandler = job =>
        {
            job.Renderer.Dispose();
            annotationsSeenByPrinter = document.GetFreeTextAnnotations(0).Count;
            return Task.CompletedTask;
        };

        await vm.PrintAsync();

        Assert.False(vm.HasActiveEditor);
        Assert.Equal(1, annotationsSeenByPrinter);
    }

    [Fact]
    public async Task Print_WhileBusy_IsDisabled()
    {
        var (vm, _) = Open();
        var release = new TaskCompletionSource();
        vm.PrintHandler = job =>
        {
            job.Renderer.Dispose();
            return release.Task;
        };

        var printing = vm.PrintAsync();

        Assert.True(vm.IsBusy);
        Assert.False(vm.PrintCommand.CanExecute(null));
        Assert.False(vm.SaveCommand.CanExecute(null));
        release.SetResult();
        await printing;
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Print_FailureIsReportedInPortuguese()
    {
        var (vm, _) = Open();
        string? error = null;
        vm.ErrorOccurred += message => error = message;
        vm.PrintHandler = job =>
        {
            job.Renderer.Dispose();
            throw new InvalidOperationException("impressora desligada");
        };

        await vm.PrintAsync();

        Assert.Equal("Não foi possível imprimir: impressora desligada", error);
        Assert.False(vm.IsBusy);
    }
}
