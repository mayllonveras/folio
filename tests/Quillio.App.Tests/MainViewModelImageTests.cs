using Quillio.App.ViewModels;

namespace Quillio.App.Tests;

public sealed class MainViewModelImageTests : IDisposable
{
    private readonly TempPdfs _pdfs = new();

    // PNG de 1x1 pixel vermelho
    private static readonly byte[] RedPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    public void Dispose() => _pdfs.Dispose();

    [Fact]
    public async Task BeginInsertImageFromFileAsync_PlacesImageCenteredAndScaledToCurrentPage()
    {
        using var vm = new MainViewModel();
        await vm.OpenAsync(_pdfs.Create("a.pdf", (200, 300), (200, 300)));
        vm.GoToPage(1);

        // Imagem grande (800x400 px -> proporção 2:1) deve ser reduzida para caber em 60% da página (120x60 pt).
        vm.PickImageFromFile = () => new PendingImageData(RedPng, PreviewImage: null, PixelWidth: 800, PixelHeight: 400);

        Assert.True(await vm.BeginInsertImageFromFileAsync());

        Assert.True(vm.HasPendingImage);
        Assert.True(vm.HasUnsavedChanges);
        Assert.False(vm.Pages[0].HasPendingImage);
        Assert.True(vm.Pages[1].HasPendingImage);

        var pending = vm.PendingImage!;
        Assert.Equal(1, pending.PageIndex);
        Assert.Equal(120, pending.Width, 1);
        Assert.Equal(60, pending.Height, 1);
        Assert.Equal(40, pending.Left, 1);
    }

    [Fact]
    public async Task BeginInsertImageFromClipboardAsync_NotifiesWhenEmptyAndPlacesWhenPresent()
    {
        using var vm = new MainViewModel();
        await vm.OpenAsync(_pdfs.Create("a.pdf", (200, 300)));

        string? status = null;
        vm.StatusNotificationRequested += msg => status = msg;
        vm.ReadImageFromClipboard = () => null;

        Assert.False(await vm.BeginInsertImageFromClipboardAsync());
        Assert.False(vm.HasPendingImage);
        Assert.False(string.IsNullOrWhiteSpace(status));

        vm.ReadImageFromClipboard = () => new PendingImageData(RedPng, PreviewImage: null, PixelWidth: 96, PixelHeight: 96);
        Assert.True(await vm.BeginInsertImageFromClipboardAsync());
        Assert.True(vm.HasPendingImage);
        Assert.Equal(72, vm.PendingImage!.Width, 1);
        Assert.Equal(72, vm.PendingImage.Height, 1);
    }

    [Fact]
    public async Task MoveAndResizePendingImage_ClampToPageAndPreserveAspectRatio()
    {
        using var vm = new MainViewModel();
        await vm.OpenAsync(_pdfs.Create("a.pdf", (200, 300)));
        await vm.BeginPlaceImageAsync(new PendingImageData(RedPng, PreviewImage: null, PixelWidth: 192, PixelHeight: 96));

        var pending = vm.PendingImage!;
        Assert.Equal(2.0, pending.AspectRatio, 3);

        vm.MovePendingImage(-20, 500, isDragging: true);
        Assert.Equal(0, pending.Left);
        Assert.Equal(300 - pending.Height, pending.Top, 3);

        vm.MovePendingImage(20, 40, isDragging: false);
        vm.ResizePendingImage(AreaResizeCorner.BottomRight, currentXPoints: 120, currentYPoints: 60, isDragging: true);
        Assert.Equal(20, pending.Left, 3);
        Assert.Equal(40, pending.Top, 3);
        Assert.Equal(100, pending.Width, 3);
        Assert.Equal(50, pending.Height, 3);

        vm.FinishPendingImageGesture();
        Assert.False(pending.IsDragging);
        Assert.True(pending.ShowActionBar);
    }

    [Fact]
    public async Task CommitAndCancelPendingImage_UpdateDocumentAndSupportUndo()
    {
        using var vm = new MainViewModel();
        await vm.OpenAsync(_pdfs.Create("a.pdf", (200, 300)));

        await vm.BeginPlaceImageAsync(new PendingImageData(RedPng, PreviewImage: null, PixelWidth: 96, PixelHeight: 96));
        Assert.True(vm.HasUnsavedChanges);
        vm.CancelPendingImage();
        Assert.False(vm.HasPendingImage);
        Assert.False(vm.HasUnsavedChanges);

        await vm.BeginPlaceImageAsync(new PendingImageData(RedPng, PreviewImage: null, PixelWidth: 96, PixelHeight: 96));
        var committed = await vm.CommitPendingImageAsync();

        Assert.True(committed);
        Assert.False(vm.HasPendingImage);
        Assert.False(vm.Pages[0].HasPendingImage);
        Assert.True(vm.HasUnsavedChanges);
        Assert.True(vm.CanUndo);

        Assert.True(await vm.UndoAsync());
        Assert.False(vm.HasUnsavedChanges);

        Assert.True(await vm.RedoAsync());
        Assert.True(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task SaveAndClosePrompt_CommitPendingImageBeforeSaving()
    {
        using var vm = new MainViewModel();
        var path = _pdfs.Create("a.pdf", (200, 300));
        await vm.OpenAsync(path);

        await vm.BeginPlaceImageAsync(new PendingImageData(RedPng, PreviewImage: null, PixelWidth: 96, PixelHeight: 96));
        Assert.True(vm.HasUnsavedChanges);
        Assert.False(vm.CanUndo);

        vm.UnsavedChangesPrompt = _ => UnsavedChangesChoice.Save;
        Assert.True(await vm.ConfirmCloseAsync());

        Assert.False(vm.HasPendingImage);
        Assert.False(vm.HasUnsavedChanges);
        Assert.True(vm.CanUndo);
    }

    [Fact]
    public async Task BeginPlaceImageAsync_CommitsPreviousPendingImageBeforePlacingNewOne()
    {
        using var vm = new MainViewModel();
        await vm.OpenAsync(_pdfs.Create("a.pdf", (200, 300)));

        await vm.BeginPlaceImageAsync(new PendingImageData(RedPng, PreviewImage: null, PixelWidth: 96, PixelHeight: 96));
        Assert.False(vm.CanUndo);

        await vm.BeginPlaceImageAsync(new PendingImageData(RedPng, PreviewImage: null, PixelWidth: 48, PixelHeight: 48));
        Assert.True(vm.CanUndo); // A primeira imagem foi gravada no histórico antes da segunda entrar.
        Assert.True(vm.HasPendingImage);
        Assert.Equal(36, vm.PendingImage!.Width, 1);
    }
}
