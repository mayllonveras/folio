namespace Quillio.Core;

/// <summary>Por que um PDF não pôde ser aberto.</summary>
public enum PdfOpenFailure
{
    /// <summary>O arquivo não existe ou não pôde ser lido do disco.</summary>
    Unreadable,

    /// <summary>O conteúdo não é um PDF válido ou está corrompido.</summary>
    InvalidFormat,

    /// <summary>O PDF exige senha para abrir.</summary>
    PasswordProtected,

    /// <summary>O PDF não tem páginas.</summary>
    NoPages,

    /// <summary>Outro motivo.</summary>
    Unknown,
}

/// <summary>Falha ao abrir um PDF. A mensagem está em português e pode ser mostrada ao usuário.</summary>
public sealed class PdfOpenException : Exception
{
    public PdfOpenException(PdfOpenFailure failure, string message, Exception? inner = null)
        : base(message, inner)
    {
        Failure = failure;
    }

    public PdfOpenFailure Failure { get; }
}
