using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Quillio.App.Infrastructure;
using Quillio.App.Services;
using Quillio.Core;

namespace Quillio.App.ViewModels;

/// <summary>Onde as páginas importadas serão inseridas no documento atual.</summary>
public enum InsertPositionMode
{
    AfterPage,
    BeforePage,
    AtStart,
    AtEnd,
}

public sealed record InsertPositionOption(InsertPositionMode Mode, string Label);

/// <summary>
/// Estado do diálogo de importação: mostra as miniaturas do PDF de origem, permite selecionar quais
/// páginas inserir e escolher em qual posição do documento atual elas entrarão.
/// </summary>
public sealed class ImportPagesViewModel : ObservableObject, IPageImageProvider, IDisposable
{
    private readonly EditableDocument? _sourceDocument;
    private readonly IPageImageProvider _imageProvider;
    private readonly int _targetPageCount;
    private double _dpiScale = 1.0;
    private InsertPositionMode _positionMode;
    private int _anchorPageNumber;
    private bool _disposed;

    public ImportPagesViewModel(
        string sourceName,
        IReadOnlyList<PdfPageSize> sourcePageSizes,
        IPageImageProvider imageProvider,
        int targetPageCount,
        int defaultInsertIndex)
        : this(sourceDocument: null, sourceName, sourcePageSizes, imageProvider, targetPageCount, defaultInsertIndex)
    {
    }

    private ImportPagesViewModel(
        EditableDocument? sourceDocument,
        string sourceName,
        IReadOnlyList<PdfPageSize> sourcePageSizes,
        IPageImageProvider imageProvider,
        int targetPageCount,
        int defaultInsertIndex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
        ArgumentNullException.ThrowIfNull(sourcePageSizes);
        ArgumentNullException.ThrowIfNull(imageProvider);
        ArgumentOutOfRangeException.ThrowIfLessThan(targetPageCount, 1);

        _sourceDocument = sourceDocument;
        _imageProvider = imageProvider;
        _dpiScale = imageProvider.DpiScale;
        _targetPageCount = targetPageCount;
        SourceName = sourceName;
        TargetPageNumbers = Enumerable.Range(1, targetPageCount).ToArray();

        PositionOptions = new[]
        {
            new InsertPositionOption(InsertPositionMode.AfterPage, "Depois da página"),
            new InsertPositionOption(InsertPositionMode.BeforePage, "Antes da página"),
            new InsertPositionOption(InsertPositionMode.AtStart, "No início do documento"),
            new InsertPositionOption(InsertPositionMode.AtEnd, "No final do documento"),
        };

        if (defaultInsertIndex <= 0)
        {
            _positionMode = InsertPositionMode.AtStart;
            _anchorPageNumber = 1;
        }
        else if (defaultInsertIndex >= targetPageCount)
        {
            _positionMode = InsertPositionMode.AtEnd;
            _anchorPageNumber = targetPageCount;
        }
        else
        {
            _positionMode = InsertPositionMode.AfterPage;
            _anchorPageNumber = defaultInsertIndex;
        }

        for (var i = 0; i < sourcePageSizes.Count; i++)
        {
            var page = new PageViewModel(i, sourcePageSizes[i], this) { IsSelected = true };
            page.PropertyChanged += OnSourcePagePropertyChanged;
            SourcePages.Add(page);
        }

        SelectAllCommand = new RelayCommand(SelectAll, () => SelectedSourcePageCount < SourcePages.Count);
        ClearSelectionCommand = new RelayCommand(ClearSelection, () => SelectedSourcePageCount > 0);
    }

    /// <summary>
    /// Abre o PDF de origem em memória (somente leitura) para exibir suas miniaturas.
    /// Lança <see cref="PdfOpenException"/> se o arquivo estiver corrompido ou protegido por senha.
    /// </summary>
    public static ImportPagesViewModel Open(
        string sourcePath,
        int targetPageCount,
        int defaultInsertIndex,
        double dpiScale = 1.0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);

        var sourceDocument = EditableDocument.Open(sourcePath);
        try
        {
            var renderer = new PageImageRenderer(sourceDocument);
            var provider = new RendererImageProvider(renderer, dpiScale);
            return new ImportPagesViewModel(
                sourceDocument,
                Path.GetFileName(sourcePath),
                sourceDocument.PageSizes,
                provider,
                targetPageCount,
                defaultInsertIndex);
        }
        catch
        {
            sourceDocument.Dispose();
            throw;
        }
    }

    public string SourceName { get; }

    public string Heading => $"Inserir páginas de \"{SourceName}\"";

    public ObservableCollection<PageViewModel> SourcePages { get; } = new();

    public IReadOnlyList<InsertPositionOption> PositionOptions { get; }

    public IReadOnlyList<int> TargetPageNumbers { get; }

    public ICommand SelectAllCommand { get; }

    public ICommand ClearSelectionCommand { get; }

    public int SelectedSourcePageCount => SourcePages.Count(p => p.IsSelected);

    public bool CanConfirm => SelectedSourcePageCount > 0;

    public string SelectionSummary => SelectedSourcePageCount switch
    {
        0 => $"Nenhuma de {SourcePages.Count} páginas selecionada",
        1 => $"1 de {SourcePages.Count} página(s) selecionada",
        _ => $"{SelectedSourcePageCount} de {SourcePages.Count} páginas selecionadas",
    };

    public string ConfirmButtonText => SelectedSourcePageCount switch
    {
        0 => "Inserir",
        1 => "Inserir 1 página",
        _ => $"Inserir {SelectedSourcePageCount} páginas",
    };

    public InsertPositionMode PositionMode
    {
        get => _positionMode;
        set
        {
            if (!Set(ref _positionMode, value)) return;
            Raise(nameof(NeedsAnchorPage));
            Raise(nameof(DestinationSummary));
        }
    }

    public int AnchorPageNumber
    {
        get => _anchorPageNumber;
        set
        {
            var clamped = Math.Clamp(value, 1, _targetPageCount);
            if (!Set(ref _anchorPageNumber, clamped)) return;
            Raise(nameof(DestinationSummary));
        }
    }

    public bool NeedsAnchorPage => _positionMode is InsertPositionMode.BeforePage or InsertPositionMode.AfterPage;

    public string DestinationSummary => _positionMode switch
    {
        InsertPositionMode.AtStart => "Será inserido no início do documento.",
        InsertPositionMode.AtEnd => "Será inserido no final do documento.",
        InsertPositionMode.BeforePage => $"Será inserido antes da página {AnchorPageNumber}.",
        InsertPositionMode.AfterPage => $"Será inserido depois da página {AnchorPageNumber}.",
        _ => string.Empty,
    };

    public IReadOnlyList<int> SelectedSourcePageIndexes
        => SourcePages.Where(p => p.IsSelected).Select(p => p.Index).ToArray();

    public int ResolveInsertIndex() => _positionMode switch
    {
        InsertPositionMode.AtStart => 0,
        InsertPositionMode.AtEnd => _targetPageCount,
        InsertPositionMode.BeforePage => Math.Clamp(_anchorPageNumber - 1, 0, _targetPageCount),
        InsertPositionMode.AfterPage => Math.Clamp(_anchorPageNumber, 0, _targetPageCount),
        _ => _targetPageCount,
    };

    public ReadOnlyMemory<byte> SourcePdfBytes
        => _sourceDocument?.CurrentBytes ?? ReadOnlyMemory<byte>.Empty;

    public void SelectAll()
    {
        foreach (var page in SourcePages)
            page.IsSelected = true;
    }

    public void ClearSelection()
    {
        foreach (var page in SourcePages)
            page.IsSelected = false;
    }

    // ---- IPageImageProvider ----

    public double DpiScale
    {
        get => _dpiScale;
        set
        {
            if (!Set(ref _dpiScale, value)) return;
            foreach (var page in SourcePages)
                page.RefreshImages();
        }
    }

    Task<BitmapSource> IPageImageProvider.RenderAsync(int pageIndex, double scale, CancellationToken cancellationToken)
        => _imageProvider.RenderAsync(pageIndex, scale, cancellationToken);

    private void OnSourcePagePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PageViewModel.IsSelected)) return;
        Raise(nameof(SelectedSourcePageCount));
        Raise(nameof(CanConfirm));
        Raise(nameof(SelectionSummary));
        Raise(nameof(ConfirmButtonText));
        CommandManager.InvalidateRequerySuggested();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (var page in SourcePages)
        {
            page.PropertyChanged -= OnSourcePagePropertyChanged;
            page.Shutdown();
        }
        SourcePages.Clear();
        _sourceDocument?.Dispose();
    }

    private sealed class RendererImageProvider : IPageImageProvider
    {
        private readonly PageImageRenderer _renderer;

        public RendererImageProvider(PageImageRenderer renderer, double dpiScale)
        {
            _renderer = renderer;
            DpiScale = dpiScale;
        }

        public double DpiScale { get; }

        public Task<BitmapSource> RenderAsync(int pageIndex, double scale, CancellationToken cancellationToken)
            => _renderer.RenderAsync(pageIndex, scale, cancellationToken);
    }
}
