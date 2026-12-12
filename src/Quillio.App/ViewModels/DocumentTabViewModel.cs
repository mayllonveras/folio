using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media.Imaging;
using Quillio.App.Infrastructure;
using Quillio.App.Services;
using Quillio.Core;

namespace Quillio.App.ViewModels;

/// <summary>
/// Estado de uma aba aberta no Quillio: documento em memória, páginas, layout, zoom, rolagem e seleção de anotação.
/// Cada aba fornece suas próprias imagens (<see cref="IPageImageProvider"/>) para evitar mistura entre documentos.
/// </summary>
public sealed class DocumentTabViewModel : ObservableObject, IPageImageProvider, IDisposable
{
    private readonly Func<double> _getDpiScale;
    private string? _filePath;
    private bool _isActive;
    private bool _disposed;

    public DocumentTabViewModel(EditableDocument document, Func<double> getDpiScale)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(getDpiScale);

        Document = document;
        _getDpiScale = getDpiScale;
        _filePath = document.FilePath;
        Images = new PageImageRenderer(document);
        Pages = new ObservableCollection<PageViewModel>(
            document.PageSizes.Select((size, i) => new PageViewModel(i, size, this)));
    }

    public EditableDocument Document { get; }

    public PageImageRenderer Images { get; }

    public ObservableCollection<PageViewModel> Pages { get; }

    public PageLayout Layout { get; } = new();

    public string? FilePath
    {
        get => _filePath;
        set
        {
            if (!Set(ref _filePath, value)) return;
            Raise(nameof(DisplayName));
            Raise(nameof(TabTitle));
        }
    }

    public string DisplayName => string.IsNullOrWhiteSpace(_filePath) ? "Sem título" : Path.GetFileName(_filePath);

    public string TabTitle => HasUnsavedChanges ? $"• {DisplayName}" : DisplayName;

    public bool HasUnsavedChanges => Document.HasUnsavedChanges
        || (ActiveEditor?.HasPendingChanges ?? false)
        || PendingImage is not null;

    public bool IsActive
    {
        get => _isActive;
        set => Set(ref _isActive, value);
    }

    public double Zoom { get; set; } = 1.0;

    public double ScrollOffset { get; set; }

    public int CurrentPageIndex { get; set; }

    public bool PendingInitialFit { get; set; }

    public int ActiveFirst { get; set; } = -1;

    public int ActiveLast { get; set; } = -2;

    public bool AnnotationsLoaded { get; set; }

    public TextAnnotationViewModel? SelectedAnnotation { get; set; }

    public HighlightAnnotationViewModel? SelectedHighlight { get; set; }

    public ObservableCollection<AnnotationListItemViewModel> DocumentAnnotations { get; } = new();

    public ActiveTextEditorViewModel? ActiveEditor { get; set; }

    public PageAreaSelectionViewModel? AreaSelection { get; set; }

    public PageImagePlacementViewModel? PendingImage { get; set; }

    public double DpiScale => _getDpiScale();

    Task<BitmapSource> IPageImageProvider.RenderAsync(int pageIndex, double scale, CancellationToken cancellationToken)
        => !_disposed
            ? Images.RenderAsync(pageIndex, scale, cancellationToken)
            : Task.FromException<BitmapSource>(new ObjectDisposedException(nameof(PageImageRenderer)));

    public void NotifyUnsavedChangesChanged()
    {
        Raise(nameof(HasUnsavedChanges));
        Raise(nameof(TabTitle));
    }

    public void DeactivateAllPages()
    {
        for (var i = 0; i < Pages.Count; i++)
            Pages[i].DeactivatePage();

        ActiveFirst = -1;
        ActiveLast = -2;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (ActiveEditor is not null)
        {
            ActiveEditor.TextChanged = null;
            if (ActiveEditor.PageIndex >= 0 && ActiveEditor.PageIndex < Pages.Count)
                Pages[ActiveEditor.PageIndex].ActiveEditor = null;
            ActiveEditor = null;
        }

        if (SelectedAnnotation is not null)
        {
            SelectedAnnotation.IsSelected = false;
            SelectedAnnotation.IsBeingEdited = false;
            SelectedAnnotation = null;
        }

        if (SelectedHighlight is not null)
        {
            SelectedHighlight.IsSelected = false;
            SelectedHighlight = null;
        }

        DocumentAnnotations.Clear();

        if (AreaSelection is not null)
        {
            if (AreaSelection.PageIndex >= 0 && AreaSelection.PageIndex < Pages.Count)
                Pages[AreaSelection.PageIndex].AreaSelection = null;
            AreaSelection = null;
        }

        if (PendingImage is not null)
        {
            if (PendingImage.PageIndex >= 0 && PendingImage.PageIndex < Pages.Count)
                Pages[PendingImage.PageIndex].PendingImage = null;
            PendingImage = null;
        }

        foreach (var page in Pages)
            page.Shutdown();

        ActiveFirst = -1;
        ActiveLast = -2;
        Document.Dispose();
    }
}
