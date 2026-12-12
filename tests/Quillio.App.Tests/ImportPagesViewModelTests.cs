using Quillio.App.ViewModels;
using Quillio.Core;

namespace Quillio.App.Tests;

public sealed class ImportPagesViewModelTests
{
    private static ImportPagesViewModel Create(
        int sourcePages = 4,
        int targetPages = 5,
        int defaultInsertIndex = 2)
    {
        var sizes = Enumerable.Range(0, sourcePages)
            .Select(i => new PdfPageSize(200 + i * 10, 300))
            .ToArray();
        return new ImportPagesViewModel("origem.pdf", sizes, new FakeImageProvider(), targetPages, defaultInsertIndex);
    }

    [Fact]
    public void Opening_SelectsAllSourcePagesByDefault()
    {
        using var vm = Create(sourcePages: 3);

        Assert.Equal(3, vm.SourcePages.Count);
        Assert.Equal(3, vm.SelectedSourcePageCount);
        Assert.True(vm.CanConfirm);
        Assert.Equal(new[] { 0, 1, 2 }, vm.SelectedSourcePageIndexes);
        Assert.Equal("Inserir 3 páginas", vm.ConfirmButtonText);
    }

    [Fact]
    public void ClearAndSelectAll_UpdateSelectionCountAndIndexes()
    {
        using var vm = Create(sourcePages: 4);

        vm.ClearSelection();
        Assert.Equal(0, vm.SelectedSourcePageCount);
        Assert.False(vm.CanConfirm);
        Assert.Empty(vm.SelectedSourcePageIndexes);
        Assert.Equal("Inserir", vm.ConfirmButtonText);

        vm.SourcePages[3].IsSelected = true;
        vm.SourcePages[1].IsSelected = true;
        Assert.Equal(2, vm.SelectedSourcePageCount);
        Assert.True(vm.CanConfirm);
        Assert.Equal(new[] { 1, 3 }, vm.SelectedSourcePageIndexes);
        Assert.Equal("Inserir 2 páginas", vm.ConfirmButtonText);

        vm.SelectAll();
        Assert.Equal(4, vm.SelectedSourcePageCount);
        Assert.Equal(new[] { 0, 1, 2, 3 }, vm.SelectedSourcePageIndexes);
    }

    [Theory]
    [InlineData(0, 5, InsertPositionMode.AtStart, 1, 0)]
    [InlineData(2, 5, InsertPositionMode.AfterPage, 2, 2)]
    [InlineData(5, 5, InsertPositionMode.AtEnd, 5, 5)]
    public void DefaultInsertIndex_MapsToExpectedPositionModeAndIndex(
        int defaultIndex,
        int targetPages,
        InsertPositionMode expectedMode,
        int expectedAnchor,
        int expectedResolvedIndex)
    {
        using var vm = Create(targetPages: targetPages, defaultInsertIndex: defaultIndex);

        Assert.Equal(expectedMode, vm.PositionMode);
        Assert.Equal(expectedAnchor, vm.AnchorPageNumber);
        Assert.Equal(expectedResolvedIndex, vm.ResolveInsertIndex());
    }

    [Fact]
    public void ChangingPositionModeAndAnchorPage_ResolvesExactTargetIndex()
    {
        using var vm = Create(targetPages: 5, defaultInsertIndex: 2);

        vm.PositionMode = InsertPositionMode.BeforePage;
        vm.AnchorPageNumber = 1;
        Assert.True(vm.NeedsAnchorPage);
        Assert.Equal(0, vm.ResolveInsertIndex());

        vm.AnchorPageNumber = 4;
        Assert.Equal(3, vm.ResolveInsertIndex());

        vm.PositionMode = InsertPositionMode.AfterPage;
        vm.AnchorPageNumber = 4;
        Assert.Equal(4, vm.ResolveInsertIndex());

        vm.PositionMode = InsertPositionMode.AtStart;
        Assert.False(vm.NeedsAnchorPage);
        Assert.Equal(0, vm.ResolveInsertIndex());

        vm.PositionMode = InsertPositionMode.AtEnd;
        Assert.False(vm.NeedsAnchorPage);
        Assert.Equal(5, vm.ResolveInsertIndex());
    }
}
