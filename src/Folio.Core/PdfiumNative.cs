using System.Runtime.InteropServices;

namespace Folio.Core;

/// <summary>
/// Chamadas diretas à API C do PDFium (pdfium.dll, distribuída pelo pacote Docnet.Core).
/// Usamos só o necessário para abrir um documento e renderizar páginas. Evitamos de propósito o
/// leitor de alto nível do Docnet: ele cria um "ambiente de formulários" do PDFium que derrubava o
/// processo com AccessViolationException ao ser fechado. O Folio não usa formulários.
///
/// Todas as chamadas devem ser feitas na thread do <see cref="PdfiumThread"/>.
/// </summary>
internal static class PdfiumNative
{
    private const string Library = "pdfium";

    /// <summary>Anota anotações (comentários, destaques) na renderização.</summary>
    public const int RenderAnnotations = 0x01;

    /// <summary>Suavização de texto otimizada para telas LCD.</summary>
    public const int RenderLcdText = 0x02;

    private static bool _initialized;

    /// <summary>Inicializa a biblioteca uma única vez. Chamar de dentro de <see cref="PdfiumThread"/>.</summary>
    public static void EnsureInitialized()
    {
        if (_initialized) return;
        FPDF_InitLibrary();
        _initialized = true;
    }

    [DllImport(Library)] private static extern void FPDF_InitLibrary();

    /// <summary>Último erro: 1 desconhecido, 2 arquivo, 3 formato, 4 senha, 5 segurança, 6 página.</summary>
    [DllImport(Library)] public static extern uint FPDF_GetLastError();

    /// <summary>Carrega um documento de um buffer que precisa continuar válido e fixo até FPDF_CloseDocument.</summary>
    [DllImport(Library, CharSet = CharSet.Ansi)]
    public static extern IntPtr FPDF_LoadMemDocument(IntPtr data, int size, string? password);

    [DllImport(Library)] public static extern void FPDF_CloseDocument(IntPtr document);
    [DllImport(Library)] public static extern int FPDF_GetPageCount(IntPtr document);

    /// <summary>Tamanho da página em pontos, já considerando a rotação. Devolve 0 em caso de falha.</summary>
    [DllImport(Library)]
    public static extern int FPDF_GetPageSizeByIndex(IntPtr document, int pageIndex, out double width, out double height);

    [DllImport(Library)] public static extern IntPtr FPDF_LoadPage(IntPtr document, int pageIndex);
    [DllImport(Library)] public static extern void FPDF_ClosePage(IntPtr page);

    /// <summary>Cria um bitmap BGRx (alpha = 0) ou BGRA (alpha != 0) de 32 bits por pixel.</summary>
    [DllImport(Library)] public static extern IntPtr FPDFBitmap_Create(int width, int height, int alpha);

    [DllImport(Library)]
    public static extern void FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);

    [DllImport(Library)] public static extern IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);
    [DllImport(Library)] public static extern int FPDFBitmap_GetStride(IntPtr bitmap);
    [DllImport(Library)] public static extern void FPDFBitmap_Destroy(IntPtr bitmap);

    [DllImport(Library)]
    public static extern void FPDF_RenderPageBitmap(
        IntPtr bitmap, IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);
}
