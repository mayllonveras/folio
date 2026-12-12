using Quillio.App.ViewModels;
using Quillio.Core;

namespace Quillio.App.Tests;

public sealed class MainViewModelUndoRedoTests : IDisposable
{
    private readonly TempPdfs _pdfs = new();
    private readonly List<MainViewModel> _viewModels = new();

    public void Dispose()
    {
        foreach (var vm in _viewModels) vm.Dispose();
        _pdfs.Dispose();
    }

    private (MainViewModel Vm, EditableDocument Document) Open(int pages = 3)
    {
        var path = _pdfs.CreateDistinct($"undo-{Guid.NewGuid():N}.pdf", pages);
        var document = EditableDocument.Open(path);
        var vm = new MainViewModel();
        _viewModels.Add(vm);
        vm.AttachDocument(document);
        return (vm, document);
    }

    [Fact]
    public void Commands_AreDisabledWithoutDocumentOrHistory()
    {
        var emptyVm = new MainViewModel();
        _viewModels.Add(emptyVm);
        Assert.False(emptyVm.CanUndo);
        Assert.False(emptyVm.CanRedo);
        Assert.False(emptyVm.UndoCommand.CanExecute(null));
        Assert.False(emptyVm.RedoCommand.CanExecute(null));

        var (vm, _) = Open();
        Assert.False(vm.CanUndo);
        Assert.False(vm.CanRedo);
        Assert.False(vm.UndoCommand.CanExecute(null));
        Assert.False(vm.RedoCommand.CanExecute(null));
    }

    [Fact]
    public async Task UndoAndRedo_AfterRemovingPages_ReusesSurvivorsAndUpdatesState()
    {
        var (vm, _) = Open(4);
        var originalPages = vm.Pages.ToArray();
        vm.Pages[1].IsSelected = true;

        Assert.True(await vm.RemoveSelectedPagesAsync());
        Assert.Equal(3, vm.Pages.Count);
        Assert.True(vm.CanUndo);
        Assert.False(vm.CanRedo);
        Assert.True(vm.UndoCommand.CanExecute(null));
        Assert.False(vm.RedoCommand.CanExecute(null));
        Assert.True(vm.HasUnsavedChanges);
        Assert.StartsWith("• ", vm.Title);

        Assert.True(await vm.UndoAsync());
        Assert.Equal(4, vm.Pages.Count);
        Assert.Same(originalPages[0], vm.Pages[0]);
        Assert.Same(originalPages[2], vm.Pages[2]);
        Assert.Same(originalPages[3], vm.Pages[3]);
        Assert.False(vm.CanUndo);
        Assert.True(vm.CanRedo);
        Assert.False(vm.HasUnsavedChanges);
        Assert.DoesNotContain("• ", vm.Title);
        Assert.Equal("Página 1 de 4", vm.PageIndicator);

        Assert.True(await vm.RedoAsync());
        Assert.Equal(3, vm.Pages.Count);
        Assert.True(vm.CanUndo);
        Assert.False(vm.CanRedo);
        Assert.True(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task UndoAndRedo_SyncAnnotationsAcrossCreateMoveAndDelete()
    {
        var (vm, _) = Open(2);
        vm.IsAnnotationMode = true;

        vm.BeginNewTextAt(0, 30, 40);
        vm.ActiveEditor!.Text = "Nota 1";
        Assert.True(await vm.CommitActiveEditorAsync());
        var created = Assert.Single(vm.Pages[0].Annotations);

        Assert.True(await vm.MoveOrResizeAnnotationAsync(created, 80, 90, 150));
        Assert.Equal(80, Assert.Single(vm.Pages[0].Annotations).Left, 1);

        vm.SelectAnnotation(vm.Pages[0].Annotations[0]);
        Assert.True(await vm.DeleteSelectedAnnotationAsync());
        Assert.Empty(vm.Pages[0].Annotations);

        Assert.True(await vm.UndoAsync());
        var restoredAfterDelete = Assert.Single(vm.Pages[0].Annotations);
        Assert.Equal("Nota 1", restoredAfterDelete.Text);
        Assert.Equal(80, restoredAfterDelete.Left, 1);

        Assert.True(await vm.UndoAsync());
        Assert.Equal(30, Assert.Single(vm.Pages[0].Annotations).Left, 1);

        Assert.True(await vm.UndoAsync());
        Assert.Empty(vm.Pages[0].Annotations);
        Assert.False(vm.HasUnsavedChanges);

        Assert.True(await vm.RedoAsync());
        Assert.Single(vm.Pages[0].Annotations);
    }

    [Fact]
    public async Task AttachingAnotherDocument_ResetsHistoryState()
    {
        var (vm, _) = Open(2);
        vm.Pages[0].IsSelected = true;
        await vm.RemoveSelectedPagesAsync();
        Assert.True(vm.CanUndo);

        var secondPath = _pdfs.CreateDistinct("second.pdf", 2);
        vm.AttachDocument(EditableDocument.Open(secondPath));

        Assert.False(vm.CanUndo);
        Assert.False(vm.CanRedo);
        Assert.False(vm.UndoCommand.CanExecute(null));
        Assert.False(vm.RedoCommand.CanExecute(null));
    }
}
