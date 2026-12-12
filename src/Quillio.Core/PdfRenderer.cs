using System.Runtime.InteropServices;

namespace Quillio.Core;

/// <summary>Tamanho de uma página em pontos (1 ponto = 1/72 de polegada), já considerando a rotação.</summary>
public readonly record struct PdfPageSize(double Width, double Height);

/// <summary>Retângulo em coordenadas visuais da página (pontos com origem no canto superior esquerdo, y cresce para baixo).</summary>
public readonly record struct VisualRect(double Left, double Top, double Right, double Bottom)
{
    public double Width => Right - Left;
    public double Height => Bottom - Top;
}

/// <summary>Resultado da seleção de texto entre dois pontos visuais da página.</summary>
public sealed record PageTextSelection(bool HasTextLayer, IReadOnlyList<VisualRect> Rects, string Text);

/// <summary>Página renderizada: pixels BGRA (4 bytes por pixel, linhas sem preenchimento extra).</summary>
public sealed record RenderedPage(int PixelWidth, int PixelHeight, byte[] Bgra)
{
    public int Stride => PixelWidth * 4;

    /// <summary>Recorta uma sub-região retangular em pixels a partir desta página renderizada.</summary>
    public RenderedPage Crop(int x, int y, int width, int height)
    {
        if (x < 0 || x >= PixelWidth)
            throw new ArgumentOutOfRangeException(nameof(x), x, "Coordenada X fora dos limites da imagem.");
        if (y < 0 || y >= PixelHeight)
            throw new ArgumentOutOfRangeException(nameof(y), y, "Coordenada Y fora dos limites da imagem.");
        if (width <= 0 || x + width > PixelWidth)
            throw new ArgumentOutOfRangeException(nameof(width), width, "Largura do recorte fora dos limites da imagem.");
        if (height <= 0 || y + height > PixelHeight)
            throw new ArgumentOutOfRangeException(nameof(height), height, "Altura do recorte fora dos limites da imagem.");

        if (x == 0 && y == 0 && width == PixelWidth && height == PixelHeight)
            return new RenderedPage(width, height, (byte[])Bgra.Clone());

        var rowBytes = width * 4;
        var cropped = new byte[rowBytes * height];
        var sourceStride = Stride;
        for (var row = 0; row < height; row++)
        {
            var sourceOffset = (y + row) * sourceStride + x * 4;
            Buffer.BlockCopy(Bgra, sourceOffset, cropped, row * rowBytes, rowBytes);
        }

        return new RenderedPage(width, height, cropped);
    }
}

/// <summary>
/// Renderiza páginas de um PDF com o PDFium. Não depende de WPF.
/// Todas as chamadas nativas, de qualquer instância, rodam numa única thread dedicada
/// (<see cref="PdfiumThread"/>); os métodos podem ser chamados de qualquer thread e bloqueiam até terminar.
/// O conteúdo do arquivo é lido para a memória ao abrir, então o arquivo não fica bloqueado.
/// </summary>
public sealed class PdfRenderer : IDisposable
{
    /// <summary>Limite de pixels por página renderizada; acima disso a escala é reduzida.</summary>
    public const long MaxPixels = 36_000_000;

    // O PDFium lê direto deste buffer durante toda a vida do documento, então ele não pode mudar de endereço:
    // é alocado no heap de objetos fixados (ver Open).
    private readonly byte[] _bytes;

    // Só acessados na thread do PDFium.
    private IntPtr _document;
    private bool _disposed;

    private PdfRenderer(byte[] bytes, IntPtr document, IReadOnlyList<PdfPageSize> pageSizes)
    {
        _bytes = bytes;
        _document = document;
        PageSizes = pageSizes;
    }

    /// <summary>Número de páginas.</summary>
    public int PageCount => PageSizes.Count;

    /// <summary>Tamanho de cada página em pontos.</summary>
    public IReadOnlyList<PdfPageSize> PageSizes { get; }

    /// <summary>Abre o PDF a partir de um arquivo. Lança <see cref="PdfOpenException"/>, com mensagem em português, se não for possível.</summary>
    public static PdfRenderer Open(string path)
        => OpenPinned(ReadPinnedFile(path));

    /// <summary>
    /// Abre o PDF a partir dos bytes em memória. Os dados são copiados para um buffer fixo
    /// gerenciado por esta instância. Lança <see cref="PdfOpenException"/> se não for possível abrir.
    /// </summary>
    public static PdfRenderer Open(ReadOnlySpan<byte> pdfBytes)
    {
        if (pdfBytes.IsEmpty)
            throw new PdfOpenException(PdfOpenFailure.InvalidFormat, "O arquivo está vazio.");

        return OpenPinned(PinCopy(pdfBytes));
    }

    /// <summary>Lê o arquivo inteiro diretamente num array do heap de objetos fixados.</summary>
    internal static byte[] ReadPinnedFile(string path)
    {
        byte[] bytes;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

            // Heap de objetos fixados: o array nunca muda de endereço enquanto o PDFium o usa.
            bytes = GC.AllocateUninitializedArray<byte>(checked((int)stream.Length), pinned: true);
            stream.ReadExactly(bytes);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new PdfOpenException(PdfOpenFailure.Unreadable, "O arquivo não foi encontrado.", ex);
        }
        catch (OverflowException ex)
        {
            throw new PdfOpenException(PdfOpenFailure.Unreadable, "O arquivo é grande demais para ser aberto.", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PdfOpenException(PdfOpenFailure.Unreadable, $"Não foi possível ler o arquivo: {ex.Message}", ex);
        }

        if (bytes.Length == 0)
            throw new PdfOpenException(PdfOpenFailure.InvalidFormat, "O arquivo está vazio.");

        return bytes;
    }

    /// <summary>Copia os bytes para um novo array no heap de objetos fixados.</summary>
    internal static byte[] PinCopy(ReadOnlySpan<byte> data)
    {
        var pinned = GC.AllocateUninitializedArray<byte>(data.Length, pinned: true);
        data.CopyTo(pinned);
        return pinned;
    }

    /// <summary>
    /// Abre o PDF usando um array já alocado com <c>pinned: true</c> que não será mais modificado.
    /// </summary>
    internal static PdfRenderer OpenPinned(byte[] pinnedBytes)
    {
        if (pinnedBytes.Length == 0)
            throw new PdfOpenException(PdfOpenFailure.InvalidFormat, "O arquivo está vazio.");

        var (document, sizes) = PdfiumThread.Run(() => LoadDocument(pinnedBytes));
        return new PdfRenderer(pinnedBytes, document, sizes);
    }

    /// <summary>
    /// Renderiza a página <paramref name="pageIndex"/> (a partir de zero) com
    /// <paramref name="scale"/> pixels por ponto (1.0 = 72 dpi). O fundo sai branco e opaco.
    /// Com <paramref name="forPrinting"/>, o PDFium usa o modo de impressão: só as anotações marcadas para imprimir
    /// aparecem, e o texto sai sem a suavização própria para telas LCD.
    /// </summary>
    public RenderedPage Render(int pageIndex, double scale, bool forPrinting = false)
    {
        if (pageIndex < 0 || pageIndex >= PageCount)
            throw new ArgumentOutOfRangeException(nameof(pageIndex), pageIndex, $"Página fora do intervalo (0 a {PageCount - 1}).");
        if (!(scale > 0) || double.IsInfinity(scale))
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "A escala deve ser positiva.");

        scale = ClampScale(pageIndex, scale);
        var size = PageSizes[pageIndex];
        var width = Math.Max(1, (int)Math.Round(size.Width * scale));
        var height = Math.Max(1, (int)Math.Round(size.Height * scale));

        return PdfiumThread.Run(() =>
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var page = PdfiumNative.FPDF_LoadPage(_document, pageIndex);
            if (page == IntPtr.Zero)
                throw new InvalidOperationException($"Não foi possível carregar a página {pageIndex + 1}.");

            try
            {
                var bitmap = PdfiumNative.FPDFBitmap_Create(width, height, alpha: 0);
                if (bitmap == IntPtr.Zero)
                    throw new OutOfMemoryException($"Sem memória para renderizar a página {pageIndex + 1}.");

                try
                {
                    PdfiumNative.FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF); // fundo branco opaco
                    PdfiumNative.FPDF_RenderPageBitmap(
                        bitmap, page, 0, 0, width, height, rotate: 0,
                        flags: PdfiumNative.RenderAnnotations |
                               (forPrinting ? PdfiumNative.RenderPrinting : PdfiumNative.RenderLcdText));

                    return new RenderedPage(width, height, CopyPixels(bitmap, width, height));
                }
                finally
                {
                    PdfiumNative.FPDFBitmap_Destroy(bitmap);
                }
            }
            finally
            {
                PdfiumNative.FPDF_ClosePage(page);
            }
        });
    }

    /// <summary>
    /// Renderiza apenas uma área retangular da página <paramref name="pageIndex"/> (coordenadas em pontos do PDF,
    /// com origem no canto superior esquerdo) na escala informada.
    /// </summary>
    public RenderedPage RenderArea(
        int pageIndex,
        double leftPoints,
        double topPoints,
        double widthPoints,
        double heightPoints,
        double scale,
        bool forPrinting = false)
    {
        if (pageIndex < 0 || pageIndex >= PageCount)
            throw new ArgumentOutOfRangeException(nameof(pageIndex), pageIndex, $"Página fora do intervalo (0 a {PageCount - 1}).");
        if (!(widthPoints > 0) || double.IsNaN(widthPoints) || double.IsInfinity(widthPoints))
            throw new ArgumentOutOfRangeException(nameof(widthPoints), widthPoints, "A largura da área deve ser positiva.");
        if (!(heightPoints > 0) || double.IsNaN(heightPoints) || double.IsInfinity(heightPoints))
            throw new ArgumentOutOfRangeException(nameof(heightPoints), heightPoints, "A altura da área deve ser positiva.");

        var size = PageSizes[pageIndex];
        var clampedLeft = Math.Clamp(leftPoints, 0, size.Width);
        var clampedTop = Math.Clamp(topPoints, 0, size.Height);
        var clampedRight = Math.Clamp(leftPoints + widthPoints, clampedLeft, size.Width);
        var clampedBottom = Math.Clamp(topPoints + heightPoints, clampedTop, size.Height);

        var full = Render(pageIndex, scale, forPrinting);
        var scaleX = full.PixelWidth / size.Width;
        var scaleY = full.PixelHeight / size.Height;

        var x = Math.Clamp((int)Math.Floor(clampedLeft * scaleX), 0, full.PixelWidth - 1);
        var y = Math.Clamp((int)Math.Floor(clampedTop * scaleY), 0, full.PixelHeight - 1);
        var right = Math.Clamp((int)Math.Ceiling(clampedRight * scaleX), x + 1, full.PixelWidth);
        var bottom = Math.Clamp((int)Math.Ceiling(clampedBottom * scaleY), y + 1, full.PixelHeight);

        return full.Crop(x, y, right - x, bottom - y);
    }

    /// <summary>
    /// Seleciona o texto entre dois pontos em coordenadas visuais da página (pontos a partir do canto superior esquerdo)
    /// e devolve os retângulos por linha e o texto extraído.
    /// </summary>
    public PageTextSelection SelectText(
        int pageIndex, double startX, double startY, double endX, double endY)
    {
        if (pageIndex < 0 || pageIndex >= PageCount)
            throw new ArgumentOutOfRangeException(nameof(pageIndex), pageIndex, $"Página fora do intervalo (0 a {PageCount - 1}).");

        const double CoordScale = 100.0;
        var size = PageSizes[pageIndex];
        var scaledW = Math.Max(1, (int)Math.Round(size.Width * CoordScale));
        var scaledH = Math.Max(1, (int)Math.Round(size.Height * CoordScale));

        return PdfiumThread.Run(() =>
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var page = PdfiumNative.FPDF_LoadPage(_document, pageIndex);
            if (page == IntPtr.Zero)
                return new PageTextSelection(false, Array.Empty<VisualRect>(), string.Empty);

            try
            {
                var textPage = PdfiumNative.FPDFText_LoadPage(page);
                if (textPage == IntPtr.Zero)
                    return new PageTextSelection(false, Array.Empty<VisualRect>(), string.Empty);

                try
                {
                    if (PdfiumNative.FPDFText_CountChars(textPage) <= 0)
                        return new PageTextSelection(false, Array.Empty<VisualRect>(), string.Empty);

                    PdfiumNative.FPDF_DeviceToPage(
                        page, 0, 0, scaledW, scaledH, 0,
                        (int)Math.Round(startX * CoordScale), (int)Math.Round(startY * CoordScale),
                        out var pStartX, out var pStartY);
                    PdfiumNative.FPDF_DeviceToPage(
                        page, 0, 0, scaledW, scaledH, 0,
                        (int)Math.Round(endX * CoordScale), (int)Math.Round(endY * CoordScale),
                        out var pEndX, out var pEndY);

                    var startIdx = FindCharIndex(textPage, pStartX, pStartY);
                    var endIdx = FindCharIndex(textPage, pEndX, pEndY);
                    if (startIdx < 0 || endIdx < 0)
                        return new PageTextSelection(true, Array.Empty<VisualRect>(), string.Empty);

                    var first = Math.Min(startIdx, endIdx);
                    var count = Math.Abs(endIdx - startIdx) + 1;
                    return BuildSelectionForRange(page, textPage, scaledW, scaledH, first, count);
                }
                finally
                {
                    PdfiumNative.FPDFText_ClosePage(textPage);
                }
            }
            finally
            {
                PdfiumNative.FPDF_ClosePage(page);
            }
        });
    }

    /// <summary>
    /// Verifica se há texto exatamente sob o ponto visual <paramref name="visualX"/>, <paramref name="visualY"/> e,
    /// caso haja, devolve os retângulos e o texto da linha correspondente.
    /// </summary>
    public PageTextSelection HitTestTextAt(int pageIndex, double visualX, double visualY)
    {
        if (pageIndex < 0 || pageIndex >= PageCount)
            throw new ArgumentOutOfRangeException(nameof(pageIndex), pageIndex, $"Página fora do intervalo (0 a {PageCount - 1}).");

        const double CoordScale = 100.0;
        var size = PageSizes[pageIndex];
        var scaledW = Math.Max(1, (int)Math.Round(size.Width * CoordScale));
        var scaledH = Math.Max(1, (int)Math.Round(size.Height * CoordScale));

        return PdfiumThread.Run(() =>
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var page = PdfiumNative.FPDF_LoadPage(_document, pageIndex);
            if (page == IntPtr.Zero)
                return new PageTextSelection(false, Array.Empty<VisualRect>(), string.Empty);

            try
            {
                var textPage = PdfiumNative.FPDFText_LoadPage(page);
                if (textPage == IntPtr.Zero)
                    return new PageTextSelection(false, Array.Empty<VisualRect>(), string.Empty);

                try
                {
                    var totalChars = PdfiumNative.FPDFText_CountChars(textPage);
                    if (totalChars <= 0)
                        return new PageTextSelection(false, Array.Empty<VisualRect>(), string.Empty);

                    PdfiumNative.FPDF_DeviceToPage(
                        page, 0, 0, scaledW, scaledH, 0,
                        (int)Math.Round(visualX * CoordScale), (int)Math.Round(visualY * CoordScale),
                        out var pageX, out var pageY);

                    var idx = PdfiumNative.FPDFText_GetCharIndexAtPos(textPage, pageX, pageY, 4, 4);
                    if (idx < 0)
                        return new PageTextSelection(true, Array.Empty<VisualRect>(), string.Empty);

                    if (PdfiumNative.FPDFText_GetCharBox(textPage, idx, out _, out _, out var baseBottom, out var baseTop) == 0)
                        return new PageTextSelection(true, Array.Empty<VisualRect>(), string.Empty);

                    var baseCenterY = (baseBottom + baseTop) * 0.5;
                    var toleranceY = Math.Max(4.0, Math.Abs(baseTop - baseBottom) * 0.65);

                    var first = idx;
                    while (first > 0 && IsSameTextLine(textPage, first - 1, baseCenterY, toleranceY))
                        first--;

                    var last = idx;
                    while (last + 1 < totalChars && IsSameTextLine(textPage, last + 1, baseCenterY, toleranceY))
                        last++;

                    return BuildSelectionForRange(page, textPage, scaledW, scaledH, first, last - first + 1);
                }
                finally
                {
                    PdfiumNative.FPDFText_ClosePage(textPage);
                }
            }
            finally
            {
                PdfiumNative.FPDF_ClosePage(page);
            }
        });
    }

    private static bool IsSameTextLine(IntPtr textPage, int charIndex, double baseCenterY, double toleranceY)
    {
        var ch = PdfiumNative.FPDFText_GetUnicode(textPage, charIndex);
        if (ch is '\r' or '\n')
            return false;
        if (PdfiumNative.FPDFText_GetCharBox(textPage, charIndex, out _, out _, out var b, out var t) == 0)
            return false;

        var centerY = (b + t) * 0.5;
        return Math.Abs(centerY - baseCenterY) <= toleranceY;
    }

    private static PageTextSelection BuildSelectionForRange(
        IntPtr page, IntPtr textPage, int scaledW, int scaledH, int first, int count)
    {
        const double CoordScale = 100.0;
        var rectCount = PdfiumNative.FPDFText_CountRects(textPage, first, count);
        var rects = new List<VisualRect>(Math.Max(0, rectCount));
        for (var i = 0; i < rectCount; i++)
        {
            if (PdfiumNative.FPDFText_GetRect(textPage, i, out var l, out var t, out var r, out var b) == 0)
                continue;

            PdfiumNative.FPDF_PageToDevice(page, 0, 0, scaledW, scaledH, 0, l, t, out var dx1, out var dy1);
            PdfiumNative.FPDF_PageToDevice(page, 0, 0, scaledW, scaledH, 0, r, b, out var dx2, out var dy2);

            var vLeft = Math.Min(dx1, dx2) / CoordScale;
            var vRight = Math.Max(dx1, dx2) / CoordScale;
            var vTop = Math.Min(dy1, dy2) / CoordScale;
            var vBottom = Math.Max(dy1, dy2) / CoordScale;

            if (vRight > vLeft && vBottom > vTop)
                rects.Add(new VisualRect(vLeft, vTop, vRight, vBottom));
        }

        var mergedRects = PdfAnnotations.MergeLineRects(rects);
        var text = ExtractText(textPage, first, count);
        return new PageTextSelection(true, mergedRects, text);
    }

    private static int FindCharIndex(IntPtr textPage, double pageX, double pageY)
    {
        var idx = PdfiumNative.FPDFText_GetCharIndexAtPos(textPage, pageX, pageY, 6, 6);
        if (idx >= 0) return idx;
        return PdfiumNative.FPDFText_GetCharIndexAtPos(textPage, pageX, pageY, 18, 12);
    }

    private static unsafe string ExtractText(IntPtr textPage, int first, int count)
    {
        if (count <= 0) return string.Empty;
        var buffer = new ushort[count + 1];
        int written;
        fixed (ushort* ptr = buffer)
        {
            written = PdfiumNative.FPDFText_GetText(textPage, first, count, ptr);
        }

        if (written <= 1) return string.Empty;
        var chars = new char[written - 1];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = (char)buffer[i];

        return new string(chars)
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Trim();
    }

    public void Dispose()
    {
        PdfiumThread.Run(() =>
        {
            if (_disposed) return;
            _disposed = true;
            PdfiumNative.FPDF_CloseDocument(_document);
            _document = IntPtr.Zero;
        });

        GC.KeepAlive(_bytes); // o buffer só pode ser liberado depois de fechar o documento
    }

    // Roda na thread do PDFium.
    private static (IntPtr Document, List<PdfPageSize> Sizes) LoadDocument(byte[] bytes)
    {
        PdfiumNative.EnsureInitialized();

        var document = PdfiumNative.FPDF_LoadMemDocument(
            Marshal.UnsafeAddrOfPinnedArrayElement(bytes, 0), bytes.Length, password: null);
        if (document == IntPtr.Zero)
            throw Describe(PdfiumNative.FPDF_GetLastError());

        try
        {
            var count = PdfiumNative.FPDF_GetPageCount(document);
            if (count <= 0)
                throw new PdfOpenException(PdfOpenFailure.NoPages, "O PDF não tem páginas.");

            var sizes = new List<PdfPageSize>(count);
            for (var i = 0; i < count; i++)
            {
                if (PdfiumNative.FPDF_GetPageSizeByIndex(document, i, out var width, out var height) == 0
                    || !(width > 0) || !(height > 0))
                {
                    throw new PdfOpenException(
                        PdfOpenFailure.InvalidFormat, $"O PDF está corrompido: a página {i + 1} é inválida.");
                }

                sizes.Add(new PdfPageSize(width, height));
            }

            return (document, sizes);
        }
        catch
        {
            PdfiumNative.FPDF_CloseDocument(document);
            throw;
        }
    }

    /// <summary>Traduz o código de erro do PDFium (FPDF_ERR_*).</summary>
    internal static PdfOpenException Describe(uint errorCode) => errorCode switch
    {
        2 => new PdfOpenException(PdfOpenFailure.Unreadable, "O arquivo não pôde ser aberto."),
        3 => new PdfOpenException(PdfOpenFailure.InvalidFormat, "O arquivo não é um PDF válido ou está corrompido."),
        4 => new PdfOpenException(
            PdfOpenFailure.PasswordProtected, "O PDF é protegido por senha, o que o Quillio ainda não suporta."),
        5 => new PdfOpenException(PdfOpenFailure.Unknown, "O PDF usa um tipo de proteção que o Quillio não suporta."),
        _ => new PdfOpenException(PdfOpenFailure.Unknown, $"Não foi possível abrir o PDF (erro {errorCode} do PDFium)."),
    };

    private double ClampScale(int pageIndex, double scale)
    {
        var size = PageSizes[pageIndex];
        var pixels = size.Width * scale * (size.Height * scale);
        return pixels > MaxPixels ? scale * Math.Sqrt(MaxPixels / pixels) : scale;
    }

    /// <summary>Copia os pixels do bitmap nativo para um array gerenciado, sem preenchimento no fim das linhas.</summary>
    private static byte[] CopyPixels(IntPtr bitmap, int width, int height)
    {
        var source = PdfiumNative.FPDFBitmap_GetBuffer(bitmap);
        var stride = PdfiumNative.FPDFBitmap_GetStride(bitmap);
        var rowBytes = width * 4;
        var pixels = new byte[rowBytes * height];

        if (stride == rowBytes)
        {
            Marshal.Copy(source, pixels, 0, pixels.Length);
        }
        else
        {
            for (var y = 0; y < height; y++)
                Marshal.Copy(source + y * stride, pixels, y * rowBytes, rowBytes);
        }

        // Num bitmap BGRx o quarto byte não tem significado garantido: força opaco.
        for (var i = 3; i < pixels.Length; i += 4)
            pixels[i] = 255;

        return pixels;
    }
}
