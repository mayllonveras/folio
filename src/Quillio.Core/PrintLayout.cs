namespace Quillio.Core;

/// <summary>Quais páginas imprimir, como no diálogo de impressão do Windows.</summary>
public enum PrintScope
{
    All,
    CurrentPage,
    Range,
}

/// <summary>
/// Onde uma página do PDF fica no papel, nas unidades do papel (no WPF, 1/96 de polegada).
/// <see cref="Width"/> e <see cref="Height"/> são o retângulo ocupado no papel; com <see cref="Rotate"/>, a página foi
/// girada 90° para aproveitar o papel, então a largura da página corresponde a <see cref="Height"/>.
/// </summary>
public readonly record struct PrintPlacement(bool Rotate, double X, double Y, double Width, double Height);

/// <summary>
/// Cálculos da impressão que não dependem do WPF nem da impressora: quais páginas sair, como encaixar cada página na
/// área imprimível e com que resolução renderizá-la.
/// </summary>
public static class PrintLayout
{
    /// <summary>Resolução usada quando a impressora não informa a dela.</summary>
    public const double DefaultDpi = 300;

    /// <summary>
    /// Teto de resolução. Acima disso o arquivo enviado à impressora cresce muito sem diferença visível numa página
    /// renderizada como imagem; o <see cref="PdfRenderer"/> ainda limita cada página a <see cref="PdfRenderer.MaxPixels"/>.
    /// </summary>
    public const double MaxDpi = 600;

    /// <summary>
    /// Índices (a partir de zero) das páginas a imprimir. <paramref name="fromPage"/> e <paramref name="toPage"/> são
    /// números de página como o usuário digita (a partir de 1) e só valem para <see cref="PrintScope.Range"/>; um
    /// intervalo invertido é aceito e um intervalo além do documento é cortado.
    /// </summary>
    public static IReadOnlyList<int> Pages(PrintScope scope, int pageCount, int currentPageIndex, int fromPage = 1, int toPage = int.MaxValue)
    {
        if (pageCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(pageCount), pageCount, "O documento não tem páginas.");

        switch (scope)
        {
            case PrintScope.CurrentPage:
                return new[] { Math.Clamp(currentPageIndex, 0, pageCount - 1) };

            case PrintScope.Range:
                var first = Math.Min(fromPage, toPage);
                var last = Math.Max(fromPage, toPage);
                first = Math.Max(first, 1);
                last = Math.Min(last, pageCount);
                if (first > last)
                    throw new ArgumentOutOfRangeException(
                        nameof(fromPage), $"O intervalo {fromPage}–{toPage} não tem páginas deste documento (1 a {pageCount}).");
                return Enumerable.Range(first - 1, last - first + 1).ToArray();

            default:
                return Enumerable.Range(0, pageCount).ToArray();
        }
    }

    /// <summary>
    /// Encaixa a página na área imprimível, como o "ajustar à página" do Preview: gira 90° quando a orientação da página
    /// é diferente da do papel, reduz ou amplia mantendo a proporção e centraliza.
    /// </summary>
    public static PrintPlacement Fit(PdfPageSize page, double areaX, double areaY, double areaWidth, double areaHeight)
    {
        if (!(page.Width > 0) || !(page.Height > 0))
            throw new ArgumentOutOfRangeException(nameof(page), page, "A página precisa ter largura e altura positivas.");
        if (!(areaWidth > 0) || !(areaHeight > 0))
            throw new ArgumentOutOfRangeException(nameof(areaWidth), "A área imprimível precisa ter largura e altura positivas.");

        var pageLandscape = page.Width > page.Height;
        var areaLandscape = areaWidth > areaHeight;
        var rotate = pageLandscape != areaLandscape && page.Width != page.Height && areaWidth != areaHeight;

        // Tamanho da página já na orientação em que vai para o papel.
        var (w, h) = rotate ? (page.Height, page.Width) : (page.Width, page.Height);
        var scale = Math.Min(areaWidth / w, areaHeight / h);
        var width = w * scale;
        var height = h * scale;
        return new PrintPlacement(
            rotate, areaX + (areaWidth - width) / 2, areaY + (areaHeight - height) / 2, width, height);
    }

    /// <summary>
    /// Pixels por ponto do PDF para renderizar a página no tamanho que ela ocupa no papel, na resolução da impressora.
    /// <paramref name="unitsPerInch"/> é a unidade de <paramref name="placement"/> (96 no WPF).
    /// </summary>
    public static double RenderScale(PdfPageSize page, PrintPlacement placement, double dpi, double unitsPerInch = 96)
    {
        if (!(dpi > 0) || double.IsInfinity(dpi)) dpi = DefaultDpi;
        dpi = Math.Min(dpi, MaxDpi);

        var widthOnPaper = placement.Rotate ? placement.Height : placement.Width;
        return widthOnPaper / unitsPerInch * dpi / page.Width;
    }
}
