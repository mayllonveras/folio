namespace Quillio.Core;

/// <summary>
/// Grava bytes em disco de forma atômica: escreve num arquivo temporário na mesma pasta,
/// força a descarga no disco e substitui o destino. Se qualquer etapa falhar, o arquivo
/// original permanece intacto e o temporário é removido.
/// </summary>
internal static class AtomicFileWriter
{
    // Códigos de erro do Windows (Win32 HRESULT 0x8007xxxx) e do Linux/POSIX (errno).
    private const int Win32AccessDenied = 5;
    private const int Win32WriteProtect = 19;
    private const int Win32SharingViolation = 32;
    private const int Win32LockViolation = 33;
    private const int Win32HandleDiskFull = 39;
    private const int Win32DiskFull = 112;
    private const int Win32UserMappedFile = 1224;

    private const int PosixPerm = 1;
    private const int PosixAccess = 13;
    private const int PosixTextBusy = 26;
    private const int PosixNoSpace = 28;
    private const int PosixReadOnlyFs = 30;
    private const int PosixDiskQuota = 122;

    /// <summary>
    /// Grava <paramref name="data"/> em <paramref name="destinationPath"/> de forma atômica.
    /// Os delegados opcionais existem apenas para testes determinísticos de falha intermediária.
    /// </summary>
    internal static void Write(
        string destinationPath,
        ReadOnlyMemory<byte> data,
        Action<FileStream, ReadOnlyMemory<byte>>? writeContent = null,
        Action<string, string>? replaceFile = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(destinationPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw TranslateException(ex, destinationPath);
        }

        if (Directory.Exists(fullPath))
            throw new PdfSaveException(PdfSaveFailure.InvalidPath, "O caminho escolhido é uma pasta, não um arquivo.");

        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            throw new PdfSaveException(PdfSaveFailure.InvalidPath, "A pasta de destino não foi encontrada.");

        if (IsReadOnlyFile(fullPath))
        {
            throw new PdfSaveException(
                PdfSaveFailure.ReadOnlyOrAccessDenied,
                "O arquivo é somente leitura e não pode ser sobrescrito. Use \"Salvar como…\" para gravar em outro local.");
        }

        // Nome curto na mesma pasta: garante substituição no mesmo volume e evita estourar limite de caminho.
        string? tempPath = Path.Combine(directory, $".quillio-{Guid.NewGuid():N}.tmp");

        try
        {
            using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                FileOptions.None))
            {
                if (writeContent is not null)
                    writeContent(stream, data);
                else
                    WriteAndFlush(stream, data);
            }

            if (replaceFile is not null)
                replaceFile(tempPath, fullPath);
            else
                File.Move(tempPath, fullPath, overwrite: true);

            // Substituição concluída: o temporário passou a ser o arquivo de destino.
            tempPath = null;
        }
        catch (PdfSaveException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw TranslateException(ex, fullPath);
        }
        finally
        {
            if (tempPath is not null)
            {
                try { File.Delete(tempPath); }
                catch { /* melhor esforço: não mascarar o erro original */ }
            }
        }
    }

    private static void WriteAndFlush(FileStream stream, ReadOnlyMemory<byte> data)
    {
        stream.Write(data.Span);
        stream.Flush(flushToDisk: true);
    }

    internal static PdfSaveException TranslateException(Exception ex, string destinationPath)
    {
        if (IsDiskFull(ex))
        {
            return new PdfSaveException(
                PdfSaveFailure.DiskFull,
                "Não há espaço suficiente no disco para salvar o arquivo.",
                ex);
        }

        if (IsFileInUse(ex))
        {
            return new PdfSaveException(
                PdfSaveFailure.FileInUse,
                "O arquivo está aberto em outro programa e não pode ser substituído. Feche o outro programa ou use \"Salvar como…\".",
                ex);
        }

        if (IsWriteProtected(ex))
        {
            return new PdfSaveException(
                PdfSaveFailure.ReadOnlyOrAccessDenied,
                "O disco ou a pasta está protegido contra gravação. Escolha outro local com \"Salvar como…\".",
                ex);
        }

        if (ex is UnauthorizedAccessException || IsAccessDenied(ex))
        {
            var message = IsReadOnlyFile(destinationPath)
                ? "O arquivo é somente leitura e não pode ser sobrescrito. Use \"Salvar como…\" para gravar em outro local."
                : "Sem permissão para gravar neste local (ou o arquivo está bloqueado por outro programa). Escolha outro local com \"Salvar como…\".";
            return new PdfSaveException(PdfSaveFailure.ReadOnlyOrAccessDenied, message, ex);
        }

        if (ex is DirectoryNotFoundException)
            return new PdfSaveException(PdfSaveFailure.InvalidPath, "A pasta de destino não foi encontrada.", ex);

        if (ex is PathTooLongException)
            return new PdfSaveException(PdfSaveFailure.InvalidPath, "O caminho do arquivo é longo demais.", ex);

        if (ex is NotSupportedException or ArgumentException)
            return new PdfSaveException(PdfSaveFailure.InvalidPath, "O caminho do arquivo é inválido.", ex);

        return new PdfSaveException(PdfSaveFailure.Unknown, $"Não foi possível gravar o arquivo: {ex.Message}", ex);
    }

    private static bool IsReadOnlyFile(string path)
    {
        try
        {
            return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsDiskFull(Exception ex)
    {
        if (TryGetWin32Code(ex.HResult, out var win32))
            return win32 is Win32DiskFull or Win32HandleDiskFull;

        return ex.HResult is PosixNoSpace or PosixDiskQuota;
    }

    private static bool IsFileInUse(Exception ex)
    {
        if (TryGetWin32Code(ex.HResult, out var win32))
            return win32 is Win32SharingViolation or Win32LockViolation or Win32UserMappedFile;

        return ex.HResult == PosixTextBusy;
    }

    private static bool IsWriteProtected(Exception ex)
    {
        if (TryGetWin32Code(ex.HResult, out var win32))
            return win32 == Win32WriteProtect;

        return ex.HResult == PosixReadOnlyFs;
    }

    private static bool IsAccessDenied(Exception ex)
    {
        if (TryGetWin32Code(ex.HResult, out var win32))
            return win32 == Win32AccessDenied;

        return ex.HResult is PosixAccess or PosixPerm;
    }

    private static bool TryGetWin32Code(int hresult, out int win32Code)
    {
        if (((uint)hresult & 0xFFFF0000u) == 0x80070000u)
        {
            win32Code = hresult & 0xFFFF;
            return true;
        }

        win32Code = 0;
        return false;
    }
}
