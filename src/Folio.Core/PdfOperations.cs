using System.Runtime.InteropServices;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Folio.Core;

/// <summary>
/// Operações de página sobre PDFs. Todos os índices de página são baseados em zero.
/// As sobrecargas de arquivo leem o conteúdo inteiro para a memória antes de gravar,
/// então <c>inputPath</c> e <c>outputPath</c> podem ser o mesmo arquivo.
/// </summary>
public static class PdfOperations
{
    /// <summary>Devolve os bytes de uma cópia do PDF sem as páginas indicadas.</summary>
    public static byte[] RemovePages(ReadOnlyMemory<byte> pdfBytes, IEnumerable<int> pageIndexes)
    {
        ArgumentNullException.ThrowIfNull(pageIndexes);

        var indexes = pageIndexes.Distinct().OrderByDescending(i => i).ToList();
        if (indexes.Count == 0)
            throw new ArgumentException("Informe ao menos uma página para remover.", nameof(pageIndexes));

        using var document = Open(pdfBytes, PdfDocumentOpenMode.Modify);
        foreach (var index in indexes)
            ValidatePageIndex(document, index, nameof(pageIndexes));

        if (indexes.Count >= document.PageCount)
            throw new InvalidOperationException("Não é possível remover todas as páginas de um PDF.");

        foreach (var index in indexes)
            document.Pages.RemoveAt(index);

        return SaveToBytes(document);
    }

    /// <summary>Grava em <paramref name="outputPath"/> uma cópia sem as páginas indicadas.</summary>
    public static void RemovePages(string inputPath, string outputPath, IEnumerable<int> pageIndexes)
        => File.WriteAllBytes(outputPath, RemovePages(File.ReadAllBytes(inputPath), pageIndexes));

    /// <summary>
    /// Devolve os bytes do PDF com uma página em branco inserida na posição
    /// <paramref name="atIndex"/> (0 a número de páginas).
    /// A página nova tem o tamanho da página vizinha, como no Preview do macOS.
    /// </summary>
    public static byte[] InsertBlankPage(ReadOnlyMemory<byte> pdfBytes, int atIndex)
    {
        using var document = Open(pdfBytes, PdfDocumentOpenMode.Modify);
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
        return SaveToBytes(document);
    }

    /// <summary>
    /// Insere uma página em branco na posição <paramref name="atIndex"/> (0 a número de páginas).
    /// A página nova tem o tamanho da página vizinha, como no Preview do macOS.
    /// </summary>
    public static void InsertBlankPage(string inputPath, string outputPath, int atIndex)
        => File.WriteAllBytes(outputPath, InsertBlankPage(File.ReadAllBytes(inputPath), atIndex));

    /// <summary>
    /// Copia páginas de <paramref name="sourceBytes"/> para dentro de <paramref name="targetBytes"/>,
    /// a partir da posição <paramref name="atIndex"/>, e devolve os bytes resultantes.
    /// </summary>
    public static byte[] InsertPagesFrom(
        ReadOnlyMemory<byte> targetBytes,
        ReadOnlyMemory<byte> sourceBytes,
        IEnumerable<int> sourcePageIndexes,
        int atIndex)
    {
        ArgumentNullException.ThrowIfNull(sourcePageIndexes);

        var sourceIndexes = sourcePageIndexes.ToList();
        if (sourceIndexes.Count == 0)
            throw new ArgumentException("Informe ao menos uma página de origem.", nameof(sourcePageIndexes));

        using var source = Open(sourceBytes, PdfDocumentOpenMode.Import);
        foreach (var index in sourceIndexes)
            ValidatePageIndex(source, index, nameof(sourcePageIndexes));

        using var target = Open(targetBytes, PdfDocumentOpenMode.Modify);
        ValidateInsertIndex(target, atIndex);

        try
        {
            var position = atIndex;
            foreach (var index in sourceIndexes)
                target.InsertPage(position++, source.Pages[index]);
        }
        catch (Exception ex) when (IsPdfSharpFailure(ex))
        {
            throw Wrap(ex);
        }

        return SaveToBytes(target);
    }

    /// <summary>
    /// Copia páginas de <paramref name="sourcePath"/> para dentro de <paramref name="targetPath"/>,
    /// a partir da posição <paramref name="atIndex"/>, e grava o resultado em <paramref name="outputPath"/>.
    /// </summary>
    public static void InsertPagesFrom(
        string targetPath, string sourcePath, IEnumerable<int> sourcePageIndexes, int atIndex, string outputPath)
        => File.WriteAllBytes(
            outputPath,
            InsertPagesFrom(File.ReadAllBytes(targetPath), File.ReadAllBytes(sourcePath), sourcePageIndexes, atIndex));

    /// <summary>Número de páginas do PDF em memória.</summary>
    public static int GetPageCount(ReadOnlyMemory<byte> pdfBytes)
    {
        using var document = Open(pdfBytes, PdfDocumentOpenMode.Import);
        return document.PageCount;
    }

    /// <summary>Número de páginas do PDF.</summary>
    public static int GetPageCount(string path)
        => GetPageCount(File.ReadAllBytes(path));

    internal static PdfDocument Open(ReadOnlyMemory<byte> bytes, PdfDocumentOpenMode mode)
    {
        if (bytes.IsEmpty)
            throw new PdfOpenException(PdfOpenFailure.InvalidFormat, "O arquivo está vazio.");

        MemoryStream stream = MemoryMarshal.TryGetArray(bytes, out var segment) && segment.Array is not null
            ? new MemoryStream(segment.Array, segment.Offset, segment.Count, writable: false)
            : new MemoryStream(bytes.ToArray(), writable: false);

        try
        {
            return PdfReader.Open(stream, mode);
        }
        catch (Exception ex) when (IsPdfSharpFailure(ex))
        {
            throw Wrap(ex);
        }
    }

    internal static byte[] SaveToBytes(PdfDocument document)
    {
        try
        {
            using var buffer = new MemoryStream();
            document.Save(buffer, closeStream: false);
            return buffer.ToArray();
        }
        catch (Exception ex) when (IsPdfSharpFailure(ex))
        {
            throw Wrap(ex);
        }
    }

    /// <summary>
    /// Falhas do PDFsharp ao ler, copiar páginas ou gravar um PDF que ele não consegue processar (em testes com
    /// PDFs reais apareceram <see cref="NotImplementedException"/> e erros de leitura de conteúdo). Nossas próprias
    /// validações lançam <see cref="ArgumentException"/> e <see cref="InvalidOperationException"/> antes de chegar aqui.
    /// </summary>
    internal static bool IsPdfSharpFailure(Exception ex)
        => ex is not (OutOfMemoryException or OperationCanceledException or PdfOpenException or PdfEditException);

    internal static PdfEditException Wrap(Exception ex)
        => new("Não foi possível editar este PDF: ele usa um recurso que o Folio ainda não consegue processar. " +
               "O arquivo aberto não foi alterado.", ex);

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
