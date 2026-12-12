using System.Runtime.InteropServices;

namespace Quillio.Core;

/// <summary>
/// Chamadas diretas à API C do PDFium (pdfium.dll, distribuída pelo pacote Docnet.Core).
/// Usamos só o necessário para abrir um documento e renderizar páginas. Evitamos de propósito o
/// leitor de alto nível do Docnet: ele cria um "ambiente de formulários" do PDFium que derrubava o
/// processo com AccessViolationException ao ser fechado. O Quillio não usa formulários.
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

    /// <summary>
    /// Renderiza para impressão (FPDF_PRINTING): respeita os sinalizadores de impressão das anotações (/F) e desliga
    /// otimizações de tela.
    /// </summary>
    public const int RenderPrinting = 0x800;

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

    // ---- Edição de páginas (usada pelo PdfiumEditor) ----

    /// <summary>Remove a página do documento. O documento precisa ter sido carregado com FPDF_LoadMemDocument.</summary>
    [DllImport(Library)] public static extern void FPDFPage_Delete(IntPtr document, int pageIndex);

    /// <summary>Cria uma página vazia, em branco, na posição indicada. O chamador deve fechá-la com FPDF_ClosePage.</summary>
    [DllImport(Library)] public static extern IntPtr FPDFPage_New(IntPtr document, int pageIndex, double width, double height);

    /// <summary>
    /// Copia páginas de <paramref name="source"/> para <paramref name="destination"/> a partir de <paramref name="index"/>.
    /// Devolve zero em caso de falha. <paramref name="length"/> é um "unsigned long" (32 bits no Windows).
    /// </summary>
    [DllImport(Library)]
    public static extern unsafe int FPDF_ImportPagesByIndex(
        IntPtr destination, IntPtr source, int* pageIndices, uint length, int index);

    /// <summary>Grava o documento inteiro chamando <see cref="FileWrite.WriteBlock"/> com cada bloco de bytes.</summary>
    [DllImport(Library)]
    public static extern unsafe int FPDF_SaveAsCopy(IntPtr document, FileWrite* fileWrite, uint flags);

    /// <summary>Grava o arquivo inteiro de novo, sem acrescentar uma atualização incremental no fim.</summary>
    public const uint SaveNoIncremental = 2;

    /// <summary>
    /// Estrutura FPDF_FILEWRITE do PDFium: as duas primeiras partes são o contrato nativo; <see cref="Context"/>
    /// vem depois e é nosso (o PDFium devolve o ponteiro da estrutura inteira ao callback).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct FileWrite
    {
        public int Version;
        public delegate* unmanaged[Cdecl]<FileWrite*, void*, uint, int> WriteBlock;
        public IntPtr Context;
    }

    // ---- Texto e conversão de coordenadas ----

    [DllImport(Library)]
    public static extern int FPDF_DeviceToPage(
        IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate,
        int deviceX, int deviceY, out double pageX, out double pageY);

    [DllImport(Library)]
    public static extern int FPDF_PageToDevice(
        IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate,
        double pageX, double pageY, out int deviceX, out int deviceY);

    [DllImport(Library)] public static extern IntPtr FPDFText_LoadPage(IntPtr page);
    [DllImport(Library)] public static extern void FPDFText_ClosePage(IntPtr textPage);
    [DllImport(Library)] public static extern int FPDFText_CountChars(IntPtr textPage);

    [DllImport(Library)]
    public static extern int FPDFText_GetCharIndexAtPos(
        IntPtr textPage, double x, double y, double xTolerance, double yTolerance);

    [DllImport(Library)]
    public static extern int FPDFText_CountRects(IntPtr textPage, int startIndex, int count);

    [DllImport(Library)]
    public static extern int FPDFText_GetRect(
        IntPtr textPage, int rectIndex, out double left, out double top, out double right, out double bottom);

    [DllImport(Library)]
    public static extern unsafe int FPDFText_GetText(
        IntPtr textPage, int startIndex, int count, ushort* result);

    [DllImport(Library)]
    public static extern uint FPDFText_GetUnicode(IntPtr textPage, int index);

    [DllImport(Library)]
    public static extern int FPDFText_GetCharBox(
        IntPtr textPage, int index, out double left, out double right, out double bottom, out double top);
}
