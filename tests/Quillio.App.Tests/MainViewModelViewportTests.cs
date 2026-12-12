using Quillio.App.ViewModels;
using Quillio.Core;

namespace Quillio.App.Tests;

/// <summary>
/// O <see cref="MainViewModel"/> coordena zoom e rolagem com o <see cref="PageLayout"/>: estes testes conferem a
/// ligação (o que ele pede à janela), não os cálculos, que estão em <see cref="PageLayoutTests"/>.
/// </summary>
public sealed class MainViewModelViewportTests : IDisposable
{
    private const double ViewportWidth = 900;
    private const double ViewportHeight = 700;

    private readonly TempPdfs _pdfs = new();
    private readonly List<MainViewModel> _viewModels = new();
    private readonly List<(double Vertical, double? Horizontal)> _scrollRequests = new();

    public void Dispose()
    {
        foreach (var vm in _viewModels) vm.Dispose();
        _pdfs.Dispose();
    }

    /// <summary>Abre um documento de páginas com larguras 100, 110, 120... pontos e 200 de altura.</summary>
    private MainViewModel Open(int pages)
    {
        var vm = new MainViewModel();
        _viewModels.Add(vm);
        vm.ScrollToOffsetRequested += (vertical, horizontal) => _scrollRequests.Add((vertical, horizontal));
        vm.AttachDocument(EditableDocument.Open(_pdfs.CreateDistinct($"doc-{Guid.NewGuid():N}.pdf", pages)));
        return vm;
    }

    [Fact]
    public void FirstDocument_WaitsForTheViewportToFitTheWidth()
    {
        var vm = Open(3);
        Assert.Equal(1.0, vm.Zoom); // a janela ainda não mediu a área (nem a barra lateral apareceu)

        vm.SetViewport(0, ViewportWidth, ViewportHeight);

        Assert.Equal(PageLayout.InitialZoom(ViewportWidth, 100), vm.Zoom);
        Assert.Equal(0, _scrollRequests[^1].Vertical);
    }

    [Fact]
    public void SecondDocument_FitsTheWidthRightAway()
    {
        var vm = Open(3);
        vm.SetViewport(0, 200, ViewportHeight); // estreita: zoom abaixo do limite inicial

        vm.AttachDocument(EditableDocument.Open(_pdfs.CreateDistinct("outro.pdf", 2)));

        Assert.Equal(PageLayout.InitialZoom(200, 100), vm.Zoom);
        Assert.True(vm.Zoom < PageLayout.MaxInitialZoom);
    }

    [Fact]
    public void GoToPage_ScrollsToTheGapAboveThePage()
    {
        var vm = Open(6);
        vm.SetViewport(0, ViewportWidth, ViewportHeight);

        vm.GoToLastPage();
        Assert.Equal(vm.Pages[5].Top - PageLayout.PageGap, _scrollRequests[^1].Vertical, 6);
        Assert.Equal(5, vm.CurrentPageIndex);

        vm.GoToFirstPage();
        Assert.Equal(0, _scrollRequests[^1].Vertical);
        Assert.Equal(0, vm.CurrentPageIndex);
    }

    [Fact]
    public void ScrollingByTheUser_UpdatesTheCurrentPageAtFortyPercent()
    {
        var vm = Open(6);
        vm.SetViewport(0, ViewportWidth, ViewportHeight);

        var offset = vm.Pages[3].Top - ViewportHeight * 0.4 + 1;
        vm.SetViewport(offset, ViewportWidth, ViewportHeight);

        Assert.Equal(3, vm.CurrentPageIndex);
    }

    [Fact]
    public void SetZoom_KeepsTheDocumentPointAtFortyPercentOfTheViewport()
    {
        var vm = Open(8);
        vm.SetViewport(0, ViewportWidth, ViewportHeight);
        const double scroll = 1000;
        vm.SetViewport(scroll, ViewportWidth, ViewportHeight);

        var probe = scroll + ViewportHeight * 0.4;
        var page = vm.Pages.Last(p => p.Top <= probe);
        var fraction = (probe - page.Top) / page.DisplayHeight;

        vm.SetZoom(vm.Zoom * 2);

        var newProbe = _scrollRequests[^1].Vertical + ViewportHeight * 0.4;
        Assert.Same(page, vm.Pages.Last(p => p.Top <= newProbe));
        Assert.Equal(fraction, (newProbe - page.Top) / page.DisplayHeight, 6);
    }

    [Fact]
    public void ActualSize_And_FitWidth_SetTheExpectedZoom()
    {
        var vm = Open(3);
        vm.SetViewport(0, ViewportWidth, ViewportHeight);
        vm.CurrentPageIndex = 2; // 120 pontos de largura

        vm.ActualSizeCommand.Execute(null);
        Assert.Equal(1.0, vm.Zoom);

        vm.FitWidthCommand.Execute(null);
        Assert.Equal(PageLayout.FitWidthZoom(ViewportWidth, 120), vm.Zoom, 10);
    }

    [Fact]
    public void ZoomInAndOut_FollowTheSteps()
    {
        var vm = Open(2);
        vm.SetViewport(0, ViewportWidth, ViewportHeight);
        vm.SetZoom(1.0);

        vm.ZoomIn();
        Assert.Equal(1.25, vm.Zoom);
        vm.ZoomOut();
        vm.ZoomOut();
        Assert.Equal(0.75, vm.Zoom);
    }

    [Fact]
    public void ZoomedPages_AreCenteredHorizontallyWhenWiderThanTheViewport()
    {
        var vm = Open(3);
        vm.SetViewport(0, ViewportWidth, ViewportHeight);

        vm.SetZoom(PageLayout.MaxZoom);

        var widest = vm.Pages.Max(p => p.DisplayWidth);
        Assert.Equal((widest + 2 * PageLayout.HorizontalMargin - ViewportWidth) / 2, _scrollRequests[^1].Horizontal!.Value, 6);
    }
}
