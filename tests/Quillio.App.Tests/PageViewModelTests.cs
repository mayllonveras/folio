using Quillio.App.ViewModels;
using Quillio.Core;

namespace Quillio.App.Tests;

public sealed class PageViewModelTests
{
    private static readonly PdfPageSize Size = new(600, 800);

    [Fact]
    public void ActivatePage_RendersWithItsIndexAndShowsTheImage()
    {
        var provider = new FakeImageProvider();
        var page = new PageViewModel(5, Size, provider);

        page.ActivatePage();

        Assert.True(Wait.Until(() => provider.Requests.Count == 1));
        Assert.Equal(5, provider.Requests[0].PageIndex);

        var image = FakeImageProvider.NewImage();
        provider.Requests[0].Result.SetResult(image);

        Assert.True(Wait.Until(() => ReferenceEquals(page.Image, image)));
    }

    [Fact]
    public void SetIndex_WhileAFirstRenderIsPending_DiscardsItAndRendersAgainWithTheNewIndex()
    {
        var provider = new FakeImageProvider();
        var page = new PageViewModel(5, Size, provider);
        page.ActivatePage();
        Assert.True(Wait.Until(() => provider.Requests.Count == 1));

        page.SetIndex(4); // uma página acima foi removida
        var stale = FakeImageProvider.NewImage();
        provider.Requests[0].Result.SetResult(stale);

        Assert.True(Wait.Until(() => provider.Requests.Count == 2));
        Assert.Equal(4, provider.Requests[1].PageIndex);
        Assert.NotSame(stale, page.Image);

        var fresh = FakeImageProvider.NewImage();
        provider.Requests[1].Result.SetResult(fresh);
        Assert.True(Wait.Until(() => ReferenceEquals(page.Image, fresh)));
    }

    [Fact]
    public void SetIndex_WhileARerenderForANewZoomIsPending_DoesNotShowTheOldIndexImage()
    {
        // Corrida: a página já tem imagem, o zoom muda e dispara uma nova renderização; antes de ela terminar,
        // uma edição reindexa a página. A renderização antiga foi pedida com o índice antigo e, ao terminar,
        // pegaria o conteúdo de outra página do documento já editado.
        var provider = new FakeImageProvider();
        var page = new PageViewModel(5, Size, provider);
        page.ActivatePage();
        Assert.True(Wait.Until(() => provider.Requests.Count == 1));
        var first = FakeImageProvider.NewImage();
        provider.Requests[0].Result.SetResult(first);
        Assert.True(Wait.Until(() => ReferenceEquals(page.Image, first)));

        page.ApplyZoom(2.0); // re-renderização no novo zoom, depois de uma pequena pausa
        Assert.True(Wait.Until(() => provider.Requests.Count == 2));
        Assert.Equal(5, provider.Requests[1].PageIndex);

        page.SetIndex(4);
        var stale = FakeImageProvider.NewImage();
        provider.Requests[1].Result.SetResult(stale); // termina tarde, com o índice antigo

        // Espera o suficiente para o resultado atrasado ser (indevidamente) aplicado, se for o caso.
        Wait.Until(() => ReferenceEquals(page.Image, stale) || provider.Requests.Count >= 3, 1000);

        Assert.NotSame(stale, page.Image);
        Assert.True(Wait.Until(() => provider.Requests.Count == 3));
        Assert.Equal(4, provider.Requests[2].PageIndex);
        Assert.Equal(provider.Requests[1].Scale, provider.Requests[2].Scale, 3);

        var fresh = FakeImageProvider.NewImage();
        provider.Requests[2].Result.SetResult(fresh);
        Assert.True(Wait.Until(() => ReferenceEquals(page.Image, fresh)));
    }

    [Fact]
    public void SetIndex_WithTheImageAlreadyRendered_KeepsItWithoutRenderingAgain()
    {
        var provider = new FakeImageProvider();
        var page = new PageViewModel(5, Size, provider);
        page.ActivatePage();
        Assert.True(Wait.Until(() => provider.Requests.Count == 1));
        var image = FakeImageProvider.NewImage();
        provider.Requests[0].Result.SetResult(image);
        Assert.True(Wait.Until(() => ReferenceEquals(page.Image, image)));

        page.SetIndex(4);
        Thread.Sleep(300);

        Assert.Same(image, page.Image);
        Assert.Single(provider.Requests); // a imagem já pronta continua valendo: o conteúdo da página não mudou
        Assert.Equal(5, page.Number);
    }

    [Fact]
    public void UpdatePage_InvalidatesTheImageAndRendersAgainWithTheNewSize()
    {
        var provider = new FakeImageProvider();
        var page = new PageViewModel(2, Size, provider);
        page.ActivatePage();
        Assert.True(Wait.Until(() => provider.Requests.Count == 1));
        provider.Requests[0].Result.SetResult(FakeImageProvider.NewImage());
        Assert.True(Wait.Until(() => page.Image is not null));

        page.UpdatePage(2, new PdfPageSize(800, 600), 1.0); // por exemplo, depois de girar a página

        Assert.True(Wait.Until(() => provider.Requests.Count == 2));
        Assert.Equal(800, page.WidthPoints);
        Assert.Equal(600, page.HeightPoints);
    }
}
