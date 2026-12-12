using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Quillio.Core;

/// <summary>
/// Motor de edição de páginas baseado no PDFium. É o <b>motor secundário</b> do <see cref="EditableDocument.DefaultEditor"/>:
/// entra quando o PDFsharp não consegue processar o PDF. Em 768 PDFs reais, acrescentar e remover páginas funcionou
/// em todos; copiar páginas de outro PDF falhou em 21 (arquivos que o PDFsharp processa), por isso ele não é o primeiro.
///
/// O PDFium trabalha nos objetos do PDF, sem reinterpretar o conteúdo das páginas. Todas as chamadas rodam na
/// thread do <see cref="PdfiumThread"/>.
/// O callback de gravação usa ponteiro de função estático (sem delegate), então não há ciclo de vida de
/// delegate para gerenciar.
/// </summary>
public sealed unsafe class PdfiumEditor : IPdfEditor
{
    public static PdfiumEditor Instance { get; } = new();

    public byte[] RemovePages(ReadOnlyMemory<byte> pdf, IEnumerable<int> pageIndexes)
    {
        ArgumentNullException.ThrowIfNull(pageIndexes);
        var indexes = pageIndexes.Distinct().OrderByDescending(i => i).ToList();
        if (indexes.Count == 0)
            throw new ArgumentException("Informe ao menos uma página para remover.", nameof(pageIndexes));

        return PdfiumThread.Run(() =>
        {
            using var document = EditSession.Open(pdf);
            foreach (var index in indexes)
                document.ValidatePageIndex(index, nameof(pageIndexes));

            if (indexes.Count >= document.PageCount)
                throw new InvalidOperationException("Não é possível remover todas as páginas de um PDF.");

            foreach (var index in indexes) // do fim para o começo, para os índices anteriores continuarem valendo
                PdfiumNative.FPDFPage_Delete(document.Handle, index);

            return document.Save();
        });
    }

    public byte[] InsertBlankPage(ReadOnlyMemory<byte> pdf, int atIndex)
        => PdfiumThread.Run(() =>
        {
            using var document = EditSession.Open(pdf);
            document.ValidateInsertIndex(atIndex);

            // Tamanho da página vizinha (a anterior; no começo, a primeira), como no Preview.
            var neighbor = Math.Min(Math.Max(atIndex - 1, 0), document.PageCount - 1);
            var (width, height) = document.PageSize(neighbor);

            var page = PdfiumNative.FPDFPage_New(document.Handle, atIndex, width, height);
            if (page == IntPtr.Zero)
                throw new PdfEditException("Não foi possível criar a página em branco.");
            PdfiumNative.FPDF_ClosePage(page);

            return document.Save();
        });

    public byte[] InsertPagesFrom(
        ReadOnlyMemory<byte> target, ReadOnlyMemory<byte> source, IEnumerable<int> sourcePageIndexes, int atIndex)
    {
        ArgumentNullException.ThrowIfNull(sourcePageIndexes);
        var indexes = sourcePageIndexes.ToArray();
        if (indexes.Length == 0)
            throw new ArgumentException("Informe ao menos uma página de origem.", nameof(sourcePageIndexes));

        return PdfiumThread.Run(() =>
        {
            using var from = EditSession.Open(source);
            foreach (var index in indexes)
                from.ValidatePageIndex(index, nameof(sourcePageIndexes));

            using var into = EditSession.Open(target);
            into.ValidateInsertIndex(atIndex);

            int ok;
            fixed (int* pages = indexes)
                ok = PdfiumNative.FPDF_ImportPagesByIndex(into.Handle, from.Handle, pages, (uint)indexes.Length, atIndex);
            if (ok == 0)
                throw new PdfEditException("Não foi possível copiar as páginas para este PDF.");

            return into.Save();
        });
    }

    /// <summary>Um documento carregado do PDFium para editar. Só pode ser usado na thread do PDFium.</summary>
    private sealed class EditSession : IDisposable
    {
        // O PDFium lê direto deste buffer enquanto o documento existir, então ele não pode se mover.
        private readonly byte[] _pinned;
        private IntPtr _handle;

        private EditSession(byte[] pinned, IntPtr handle, int pageCount)
        {
            _pinned = pinned;
            _handle = handle;
            PageCount = pageCount;
        }

        public IntPtr Handle => _handle;
        public int PageCount { get; }

        public static EditSession Open(ReadOnlyMemory<byte> pdf)
        {
            if (pdf.IsEmpty)
                throw new PdfOpenException(PdfOpenFailure.InvalidFormat, "O arquivo está vazio.");

            PdfiumNative.EnsureInitialized();
            var pinned = PdfRenderer.PinCopy(pdf.Span);
            var handle = PdfiumNative.FPDF_LoadMemDocument(
                Marshal.UnsafeAddrOfPinnedArrayElement(pinned, 0), pinned.Length, password: null);
            if (handle == IntPtr.Zero)
                throw PdfRenderer.Describe(PdfiumNative.FPDF_GetLastError());

            var count = PdfiumNative.FPDF_GetPageCount(handle);
            if (count <= 0)
            {
                PdfiumNative.FPDF_CloseDocument(handle);
                throw new PdfOpenException(PdfOpenFailure.NoPages, "O PDF não tem páginas.");
            }

            return new EditSession(pinned, handle, count);
        }

        public (double Width, double Height) PageSize(int index)
        {
            if (PdfiumNative.FPDF_GetPageSizeByIndex(_handle, index, out var width, out var height) == 0)
                throw new PdfEditException($"Não foi possível ler o tamanho da página {index + 1}.");
            return (width, height);
        }

        public void ValidatePageIndex(int index, string paramName)
        {
            if (index < 0 || index >= PageCount)
                throw new ArgumentOutOfRangeException(paramName, index, $"Página fora do intervalo (0 a {PageCount - 1}).");
        }

        public void ValidateInsertIndex(int atIndex)
        {
            if (atIndex < 0 || atIndex > PageCount)
                throw new ArgumentOutOfRangeException(nameof(atIndex), atIndex, $"Posição fora do intervalo (0 a {PageCount}).");
        }

        /// <summary>Grava o documento inteiro e devolve os bytes.</summary>
        public byte[] Save()
        {
            using var output = new MemoryStream();
            var gcHandle = GCHandle.Alloc(output);
            try
            {
                var writer = new PdfiumNative.FileWrite
                {
                    Version = 1,
                    WriteBlock = &WriteBlock,
                    Context = GCHandle.ToIntPtr(gcHandle),
                };

                if (PdfiumNative.FPDF_SaveAsCopy(_handle, &writer, PdfiumNative.SaveNoIncremental) == 0)
                    throw new PdfEditException("Não foi possível gravar o PDF editado.");
            }
            finally
            {
                gcHandle.Free();
            }

            return output.ToArray();
        }

        public void Dispose()
        {
            if (_handle == IntPtr.Zero) return;
            PdfiumNative.FPDF_CloseDocument(_handle);
            _handle = IntPtr.Zero;
            GC.KeepAlive(_pinned);
        }

        /// <summary>Chamado pelo PDFium com cada bloco do arquivo. Nunca deixa uma exceção escapar para o código nativo.</summary>
        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static int WriteBlock(PdfiumNative.FileWrite* self, void* data, uint size)
        {
            try
            {
                var stream = (MemoryStream)GCHandle.FromIntPtr(self->Context).Target!;
                stream.Write(new ReadOnlySpan<byte>(data, checked((int)size)));
                return 1; // sucesso
            }
            catch
            {
                return 0; // falha: o FPDF_SaveAsCopy devolve zero
            }
        }
    }
}
