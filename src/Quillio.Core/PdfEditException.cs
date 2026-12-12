namespace Quillio.Core;

/// <summary>
/// Não foi possível aplicar uma edição de página a este PDF (por exemplo, o motor de edição não consegue
/// processar algum recurso do arquivo). A mensagem está em português e pode ser mostrada ao usuário;
/// o documento aberto não é alterado quando isto acontece.
/// </summary>
public sealed class PdfEditException : Exception
{
    public PdfEditException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}
