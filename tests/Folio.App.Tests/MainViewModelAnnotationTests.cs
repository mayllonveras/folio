using System.IO;
using Folio.App.ViewModels;
using Folio.Core;

namespace Folio.App.Tests;

/// <summary>
/// Fluxos da barra de anotação e escrita de texto livre sobre páginas do PDF no <see cref="MainViewModel"/>.
/// </summary>
public sealed class MainViewModelAnnotationTests : IDisposable
{
    private readonly TempPdfs _pdfs = new();
    private readonly List<MainViewModel> _viewModels = new();

    public void Dispose()
    {
        foreach (var vm in _viewModels) vm.Dispose();
        _pdfs.Dispose();
    }

    private (MainViewModel Vm, EditableDocument Document, string Path) Open(string name, int pages = 2)
    {
        var path = _pdfs.Create(name, Enumerable.Repeat((400.0, 300.0), pages).ToArray());
        var document = EditableDocument.Open(path);
        var vm = new MainViewModel();
        _viewModels.Add(vm);
        vm.AttachDocument(document);
        return (vm, document, path);
    }

    [Fact]
    public async Task TogglingAnnotationMode_LoadsExistingFreeTextAnnotationsAndDefaultsToTextTool()
    {
        var path = _pdfs.Create("com-texto.pdf", (400, 300));
        var withText = PdfAnnotations.AddFreeTextVisual(
            File.ReadAllBytes(path), 0, 20, 30, 180, "Anotação existente", 16, new PdfColor(29, 78, 216)).Pdf;
        File.WriteAllBytes(path, withText);

        var vm = new MainViewModel();
        _viewModels.Add(vm);
        await vm.OpenAsync(path);

        Assert.False(vm.IsAnnotationBarShown);
        Assert.Empty(vm.Pages[0].Annotations);

        vm.IsAnnotationMode = true;

        Assert.True(vm.IsAnnotationBarShown);
        Assert.Equal(AnnotationTool.Text, vm.SelectedTool);
        var loaded = Assert.Single(vm.Pages[0].Annotations);
        Assert.Equal("Anotação existente", loaded.Text);
        Assert.Equal(16, loaded.FontSize, 2);
    }

    [Fact]
    public async Task BeginNewTextAndCommit_WritesFreeTextWithAccentsAndMarksDocumentDirty()
    {
        var (vm, document, _) = Open("escrever.pdf");
        vm.IsAnnotationMode = true;
        var blue = new PdfColor(29, 78, 216);
        await vm.SetAnnotationColorAsync(blue);
        vm.AnnotationFontSize = 18;

        vm.BeginNewTextAt(0, 40, 50);

        Assert.True(vm.HasActiveEditor);
        Assert.NotNull(vm.Pages[0].ActiveEditor);
        vm.ActiveEditor!.Text = "Ação e coração!";
        Assert.True(vm.HasUnsavedChanges);
        Assert.StartsWith("• ", vm.Title);

        Assert.True(await vm.CommitActiveEditorAsync());

        Assert.False(vm.HasActiveEditor);
        Assert.Null(vm.Pages[0].ActiveEditor);
        Assert.True(document.HasUnsavedChanges);
        var ann = Assert.Single(vm.Pages[0].Annotations);
        Assert.Equal("Ação e coração!", ann.Text);
        Assert.Equal(18, ann.FontSize, 2);
        Assert.Equal(blue, ann.Color);
    }

    [Fact]
    public async Task EmptyNewTextOrCancel_DoesNotModifyDocument()
    {
        var (vm, document, _) = Open("cancelar.pdf");
        vm.IsAnnotationMode = true;

        vm.BeginNewTextAt(0, 30, 30);
        vm.ActiveEditor!.Text = "Texto descartado";
        vm.CancelActiveEditor();

        Assert.False(vm.HasActiveEditor);
        Assert.False(document.HasUnsavedChanges);
        Assert.Empty(vm.Pages[0].Annotations);

        vm.BeginNewTextAt(0, 30, 30);
        vm.ActiveEditor!.Text = "   ";
        Assert.True(await vm.CommitActiveEditorAsync());
        Assert.False(document.HasUnsavedChanges);
        Assert.Empty(vm.Pages[0].Annotations);
    }

    [Fact]
    public async Task EditMoveResizeStyleAndDelete_UpdatesExistingAnnotationInPdf()
    {
        var (vm, _, _) = Open("editar-anotacao.pdf");
        vm.IsAnnotationMode = true;

        vm.BeginNewTextAt(0, 20, 30);
        vm.ActiveEditor!.Text = "Original";
        await vm.CommitActiveEditorAsync();
        var ann = Assert.Single(vm.Pages[0].Annotations);

        // Editar texto
        vm.BeginEditAnnotation(ann);
        Assert.True(ann.IsBeingEdited);
        vm.ActiveEditor!.Text = "Modificado";
        await vm.CommitActiveEditorAsync();
        ann = Assert.Single(vm.Pages[0].Annotations);
        Assert.Equal("Modificado", ann.Text);

        // Mover e redimensionar
        Assert.True(await vm.MoveOrResizeAnnotationAsync(ann, 120, 140, 200));
        ann = Assert.Single(vm.Pages[0].Annotations);
        Assert.Equal(120, ann.Left, 2);
        Assert.Equal(140, ann.Top, 2);
        Assert.Equal(200, ann.Width, 2);
        Assert.True(ann.IsSelected);

        // Mudar cor da anotação selecionada
        var red = new PdfColor(220, 38, 38);
        await vm.SetAnnotationColorAsync(red);
        ann = Assert.Single(vm.Pages[0].Annotations);
        Assert.Equal(red, ann.Color);

        // Excluir
        Assert.True(await vm.DeleteSelectedAnnotationAsync());
        Assert.Empty(vm.Pages[0].Annotations);
        Assert.Null(vm.SelectedAnnotation);
    }

    [Fact]
    public async Task ClearingExistingAnnotationText_RemovesItOnCommit()
    {
        var (vm, _, _) = Open("limpar.pdf");
        vm.IsAnnotationMode = true;

        vm.BeginNewTextAt(0, 20, 30);
        vm.ActiveEditor!.Text = "Temporário";
        await vm.CommitActiveEditorAsync();
        var ann = Assert.Single(vm.Pages[0].Annotations);

        vm.BeginEditAnnotation(ann);
        vm.ActiveEditor!.Text = "";
        await vm.CommitActiveEditorAsync();

        Assert.Empty(vm.Pages[0].Annotations);
    }

    [Fact]
    public async Task SaveAndConfirmClose_AutoCommitPendingInlineText()
    {
        var (vm, _, path) = Open("autosave-inline.pdf");
        vm.IsAnnotationMode = true;

        vm.BeginNewTextAt(0, 40, 40);
        vm.ActiveEditor!.Text = "Digitado sem clicar fora";

        // Cancelar o fechamento mantém o editor aberto com o texto intacto.
        vm.UnsavedChangesPrompt = _ => UnsavedChangesChoice.Cancel;
        Assert.False(await vm.ConfirmCloseAsync());
        Assert.True(vm.HasActiveEditor);
        Assert.Equal("Digitado sem clicar fora", vm.ActiveEditor!.Text);

        // Escolher Salvar confirma o editor no PDF e grava no disco.
        vm.UnsavedChangesPrompt = _ => UnsavedChangesChoice.Save;
        Assert.True(await vm.ConfirmCloseAsync());
        Assert.False(vm.HasActiveEditor);
        Assert.False(vm.HasUnsavedChanges);

        using var reopened = EditableDocument.Open(path);
        var saved = Assert.Single(reopened.GetFreeTextAnnotations(0));
        Assert.Equal("Digitado sem clicar fora", saved.Text);
    }

    [Fact]
    public async Task Zooming_ScalesAnnotationAndEditorDisplayCoordinates()
    {
        var (vm, _, _) = Open("zoom-anotacao.pdf");
        vm.IsAnnotationMode = true;
        vm.SetZoom(1.0, keepAnchor: false);

        vm.BeginNewTextAt(0, 50, 60);
        vm.ActiveEditor!.Text = "Escala";
        await vm.CommitActiveEditorAsync();

        var ann = Assert.Single(vm.Pages[0].Annotations);
        var leftAt100 = ann.DisplayLeft;

        vm.SetZoom(2.0, keepAnchor: false);

        Assert.Equal(leftAt100 * 2.0, ann.DisplayLeft, 2);
    }
}
