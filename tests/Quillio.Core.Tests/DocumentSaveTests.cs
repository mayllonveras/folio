using Quillio.Core;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Quillio.Core.Tests;

public sealed class DocumentSaveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "quillio-save-tests-" + Guid.NewGuid().ToString("N"));

    public DocumentSaveTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        // Garante que arquivos marcados como somente leitura possam ser removidos ao fim do teste.
        if (Directory.Exists(_dir))
        {
            foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(file, FileAttributes.Normal); }
                catch { /* melhor esforço */ }
            }

            try { Directory.Delete(_dir, recursive: true); }
            catch { /* melhor esforço */ }
        }
    }

    private string CreatePdfWithMetadata(string name, params (double Width, double Height, XBrush Brush)[] pages)
    {
        var document = new PdfDocument();
        document.Info.Title = "Relatório Trimestral";
        document.Info.Author = "Equipe Quillio";
        document.Info.Subject = "Finanças e Operações";
        document.Info.Keywords = "pdf, quillio, teste";
        document.Info.Creator = "Quillio Test Suite";

        for (var i = 0; i < pages.Length; i++)
        {
            var (width, height, brush) = pages[i];
            var page = document.AddPage();
            page.Width = XUnit.FromPoint(width);
            page.Height = XUnit.FromPoint(height);
            using var graphics = XGraphics.FromPdfPage(page);
            graphics.DrawRectangle(brush, new XRect(0, 0, width, height));
            document.Outlines.Add($"Capítulo {i + 1}", page, opened: true);
        }

        var path = Path.Combine(_dir, name);
        document.Save(path);
        return path;
    }

    [Fact]
    public async Task Save_OverwritesOriginalAtomicallyClearsDirtyFlagAndLeavesNoTempFiles()
    {
        var path = CreatePdfWithMetadata("doc.pdf", (100, 120, XBrushes.Red), (200, 240, XBrushes.Blue));
        var originalBytes = File.ReadAllBytes(path);

        using var doc = EditableDocument.Open(path);
        var savedCount = 0;
        doc.Saved += (_, _) => savedCount++;

        await doc.InsertBlankPageAsync(1);
        Assert.True(doc.HasUnsavedChanges);

        doc.Save();

        Assert.False(doc.HasUnsavedChanges);
        Assert.Equal(path, doc.FilePath);
        Assert.Equal(1, savedCount);
        Assert.NotEqual(originalBytes, File.ReadAllBytes(path));
        Assert.Equal(doc.CurrentBytes.ToArray(), File.ReadAllBytes(path));
        Assert.Equal(new[] { path }, Directory.GetFiles(_dir)); // nenhum .tmp sobrou

        using var reopened = EditableDocument.Open(path);
        Assert.Equal(3, reopened.PageCount);
        Assert.Equal(new PdfPageSize(100, 120), reopened.PageSizes[1]);
    }

    [Fact]
    public async Task SaveAsync_SavesInBackgroundClearsDirtyFlagAndRaisesSaved()
    {
        var path = CreatePdfWithMetadata("async.pdf", (100, 100, XBrushes.Red), (150, 150, XBrushes.Blue));
        using var doc = EditableDocument.Open(path);
        var savedCount = 0;
        doc.Saved += (_, _) => savedCount++;

        await doc.RemovePagesAsync(new[] { 0 });
        Assert.True(doc.HasUnsavedChanges);

        await doc.SaveAsync();

        Assert.False(doc.HasUnsavedChanges);
        Assert.Equal(1, savedCount);
        using var reopened = EditableDocument.Open(path);
        Assert.Equal(1, reopened.PageCount);
        Assert.Equal(new PdfPageSize(150, 150), reopened.PageSizes[0]);
    }

    [Fact]
    public void Save_WithoutFilePath_ThrowsInvalidOperationException()
    {
        var path = CreatePdfWithMetadata("mem.pdf", (100, 100, XBrushes.Red));
        using var doc = EditableDocument.Open(File.ReadAllBytes(path));

        Assert.Null(doc.FilePath);
        Assert.Throws<InvalidOperationException>(() => doc.Save());
    }

    [Fact]
    public async Task SaveAs_LeavesOriginalUntouchedAndUpdatesFilePathForFutureSaves()
    {
        var originalPath = CreatePdfWithMetadata("original.pdf", (100, 100, XBrushes.Red), (200, 200, XBrushes.Blue));
        var originalBytes = File.ReadAllBytes(originalPath);
        var copyPath = Path.Combine(_dir, "copia.pdf");

        using var doc = EditableDocument.Open(originalPath);
        var savedCount = 0;
        doc.Saved += (_, _) => savedCount++;

        await doc.InsertBlankPageAsync(2);
        Assert.True(doc.HasUnsavedChanges);

        await doc.SaveAsAsync(copyPath);

        Assert.False(doc.HasUnsavedChanges);
        Assert.Equal(copyPath, doc.FilePath);
        Assert.Equal(1, savedCount);
        Assert.Equal(originalBytes, File.ReadAllBytes(originalPath)); // original intacto
        Assert.Equal(doc.CurrentBytes.ToArray(), File.ReadAllBytes(copyPath));

        // Próximo Save grava no novo caminho, continuando sem alterar o original.
        await doc.RemovePagesAsync(new[] { 0 });
        doc.Save();

        Assert.False(doc.HasUnsavedChanges);
        Assert.Equal(originalBytes, File.ReadAllBytes(originalPath));
        using var reopenedCopy = EditableDocument.Open(copyPath);
        Assert.Equal(2, reopenedCopy.PageCount);
    }

    [Fact]
    public async Task SaveAndSaveAs_PreservePdfMetadataAndStructure()
    {
        var originalPath = CreatePdfWithMetadata("meta.pdf", (120, 180, XBrushes.Red), (220, 280, XBrushes.Green));
        var originalBytes = File.ReadAllBytes(originalPath);
        var untouchedCopy = Path.Combine(_dir, "meta-copia.pdf");

        using var doc = EditableDocument.Open(originalPath);

        // Sem edições, Salvar como grava exatamente os mesmos bytes originais.
        doc.SaveAs(untouchedCopy);
        Assert.Equal(originalBytes, File.ReadAllBytes(untouchedCopy));

        // Depois de editar e salvar, metadados e estrutura (marcadores/tamanhos) continuam preservados.
        await doc.InsertBlankPageAsync(1);
        doc.Save();

        using var inspected = PdfReader.Open(untouchedCopy, PdfDocumentOpenMode.Import);
        Assert.Equal("Relatório Trimestral", inspected.Info.Title);
        Assert.Equal("Equipe Quillio", inspected.Info.Author);
        Assert.Equal("Finanças e Operações", inspected.Info.Subject);
        Assert.Equal("pdf, quillio, teste", inspected.Info.Keywords);
        Assert.Equal("Quillio Test Suite", inspected.Info.Creator);
        Assert.Equal(3, inspected.PageCount);
        Assert.Equal(2, inspected.Outlines.Count);
        Assert.Equal("Capítulo 1", inspected.Outlines[0].Title);
        Assert.Equal("Capítulo 2", inspected.Outlines[1].Title);
    }

    [Fact]
    public void AtomicWrite_CreatesTempFileInSameDirectoryAndReplacesDestination()
    {
        var destination = Path.Combine(_dir, "destino.pdf");
        var original = "conteudo-antigo"u8.ToArray();
        var updated = "conteudo-novo-completo"u8.ToArray();
        File.WriteAllBytes(destination, original);

        string? capturedTemp = null;
        AtomicFileWriter.Write(
            destination,
            updated,
            replaceFile: (temp, dest) =>
            {
                capturedTemp = temp;
                Assert.Equal(Path.GetDirectoryName(dest), Path.GetDirectoryName(temp));
                Assert.True(File.Exists(temp));
                Assert.Equal(updated, File.ReadAllBytes(temp));
                Assert.Equal(original, File.ReadAllBytes(dest)); // original intacto até a substituição
                File.Move(temp, dest, overwrite: true);
            });

        Assert.NotNull(capturedTemp);
        Assert.False(File.Exists(capturedTemp!));
        Assert.Equal(updated, File.ReadAllBytes(destination));
    }

    [Fact]
    public void AtomicWrite_WhenDiskFullMidWrite_LeavesOriginalIntactAndDeletesTempFile()
    {
        var destination = Path.Combine(_dir, "protegido.pdf");
        var original = "pdf-original-intacto"u8.ToArray();
        File.WriteAllBytes(destination, original);

        var ex = Assert.Throws<PdfSaveException>(() => AtomicFileWriter.Write(
            destination,
            "novos-bytes-maiores"u8.ToArray(),
            writeContent: (stream, data) =>
            {
                // Escreve metade e simula disco cheio (Win32 ERROR_DISK_FULL).
                stream.Write(data.Span[..5]);
                throw new IOException("There is not enough space on the disk.", unchecked((int)0x80070070));
            }));

        Assert.Equal(PdfSaveFailure.DiskFull, ex.Failure);
        Assert.Contains("espaço", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(original, File.ReadAllBytes(destination));
        Assert.Equal(new[] { destination }, Directory.GetFiles(_dir)); // temporário removido
    }

    [Fact]
    public void AtomicWrite_WhenFileInUseDuringReplace_LeavesOriginalIntactAndDeletesTempFile()
    {
        var destination = Path.Combine(_dir, "em-uso.pdf");
        var original = "pdf-original-aberto-em-outro-app"u8.ToArray();
        File.WriteAllBytes(destination, original);

        var ex = Assert.Throws<PdfSaveException>(() => AtomicFileWriter.Write(
            destination,
            "novos-bytes"u8.ToArray(),
            replaceFile: (_, _) => throw new IOException("The process cannot access the file.", unchecked((int)0x80070020))));

        Assert.Equal(PdfSaveFailure.FileInUse, ex.Failure);
        Assert.Contains("outro programa", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(original, File.ReadAllBytes(destination));
        Assert.Equal(new[] { destination }, Directory.GetFiles(_dir)); // temporário removido
    }

    [Fact]
    public void AtomicWrite_WhenNewFileFailsMidWrite_LeavesNoPartialOrTempFile()
    {
        var destination = Path.Combine(_dir, "novo-que-falha.pdf");

        Assert.Throws<PdfSaveException>(() => AtomicFileWriter.Write(
            destination,
            "dados"u8.ToArray(),
            writeContent: (stream, data) =>
            {
                stream.Write(data.Span[..2]);
                throw new IOException("No space left on device", 28); // POSIX ENOSPC
            }));

        Assert.False(File.Exists(destination));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Save_WhenFileIsReadOnly_ThrowsClearErrorAndKeepsEditsInMemory()
    {
        var path = CreatePdfWithMetadata("somente-leitura.pdf", (100, 100, XBrushes.Red));
        var originalBytes = File.ReadAllBytes(path);

        using var doc = EditableDocument.Open(path);
        await doc.InsertBlankPageAsync(1);
        Assert.Equal(2, doc.PageCount);

        File.SetAttributes(path, FileAttributes.ReadOnly);

        var ex = Assert.Throws<PdfSaveException>(() => doc.Save());

        Assert.Equal(PdfSaveFailure.ReadOnlyOrAccessDenied, ex.Failure);
        Assert.Contains("somente leitura", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(doc.HasUnsavedChanges);
        Assert.Equal(path, doc.FilePath);
        Assert.Equal(2, doc.PageCount); // edições preservadas em memória
        Assert.Equal(originalBytes, File.ReadAllBytes(path));
        Assert.Equal(new[] { path }, Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task SaveAs_WhenDirectoryDoesNotExist_ThrowsInvalidPathAndKeepsOriginalState()
    {
        var originalPath = CreatePdfWithMetadata("doc.pdf", (100, 100, XBrushes.Red));
        using var doc = EditableDocument.Open(originalPath);
        await doc.InsertBlankPageAsync(1);

        var invalidTarget = Path.Combine(_dir, "pasta-inexistente", "saida.pdf");
        var ex = Assert.Throws<PdfSaveException>(() => doc.SaveAs(invalidTarget));

        Assert.Equal(PdfSaveFailure.InvalidPath, ex.Failure);
        Assert.Equal(originalPath, doc.FilePath);
        Assert.True(doc.HasUnsavedChanges);
        Assert.Equal(2, doc.PageCount);
    }

    [Fact]
    public void SaveAs_WhenDestinationIsADirectory_ThrowsInvalidPath()
    {
        var originalPath = CreatePdfWithMetadata("doc.pdf", (100, 100, XBrushes.Red));
        using var doc = EditableDocument.Open(originalPath);

        var ex = Assert.Throws<PdfSaveException>(() => doc.SaveAs(_dir));

        Assert.Equal(PdfSaveFailure.InvalidPath, ex.Failure);
    }

    [Theory]
    [InlineData(unchecked((int)0x80070070), PdfSaveFailure.DiskFull)]
    [InlineData(unchecked((int)0x80070027), PdfSaveFailure.DiskFull)]
    [InlineData(28, PdfSaveFailure.DiskFull)]
    [InlineData(unchecked((int)0x80070020), PdfSaveFailure.FileInUse)]
    [InlineData(unchecked((int)0x80070021), PdfSaveFailure.FileInUse)]
    [InlineData(unchecked((int)0x800704C8), PdfSaveFailure.FileInUse)]
    [InlineData(unchecked((int)0x80070013), PdfSaveFailure.ReadOnlyOrAccessDenied)]
    [InlineData(30, PdfSaveFailure.ReadOnlyOrAccessDenied)]
    public void TranslateException_MapsKnownIoErrorCodesToExpectedFailure(int hresult, PdfSaveFailure expected)
    {
        var io = new IOException("simulated", hresult);

        var translated = AtomicFileWriter.TranslateException(io, Path.Combine(_dir, "x.pdf"));

        Assert.Equal(expected, translated.Failure);
        Assert.Same(io, translated.InnerException);
        Assert.False(string.IsNullOrWhiteSpace(translated.Message));
    }

    [Fact]
    public void TranslateException_MapsUnauthorizedAndPathExceptions()
    {
        var target = Path.Combine(_dir, "x.pdf");

        Assert.Equal(
            PdfSaveFailure.ReadOnlyOrAccessDenied,
            AtomicFileWriter.TranslateException(new UnauthorizedAccessException(), target).Failure);
        Assert.Equal(
            PdfSaveFailure.InvalidPath,
            AtomicFileWriter.TranslateException(new DirectoryNotFoundException(), target).Failure);
        Assert.Equal(
            PdfSaveFailure.InvalidPath,
            AtomicFileWriter.TranslateException(new PathTooLongException(), target).Failure);
    }
}
