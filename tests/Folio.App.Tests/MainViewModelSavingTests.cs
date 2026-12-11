using System.IO;
using Folio.App.ViewModels;
using Folio.Core;

namespace Folio.App.Tests;

/// <summary>
/// Fluxos de salvar, salvar como, título com indicador de alteração e confirmação
/// ao fechar ou trocar de documento com alterações pendentes.
/// </summary>
public sealed class MainViewModelSavingTests : IDisposable
{
    private readonly TempPdfs _pdfs = new();
    private readonly List<MainViewModel> _viewModels = new();
    private readonly List<string> _readOnlyFiles = new();

    public void Dispose()
    {
        foreach (var vm in _viewModels) vm.Dispose();
        foreach (var file in _readOnlyFiles)
        {
            try
            {
                if (File.Exists(file))
                    File.SetAttributes(file, FileAttributes.Normal);
            }
            catch { /* melhor esforço */ }
        }

        _pdfs.Dispose();
    }

    private (MainViewModel Vm, EditableDocument Document, string Path) Open(string name, int pages = 3)
    {
        var path = _pdfs.CreateDistinct(name, pages);
        var document = EditableDocument.Open(path);
        var vm = new MainViewModel();
        _viewModels.Add(vm);
        vm.AttachDocument(document);
        return (vm, document, path);
    }

    private void MarkReadOnly(string path)
    {
        File.SetAttributes(path, FileAttributes.ReadOnly);
        _readOnlyFiles.Add(path);
    }

    // ---- Título e comandos ----

    [Fact]
    public void WithoutDocument_SaveCommandsAreDisabledAndTitleIsAppName()
    {
        using var vm = new MainViewModel();

        Assert.Equal("Folio", vm.Title);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.False(vm.SaveAsCommand.CanExecute(null));
    }

    [Fact]
    public async Task EditingAndSaving_UpdatesTitleWithDirtyMarkerAndWritesToDisk()
    {
        var (vm, document, path) = Open("contrato.pdf", pages: 2);
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        Assert.Equal("contrato.pdf — Folio", vm.Title);
        Assert.True(vm.SaveCommand.CanExecute(null));
        Assert.True(vm.SaveAsCommand.CanExecute(null));

        await document.InsertBlankPageAsync(1);

        Assert.True(vm.HasUnsavedChanges);
        Assert.Equal("• contrato.pdf — Folio", vm.Title);
        Assert.Contains(nameof(MainViewModel.Title), raised);

        raised.Clear();
        var saved = await vm.SaveAsync();

        Assert.True(saved);
        Assert.False(vm.HasUnsavedChanges);
        Assert.Equal("contrato.pdf — Folio", vm.Title);
        Assert.Contains(nameof(MainViewModel.Title), raised);
        Assert.Contains(nameof(MainViewModel.HasUnsavedChanges), raised);

        using var reopened = EditableDocument.Open(path);
        Assert.Equal(3, reopened.PageCount);
    }

    [Fact]
    public async Task Save_OnInMemoryDocument_UsesSaveFilePickerAndUpdatesFilePathAndTitle()
    {
        var sourcePath = _pdfs.CreateDistinct("origem.pdf", 2);
        var targetPath = Path.Combine(Path.GetDirectoryName(sourcePath)!, "novo.pdf");

        var document = EditableDocument.Open(File.ReadAllBytes(sourcePath));
        var vm = new MainViewModel();
        _viewModels.Add(vm);
        vm.AttachDocument(document);

        Assert.Equal("Sem título — Folio", vm.Title);
        await document.InsertBlankPageAsync(0);
        Assert.Equal("• Sem título — Folio", vm.Title);

        string? suggestedPath = "nao-chamado";
        vm.SaveFilePicker = current =>
        {
            suggestedPath = current;
            return targetPath;
        };

        var saved = await vm.SaveAsync();

        Assert.True(saved);
        Assert.Null(suggestedPath);
        Assert.Equal(targetPath, vm.FilePath);
        Assert.False(vm.HasUnsavedChanges);
        Assert.Equal("novo.pdf — Folio", vm.Title);
        Assert.True(File.Exists(targetPath));
    }

    // ---- Salvar como ----

    [Fact]
    public async Task SaveAs_WritesToNewPathLeavesOriginalUntouchedAndPointsToNewFile()
    {
        var (vm, document, originalPath) = Open("relatorio.pdf", pages: 2);
        var originalBytes = File.ReadAllBytes(originalPath);
        var copyPath = Path.Combine(Path.GetDirectoryName(originalPath)!, "relatorio-v2.pdf");

        await document.InsertBlankPageAsync(2);
        string? suggested = null;
        vm.SaveFilePicker = current =>
        {
            suggested = current;
            return copyPath;
        };

        var saved = await vm.SaveAsAsync();

        Assert.True(saved);
        Assert.Equal(originalPath, suggested);
        Assert.Equal(copyPath, vm.FilePath);
        Assert.False(vm.HasUnsavedChanges);
        Assert.Equal("relatorio-v2.pdf — Folio", vm.Title);
        Assert.Equal(originalBytes, File.ReadAllBytes(originalPath));
        using var reopened = EditableDocument.Open(copyPath);
        Assert.Equal(3, reopened.PageCount);
    }

    [Fact]
    public async Task SaveAs_WhenCanceled_KeepsOriginalPathAndUnsavedChanges()
    {
        var (vm, document, originalPath) = Open("rascunho.pdf", pages: 2);
        await document.InsertBlankPageAsync(1);
        vm.SaveFilePicker = _ => null;

        var saved = await vm.SaveAsAsync();

        Assert.False(saved);
        Assert.Equal(originalPath, vm.FilePath);
        Assert.True(vm.HasUnsavedChanges);
        Assert.Equal("• rascunho.pdf — Folio", vm.Title);
    }

    // ---- Erros ao salvar ----

    [Fact]
    public async Task Save_WhenFileIsReadOnly_ReportsPortugueseErrorAndPreservesEdits()
    {
        var (vm, document, path) = Open("protegido.pdf", pages: 2);
        await document.InsertBlankPageAsync(1);
        MarkReadOnly(path);

        string? error = null;
        vm.ErrorOccurred += msg => error = msg;

        var saved = await vm.SaveAsync();

        Assert.False(saved);
        Assert.NotNull(error);
        Assert.Contains("protegido.pdf", error);
        Assert.Contains("somente leitura", error, StringComparison.OrdinalIgnoreCase);
        Assert.True(vm.HasUnsavedChanges);
        Assert.Equal("• protegido.pdf — Folio", vm.Title);
        Assert.Equal(3, vm.Pages.Count);
    }

    // ---- Confirmação ao fechar ----

    [Fact]
    public async Task ConfirmClose_WhenNoUnsavedChanges_AllowsCloseWithoutPrompting()
    {
        var (vm, _, _) = Open("limpo.pdf");
        var prompted = false;
        vm.UnsavedChangesPrompt = _ =>
        {
            prompted = true;
            return UnsavedChangesChoice.Cancel;
        };

        Assert.True(await vm.ConfirmCloseAsync());
        Assert.False(prompted);
    }

    [Fact]
    public async Task ConfirmClose_WhenCancel_KeepsWindowOpenAndEditsIntact()
    {
        var (vm, document, _) = Open("editar.pdf");
        await document.InsertBlankPageAsync(0);

        string? promptedName = null;
        vm.UnsavedChangesPrompt = name =>
        {
            promptedName = name;
            return UnsavedChangesChoice.Cancel;
        };

        Assert.False(await vm.ConfirmCloseAsync());
        Assert.Equal("editar.pdf", promptedName);
        Assert.True(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task ConfirmClose_WhenDiscard_AllowsCloseWithoutSavingToDisk()
    {
        var (vm, document, path) = Open("descartar.pdf", pages: 2);
        var originalBytes = File.ReadAllBytes(path);
        await document.InsertBlankPageAsync(0);
        vm.UnsavedChangesPrompt = _ => UnsavedChangesChoice.Discard;

        Assert.True(await vm.ConfirmCloseAsync());
        Assert.Equal(originalBytes, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task ConfirmClose_WhenSave_SavesFirstAndAllowsClose()
    {
        var (vm, document, path) = Open("salvar-e-fechar.pdf", pages: 2);
        await document.InsertBlankPageAsync(0);
        vm.UnsavedChangesPrompt = _ => UnsavedChangesChoice.Save;

        Assert.True(await vm.ConfirmCloseAsync());
        Assert.False(vm.HasUnsavedChanges);
        using var reopened = EditableDocument.Open(path);
        Assert.Equal(3, reopened.PageCount);
    }

    [Fact]
    public async Task ConfirmClose_WhenSaveFails_PreventsClosingSoEditsAreNotLost()
    {
        var (vm, document, path) = Open("falha-ao-fechar.pdf", pages: 2);
        await document.InsertBlankPageAsync(0);
        MarkReadOnly(path);

        string? error = null;
        vm.ErrorOccurred += msg => error = msg;
        vm.UnsavedChangesPrompt = _ => UnsavedChangesChoice.Save;

        Assert.False(await vm.ConfirmCloseAsync());
        Assert.NotNull(error);
        Assert.True(vm.HasUnsavedChanges);
        Assert.Equal(3, vm.Pages.Count);
    }

    // ---- Confirmação ao abrir outro documento ----

    [Fact]
    public async Task OpenAsync_WithUnsavedChanges_WhenCanceled_KeepsCurrentDocument()
    {
        var (vm, document, firstPath) = Open("primeiro.pdf", pages: 2);
        var secondPath = _pdfs.CreateDistinct("segundo.pdf", 4);
        await document.InsertBlankPageAsync(0);
        vm.UnsavedChangesPrompt = _ => UnsavedChangesChoice.Cancel;

        await vm.OpenAsync(secondPath);

        Assert.Equal(firstPath, vm.FilePath);
        Assert.Equal(3, vm.Pages.Count);
        Assert.True(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task OpenAsync_WithUnsavedChanges_WhenSave_SavesFirstAndOpensNewDocument()
    {
        var (vm, document, firstPath) = Open("primeiro-salvar.pdf", pages: 2);
        var secondPath = _pdfs.CreateDistinct("segundo-abrir.pdf", 4);
        await document.InsertBlankPageAsync(0);
        vm.UnsavedChangesPrompt = _ => UnsavedChangesChoice.Save;

        await vm.OpenAsync(secondPath);

        Assert.Equal(secondPath, vm.FilePath);
        Assert.Equal(4, vm.Pages.Count);
        Assert.False(vm.HasUnsavedChanges);

        using var reopenedFirst = EditableDocument.Open(firstPath);
        Assert.Equal(3, reopenedFirst.PageCount);
    }

    [Fact]
    public async Task OpenAsync_WithUnsavedChanges_WhenDiscard_ReplacesDocumentWithoutSavingOriginal()
    {
        var (vm, document, firstPath) = Open("primeiro-descartar.pdf", pages: 2);
        var originalBytes = File.ReadAllBytes(firstPath);
        var secondPath = _pdfs.CreateDistinct("segundo-descartar.pdf", 4);
        await document.InsertBlankPageAsync(0);
        vm.UnsavedChangesPrompt = _ => UnsavedChangesChoice.Discard;

        await vm.OpenAsync(secondPath);

        Assert.Equal(secondPath, vm.FilePath);
        Assert.Equal(4, vm.Pages.Count);
        Assert.False(vm.HasUnsavedChanges);
        Assert.Equal(originalBytes, File.ReadAllBytes(firstPath));
    }

    [Fact]
    public async Task OpenAsync_WithUnsavedChanges_WhenSaveFails_KeepsCurrentDocument()
    {
        var (vm, document, firstPath) = Open("primeiro-readonly.pdf", pages: 2);
        var secondPath = _pdfs.CreateDistinct("segundo-nao-abre.pdf", 4);
        await document.InsertBlankPageAsync(0);
        MarkReadOnly(firstPath);

        string? error = null;
        vm.ErrorOccurred += msg => error = msg;
        vm.UnsavedChangesPrompt = _ => UnsavedChangesChoice.Save;

        await vm.OpenAsync(secondPath);

        Assert.NotNull(error);
        Assert.Equal(firstPath, vm.FilePath);
        Assert.Equal(3, vm.Pages.Count);
        Assert.True(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task OpenAsync_WhenNoUnsavedChanges_DoesNotPrompt()
    {
        var (vm, _, _) = Open("limpo-a.pdf", pages: 2);
        var secondPath = _pdfs.CreateDistinct("limpo-b.pdf", 4);
        var prompted = false;
        vm.UnsavedChangesPrompt = _ =>
        {
            prompted = true;
            return UnsavedChangesChoice.Cancel;
        };

        await vm.OpenAsync(secondPath);

        Assert.False(prompted);
        Assert.Equal(secondPath, vm.FilePath);
        Assert.Equal(4, vm.Pages.Count);
    }
}
