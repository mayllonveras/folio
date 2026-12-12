namespace Quillio.App.ViewModels;

/// <summary>
/// Cálculos de posição, zoom e rolagem da área das páginas, sem WPF e sem estado de interface: recebe tamanhos
/// já com o zoom aplicado e a área visível, e devolve posições e índices. Fica fora do <see cref="MainViewModel"/>
/// para que zoom e rolagem tenham testes próprios (<c>PageLayoutTests</c>).
/// </summary>
/// <remarks>
/// As páginas ficam empilhadas na vertical: a primeira a <see cref="PageGap"/> do topo e cada uma
/// <see cref="PageGap"/> abaixo da anterior. Todas as posições estão em unidades independentes de dispositivo.
/// </remarks>
public sealed class PageLayout
{
    /// <summary>Espaço entre páginas e acima da primeira, em unidades independentes de dispositivo.</summary>
    public const double PageGap = 16;

    /// <summary>Margem à esquerda e à direita das páginas.</summary>
    public const double HorizontalMargin = 16;

    public const double MinZoom = 0.1;
    public const double MaxZoom = 8.0;

    /// <summary>Limite do zoom aplicado automaticamente ao abrir, para páginas pequenas não ficarem gigantes.</summary>
    public const double MaxInitialZoom = 1.5;

    /// <summary>
    /// Fração da altura da área visível usada como referência: a página atual é a que está nessa altura, e o
    /// zoom mantém parado o ponto do documento que está nela.
    /// </summary>
    public const double AnchorRatio = 0.4;

    private static readonly double[] ZoomSteps = { 0.1, 0.25, 0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 3.0, 4.0, 6.0, 8.0 };

    private double[] _tops = Array.Empty<double>();
    private double[] _heights = Array.Empty<double>();

    /// <summary>Posição vertical do topo de cada página.</summary>
    public IReadOnlyList<double> Tops => _tops;

    /// <summary>Altura total do conteúdo, incluindo o espaço abaixo da última página.</summary>
    public double ContentHeight { get; private set; }

    /// <summary>Largura da página mais larga.</summary>
    public double WidestPage { get; private set; }

    public int Count => _tops.Length;

    /// <summary>Recalcula as posições a partir do tamanho exibido (com zoom) de cada página.</summary>
    public void Arrange(IReadOnlyList<(double Width, double Height)> displaySizes)
    {
        var tops = new double[displaySizes.Count];
        var heights = new double[displaySizes.Count];
        var y = PageGap;
        var widest = 0.0;
        for (var i = 0; i < displaySizes.Count; i++)
        {
            tops[i] = y;
            heights[i] = displaySizes[i].Height;
            y += displaySizes[i].Height + PageGap;
            widest = Math.Max(widest, displaySizes[i].Width);
        }

        _tops = tops;
        _heights = heights;
        WidestPage = widest;
        ContentHeight = y;
    }

    /// <summary>
    /// Índice da página que contém a posição vertical <paramref name="y"/>. Acima da primeira devolve 0; no
    /// espaço entre duas páginas, a de cima; abaixo da última, a última. Sem páginas, 0.
    /// </summary>
    public int PageAt(double y)
    {
        int lo = 0, hi = _tops.Length - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (_tops[mid] <= y) lo = mid;
            else hi = mid - 1;
        }

        return lo;
    }

    /// <summary>Página que está a <see cref="AnchorRatio"/> da altura da área visível: a página atual.</summary>
    public int PageAtAnchor(double scrollOffset, double viewportHeight)
        => PageAt(scrollOffset + viewportHeight * AnchorRatio);

    /// <summary>Rolagem vertical que mostra a página com o espaço acima dela.</summary>
    public double ScrollOffsetForPage(int index) => Math.Max(0, _tops[index] - PageGap);

    /// <summary>Maior rolagem vertical possível para esta altura da área visível.</summary>
    public double MaxScrollOffset(double viewportHeight) => Math.Max(0, ContentHeight - viewportHeight);

    /// <summary>
    /// Primeira e última página que devem estar ativas (com imagem): as visíveis e mais meia área visível
    /// acima e abaixo, para a imagem já estar pronta quando a página entrar na tela.
    /// </summary>
    public (int First, int Last) ActiveRange(double scrollOffset, double viewportHeight)
    {
        var overscan = viewportHeight * 0.5;
        return (PageAt(scrollOffset - overscan), PageAt(scrollOffset + viewportHeight + overscan));
    }

    /// <summary>
    /// As páginas ficam centralizadas na área rolável, cuja largura é a da página mais larga. Quando ela é
    /// maior que a área visível, o deslocamento que deixa o centro do conteúdo no centro da janela.
    /// </summary>
    public double CenteredHorizontalOffset(double viewportWidth)
        => Math.Max(0, (WidestPage + 2 * HorizontalMargin - viewportWidth) / 2);

    // ---- Âncora do zoom ----

    /// <summary>Um ponto do documento: a página e a fração da altura dela (0 no topo, 1 na base).</summary>
    public readonly record struct DocumentPoint(int PageIndex, double Fraction);

    /// <summary>Ponto do documento que está a <see cref="AnchorRatio"/> da altura da área visível.</summary>
    public DocumentPoint AnchorAt(double scrollOffset, double viewportHeight)
    {
        var probe = scrollOffset + viewportHeight * AnchorRatio;
        var page = PageAt(probe);
        return new DocumentPoint(page, (probe - _tops[page]) / _heights[page]);
    }

    /// <summary>
    /// Rolagem vertical que deixa <paramref name="anchor"/> a <see cref="AnchorRatio"/> da altura da área visível.
    /// Chamada depois de <see cref="Arrange"/> com o zoom novo, mantém o mesmo ponto do documento no mesmo lugar
    /// da tela. Não passa de zero; o limite inferior fica com quem rola.
    /// </summary>
    public double ScrollOffsetForAnchor(DocumentPoint anchor, double viewportHeight)
        => Math.Max(0, _tops[anchor.PageIndex] + anchor.Fraction * _heights[anchor.PageIndex] - viewportHeight * AnchorRatio);

    // ---- Zoom ----

    /// <summary>Zoom em que a página cabe na largura da área visível, descontadas as margens.</summary>
    public static double FitWidthZoom(double viewportWidth, double pageWidthPoints)
        => (viewportWidth - 2 * HorizontalMargin) / (pageWidthPoints * PageViewModel.DipPerPoint);

    /// <summary>Zoom aplicado ao abrir: ajusta à largura, sem passar de <see cref="MaxInitialZoom"/>.</summary>
    public static double InitialZoom(double viewportWidth, double firstPageWidthPoints)
        => Math.Clamp(FitWidthZoom(viewportWidth, firstPageWidthPoints), MinZoom, MaxInitialZoom);

    /// <summary>Próximo degrau de zoom acima de <paramref name="zoom"/>.</summary>
    public static double NextZoomStep(double zoom) => ZoomSteps.FirstOrDefault(step => step > zoom + 0.001, MaxZoom);

    /// <summary>Degrau de zoom anterior a <paramref name="zoom"/>.</summary>
    public static double PreviousZoomStep(double zoom) => ZoomSteps.LastOrDefault(step => step < zoom - 0.001, MinZoom);
}
