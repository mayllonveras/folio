namespace Quillio.Core;

/// <summary>Por que um PDF não pôde ser gravado no disco.</summary>
public enum PdfSaveFailure
{
    /// <summary>O arquivo ou a pasta é somente leitura, ou falta permissão de escrita.</summary>
    ReadOnlyOrAccessDenied,

    /// <summary>O arquivo está aberto ou bloqueado em outro programa.</summary>
    FileInUse,

    /// <summary>Não há espaço suficiente no disco.</summary>
    DiskFull,

    /// <summary>A pasta de destino não existe ou o caminho é inválido.</summary>
    InvalidPath,

    /// <summary>Outro erro de entrada/saída.</summary>
    Unknown,
}

/// <summary>Falha ao gravar um PDF no disco. A mensagem está em português e pode ser mostrada ao usuário.</summary>
public sealed class PdfSaveException : Exception
{
    public PdfSaveException(PdfSaveFailure failure, string message, Exception? inner = null)
        : base(message, inner)
    {
        Failure = failure;
    }

    public PdfSaveFailure Failure { get; }
}
