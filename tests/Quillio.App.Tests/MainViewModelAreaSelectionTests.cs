using System.Windows.Media.Imaging;
using Quillio.App.ViewModels;

namespace Quillio.App.Tests;

public sealed class MainViewModelAreaSelectionTests : IDisposable
{
    private readonly TempPdfs _pdfs = new();

    public void Dispose() => _pdfs.Dispose();

    [Fact]
    public async Task ToggleAreaSelectionMode_IsMutuallyExclusiveWithAnnotationModeAndClearsOnExit()
    {
        using var vm = new MainViewModel();
        await vm.OpenAsync(_pdfs.Create("a.pdf", (200, 300)));

        vm.IsAnnotationMode = true;
        Assert.True(vm.IsAnnotationMode);
        Assert.False(vm.IsAreaSelectionMode);

        vm.IsAreaSelectionMode = true;
        Assert.True(vm.IsAreaSelectionMode);
        Assert.True(vm.IsAreaSelectionActive);
        Assert.False(vm.IsAnnotationMode);

        vm.UpdateAreaSelection(0, 10, 20, 80, 60, isDragging: false);
        Assert.True(vm.HasAreaSelection);
        Assert.True(vm.Pages[0].HasAreaSelection);

        vm.IsAreaSelectionMode = false;
        Assert.False(vm.HasAreaSelection);
        Assert.False(vm.Pages[0].HasAreaSelection);
    }

    [Fact]
    public async Task UpdateAreaSelection_ClampsToPageBoundsAndOnlyOnePageSelectedAtATime()
    {
        using var vm = new MainViewModel();
        await vm.OpenAsync(_pdfs.Create("a.pdf", (200, 300), (200, 300)));
        vm.IsAreaSelectionMode = true;

        vm.UpdateAreaSelection(0, -10, -5, 250, 350, isDragging: true);
        Assert.NotNull(vm.AreaSelection);
        Assert.Equal(0, vm.AreaSelection!.Left);
        Assert.Equal(0, vm.AreaSelection.Top);
        Assert.Equal(200, vm.AreaSelection.Width);
        Assert.Equal(300, vm.AreaSelection.Height);

        vm.UpdateAreaSelection(1, 20, 30, 50, 40, isDragging: false);
        Assert.False(vm.Pages[0].HasAreaSelection);
        Assert.True(vm.Pages[1].HasAreaSelection);
        Assert.Equal(1, vm.AreaSelection!.PageIndex);
    }

    [Fact]
    public async Task FinishAreaSelection_DiscardsTinyClicksAndKeepsRealSelections()
    {
        using var vm = new MainViewModel();
        await vm.OpenAsync(_pdfs.Create("a.pdf", (200, 300)));
        vm.SetZoom(1.0, keepAnchor: false);
        vm.IsAreaSelectionMode = true;

        vm.UpdateAreaSelection(0, 10, 10, 1, 1, isDragging: true);
        vm.FinishAreaSelection();
        Assert.False(vm.HasAreaSelection);

        vm.UpdateAreaSelection(0, 10, 10, 60, 40, isDragging: true);
        vm.FinishAreaSelection();
        Assert.True(vm.HasAreaSelection);
        Assert.False(vm.AreaSelection!.IsDragging);
        Assert.True(vm.AreaSelection.ShowActionBar);
    }

    [Fact]
    public async Task AreaSelection_ScalesWithZoomAndUpdatesActionBarPosition()
    {
        using var vm = new MainViewModel();
        await vm.OpenAsync(_pdfs.Create("a.pdf", (200, 300)));
        vm.SetZoom(1.5, keepAnchor: false);
        vm.IsAreaSelectionMode = true;

        vm.UpdateAreaSelection(0, 10, 20, 40, 30, isDragging: false);
        var selection = vm.AreaSelection!;
        Assert.Equal(10 * 1.5 * PageViewModel.DipPerPoint, selection.DisplayLeft, 3);
        Assert.Equal(20 * 1.5 * PageViewModel.DipPerPoint, selection.DisplayTop, 3);
        Assert.Equal(40 * 1.5 * PageViewModel.DipPerPoint, selection.DisplayWidth, 3);
        Assert.Equal(30 * 1.5 * PageViewModel.DipPerPoint, selection.DisplayHeight, 3);
        Assert.True(selection.ActionBarTop > selection.DisplayTop + selection.DisplayHeight);

        // Perto do rodapé da página, a barra flutuante sobe para cima da seleção.
        vm.UpdateAreaSelection(0, 10, 260, 40, 35, isDragging: false);
        Assert.True(selection.ActionBarTop < selection.DisplayTop);
    }

    [Fact]
    public async Task CopySelectedAreaAsync_RendersHighResCroppedBitmapAndNotifies()
    {
        using var vm = new MainViewModel();
        await vm.OpenAsync(_pdfs.Create("a.pdf", (200, 300)));
        vm.IsAreaSelectionMode = true;
        vm.UpdateAreaSelection(0, 0, 0, 40, 30, isDragging: false);

        BitmapSource? copied = null;
        string? status = null;
        vm.CopyImageToClipboard = bmp => copied = bmp;
        vm.StatusNotificationRequested += msg => status = msg;

        var ok = await vm.CopySelectedAreaAsync();

        Assert.True(ok);
        Assert.NotNull(copied);
        var expectedWidth = (int)Math.Round(40 * (MainViewModel.AreaCopyMinDpi / 72.0));
        var expectedHeight = (int)Math.Round(30 * (MainViewModel.AreaCopyMinDpi / 72.0));
        Assert.InRange(copied!.PixelWidth, expectedWidth - 1, expectedWidth + 1);
        Assert.InRange(copied.PixelHeight, expectedHeight - 1, expectedHeight + 1);
        Assert.False(string.IsNullOrWhiteSpace(status));
        Assert.False(vm.HasAreaSelection);
        Assert.Null(vm.AreaSelection);
    }

    [Fact]
    public async Task AreaSelection_WithoutToggleMode_ActivatesWhileSelectionExistsAndClearsOnCopy()
    {
        using var vm = new MainViewModel();
        await vm.OpenAsync(_pdfs.Create("a.pdf", (200, 300)));
        Assert.False(vm.IsAreaSelectionMode);
        Assert.False(vm.IsAreaSelectionActive);

        vm.UpdateAreaSelection(0, 10, 20, 40, 30, isDragging: false);
        Assert.False(vm.IsAreaSelectionMode);
        Assert.True(vm.HasAreaSelection);
        Assert.True(vm.IsAreaSelectionActive);

        vm.CopyImageToClipboard = _ => { };
        var ok = await vm.CopySelectedAreaAsync();

        Assert.True(ok);
        Assert.False(vm.HasAreaSelection);
        Assert.False(vm.IsAreaSelectionActive);
    }

    [Fact]
    public async Task ResizeAreaSelection_AdjustsFromAnyCornerAndKeepsOppositeCornerFixed()
    {
        using var vm = new MainViewModel();
        await vm.OpenAsync(_pdfs.Create("a.pdf", (300, 400)));
        vm.SetZoom(1.0, keepAnchor: false);
        vm.IsAreaSelectionMode = true;

        vm.UpdateAreaSelection(0, 50, 60, 100, 80, isDragging: false);
        var (anchorX, anchorY) = MainViewModel.GetOppositeCorner(vm.AreaSelection!, AreaResizeCorner.TopLeft);
        Assert.Equal(150, anchorX);
        Assert.Equal(140, anchorY);

        vm.ResizeAreaSelection(0, anchorX, anchorY, 20, 30, isDragging: true);
        Assert.Equal(20, vm.AreaSelection!.Left);
        Assert.Equal(30, vm.AreaSelection.Top);
        Assert.Equal(130, vm.AreaSelection.Width);
        Assert.Equal(110, vm.AreaSelection.Height);
        Assert.False(vm.AreaSelection.ShowActionBar);
        Assert.True(vm.AreaSelection.ShowHandles);

        // Arrastar o canto além do canto oposto inverte a seleção sem quebrar.
        vm.ResizeAreaSelection(0, anchorX, anchorY, 200, 180, isDragging: false);
        Assert.Equal(150, vm.AreaSelection.Left);
        Assert.Equal(140, vm.AreaSelection.Top);
        Assert.Equal(50, vm.AreaSelection.Width);
        Assert.Equal(40, vm.AreaSelection.Height);
    }

    [Fact]
    public async Task ActionBar_MovesAboveOrToSideWhenNearBottomOfApplicationViewport()
    {
        using var vm = new MainViewModel();
        await vm.OpenAsync(_pdfs.Create("a.pdf", (400, 600)));
        vm.SetZoom(1.0, keepAnchor: false);
        // Viewport de 300 DIPs de altura: página tem 800 DIPs (600 pt * 96/72), então há muita página abaixo da janela.
        vm.SetViewport(0, 600, 300);
        vm.IsAreaSelectionMode = true;

        // Seleção perto da base da janela (y = 180..210 pt => 240..280 DIPs; base da janela = 300 DIPs):
        // não cabe abaixo (280 + 6 + 32 = 318 > 296), então deve ir para cima da seleção.
        vm.UpdateAreaSelection(0, 20, 180, 60, 30, isDragging: false);
        var selection = vm.AreaSelection!;
        Assert.True(selection.ActionBarTop < selection.DisplayTop);

        // Quando o usuário rola para baixo, passa a caber abaixo da seleção.
        vm.SetViewport(100, 600, 300);
        Assert.True(selection.ActionBarTop > selection.DisplayTop + selection.DisplayHeight);

        // Seleção que ocupa quase toda a altura visível (y = 85..285 DIPs numa janela de 100..400 DIPs):
        // não cabe nem abaixo nem acima, então vai para a lateral direita.
        vm.SetViewport(100, 600, 240);
        vm.UpdateAreaSelection(0, 20, 75, 60, 170, isDragging: false);
        Assert.True(selection.ActionBarLeft > selection.DisplayLeft + selection.DisplayWidth);
    }
}
