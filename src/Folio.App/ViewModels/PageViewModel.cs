using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Folio.App.Infrastructure;
using Folio.Core;

namespace Folio.App.ViewModels;

/// <summary>Quem fornece as imagens das páginas (implementado pelo <see cref="MainViewModel"/>).</summary>
public interface IPageImageProvider
{
    /// <summary>Fator de escala do monitor (1.0 = 96 dpi, 2.0 = 192 dpi).</summary>
    double DpiScale { get; }

    Task<BitmapSource> RenderAsync(int pageIndex, double scale, CancellationToken cancellationToken);
}

/// <summary>
/// Uma página do documento. A imagem da página e a miniatura só são renderizadas enquanto
/// "ativas" (visíveis ou perto do que está visível) e são descartadas ao desativar.
/// </summary>
public sealed class PageViewModel : ObservableObject
{
    /// <summary>Largura das miniaturas, em unidades independentes de dispositivo (1/96").</summary>
    public const double ThumbnailWidth = 120;

    /// <summary>Unidades independentes de dispositivo por ponto de PDF: 100% = tamanho real na tela.</summary>
    public const double DipPerPoint = 96.0 / 72.0;

    private readonly IPageImageProvider _provider;
    private readonly ImageSlot _pageSlot;
    private readonly ImageSlot _thumbnailSlot;
    private double _zoom = 1.0;
    private double _displayWidth;
    private double _displayHeight;
    private ImageSource? _image;
    private ImageSource? _thumbnail;

    public PageViewModel(int index, PdfPageSize size, IPageImageProvider provider)
    {
        Index = index;
        WidthPoints = size.Width;
        HeightPoints = size.Height;
        _provider = provider;
        ThumbnailHeight = ThumbnailWidth * size.Height / size.Width;

        _pageSlot = new ImageSlot(this,
            () => _zoom * DipPerPoint * _provider.DpiScale,
            image => Image = image);
        _thumbnailSlot = new ImageSlot(this,
            () => ThumbnailWidth / WidthPoints * _provider.DpiScale,
            image => Thumbnail = image);

        ApplyZoom(_zoom);
    }

    /// <summary>Posição da página (a partir de zero).</summary>
    public int Index { get; }

    /// <summary>Número exibido ao usuário (a partir de 1).</summary>
    public int Number => Index + 1;

    public double WidthPoints { get; }
    public double HeightPoints { get; }

    /// <summary>Largura da miniatura (propriedade de instância, para poder ser usada em bindings).</summary>
    public double ThumbnailWidthDip => ThumbnailWidth;

    public double ThumbnailHeight { get; }

    /// <summary>Largura da página na tela com o zoom atual, em unidades independentes de dispositivo.</summary>
    public double DisplayWidth { get => _displayWidth; private set => Set(ref _displayWidth, value); }

    public double DisplayHeight { get => _displayHeight; private set => Set(ref _displayHeight, value); }

    /// <summary>Distância do topo do conteúdo até o topo desta página. Definida pelo <see cref="MainViewModel"/>.</summary>
    public double Top { get; set; }

    public ImageSource? Image { get => _image; private set => Set(ref _image, value); }

    public ImageSource? Thumbnail { get => _thumbnail; private set => Set(ref _thumbnail, value); }

    /// <summary>Muda o zoom (1.0 = 100%). Se a página estiver ativa, renderiza de novo após uma pequena pausa.</summary>
    public void ApplyZoom(double zoom)
    {
        _zoom = zoom;
        DisplayWidth = WidthPoints * zoom * DipPerPoint;
        DisplayHeight = HeightPoints * zoom * DipPerPoint;
        _pageSlot.Refresh(delayMilliseconds: 150);
    }

    public void ActivatePage() => _pageSlot.Activate();
    public void DeactivatePage() => _pageSlot.Deactivate();
    public void ActivateThumbnail() => _thumbnailSlot.Activate();
    public void DeactivateThumbnail() => _thumbnailSlot.Deactivate();

    /// <summary>Renderiza de novo o que estiver ativo (por exemplo, depois de mudar o DPI do monitor).</summary>
    public void RefreshImages()
    {
        _pageSlot.Refresh(0);
        _thumbnailSlot.Refresh(0);
    }

    /// <summary>Cancela tudo e libera as imagens. Chamado quando o documento é fechado.</summary>
    public void Shutdown()
    {
        _pageSlot.Deactivate();
        _thumbnailSlot.Deactivate();
    }

    /// <summary>Uma imagem renderizada sob demanda, na escala que o dono pedir.</summary>
    private sealed class ImageSlot
    {
        private readonly PageViewModel _owner;
        private readonly Func<double> _wantedScale;
        private readonly Action<ImageSource?> _setImage;
        private CancellationTokenSource? _cts;
        private double _renderedScale;
        private bool _hasImage;
        private bool _active;

        public ImageSlot(PageViewModel owner, Func<double> wantedScale, Action<ImageSource?> setImage)
        {
            _owner = owner;
            _wantedScale = wantedScale;
            _setImage = setImage;
        }

        public void Activate()
        {
            _active = true;
            Refresh(0);
        }

        public void Deactivate()
        {
            _active = false;
            _cts?.Cancel();
            _cts = null;
            _hasImage = false;
            _renderedScale = 0;
            _setImage(null);
        }

        public void Refresh(int delayMilliseconds)
        {
            if (_active)
                _ = RunAsync(delayMilliseconds);
        }

        private async Task RunAsync(int delayMilliseconds)
        {
            var scale = _wantedScale();
            if (_hasImage && Math.Abs(scale - _renderedScale) < 0.001)
                return;

            _cts?.Cancel();
            var cts = _cts = new CancellationTokenSource();
            var token = cts.Token;

            try
            {
                if (delayMilliseconds > 0)
                    await Task.Delay(delayMilliseconds, token);

                var image = await _owner._provider.RenderAsync(_owner.Index, scale, token);
                token.ThrowIfCancellationRequested();

                _renderedScale = scale;
                _hasImage = true;
                _setImage(image);
            }
            catch (OperationCanceledException)
            {
                // substituída por uma requisição mais nova, ou a página saiu da tela
            }
            catch (ObjectDisposedException)
            {
                // o documento foi fechado enquanto renderizava
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Falha ao renderizar a página {_owner.Number}: {ex}");
            }
        }
    }
}
