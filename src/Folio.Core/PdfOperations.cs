using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Folio.Core;

/// <summary>
/// Operações de página sobre PDFs. Todos os índices de página são baseados em zero.
/// Os métodos leem o arquivo inteiro para a memória antes de gravar, então
/// <c>inputPath</c> e <c>outputPath</c> podem ser o mesmo arquivo.
/// </summary>
public static class PdfOperations
{
    /// <summary>Grava em <paramref name="outputPath"/> uma cópia sem as páginas indicadas.</summary>
    public static void RemovePages(string inputPath, string outputPath, IEnumerable<int> pageIndexes)
    {
        var indexes = pageIndexes.Distinct().OrderByDescending(i => i).ToList();

        using var document = Open(inputPath, PdfDocumentOpenMode.Modify);
        foreach (var index in indexes)
            ValidatePageIndex(document, index, nameof(pageIndexes));

        if (indexes.Count >= document.PageCount)
            throw new InvalidOperationException("Não é possível remover todas as páginas de um PDF.");

        foreach (var index in indexes)
            document.Pages.RemoveAt(index);

        Save(document, outputPath);
    }

    /// <summary>
    /// Insere uma página em branco na posição <paramref name="atIndex"/> (0 a número de páginas).
    /// A página nova tem o tamanho da página vizinha, como no Preview do macOS.
    /// </summary>
    public static void InsertBlankPage(string inputPath, string outputPath, int atIndex)
    {
        using var document = Open(inputPath, PdfDocumentOpenMode.Modify);
        ValidateInsertIndex(document, atIndex);

        var blank = new PdfPage();
        if (document.PageCount > 0)
        {
            var neighbor = document.Pages[Math.Min(Math.Max(atIndex - 1, 0), document.PageCount - 1)];
            blank.Width = neighbor.Width;
            blank.Height = neighbor.Height;
            blank.Orientation = neighbor.Orientation;
        }

        document.Pages.Insert(atIndex, blank);
        Save(document, outputPath);
    }

    /// <summary>
    /// Copia páginas de <paramref name="sourcePath"/> para dentro de <paramref name="targetPath"/>,
    /// a partir da posição <paramref name="atIndex"/>, e grava o resultado em <paramref name="outputPath"/>.
    /// </summary>
    public static void InsertPagesFrom(
        string targetPath, string sourcePath, IEnumerable<int> sourcePageIndexes, int atIndex, string outputPath)
    {
        var sourceIndexes = sourcePageIndexes.ToList();
        if (sourceIndexes.Count == 0)
            throw new ArgumentException("Informe ao menos uma página de origem.", nameof(sourcePageIndexes));

        using var source = Open(sourcePath, PdfDocumentOpenMode.Import);
        foreach (var index in sourceIndexes)
            ValidatePageIndex(source, index, nameof(sourcePageIndexes));

        using var target = Open(targetPath, PdfDocumentOpenMode.Modify);
        ValidateInsertIndex(target, atIndex);

        var position = atIndex;
        foreach (var index in sourceIndexes)
            target.InsertPage(position++, source.Pages[index]);

        Save(target, outputPath);
    }

    /// <summary>Número de páginas do PDF.</summary>
    public static int GetPageCount(string path)
    {
        using var document = Open(path, PdfDocumentOpenMode.Import);
        return document.PageCount;
    }

    private static PdfDocument Open(string path, PdfDocumentOpenMode mode)
    {
        var bytes = File.ReadAllBytes(path);
        return PdfReader.Open(new MemoryStream(bytes), mode);
    }

    private static void Save(PdfDocument document, string outputPath)
    {
        using var buffer = new MemoryStream();
        document.Save(buffer, closeStream: false);
        File.WriteAllBytes(outputPath, buffer.ToArray());
    }

    private static void ValidatePageIndex(PdfDocument document, int index, string paramName)
    {
        if (index < 0 || index >= document.PageCount)
            throw new ArgumentOutOfRangeException(
                paramName, index, $"Página fora do intervalo (0 a {document.PageCount - 1}).");
    }

    private static void ValidateInsertIndex(PdfDocument document, int atIndex)
    {
        if (atIndex < 0 || atIndex > document.PageCount)
            throw new ArgumentOutOfRangeException(
                nameof(atIndex), atIndex, $"Posição fora do intervalo (0 a {document.PageCount}).");
    }
}
