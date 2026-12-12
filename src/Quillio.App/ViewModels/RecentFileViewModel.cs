using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Quillio.App.Infrastructure;
using Quillio.Core;

namespace Quillio.App.ViewModels;

/// <summary>
/// Representa um PDF aberto recentemente na tela inicial, com miniatura da primeira página
/// carregada sob demanda fora da thread da interface.
/// </summary>
public sealed class RecentFileViewModel : ObservableObject
{
    public const double MaxThumbnailWidth = 128;
    public const double MaxThumbnailHeight = 146;

    private ImageSource? _thumbnail;
    private int? _pageCount;
    private bool _thumbnailLoaded;

    public RecentFileViewModel(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = filePath;
    }

    public string FilePath { get; }

    public string FileName => Path.GetFileName(FilePath);

    public string DirectoryPath => Path.GetDirectoryName(FilePath) ?? "";

    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        private set
        {
            if (!Set(ref _thumbnail, value)) return;
            Raise(nameof(HasThumbnail));
        }
    }

    public bool HasThumbnail => _thumbnail is not null;

    public int? PageCount
    {
        get => _pageCount;
        private set
        {
            if (!Set(ref _pageCount, value)) return;
            Raise(nameof(Subtitle));
        }
    }

    public string Subtitle
    {
        get
        {
            if (_pageCount is { } count)
                return count == 1 ? "1 página" : $"{count} páginas";

            var folder = Path.GetFileName(DirectoryPath);
            return string.IsNullOrEmpty(folder) ? DirectoryPath : folder;
        }
    }

    /// <summary>
    /// Renderiza a miniatura da primeira página fora da thread da interface.
    /// Se o arquivo não puder ser aberto (ex.: protegido por senha ou removido), mantém o ícone padrão.
    /// </summary>
    public async Task LoadThumbnailAsync(double dpiScale, CancellationToken cancellationToken = default)
    {
        if (_thumbnailLoaded || cancellationToken.IsCancellationRequested)
            return;

        var effectiveDpi = dpiScale > 0 ? dpiScale : 1.0;

        try
        {
            var result = await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                using var renderer = PdfRenderer.Open(FilePath);
                if (renderer.PageCount == 0)
                    return (0, (BitmapSource?)null);

                var size = renderer.PageSizes[0];
                var scale = Math.Min(MaxThumbnailWidth / size.Width, MaxThumbnailHeight / size.Height) * effectiveDpi;
                if (!(scale > 0))
                    return (renderer.PageCount, (BitmapSource?)null);

                cancellationToken.ThrowIfCancellationRequested();
                var rendered = renderer.Render(0, scale);
                var bitmap = BitmapSource.Create(
                    rendered.PixelWidth,
                    rendered.PixelHeight,
                    96,
                    96,
                    PixelFormats.Bgr32,
                    null,
                    rendered.Bgra,
                    rendered.Stride);
                bitmap.Freeze();
                return (renderer.PageCount, bitmap);
            }, cancellationToken);

            if (cancellationToken.IsCancellationRequested)
                return;

            PageCount = result.Item1;
            Thumbnail = result.Item2;
            _thumbnailLoaded = true;
        }
        catch (OperationCanceledException)
        {
            // Cancelado porque o usuário abriu um documento ou fechou a janela.
        }
        catch (Exception ex) when (ex is PdfOpenException or IOException or UnauthorizedAccessException)
        {
            // Arquivo protegido por senha, corrompido ou inacessível: mantém o placeholder limpo.
            _thumbnailLoaded = true;
        }
    }
}
