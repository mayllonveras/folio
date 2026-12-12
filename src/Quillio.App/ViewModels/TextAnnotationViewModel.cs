using System.Windows.Media;
using Quillio.App.Infrastructure;
using Quillio.Core;

namespace Quillio.App.ViewModels;

/// <summary>Ferramenta ativa na barra de anotação.</summary>
public enum AnnotationTool
{
    Select,
    Text,
    Highlight,
    Comment,
}

/// <summary>Opção de cor exibida na barra de anotação.</summary>
public sealed class AnnotationColorOption : ObservableObject
{
    private bool _isSelected;

    public AnnotationColorOption(string name, PdfColor color)
    {
        Name = name;
        Color = color;
        Brush = FreezeBrush(color);
    }

    public string Name { get; }
    public PdfColor Color { get; }
    public SolidColorBrush Brush { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    internal static SolidColorBrush FreezeBrush(PdfColor c)
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(c.R, c.G, c.B));
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// Representação visual de uma anotação de texto livre (<c>/FreeText</c>) sobre uma página,
/// usada para seleção, arrasto, redimensionamento e abertura para edição.
/// </summary>
public sealed class TextAnnotationViewModel : ObservableObject
{
    private int _pageIndex;
    private double _left;
    private double _top;
    private double _width;
    private double _height;
    private double _zoom;
    private bool _isSelected;
    private bool _isBeingEdited;

    public TextAnnotationViewModel(int pageIndex, FreeTextAnnotation model, double zoom)
    {
        _pageIndex = pageIndex;
        Id = model.Id;
        _left = model.Left;
        _top = model.Top;
        _width = model.Width;
        _height = model.Height;
        Text = model.Text;
        FontSize = model.FontSize;
        Color = model.Color;
        _zoom = zoom;
    }

    public string Id { get; }
    public string Text { get; }
    public double FontSize { get; }
    public PdfColor Color { get; }

    public int PageIndex
    {
        get => _pageIndex;
        internal set => Set(ref _pageIndex, value);
    }

    /// <summary>Coordenadas visuais em pontos do PDF (origem no canto superior esquerdo da página).</summary>
    public double Left => _left;
    public double Top => _top;
    public double Width => _width;
    public double Height => _height;

    public double DisplayLeft => _left * _zoom * PageViewModel.DipPerPoint;
    public double DisplayTop => _top * _zoom * PageViewModel.DipPerPoint;
    public double DisplayWidth => Math.Max(16, _width * _zoom * PageViewModel.DipPerPoint);
    public double DisplayHeight => Math.Max(16, _height * _zoom * PageViewModel.DipPerPoint);

    public bool IsSelected
    {
        get => _isSelected;
        internal set => Set(ref _isSelected, value);
    }

    /// <summary>Oculta a caixa de seleção enquanto o editor inline está aberto por cima desta anotação.</summary>
    public bool IsBeingEdited
    {
        get => _isBeingEdited;
        internal set => Set(ref _isBeingEdited, value);
    }

    public void ApplyZoom(double zoom)
    {
        _zoom = zoom;
        RaiseDisplayBounds();
    }

    /// <summary>Atualiza a posição/largura visual durante um arrasto ou redimensionamento antes de gravar no PDF.</summary>
    public void PreviewBounds(double left, double top, double width)
    {
        _left = left;
        _top = top;
        _width = width;
        Raise(nameof(Left));
        Raise(nameof(Top));
        Raise(nameof(Width));
        RaiseDisplayBounds();
    }

    private void RaiseDisplayBounds()
    {
        Raise(nameof(DisplayLeft));
        Raise(nameof(DisplayTop));
        Raise(nameof(DisplayWidth));
        Raise(nameof(DisplayHeight));
    }
}

/// <summary>Estado do editor de texto inline aberto diretamente sobre uma página.</summary>
public sealed class ActiveTextEditorViewModel : ObservableObject
{
    private int _pageIndex;
    private double _left;
    private double _top;
    private double _width;
    private double _fontSize;
    private PdfColor _color;
    private SolidColorBrush _foregroundBrush;
    private string _text;
    private double _zoom;

    public ActiveTextEditorViewModel(
        int pageIndex,
        string? existingAnnotationId,
        double left,
        double top,
        double width,
        string initialText,
        double fontSize,
        PdfColor color,
        double zoom)
    {
        _pageIndex = pageIndex;
        ExistingAnnotationId = existingAnnotationId;
        InitialText = initialText;
        _left = left;
        _top = top;
        _width = width;
        _text = initialText;
        _fontSize = fontSize;
        _color = color;
        _foregroundBrush = AnnotationColorOption.FreezeBrush(color);
        _zoom = zoom;
    }

    public string? ExistingAnnotationId { get; }
    public string InitialText { get; }

    public int PageIndex
    {
        get => _pageIndex;
        internal set => Set(ref _pageIndex, value);
    }

    public double Left => _left;
    public double Top => _top;
    public double Width => _width;

    public string Text
    {
        get => _text;
        set
        {
            if (Set(ref _text, value))
                TextChanged?.Invoke();
        }
    }

    /// <summary>Notifica o ViewModel pai quando o texto digitado muda (para atualizar o indicador de alterações pendentes).</summary>
    internal Action? TextChanged { get; set; }

    public double FontSize
    {
        get => _fontSize;
        set
        {
            if (!Set(ref _fontSize, value)) return;
            Raise(nameof(DisplayFontSize));
        }
    }

    public PdfColor Color
    {
        get => _color;
        set
        {
            if (!Set(ref _color, value)) return;
            ForegroundBrush = AnnotationColorOption.FreezeBrush(value);
        }
    }

    public SolidColorBrush ForegroundBrush
    {
        get => _foregroundBrush;
        private set => Set(ref _foregroundBrush, value);
    }

    public double DisplayLeft => _left * _zoom * PageViewModel.DipPerPoint;
    public double DisplayTop => _top * _zoom * PageViewModel.DipPerPoint;
    public double DisplayWidth => Math.Max(40, _width * _zoom * PageViewModel.DipPerPoint);
    public double DisplayFontSize => Math.Max(6, _fontSize * _zoom * PageViewModel.DipPerPoint);

    public bool HasPendingChanges => ExistingAnnotationId is null
        ? !string.IsNullOrWhiteSpace(_text)
        : !string.Equals(_text, InitialText, StringComparison.Ordinal);

    public void ApplyZoom(double zoom)
    {
        _zoom = zoom;
        Raise(nameof(DisplayLeft));
        Raise(nameof(DisplayTop));
        Raise(nameof(DisplayWidth));
        Raise(nameof(DisplayFontSize));
    }
}

/// <summary>Retângulo individual de um destaque (ou pré-visualização durante o arraste) em coordenadas de exibição.</summary>
public sealed class HighlightQuadViewModel : ObservableObject
{
    private double _zoom;

    public HighlightQuadViewModel(VisualRect rect, PdfColor color, double zoom)
    {
        Rect = rect;
        _zoom = zoom;
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(110, color.R, color.G, color.B));
        brush.Freeze();
        PreviewBrush = brush;
    }

    public VisualRect Rect { get; }
    public SolidColorBrush PreviewBrush { get; }

    public double DisplayLeft => Rect.Left * _zoom * PageViewModel.DipPerPoint;
    public double DisplayTop => Rect.Top * _zoom * PageViewModel.DipPerPoint;
    public double DisplayWidth => Math.Max(4, Rect.Width * _zoom * PageViewModel.DipPerPoint);
    public double DisplayHeight => Math.Max(4, Rect.Height * _zoom * PageViewModel.DipPerPoint);

    public void ApplyZoom(double zoom)
    {
        _zoom = zoom;
        Raise(nameof(DisplayLeft));
        Raise(nameof(DisplayTop));
        Raise(nameof(DisplayWidth));
        Raise(nameof(DisplayHeight));
    }
}

/// <summary>Representação visual de um destaque (<c>/Highlight</c>) sobre uma página, para seleção e exclusão.</summary>
public sealed class HighlightAnnotationViewModel : ObservableObject
{
    private int _pageIndex;
    private double _zoom;
    private bool _isSelected;

    public HighlightAnnotationViewModel(int pageIndex, HighlightAnnotation model, double zoom)
    {
        _pageIndex = pageIndex;
        Id = model.Id;
        Left = model.Left;
        Top = model.Top;
        Width = model.Width;
        Height = model.Height;
        Text = model.Text;
        Color = model.Color;
        Author = model.Author;
        AuthorId = model.AuthorId;
        ModifiedAt = model.ModifiedAt;
        IsResolved = model.IsResolved;
        ResolvedBy = model.ResolvedBy;
        Replies = model.Replies ?? Array.Empty<AnnotationReply>();
        Reactions = model.Reactions ?? Array.Empty<AnnotationReaction>();
        _zoom = zoom;
        Quads = model.Quads.Select(q => new HighlightQuadViewModel(q, model.Color, zoom)).ToArray();
    }

    public string Id { get; }
    public string Text { get; }
    public PdfColor Color { get; }
    public double Left { get; }
    public double Top { get; }
    public double Width { get; }
    public double Height { get; }
    public string? Author { get; }
    public string? AuthorId { get; }
    public DateTimeOffset? ModifiedAt { get; }
    public bool IsResolved { get; }
    public string? ResolvedBy { get; }
    public IReadOnlyList<AnnotationReply> Replies { get; }
    public IReadOnlyList<AnnotationReaction> Reactions { get; }
    public IReadOnlyList<HighlightQuadViewModel> Quads { get; }

    public int PageIndex
    {
        get => _pageIndex;
        internal set => Set(ref _pageIndex, value);
    }

    public double DisplayLeft => Left * _zoom * PageViewModel.DipPerPoint;
    public double DisplayTop => Top * _zoom * PageViewModel.DipPerPoint;
    public double DisplayWidth => Math.Max(8, Width * _zoom * PageViewModel.DipPerPoint);
    public double DisplayHeight => Math.Max(8, Height * _zoom * PageViewModel.DipPerPoint);

    public bool IsSelected
    {
        get => _isSelected;
        internal set => Set(ref _isSelected, value);
    }

    public void ApplyZoom(double zoom)
    {
        _zoom = zoom;
        foreach (var quad in Quads)
            quad.ApplyZoom(zoom);
        Raise(nameof(DisplayLeft));
        Raise(nameof(DisplayTop));
        Raise(nameof(DisplayWidth));
        Raise(nameof(DisplayHeight));
    }
}

/// <summary>Resposta exibida dentro do cartão de comentário na barra lateral.</summary>
public sealed class AnnotationReplyViewModel
{
    public AnnotationReplyViewModel(string id, string author, string text, DateTimeOffset? createdAt)
    {
        Id = id;
        Author = author;
        Text = text;
        TimestampLabel = createdAt?.ToLocalTime().ToString("dd/MM HH:mm") ?? string.Empty;
    }

    public string Id { get; }
    public string Author { get; }
    public string Text { get; }
    public string TimestampLabel { get; }
}

/// <summary>Agrupamento de reações por emoji em um comentário (ex.: "👍 2").</summary>
public sealed class AnnotationReactionGroupViewModel
{
    public AnnotationReactionGroupViewModel(string emoji, int count, bool isMine, string tooltip)
    {
        Emoji = emoji;
        Count = count;
        IsMine = isMine;
        Tooltip = tooltip;
    }

    public string Emoji { get; }
    public int Count { get; }
    public bool IsMine { get; }
    public string Tooltip { get; }
    public string Label => $"{Emoji} {Count}";
}

/// <summary>Item listado na barra lateral direita de marcações (destaques, comentários e textos).</summary>
public sealed class AnnotationListItemViewModel : ObservableObject
{
    public static IReadOnlyList<string> QuickEmojis { get; } = new[] { "👍", "❤️", "🎉", "👀", "✅" };

    private bool _isSelected;
    private bool _isEditingComment;
    private string _draftCommentText = string.Empty;
    private bool _isReplying;
    private string _draftReplyText = string.Empty;
    private bool _isReactionPickerOpen;

    public AnnotationListItemViewModel(
        string id,
        int pageIndex,
        double top,
        bool isHighlight,
        string text,
        PdfColor color,
        string? author = null,
        DateTimeOffset? modifiedAt = null,
        bool isResolved = false,
        string? resolvedBy = null,
        IReadOnlyList<AnnotationReplyViewModel>? replies = null,
        IReadOnlyList<AnnotationReactionGroupViewModel>? reactions = null)
    {
        Id = id;
        PageIndex = pageIndex;
        Top = top;
        IsHighlight = isHighlight;
        RawText = text;
        Color = color;
        ColorBrush = AnnotationColorOption.FreezeBrush(color);
        Author = string.IsNullOrWhiteSpace(author) ? string.Empty : author.Trim();
        ModifiedLabel = modifiedAt?.ToLocalTime().ToString("dd/MM HH:mm") ?? string.Empty;
        IsResolved = isResolved;
        ResolvedBy = string.IsNullOrWhiteSpace(resolvedBy) ? string.Empty : resolvedBy.Trim();
        Replies = replies ?? Array.Empty<AnnotationReplyViewModel>();
        Reactions = reactions ?? Array.Empty<AnnotationReactionGroupViewModel>();

        var trimmed = text.Trim();
        HasCommentText = !string.IsNullOrEmpty(trimmed);
        PreviewText = string.IsNullOrEmpty(trimmed)
            ? (isHighlight ? $"Destaque na página {pageIndex + 1}" : "(Texto vazio)")
            : trimmed;
        _draftCommentText = trimmed;
    }

    public string Id { get; }
    public int PageIndex { get; }
    public int PageNumber => PageIndex + 1;
    public double Top { get; }
    public bool IsHighlight { get; }
    public string RawText { get; }
    public bool HasCommentText { get; }
    public string TypeLabel => IsHighlight ? (HasCommentText || Replies.Count > 0 ? "Comentário" : "Destaque") : "Texto";
    public string HeaderLabel => $"Pág. {PageNumber} · {TypeLabel}";
    public string PreviewText { get; }
    public PdfColor Color { get; }
    public SolidColorBrush ColorBrush { get; }

    public string Author { get; }
    public bool HasAuthor => !string.IsNullOrEmpty(Author);
    public string ModifiedLabel { get; }
    public bool HasModifiedLabel => !string.IsNullOrEmpty(ModifiedLabel);

    public bool IsResolved { get; }
    public string ResolvedBy { get; }
    public string ResolvedLabel => string.IsNullOrEmpty(ResolvedBy) ? "Resolvido" : $"Resolvido por {ResolvedBy}";
    public string ResolveButtonLabel => IsResolved ? "Reabrir" : "Resolver";

    public IReadOnlyList<AnnotationReplyViewModel> Replies { get; }
    public bool HasReplies => Replies.Count > 0;
    public IReadOnlyList<AnnotationReactionGroupViewModel> Reactions { get; }
    public bool HasReactions => Reactions.Count > 0;

    public bool IsSelected
    {
        get => _isSelected;
        internal set => Set(ref _isSelected, value);
    }

    public bool IsEditingComment
    {
        get => _isEditingComment;
        set => Set(ref _isEditingComment, value);
    }

    public string DraftCommentText
    {
        get => _draftCommentText;
        set => Set(ref _draftCommentText, value);
    }

    public bool IsReplying
    {
        get => _isReplying;
        set => Set(ref _isReplying, value);
    }

    public string DraftReplyText
    {
        get => _draftReplyText;
        set => Set(ref _draftReplyText, value);
    }

    public bool IsReactionPickerOpen
    {
        get => _isReactionPickerOpen;
        set => Set(ref _isReactionPickerOpen, value);
    }
}

/// <summary>
/// Barra flutuante de ações ("Marcar" e "Comentar") exibida no modo normal ao passar o mouse
/// sobre um texto ou ao selecionar um trecho do PDF.
/// </summary>
public sealed class NormalTextActionViewModel : ObservableObject
{
    private const double ActionBarWidth = 178;
    private const double ActionBarHeight = 32;
    private const double ActionBarGap = 6;
    private const double ActionBarMargin = 4;

    private double _zoom;
    private readonly double _pageWidthPoints;
    private readonly double _pageHeightPoints;

    public NormalTextActionViewModel(
        int pageIndex,
        IReadOnlyList<VisualRect> rects,
        string text,
        bool isFromHover,
        double pageWidthPoints,
        double pageHeightPoints,
        double zoom)
    {
        PageIndex = pageIndex;
        Rects = rects;
        Text = text;
        IsFromHover = isFromHover;
        _pageWidthPoints = pageWidthPoints;
        _pageHeightPoints = pageHeightPoints;
        _zoom = zoom;

        AnchorLeft = rects.Min(r => r.Left);
        AnchorRight = rects.Max(r => r.Right);
        AnchorTop = rects.Min(r => r.Top);
        AnchorBottom = rects.Max(r => r.Bottom);
    }

    public int PageIndex { get; }
    public IReadOnlyList<VisualRect> Rects { get; }
    public string Text { get; }
    public bool IsFromHover { get; }
    public double AnchorLeft { get; }
    public double AnchorRight { get; }
    public double AnchorTop { get; }
    public double AnchorBottom { get; }

    public double ActionBarLeft
    {
        get
        {
            var scale = _zoom * PageViewModel.DipPerPoint;
            var pageWidthDip = _pageWidthPoints * scale;
            var centerX = ((AnchorLeft + AnchorRight) * 0.5) * scale;
            var left = centerX - (ActionBarWidth * 0.5);
            var maxLeft = Math.Max(ActionBarMargin, pageWidthDip - ActionBarWidth - ActionBarMargin);
            return Math.Clamp(left, ActionBarMargin, maxLeft);
        }
    }

    public double ActionBarTop
    {
        get
        {
            var scale = _zoom * PageViewModel.DipPerPoint;
            var pageHeightDip = _pageHeightPoints * scale;
            var above = AnchorTop * scale - ActionBarHeight - ActionBarGap;
            if (above >= ActionBarMargin)
                return above;

            var below = AnchorBottom * scale + ActionBarGap;
            var maxTop = Math.Max(ActionBarMargin, pageHeightDip - ActionBarHeight - ActionBarMargin);
            return Math.Clamp(below, ActionBarMargin, maxTop);
        }
    }

    public void ApplyZoom(double zoom)
    {
        _zoom = zoom;
        Raise(nameof(ActionBarLeft));
        Raise(nameof(ActionBarTop));
    }
}
