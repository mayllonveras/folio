namespace Folio.Core;

/// <summary>
/// Motor que aplica edições de página sobre os bytes de um PDF e devolve os bytes do resultado.
/// O <see cref="EditableDocument"/> só conhece esta interface, então o motor pode ser trocado (ou combinado com
/// outro, por exemplo o PDFium para anotações) sem mexer no restante do app.
/// Todos os índices de página são baseados em zero. As implementações não alteram os bytes recebidos.
/// </summary>
public interface IPdfEditor
{
    /// <summary>Devolve uma cópia do PDF sem as páginas indicadas. Não permite remover todas as páginas.</summary>
    byte[] RemovePages(ReadOnlyMemory<byte> pdf, IEnumerable<int> pageIndexes);

    /// <summary>Devolve o PDF com uma página em branco em <paramref name="atIndex"/>, do tamanho da página vizinha.</summary>
    byte[] InsertBlankPage(ReadOnlyMemory<byte> pdf, int atIndex);

    /// <summary>Copia páginas de <paramref name="source"/> para <paramref name="target"/>, a partir de <paramref name="atIndex"/>.</summary>
    byte[] InsertPagesFrom(
        ReadOnlyMemory<byte> target,
        ReadOnlyMemory<byte> source,
        IEnumerable<int> sourcePageIndexes,
        int atIndex);
}

/// <summary>Motor de edição baseado no PDFsharp 6.2.4 (MIT): é o padrão do <see cref="EditableDocument"/>.</summary>
public sealed class PdfSharpEditor : IPdfEditor
{
    public static PdfSharpEditor Instance { get; } = new();

    public byte[] RemovePages(ReadOnlyMemory<byte> pdf, IEnumerable<int> pageIndexes)
        => PdfOperations.RemovePages(pdf, pageIndexes);

    public byte[] InsertBlankPage(ReadOnlyMemory<byte> pdf, int atIndex)
        => PdfOperations.InsertBlankPage(pdf, atIndex);

    public byte[] InsertPagesFrom(
        ReadOnlyMemory<byte> target, ReadOnlyMemory<byte> source, IEnumerable<int> sourcePageIndexes, int atIndex)
        => PdfOperations.InsertPagesFrom(target, source, sourcePageIndexes, atIndex);
}
