using Quillio.App.ViewModels;
using Quillio.Core;

namespace Quillio.App.Tests;

/// <summary>
/// Abertura de múltiplos arquivos em abas na mesma janela, alternância de abas,
/// fechamento individual de abas e confirmação ao fechar a janela com várias abas.
/// </summary>
public sealed class MainViewModelTabsTests : IDisposable
{
    private readonly TempPdfs _pdfs = new();
    private readonly List<MainViewModel> _viewModels = new();

    public void Dispose()
    {
        foreach (var vm in _viewModels) vm.Dispose();
        _pdfs.Dispose();
    }

    private MainViewModel CreateVm()
    {
        var vm = new MainViewModel();
        _viewModels.Add(vm);
        return vm;
    }

    [Fact]
    public async Task OpenAsync_WhenDocumentIsAlreadyOpen_OpensNewTabAndKeepsFirstTab()
    {
        var vm = CreateVm();
        var pathA = _pdfs.CreateDistinct("a.pdf", 2);
        var pathB = _pdfs.CreateDistinct("b.pdf", 4);

        await vm.OpenAsync(pathA);
        await vm.Document!.InsertBlankPageAsync(0);
        await vm.OpenAsync(pathB);

        Assert.Equal(2, vm.Tabs.Count);
        Assert.Equal(pathB, vm.FilePath);
        Assert.Equal(4, vm.Pages.Count);
        Assert.False(vm.HasUnsavedChanges);
        Assert.True(vm.Tabs[0].HasUnsavedChanges);
        Assert.Equal(3, vm.Tabs[0].Pages.Count);
        Assert.False(vm.Tabs[0].IsActive);
        Assert.True(vm.Tabs[1].IsActive);
    }

    [Fact]
    public async Task OpenAsync_WhenSameFileIsAlreadyOpen_SwitchesToExistingTabInsteadOfDuplicating()
    {
        var vm = CreateVm();
        var pathA = _pdfs.CreateDistinct("a.pdf", 2);
        var pathB = _pdfs.CreateDistinct("b.pdf", 3);

        await vm.OpenAsync(pathA);
        await vm.OpenAsync(pathB);
        await vm.OpenAsync(pathA);

        Assert.Equal(2, vm.Tabs.Count);
        Assert.Equal(pathA, vm.FilePath);
        Assert.Same(vm.Tabs[0], vm.ActiveTab);
    }

    [Fact]
    public async Task SwitchingTabs_PreservesIndependentZoomAndPageState()
    {
        var vm = CreateVm();
        vm.SetViewport(0, 800, 600);

        await vm.OpenAsync(_pdfs.CreateDistinct("um.pdf", 5));
        vm.SetZoom(1.5, keepAnchor: false);
        vm.GoToPage(2);

        await vm.OpenAsync(_pdfs.CreateDistinct("dois.pdf", 3));
        vm.SetZoom(0.75, keepAnchor: false);
        vm.GoToPage(1);

        vm.ActiveTab = vm.Tabs[0];

        Assert.Equal(1.5, vm.Zoom, 3);
        Assert.Equal(2, vm.CurrentPageIndex);
        Assert.Equal("Página 3 de 5", vm.PageIndicator);

        vm.ActiveTab = vm.Tabs[1];

        Assert.Equal(0.75, vm.Zoom, 3);
        Assert.Equal(1, vm.CurrentPageIndex);
        Assert.Equal("Página 2 de 3", vm.PageIndicator);
    }

    [Fact]
    public async Task CloseTabAsync_WhenActiveTabClosed_ActivatesNeighborAndReturnsToEmptyStateOnLast()
    {
        var vm = CreateVm();
        var pathA = _pdfs.CreateDistinct("a.pdf", 2);
        var pathB = _pdfs.CreateDistinct("b.pdf", 3);

        await vm.OpenAsync(pathA);
        await vm.OpenAsync(pathB);

        Assert.True(await vm.CloseTabAsync(vm.Tabs[1]));
        Assert.Single(vm.Tabs);
        Assert.Equal(pathA, vm.FilePath);
        Assert.True(vm.HasDocument);

        Assert.True(await vm.CloseTabAsync(vm.Tabs[0]));
        Assert.Empty(vm.Tabs);
        Assert.False(vm.HasDocument);
        Assert.Null(vm.ActiveTab);
        Assert.Equal("Quillio", vm.Title);
    }

    [Fact]
    public async Task ConfirmCloseAsync_WithMultipleTabs_WhenCloseActiveTab_ClosesOnlyActiveTabAndKeepsWindowOpen()
    {
        var vm = CreateVm();
        var pathA = _pdfs.CreateDistinct("a.pdf", 2);
        var pathB = _pdfs.CreateDistinct("b.pdf", 3);

        await vm.OpenAsync(pathA);
        await vm.OpenAsync(pathB);

        var promptedCount = 0;
        vm.CloseWindowPrompt = count =>
        {
            promptedCount = count;
            return CloseWindowChoice.CloseActiveTab;
        };

        var shouldCloseWindow = await vm.ConfirmCloseAsync();

        Assert.False(shouldCloseWindow);
        Assert.Equal(2, promptedCount);
        Assert.Single(vm.Tabs);
        Assert.Equal(pathA, vm.FilePath);
    }

    [Fact]
    public async Task ConfirmCloseAsync_WithMultipleTabs_WhenCloseAllTabs_ChecksUnsavedChangesAndAllowsClose()
    {
        var vm = CreateVm();
        var pathA = _pdfs.CreateDistinct("a.pdf", 2);
        var pathB = _pdfs.CreateDistinct("b.pdf", 2);

        await vm.OpenAsync(pathA);
        await vm.Document!.InsertBlankPageAsync(0);
        await vm.OpenAsync(pathB);

        var unsavedPrompts = new List<string>();
        vm.CloseWindowPrompt = _ => CloseWindowChoice.CloseAllTabs;
        vm.UnsavedChangesPrompt = name =>
        {
            unsavedPrompts.Add(name);
            return UnsavedChangesChoice.Save;
        };

        var shouldCloseWindow = await vm.ConfirmCloseAsync();

        Assert.True(shouldCloseWindow);
        Assert.Equal(new[] { "a.pdf" }, unsavedPrompts);
        Assert.False(vm.Tabs[0].HasUnsavedChanges);

        using var reopened = EditableDocument.Open(pathA);
        Assert.Equal(3, reopened.PageCount);
    }

    [Fact]
    public async Task ConfirmCloseAsync_WithMultipleTabs_WhenCanceled_KeepsAllTabsOpen()
    {
        var vm = CreateVm();
        await vm.OpenAsync(_pdfs.CreateDistinct("a.pdf", 2));
        await vm.OpenAsync(_pdfs.CreateDistinct("b.pdf", 2));
        vm.CloseWindowPrompt = _ => CloseWindowChoice.Cancel;

        var shouldCloseWindow = await vm.ConfirmCloseAsync();

        Assert.False(shouldCloseWindow);
        Assert.Equal(2, vm.Tabs.Count);
    }

    [Fact]
    public async Task ConfirmCloseAsync_WithMultipleTabs_WhenCloseAllAndUnsavedCanceled_KeepsWindowOpen()
    {
        var vm = CreateVm();
        await vm.OpenAsync(_pdfs.CreateDistinct("a.pdf", 2));
        await vm.Document!.InsertBlankPageAsync(0);
        await vm.OpenAsync(_pdfs.CreateDistinct("b.pdf", 2));

        vm.CloseWindowPrompt = _ => CloseWindowChoice.CloseAllTabs;
        vm.UnsavedChangesPrompt = _ => UnsavedChangesChoice.Cancel;

        var shouldCloseWindow = await vm.ConfirmCloseAsync();

        Assert.False(shouldCloseWindow);
        Assert.Equal(2, vm.Tabs.Count);
        Assert.True(vm.Tabs[0].HasUnsavedChanges);
    }
}
