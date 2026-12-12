namespace Quillio.Core;

/// <summary>
/// Tenta a edição no motor principal e, se ele não conseguir processar o PDF (<see cref="PdfEditException"/>),
/// tenta no motor secundário. Erros de uso (índices inválidos, tentar remover todas as páginas) não passam por
/// aqui: os dois motores os validam antes e eles sobem direto, sem tentar o outro.
///
/// Em 768 PDFs reais, o PDFsharp não processou 2 e o PDFium não copiou páginas de 21 (outros arquivos);
/// com os dois em sequência, nenhuma operação falhou.
/// </summary>
public sealed class FallbackPdfEditor : IPdfEditor
{
    public FallbackPdfEditor(IPdfEditor primary, IPdfEditor secondary)
    {
        Primary = primary ?? throw new ArgumentNullException(nameof(primary));
        Secondary = secondary ?? throw new ArgumentNullException(nameof(secondary));
    }

    public IPdfEditor Primary { get; }

    public IPdfEditor Secondary { get; }

    public byte[] RemovePages(ReadOnlyMemory<byte> pdf, IEnumerable<int> pageIndexes)
    {
        // O argumento é enumerado mais de uma vez (nos dois motores): materializa antes.
        var indexes = pageIndexes?.ToArray() ?? throw new ArgumentNullException(nameof(pageIndexes));
        return Run(editor => editor.RemovePages(pdf, indexes));
    }

    public byte[] InsertBlankPage(ReadOnlyMemory<byte> pdf, int atIndex)
        => Run(editor => editor.InsertBlankPage(pdf, atIndex));

    public byte[] InsertPagesFrom(
        ReadOnlyMemory<byte> target, ReadOnlyMemory<byte> source, IEnumerable<int> sourcePageIndexes, int atIndex)
    {
        var indexes = sourcePageIndexes?.ToArray() ?? throw new ArgumentNullException(nameof(sourcePageIndexes));
        return Run(editor => editor.InsertPagesFrom(target, source, indexes, atIndex));
    }

    private byte[] Run(Func<IPdfEditor, byte[]> edit)
    {
        try
        {
            return edit(Primary);
        }
        catch (PdfEditException first)
        {
            try
            {
                return edit(Secondary);
            }
            catch (PdfEditException second)
            {
                // Nenhum dos dois conseguiu: devolve a mensagem do principal e guarda as duas causas.
                throw new PdfEditException(first.Message, new AggregateException(first, second));
            }
        }
    }
}
