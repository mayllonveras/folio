using Quillio.App.ViewModels;

namespace Quillio.App.Tests;

/// <summary>Cálculos de posição, zoom e rolagem da área das páginas, sem documento nem janela.</summary>
public sealed class PageLayoutTests
{
    private const double Gap = PageLayout.PageGap;

    /// <summary>Três páginas de alturas diferentes: topos em 16, 132 (16+100+16) e 348 (132+200+16).</summary>
    private static PageLayout ThreePages()
    {
        var layout = new PageLayout();
        layout.Arrange(new[] { (300.0, 100.0), (500.0, 200.0), (400.0, 50.0) });
        return layout;
    }

    // ---- posições ----

    [Fact]
    public void Arrange_StacksPagesOfDifferentSizesWithTheGapBetweenThem()
    {
        var layout = ThreePages();

        Assert.Equal(new[] { 16.0, 132.0, 348.0 }, layout.Tops);
        Assert.Equal(348 + 50 + Gap, layout.ContentHeight);
        Assert.Equal(500, layout.WidestPage);
        Assert.Equal(3, layout.Count);
    }

    [Fact]
    public void Arrange_WithNoPages_LeavesOnlyTheTopGap()
    {
        var layout = new PageLayout();
        layout.Arrange(Array.Empty<(double, double)>());

        Assert.Empty(layout.Tops);
        Assert.Equal(Gap, layout.ContentHeight);
        Assert.Equal(0, layout.WidestPage);
        Assert.Equal(0, layout.PageAt(100));
    }

    [Fact]
    public void Arrange_AgainReplacesThePreviousPositions()
    {
        var layout = ThreePages();
        layout.Arrange(new[] { (10.0, 10.0) });

        Assert.Equal(new[] { 16.0 }, layout.Tops);
        Assert.Equal(16 + 10 + Gap, layout.ContentHeight);
        Assert.Equal(10, layout.WidestPage);
    }

    // ---- PageAt ----

    [Theory]
    [InlineData(-1000, 0)] // muito acima: a primeira
    [InlineData(0, 0)]     // no espaço acima da primeira
    [InlineData(16, 0)]    // topo exato da primeira
    [InlineData(115.9, 0)] // base da primeira
    [InlineData(120, 0)]   // no espaço entre a primeira e a segunda: a de cima
    [InlineData(132, 1)]   // topo exato da segunda
    [InlineData(331, 1)]
    [InlineData(340, 1)]   // entre a segunda e a terceira
    [InlineData(348, 2)]   // topo exato da última
    [InlineData(398, 2)]   // base da última
    [InlineData(1e9, 2)]   // depois da última: a última
    public void PageAt_FindsThePageAtTheHeight(double y, int expected)
        => Assert.Equal(expected, ThreePages().PageAt(y));

    [Fact]
    public void PageAt_WorksWithManyPages()
    {
        var layout = new PageLayout();
        layout.Arrange(Enumerable.Range(0, 1001).Select(_ => (100.0, 84.0)).ToArray()); // passo de 100

        for (var i = 0; i < 1001; i++)
        {
            Assert.Equal(i, layout.PageAt(16 + i * 100));
            Assert.Equal(i, layout.PageAt(16 + i * 100 + 99));
        }
    }

    [Fact]
    public void PageAtAnchor_UsesFortyPercentOfTheViewport()
    {
        var layout = ThreePages();

        // 100 + 0,4 x 100 = 140: segunda página. Com área de 50: 100 + 20 = 120, ainda a primeira.
        Assert.Equal(1, layout.PageAtAnchor(scrollOffset: 100, viewportHeight: 100));
        Assert.Equal(0, layout.PageAtAnchor(scrollOffset: 100, viewportHeight: 50));
    }

    // ---- rolagem ----

    [Fact]
    public void ScrollOffsetForPage_ShowsTheGapAboveThePage()
    {
        var layout = ThreePages();

        Assert.Equal(0, layout.ScrollOffsetForPage(0));
        Assert.Equal(132 - Gap, layout.ScrollOffsetForPage(1));
        Assert.Equal(348 - Gap, layout.ScrollOffsetForPage(2));
    }

    [Fact]
    public void MaxScrollOffset_IsTheContentBelowTheViewport_AndNeverNegative()
    {
        var layout = ThreePages(); // conteúdo de 414

        Assert.Equal(314, layout.MaxScrollOffset(100));
        Assert.Equal(0, layout.MaxScrollOffset(1000));
    }

    [Theory]
    [InlineData(1000, 0)]  // área maior que o conteúdo (500 + 32): nada a centralizar
    [InlineData(532, 0)]   // exatamente do tamanho do conteúdo
    [InlineData(332, 100)] // 200 a menos: metade de cada lado
    public void CenteredHorizontalOffset_CentersTheWidestPage(double viewportWidth, double expected)
        => Assert.Equal(expected, ThreePages().CenteredHorizontalOffset(viewportWidth));

    // ---- páginas ativas ----

    [Fact]
    public void ActiveRange_IncludesHalfAViewportAboveAndBelow()
    {
        var layout = new PageLayout();
        layout.Arrange(Enumerable.Range(0, 50).Select(_ => (100.0, 84.0)).ToArray()); // página i em 16 + 100i

        // Área de 16+1000 a 16+1300 (páginas 10 a 13); mais 150 acima e abaixo: 8,5 a 14,5.
        var (first, last) = layout.ActiveRange(scrollOffset: 16 + 1000, viewportHeight: 300);

        Assert.Equal(8, first);
        Assert.Equal(14, last);
    }

    [Fact]
    public void ActiveRange_StaysInsideTheDocumentAtTheEdges()
    {
        var layout = ThreePages();

        Assert.Equal((0, 2), layout.ActiveRange(scrollOffset: 0, viewportHeight: 1000));
        Assert.Equal((0, 0), layout.ActiveRange(scrollOffset: 0, viewportHeight: 50));
        Assert.Equal((2, 2), layout.ActiveRange(scrollOffset: 5000, viewportHeight: 100));
    }

    // ---- zoom ----

    [Fact]
    public void FitWidthZoom_FitsThePageBetweenTheMargins()
    {
        // 72 pontos = 96 unidades no zoom 1; a área útil é a largura menos as duas margens.
        Assert.Equal(1.0, PageLayout.FitWidthZoom(96 + 2 * PageLayout.HorizontalMargin, 72), 10);
        Assert.Equal(2.0, PageLayout.FitWidthZoom(192 + 2 * PageLayout.HorizontalMargin, 72), 10);
    }

    [Fact]
    public void InitialZoom_FitsTheWidthButNeverEnlargesTooMuch()
    {
        Assert.Equal(1.0, PageLayout.InitialZoom(96 + 2 * PageLayout.HorizontalMargin, 72), 10);
        Assert.Equal(PageLayout.MaxInitialZoom, PageLayout.InitialZoom(5000, 72));
        Assert.Equal(PageLayout.MinZoom, PageLayout.InitialZoom(40, 72));
    }

    [Theory]
    [InlineData(1.0, 1.25)]
    [InlineData(1.1, 1.25)]   // fora dos degraus: o próximo acima
    [InlineData(0.05, 0.1)]
    [InlineData(8.0, 8.0)]    // já no máximo
    [InlineData(1.0005, 1.25)]
    public void NextZoomStep(double zoom, double expected) => Assert.Equal(expected, PageLayout.NextZoomStep(zoom));

    [Theory]
    [InlineData(1.0, 0.75)]
    [InlineData(1.1, 1.0)]
    [InlineData(0.1, 0.1)]    // já no mínimo
    [InlineData(20, 8.0)]
    public void PreviousZoomStep(double zoom, double expected) => Assert.Equal(expected, PageLayout.PreviousZoomStep(zoom));

    // ---- âncora do zoom ----

    [Fact]
    public void AnchorAt_GivesThePageAndTheFractionAtFortyPercent()
    {
        var layout = ThreePages();

        // 100 + 0,4 x 200 = 180: segunda página (topo 132, altura 200), 48/200 = 0,24.
        var anchor = layout.AnchorAt(scrollOffset: 100, viewportHeight: 200);

        Assert.Equal(1, anchor.PageIndex);
        Assert.Equal(0.24, anchor.Fraction, 10);
    }

    [Theory]
    [InlineData(1.0, 2.0)]
    [InlineData(2.0, 0.5)]
    [InlineData(1.0, 3.0)]
    public void ZoomAnchor_KeepsTheSameDocumentPointAtFortyPercentOfTheViewport(double from, double to)
    {
        // Páginas de alturas diferentes (em pontos), exibidas no zoom "from" e depois no "to".
        var heights = new[] { 300.0, 500.0, 200.0, 400.0, 350.0 };
        const double viewportHeight = 600;
        var layout = new PageLayout();
        layout.Arrange(heights.Select(h => (100 * from, h * from)).ToArray());

        const double scrollBefore = 900;
        var anchor = layout.AnchorAt(scrollBefore, viewportHeight);
        var pointBefore = (scrollBefore + viewportHeight * 0.4 - layout.Tops[anchor.PageIndex]) / from;

        layout.Arrange(heights.Select(h => (100 * to, h * to)).ToArray());
        var scrollAfter = layout.ScrollOffsetForAnchor(anchor, viewportHeight);

        // O que está a 40% da área visível depois do zoom é o mesmo ponto da mesma página, em pontos do PDF.
        var probeAfter = scrollAfter + viewportHeight * 0.4;
        Assert.Equal(anchor.PageIndex, layout.PageAt(probeAfter));
        Assert.Equal(pointBefore, (probeAfter - layout.Tops[anchor.PageIndex]) / to, 6);
    }

    [Fact]
    public void ScrollOffsetForAnchor_NeverGoesAboveTheTop()
    {
        var layout = ThreePages();
        var anchor = layout.AnchorAt(scrollOffset: 0, viewportHeight: 100); // ponto 40, primeira página

        layout.Arrange(new[] { (30.0, 10.0), (50.0, 20.0), (40.0, 5.0) }); // zoom bem menor

        Assert.Equal(0, layout.ScrollOffsetForAnchor(anchor, viewportHeight: 100));
    }
}
