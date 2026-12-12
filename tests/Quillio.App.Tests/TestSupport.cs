using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Quillio.App.ViewModels;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Quillio.App.Tests;

/// <summary>Cria PDFs pequenos para os testes, sem fontes.</summary>
internal sealed class TempPdfs : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "quillio-app-tests-" + Guid.NewGuid().ToString("N"));

    public TempPdfs() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { /* arquivo ainda em uso: o sistema limpa depois */ }
    }

    /// <summary>Um PDF com uma página por tamanho informado, em pontos.</summary>
    public string Create(string name, params (double Width, double Height)[] pages)
    {
        var document = new PdfDocument();
        foreach (var (width, height) in pages)
        {
            var page = document.AddPage();
            page.Width = XUnit.FromPoint(width);
            page.Height = XUnit.FromPoint(height);
            using var graphics = XGraphics.FromPdfPage(page);
            graphics.DrawRectangle(XBrushes.Red, new XRect(0, 0, 50, 50));
        }

        var path = Path.Combine(_dir, name);
        document.Save(path);
        return path;
    }

    /// <summary>Um PDF de <paramref name="count"/> páginas em que cada página tem uma largura diferente (100, 110, 120...).</summary>
    public string CreateDistinct(string name, int count)
        => Create(name, Enumerable.Range(0, count).Select(i => (100.0 + i * 10, 200.0)).ToArray());
}

/// <summary>Provedor de imagens controlado pelo teste: cada pedido fica pendente até o teste completá-lo.</summary>
internal sealed class FakeImageProvider : IPageImageProvider
{
    public sealed record Request(int PageIndex, double Scale, CancellationToken Token)
    {
        public TaskCompletionSource<BitmapSource> Result { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly ConcurrentQueue<Request> _requests = new();

    public double DpiScale => 1.0;

    public IReadOnlyList<Request> Requests => _requests.ToArray();

    public Task<BitmapSource> RenderAsync(int pageIndex, double scale, CancellationToken cancellationToken)
    {
        var request = new Request(pageIndex, scale, cancellationToken);
        _requests.Enqueue(request);
        return request.Result.Task;
    }

    /// <summary>Uma imagem de 1x1 pixel, congelada, usada só para distinguir uma imagem da outra.</summary>
    public static BitmapSource NewImage()
    {
        var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgr32, null, new byte[4], 4);
        bitmap.Freeze();
        return bitmap;
    }
}

internal static class Wait
{
    /// <summary>Espera a condição ficar verdadeira (as renderizações terminam em outras threads).</summary>
    public static bool Until(Func<bool> condition, int timeoutMilliseconds = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(10);
        }

        return condition();
    }
}
