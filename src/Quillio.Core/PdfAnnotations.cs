using System.Globalization;
using System.Text;
using System.Text.Json;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace Quillio.Core;

/// <summary>Cor RGB de uma anotação (0 a 255 por canal).</summary>
public readonly record struct PdfColor(byte R, byte G, byte B)
{
    public static PdfColor Black { get; } = new(0, 0, 0);

    /// <summary>Amarelo do destaque, próximo ao do Preview.</summary>
    public static PdfColor HighlightYellow { get; } = new(255, 230, 0);
}

/// <summary>
/// Retângulo em pontos no espaço da página do PDF: origem no canto <b>inferior</b> esquerdo, y cresce para cima.
/// </summary>
public readonly record struct PdfRect(double Left, double Bottom, double Right, double Top)
{
    public double Width => Right - Left;
    public double Height => Top - Bottom;
}

/// <summary>
/// Anotação de texto livre (<c>/FreeText</c>) descrita em coordenadas visuais da página: pontos com origem no canto
/// <b>superior</b> esquerdo (y cresce para baixo), já considerando <c>/CropBox</c>, <c>/MediaBox</c> e <c>/Rotate</c>.
/// </summary>
public sealed record FreeTextAnnotation(
    string Id,
    double Left,
    double Top,
    double Width,
    double Height,
    string Text,
    double FontSize,
    PdfColor Color);

/// <summary>Resposta em uma thread de comentário (<c>/Text</c> com <c>/IRT</c> e <c>/RT /R</c>).</summary>
public sealed record AnnotationReply(
    string Id,
    string Author,
    string? AuthorId,
    string Text,
    DateTimeOffset? CreatedAt);

/// <summary>Reação com emoji vinculada a uma anotação.</summary>
public sealed record AnnotationReaction(
    string Emoji,
    string Author,
    string? AuthorId);

/// <summary>
/// Anotação de destaque (<c>/Highlight</c>) descrita em coordenadas visuais da página: pontos com origem no canto
/// <b>superior</b> esquerdo (y cresce para baixo), já considerando <c>/CropBox</c>, <c>/MediaBox</c> e <c>/Rotate</c>.
/// </summary>
public sealed record HighlightAnnotation(
    string Id,
    IReadOnlyList<VisualRect> Quads,
    double Left,
    double Top,
    double Width,
    double Height,
    string Text,
    PdfColor Color,
    string? Author = null,
    string? AuthorId = null,
    DateTimeOffset? ModifiedAt = null,
    bool IsResolved = false,
    string? ResolvedBy = null,
    IReadOnlyList<AnnotationReply>? Replies = null,
    IReadOnlyList<AnnotationReaction>? Reactions = null);

/// <summary>
/// Grava e lê anotações padrão do PDF (destaque e texto livre) para que apareçam e continuem editáveis em outros leitores.
///
/// <para><b>Por que PDFsharp e não PDFium</b> (prova de conceito da #10): o PDFium cria a anotação, mas o
/// <c>FPDFAnnot_SetAP</c> grava a aparência sem <c>/Resources</c>, então o texto de uma <c>FreeText</c> não tem fonte:
/// o próprio PDFium tolera, mas o Poppler não desenha nada ("Unknown font tag"). E <c>FPDFAnnot_AppendObject</c> não aceita
/// <c>FreeText</c>. Com o PDFsharp montamos o dicionário inteiro, com a aparência (<c>/AP</c>) e a fonte.</para>
///
/// <para><b>Fonte:</b> Helvetica, uma das 14 fontes padrão do PDF, com <c>WinAnsiEncoding</c>. Não precisa embutir arquivo de
/// fonte e cobre todo o português (ç, ã, õ, é, ü, aspas curvas, travessão). Caracteres fora dessa codificação aparecem
/// como "?" na aparência, mas o texto completo fica em <c>/Contents</c>, que é o que outro leitor usa para editar.</para>
///
/// Todos os índices de página são baseados em zero. Os bytes recebidos não são alterados.
/// </summary>
public static class PdfAnnotations
{
    private const string FontResourceName = "Helv";

    /// <summary>Espaço interno entre a borda da caixa e o texto, em pontos.</summary>
    private const double Padding = 2;

    /// <summary>Distância entre linhas, em múltiplos do tamanho da fonte.</summary>
    private const double LineSpacing = 1.15;

    private const string FallbackIdPrefix = "__quillio_idx:";

    /// <summary>Calcula a altura total em pontos de uma caixa de texto para a largura e fonte informadas.</summary>
    public static double MeasureFreeTextHeight(string text, double width, double fontSize)
    {
        ValidateFreeTextArgs(text, width, fontSize);
        var lines = StandardFont.Wrap(text, fontSize, width - 2 * Padding);
        var leading = fontSize * LineSpacing;
        return 2 * Padding + (lines.Count - 1) * leading + (StandardFont.Ascent - StandardFont.Descent) * fontSize;
    }

    /// <summary>
    /// Acrescenta uma caixa de texto (<c>/FreeText</c>) em coordenadas do espaço da página do PDF (origem embaixo
    /// à esquerda), com o canto superior esquerdo em (<paramref name="left"/>, <paramref name="top"/>) e largura
    /// <paramref name="width"/>. O texto quebra linhas sozinho e a altura cresce conforme o texto, como no Preview.
    /// </summary>
    public static byte[] AddFreeText(
        ReadOnlyMemory<byte> pdf, int pageIndex, double left, double top, double width, string text,
        double fontSize = 12, PdfColor? color = null)
    {
        ValidateFreeTextArgs(text, width, fontSize);

        var ink = color ?? PdfColor.Black;
        var lines = StandardFont.Wrap(text, fontSize, width - 2 * Padding);
        var leading = fontSize * LineSpacing;
        var height = 2 * Padding + (lines.Count - 1) * leading + (StandardFont.Ascent - StandardFont.Descent) * fontSize;
        var rect = new PdfRect(left, top - height, left + width, top);
        var appearance = BuildFreeTextAppearance(lines, fontSize, ink, rect.Left, rect.Top);

        return Edit(pdf, pageIndex, (document, page) =>
        {
            var annotation = NewAnnotation(document, page, "/FreeText", rect, ink, text, id: null);
            ApplyFreeTextStyleAndAppearance(document, annotation, rect, rect, matrix: null, fontSize, ink, appearance);
        });
    }

    /// <summary>
    /// Acrescenta uma caixa de texto (<c>/FreeText</c>) usando coordenadas <b>visuais</b> da página (pontos a partir
    /// do canto superior esquerdo, já considerando <c>/CropBox</c>, <c>/MediaBox</c> e <c>/Rotate</c>).
    /// </summary>
    public static (byte[] Pdf, FreeTextAnnotation Annotation) AddFreeTextVisual(
        ReadOnlyMemory<byte> pdf, int pageIndex, double left, double top, double width, string text,
        double fontSize = 12, PdfColor? color = null)
    {
        ValidateFreeTextArgs(text, width, fontSize);

        var ink = color ?? PdfColor.Black;
        var lines = StandardFont.Wrap(text, fontSize, width - 2 * Padding);
        var height = ComputeBoxHeight(lines.Count, fontSize);
        var id = Guid.NewGuid().ToString("D");

        var updated = Edit(pdf, pageIndex, (document, page) =>
        {
            var geom = PageGeometry.From(page);
            var rect = geom.VisualToPdfRect(left, top, width, height);
            var (bbox, matrix, appearance) = BuildVisualAppearance(lines, width, height, fontSize, ink, rect, geom.Rotate);

            var annotation = NewAnnotation(document, page, "/FreeText", rect, ink, text, id);
            ApplyFreeTextStyleAndAppearance(document, annotation, rect, bbox, matrix, fontSize, ink, appearance);
        });

        var created = new FreeTextAnnotation(id, left, top, width, height, text, fontSize, ink);
        return (updated, created);
    }

    /// <summary>
    /// Atualiza texto, posição, largura, tamanho da fonte e cor de uma anotação <c>/FreeText</c> existente,
    /// usando coordenadas visuais da página.
    /// </summary>
    public static (byte[] Pdf, FreeTextAnnotation Annotation) UpdateFreeTextVisual(
        ReadOnlyMemory<byte> pdf, int pageIndex, string annotationId,
        double left, double top, double width, string text,
        double fontSize = 12, PdfColor? color = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(annotationId);
        ValidateFreeTextArgs(text, width, fontSize);

        var ink = color ?? PdfColor.Black;
        var lines = StandardFont.Wrap(text, fontSize, width - 2 * Padding);
        var height = ComputeBoxHeight(lines.Count, fontSize);
        var finalId = annotationId;

        var updated = Edit(pdf, pageIndex, (document, page) =>
        {
            var (_, annotation) = FindAnnotationOrThrow(page, annotationId);
            var geom = PageGeometry.From(page);
            var rect = geom.VisualToPdfRect(left, top, width, height);
            var (bbox, matrix, appearance) = BuildVisualAppearance(lines, width, height, fontSize, ink, rect, geom.Rotate);

            // Se a anotação veio de um PDF externo sem /NM, atribuímos um identificador estável ao salvá-la.
            var existingNm = annotation.Elements.GetString("/NM");
            if (string.IsNullOrWhiteSpace(existingNm))
            {
                finalId = Guid.NewGuid().ToString("D");
                annotation.Elements["/NM"] = new PdfString(finalId);
            }
            else
            {
                finalId = existingNm;
            }

            annotation.Elements["/Rect"] = ToPdfArray(document, rect);
            annotation.Elements["/C"] = new PdfArray(document,
                new PdfReal(ink.R / 255.0), new PdfReal(ink.G / 255.0), new PdfReal(ink.B / 255.0));
            annotation.Elements["/M"] = new PdfString(PdfDate(DateTimeOffset.Now));
            annotation.Elements["/Contents"] = new PdfString(text, PdfStringEncoding.Unicode);
            ApplyFreeTextStyleAndAppearance(document, annotation, rect, bbox, matrix, fontSize, ink, appearance);
        });

        var result = new FreeTextAnnotation(finalId, left, top, width, height, text, fontSize, ink);
        return (updated, result);
    }

    /// <summary>Remove a anotação com identificador <paramref name="annotationId"/> e suas respostas/estados vinculados.</summary>
    public static byte[] RemoveAnnotation(ReadOnlyMemory<byte> pdf, int pageIndex, string annotationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(annotationId);

        return Edit(pdf, pageIndex, (_, page) =>
        {
            var annots = page.Elements.GetArray("/Annots")
                ?? throw new InvalidOperationException($"Anotação '{annotationId}' não encontrada na página {pageIndex + 1}.");
            var (index, targetDict) = FindAnnotationOrThrow(page, annotationId);

            // Remove também filhos diretos/indiretos vinculados por /IRT (respostas e marcações de status)
            // para não deixar anotações órfãs no PDF.
            for (var i = annots.Elements.Count - 1; i >= 0; i--)
            {
                if (i == index) continue;
                var candidate = ResolveDictionary(annots.Elements[i]);
                if (candidate is not null && ReferencesTarget(candidate, targetDict))
                    annots.Elements.RemoveAt(i);
            }

            // Recalcula o índice caso itens anteriores tenham sido removidos.
            var (updatedIndex, _) = FindAnnotationOrThrow(page, annotationId);
            annots.Elements.RemoveAt(updatedIndex);
        });
    }

    /// <summary>Lista as anotações <c>/FreeText</c> da página <paramref name="pageIndex"/> em coordenadas visuais.</summary>
    public static IReadOnlyList<FreeTextAnnotation> GetFreeTextAnnotations(ReadOnlyMemory<byte> pdf, int pageIndex)
    {
        using var document = PdfSharpEditor.Open(pdf, PdfDocumentOpenMode.Import);
        if (pageIndex < 0 || pageIndex >= document.PageCount)
            throw new ArgumentOutOfRangeException(
                nameof(pageIndex), pageIndex, $"Página fora do intervalo (0 a {document.PageCount - 1}).");

        return ReadPageFreeTexts(document.Pages[pageIndex]);
    }

    /// <summary>
    /// Lista as anotações <c>/FreeText</c> de todas as páginas que as possuem numa única leitura do PDF.
    /// </summary>
    public static Dictionary<int, IReadOnlyList<FreeTextAnnotation>> GetAllFreeTextAnnotations(ReadOnlyMemory<byte> pdf)
    {
        using var document = PdfSharpEditor.Open(pdf, PdfDocumentOpenMode.Import);
        var result = new Dictionary<int, IReadOnlyList<FreeTextAnnotation>>();
        for (var i = 0; i < document.PageCount; i++)
        {
            var list = ReadPageFreeTexts(document.Pages[i]);
            if (list.Count > 0)
                result[i] = list;
        }

        return result;
    }

    /// <summary>
    /// Acrescenta um destaque (<c>/Highlight</c>) cobrindo as áreas indicadas, uma por trecho de linha de texto.
    /// O destaque usa mistura "multiplicar", então o texto embaixo continua legível.
    /// </summary>
    public static byte[] AddHighlight(
        ReadOnlyMemory<byte> pdf, int pageIndex, IReadOnlyList<PdfRect> areas, PdfColor? color = null)
    {
        ArgumentNullException.ThrowIfNull(areas);
        if (areas.Count == 0)
            throw new ArgumentException("Informe ao menos uma área para destacar.", nameof(areas));
        if (areas.Any(a => !(a.Width > 0) || !(a.Height > 0)))
            throw new ArgumentException("Cada área do destaque precisa ter largura e altura positivas.", nameof(areas));

        var ink = color ?? PdfColor.HighlightYellow;
        var bounds = new PdfRect(
            areas.Min(a => a.Left), areas.Min(a => a.Bottom), areas.Max(a => a.Right), areas.Max(a => a.Top));

        var content = new StringBuilder("/GS0 gs ").Append(Rgb(ink)).Append(" rg ");
        foreach (var area in areas)
            content.Append(Num(area.Left)).Append(' ').Append(Num(area.Bottom)).Append(' ')
                .Append(Num(area.Width)).Append(' ').Append(Num(area.Height)).Append(" re f ");

        return Edit(pdf, pageIndex, (document, page) =>
        {
            var annotation = NewAnnotation(document, page, "/Highlight", bounds, ink, contents: null, id: null);
            ApplyHighlightQuadsAndAppearance(document, annotation, bounds, areas, ink);
        });
    }

    /// <summary>
    /// Acrescenta um destaque (<c>/Highlight</c>) usando coordenadas <b>visuais</b> da página (pontos a partir do
    /// canto superior esquerdo, já considerando <c>/CropBox</c>, <c>/MediaBox</c> e <c>/Rotate</c>).
    /// Destaques já existentes que se sobreponham às áreas informadas são mesclados em um único destaque contínuo.
    /// </summary>
    public static (byte[] Pdf, HighlightAnnotation Annotation) AddHighlightVisual(
        ReadOnlyMemory<byte> pdf,
        int pageIndex,
        IReadOnlyList<VisualRect> visualAreas,
        PdfColor? color = null,
        string? text = null,
        string? author = null,
        string? authorId = null)
    {
        ArgumentNullException.ThrowIfNull(visualAreas);
        if (visualAreas.Count == 0)
            throw new ArgumentException("Informe ao menos uma área para destacar.", nameof(visualAreas));
        if (visualAreas.Any(a => !(a.Width > 0) || !(a.Height > 0)))
            throw new ArgumentException("Cada área do destaque precisa ter largura e altura positivas.", nameof(visualAreas));

        var ink = color ?? PdfColor.HighlightYellow;
        var id = Guid.NewGuid().ToString("D");
        var normalizedNewAreas = MergeLineRects(visualAreas);
        var newText = string.IsNullOrWhiteSpace(text) ? string.Empty : text.Trim();

        IReadOnlyList<VisualRect> finalQuads = normalizedNewAreas;
        var finalText = newText;
        var effectiveAuthor = string.IsNullOrWhiteSpace(author) ? null : author.Trim();
        var effectiveAuthorId = string.IsNullOrWhiteSpace(authorId) ? null : authorId.Trim();
        var preservedReactions = new List<AnnotationReaction>();
        var now = DateTimeOffset.Now;

        var updated = Edit(pdf, pageIndex, (document, page) =>
        {
            var existingHighlights = ReadPageHighlightsWithAnnotIndex(page);
            var absorbed = FindOverlappingHighlights(existingHighlights, normalizedNewAreas);
            var absorbedDicts = new List<PdfDictionary>();

            if (absorbed.Count > 0)
            {
                var allQuads = new List<VisualRect>(normalizedNewAreas);
                foreach (var entry in absorbed)
                {
                    allQuads.AddRange(entry.Annotation.Quads);
                    if (entry.Annotation.Reactions is { Count: > 0 } existingReactions)
                        preservedReactions.AddRange(existingReactions);
                    effectiveAuthor ??= entry.Annotation.Author;
                    effectiveAuthorId ??= entry.Annotation.AuthorId;
                }

                finalQuads = MergeLineRects(allQuads);

                var orderedTexts = absorbed
                    .Select(e => (Top: e.Annotation.Top, Left: e.Annotation.Left, Text: e.Annotation.Text))
                    .Append((Top: normalizedNewAreas.Min(r => r.Top), Left: normalizedNewAreas.Min(r => r.Left), Text: newText))
                    .OrderBy(t => t.Top)
                    .ThenBy(t => t.Left)
                    .Select(t => t.Text)
                    .ToList();
                finalText = MergeHighlightTexts(orderedTexts);

                var annots = page.Elements.GetArray("/Annots");
                if (annots is not null)
                {
                    foreach (var entry in absorbed)
                    {
                        var dict = ResolveDictionary(annots.Elements[entry.AnnotIndex]);
                        if (dict is not null) absorbedDicts.Add(dict);
                    }
                    foreach (var entry in absorbed.OrderByDescending(e => e.AnnotIndex))
                        annots.Elements.RemoveAt(entry.AnnotIndex);
                }
            }

            var geom = PageGeometry.From(page);
            var pdfAreas = finalQuads
                .Select(a => geom.VisualToPdfRect(a.Left, a.Top, a.Width, a.Height))
                .ToArray();
            var bounds = new PdfRect(
                pdfAreas.Min(a => a.Left),
                pdfAreas.Min(a => a.Bottom),
                pdfAreas.Max(a => a.Right),
                pdfAreas.Max(a => a.Top));

            var contents = string.IsNullOrWhiteSpace(finalText) ? null : finalText;
            var annotation = NewAnnotation(document, page, "/Highlight", bounds, ink, contents, id, effectiveAuthor, effectiveAuthorId);
            ApplyHighlightQuadsAndAppearance(document, annotation, bounds, pdfAreas, ink);

            if (preservedReactions.Count > 0)
            {
                var deduped = DeduplicateReactions(preservedReactions);
                WriteReactions(annotation, deduped);
                preservedReactions = deduped;
            }

            if (absorbedDicts.Count > 0)
            {
                var annots = page.Elements.GetArray("/Annots");
                if (annots is not null)
                {
                    for (var i = 0; i < annots.Elements.Count; i++)
                    {
                        var child = ResolveDictionary(annots.Elements[i]);
                        if (child is null) continue;
                        if (absorbedDicts.Any(d => ReferencesTarget(child, d)))
                            child.Elements.SetReference("/IRT", annotation);
                    }
                }
            }
        });

        var minLeft = finalQuads.Min(a => a.Left);
        var minTop = finalQuads.Min(a => a.Top);
        var maxRight = finalQuads.Max(a => a.Right);
        var maxBottom = finalQuads.Max(a => a.Bottom);
        var created = new HighlightAnnotation(
            id,
            finalQuads,
            minLeft,
            minTop,
            maxRight - minLeft,
            maxBottom - minTop,
            finalText,
            ink,
            effectiveAuthor,
            effectiveAuthorId,
            now,
            IsResolved: false,
            ResolvedBy: null,
            Replies: Array.Empty<AnnotationReply>(),
            Reactions: preservedReactions);
        return (updated, created);
    }

    /// <summary>
    /// Agrupa retângulos da mesma linha de texto e une segmentos adjacentes ou sobrepostos
    /// em faixas contínuas com altura uniforme.
    /// </summary>
    internal static IReadOnlyList<VisualRect> MergeLineRects(IReadOnlyList<VisualRect> rects)
    {
        if (rects.Count <= 1)
            return rects;

        var sorted = rects
            .Where(r => r.Width > 0 && r.Height > 0)
            .OrderBy(r => r.Top)
            .ThenBy(r => r.Left)
            .ToList();
        if (sorted.Count <= 1)
            return sorted;

        var lines = new List<(double Top, double Bottom, List<VisualRect> Items)>();
        foreach (var rect in sorted)
        {
            var matched = -1;
            var rectCenter = (rect.Top + rect.Bottom) * 0.5;
            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                var lineHeight = line.Bottom - line.Top;
                var minHeight = Math.Min(lineHeight, rect.Height);
                var overlapY = Math.Min(line.Bottom, rect.Bottom) - Math.Max(line.Top, rect.Top);
                var lineCenter = (line.Top + line.Bottom) * 0.5;
                if (overlapY >= minHeight * 0.25 || Math.Abs(lineCenter - rectCenter) <= minHeight * 0.5)
                {
                    matched = i;
                    break;
                }
            }

            if (matched >= 0)
            {
                var line = lines[matched];
                line.Items.Add(rect);
                lines[matched] = (Math.Min(line.Top, rect.Top), Math.Max(line.Bottom, rect.Bottom), line.Items);
            }
            else
            {
                lines.Add((rect.Top, rect.Bottom, new List<VisualRect> { rect }));
            }
        }

        var merged = new List<VisualRect>(lines.Count);
        foreach (var (lineTop, lineBottom, items) in lines)
        {
            var lineHeight = lineBottom - lineTop;
            var maxGap = Math.Max(4.0, lineHeight * 2.0);
            items.Sort((a, b) => a.Left.CompareTo(b.Left));

            var current = new VisualRect(items[0].Left, lineTop, items[0].Right, lineBottom);
            for (var i = 1; i < items.Count; i++)
            {
                var next = items[i];
                if (next.Left <= current.Right + maxGap)
                {
                    current = new VisualRect(current.Left, lineTop, Math.Max(current.Right, next.Right), lineBottom);
                }
                else
                {
                    merged.Add(current);
                    current = new VisualRect(next.Left, lineTop, next.Right, lineBottom);
                }
            }

            merged.Add(current);
        }

        return merged;
    }

    private static List<(int AnnotIndex, HighlightAnnotation Annotation)> FindOverlappingHighlights(
        List<(int AnnotIndex, HighlightAnnotation Annotation)> existing,
        IReadOnlyList<VisualRect> newAreas)
    {
        var absorbed = new List<(int AnnotIndex, HighlightAnnotation Annotation)>();
        var pool = new List<VisualRect>(newAreas);

        bool added;
        do
        {
            added = false;
            foreach (var entry in existing)
            {
                if (absorbed.Contains(entry)) continue;
                if (entry.Annotation.Quads.Any(q => pool.Any(p => RectsOverlap(q, p))))
                {
                    absorbed.Add(entry);
                    pool.AddRange(entry.Annotation.Quads);
                    added = true;
                }
            }
        }
        while (added);

        return absorbed;
    }

    private static bool RectsOverlap(VisualRect a, VisualRect b)
    {
        var overlapX = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        var overlapY = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        return overlapX > -1.0 && overlapY > Math.Min(a.Height, b.Height) * 0.2;
    }

    private static string MergeHighlightTexts(IReadOnlyList<string> texts)
    {
        var cleaned = texts
            .Select(t => t.Trim())
            .Where(t => t.Length > 0)
            .ToList();
        if (cleaned.Count == 0)
            return string.Empty;

        var result = cleaned[0];
        for (var i = 1; i < cleaned.Count; i++)
        {
            var next = cleaned[i];
            if (result.Contains(next, StringComparison.OrdinalIgnoreCase))
                continue;
            if (next.Contains(result, StringComparison.OrdinalIgnoreCase))
            {
                result = next;
                continue;
            }

            var overlap = FindSuffixPrefixOverlap(result, next);
            if (overlap >= 3)
                result += next[overlap..];
            else
                result = $"{result} {next}";
        }

        return result;
    }

    private static int FindSuffixPrefixOverlap(string a, string b)
    {
        var max = Math.Min(a.Length, b.Length);
        for (var len = max; len >= 3; len--)
        {
            if (a.EndsWith(b[..len], StringComparison.OrdinalIgnoreCase))
                return len;
        }
        return 0;
    }

    /// <summary>Lista as anotações <c>/Highlight</c> da página <paramref name="pageIndex"/> em coordenadas visuais.</summary>
    public static IReadOnlyList<HighlightAnnotation> GetHighlightAnnotations(ReadOnlyMemory<byte> pdf, int pageIndex)
    {
        using var document = PdfSharpEditor.Open(pdf, PdfDocumentOpenMode.Import);
        if (pageIndex < 0 || pageIndex >= document.PageCount)
            throw new ArgumentOutOfRangeException(
                nameof(pageIndex), pageIndex, $"Página fora do intervalo (0 a {document.PageCount - 1}).");

        return ReadPageHighlights(document.Pages[pageIndex]);
    }

    /// <summary>
    /// Lista as anotações <c>/Highlight</c> de todas as páginas que as possuem numa única leitura do PDF.
    /// </summary>
    public static Dictionary<int, IReadOnlyList<HighlightAnnotation>> GetAllHighlightAnnotations(ReadOnlyMemory<byte> pdf)
    {
        using var document = PdfSharpEditor.Open(pdf, PdfDocumentOpenMode.Import);
        var result = new Dictionary<int, IReadOnlyList<HighlightAnnotation>>();
        for (var i = 0; i < document.PageCount; i++)
        {
            var list = ReadPageHighlights(document.Pages[i]);
            if (list.Count > 0)
                result[i] = list;
        }

        return result;
    }

    /// <summary>Atualiza a cor de um destaque (<c>/Highlight</c>) existente.</summary>
    public static byte[] UpdateHighlightColor(
        ReadOnlyMemory<byte> pdf, int pageIndex, string annotationId, PdfColor color)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(annotationId);

        return Edit(pdf, pageIndex, (document, page) =>
        {
            var (_, annotation) = FindAnnotationOrThrow(page, annotationId);
            var pdfAreas = ReadHighlightPdfRects(annotation);
            if (pdfAreas.Count == 0)
                throw new InvalidOperationException("O destaque não possui áreas válidas para atualizar.");

            var bounds = new PdfRect(
                pdfAreas.Min(a => a.Left),
                pdfAreas.Min(a => a.Bottom),
                pdfAreas.Max(a => a.Right),
                pdfAreas.Max(a => a.Top));

            annotation.Elements["/C"] = new PdfArray(document,
                new PdfReal(color.R / 255.0), new PdfReal(color.G / 255.0), new PdfReal(color.B / 255.0));
            annotation.Elements["/M"] = new PdfString(PdfDate(DateTimeOffset.Now));
            ApplyHighlightQuadsAndAppearance(document, annotation, bounds, pdfAreas, color);
        });
    }

    /// <summary>Atualiza o comentário (<c>/Contents</c>) de um destaque (<c>/Highlight</c>) existente.</summary>
    public static byte[] UpdateHighlightComment(
        ReadOnlyMemory<byte> pdf,
        int pageIndex,
        string annotationId,
        string comment,
        string? author = null,
        string? authorId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(annotationId);
        ArgumentNullException.ThrowIfNull(comment);

        var trimmed = comment.Trim();
        return Edit(pdf, pageIndex, (_, page) =>
        {
            var (_, annotation) = FindAnnotationOrThrow(page, annotationId);
            if (string.IsNullOrEmpty(trimmed))
                annotation.Elements.Remove("/Contents");
            else
                annotation.Elements["/Contents"] = new PdfString(trimmed, PdfStringEncoding.Unicode);

            annotation.Elements["/M"] = new PdfString(PdfDate(DateTimeOffset.Now));
            if (string.IsNullOrWhiteSpace(annotation.Elements.GetString("/T")) && !string.IsNullOrWhiteSpace(author))
                annotation.Elements["/T"] = new PdfString(author.Trim(), PdfStringEncoding.Unicode);
            if (string.IsNullOrWhiteSpace(annotation.Elements.GetString(AuthorIdKey)) && !string.IsNullOrWhiteSpace(authorId))
                annotation.Elements[AuthorIdKey] = new PdfString(authorId.Trim());
        });
    }

    /// <summary>
    /// Acrescenta uma resposta (<c>/Text</c> com <c>/IRT</c> e <c>/RT /R</c>) vinculada a um destaque existente,
    /// compatível com a exibição em threads de outros leitores como o Acrobat Reader.
    /// </summary>
    public static (byte[] Pdf, AnnotationReply Reply) AddHighlightReply(
        ReadOnlyMemory<byte> pdf,
        int pageIndex,
        string parentAnnotationId,
        string replyText,
        string author,
        string? authorId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parentAnnotationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(replyText);
        ArgumentException.ThrowIfNullOrWhiteSpace(author);

        var id = Guid.NewGuid().ToString("D");
        var trimmedText = replyText.Trim();
        var trimmedAuthor = author.Trim();
        var trimmedAuthorId = string.IsNullOrWhiteSpace(authorId) ? null : authorId.Trim();
        var now = DateTimeOffset.Now;

        var updated = Edit(pdf, pageIndex, (document, page) =>
        {
            var (_, parent) = FindAnnotationOrThrow(page, parentAnnotationId);
            var parentRect = ReadHighlightPdfRects(parent).FirstOrDefault();
            var anchor = parentRect.Width > 0
                ? new PdfRect(parentRect.Right, parentRect.Top - 18, parentRect.Right + 18, parentRect.Top)
                : new PdfRect(0, 0, 18, 18);

            var reply = NewAnnotation(
                document,
                page,
                "/Text",
                anchor,
                ReadColorEntry(parent) ?? PdfColor.HighlightYellow,
                trimmedText,
                id,
                trimmedAuthor,
                trimmedAuthorId,
                now);
            reply.Elements.SetInteger("/F", 2); // Hidden: não desenha ícone sobre o texto, aparece na thread /IRT
            reply.Elements.SetReference("/IRT", parent);
            reply.Elements.SetName("/RT", "/R");
            reply.Elements.SetName("/Name", "/Comment");
        });

        return (updated, new AnnotationReply(id, trimmedAuthor, trimmedAuthorId, trimmedText, now));
    }

    /// <summary>
    /// Grava uma marcação de status (<c>/StateModel /Marked</c>, <c>/State /Marked</c> ou <c>/Unmarked</c>)
    /// via anotação <c>/Text</c> vinculada por <c>/IRT</c>, padrão usado pelo Acrobat Reader para resolver/reabrir.
    /// </summary>
    public static byte[] SetHighlightResolved(
        ReadOnlyMemory<byte> pdf,
        int pageIndex,
        string parentAnnotationId,
        bool resolved,
        string author,
        string? authorId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parentAnnotationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(author);

        var trimmedAuthor = author.Trim();
        var trimmedAuthorId = string.IsNullOrWhiteSpace(authorId) ? null : authorId.Trim();
        var now = DateTimeOffset.Now;

        return Edit(pdf, pageIndex, (document, page) =>
        {
            var (_, parent) = FindAnnotationOrThrow(page, parentAnnotationId);
            var parentRect = ReadHighlightPdfRects(parent).FirstOrDefault();
            var anchor = parentRect.Width > 0
                ? new PdfRect(parentRect.Right, parentRect.Top - 18, parentRect.Right + 18, parentRect.Top)
                : new PdfRect(0, 0, 18, 18);

            var stateName = resolved ? "/Marked" : "/Unmarked";
            var statusNote = resolved ? "Marcado como resolvido" : "Reaberto";
            var statusAnnot = NewAnnotation(
                document,
                page,
                "/Text",
                anchor,
                ReadColorEntry(parent) ?? PdfColor.HighlightYellow,
                statusNote,
                Guid.NewGuid().ToString("D"),
                trimmedAuthor,
                trimmedAuthorId,
                now);
            statusAnnot.Elements.SetInteger("/F", 2); // Hidden: não desenha ícone sobre o texto
            statusAnnot.Elements.SetReference("/IRT", parent);
            statusAnnot.Elements.SetName("/RT", "/R");
            statusAnnot.Elements.SetName("/StateModel", "/Marked");
            statusAnnot.Elements.SetName("/State", stateName);
            parent.Elements["/M"] = new PdfString(PdfDate(now));
        });
    }

    /// <summary>Alterna a reação de emoji de um autor em um destaque (<c>/Highlight</c>).</summary>
    public static byte[] ToggleHighlightReaction(
        ReadOnlyMemory<byte> pdf,
        int pageIndex,
        string annotationId,
        string emoji,
        string author,
        string? authorId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(annotationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(emoji);
        ArgumentException.ThrowIfNullOrWhiteSpace(author);

        var trimmedEmoji = emoji.Trim();
        var trimmedAuthor = author.Trim();
        var trimmedAuthorId = string.IsNullOrWhiteSpace(authorId) ? null : authorId.Trim();

        return Edit(pdf, pageIndex, (_, page) =>
        {
            var (_, annotation) = FindAnnotationOrThrow(page, annotationId);
            var reactions = ReadReactions(annotation).ToList();
            var existingIndex = reactions.FindIndex(r =>
                string.Equals(r.Emoji, trimmedEmoji, StringComparison.Ordinal)
                && IsSameAuthor(r.Author, r.AuthorId, trimmedAuthor, trimmedAuthorId));

            if (existingIndex >= 0)
                reactions.RemoveAt(existingIndex);
            else
                reactions.Add(new AnnotationReaction(trimmedEmoji, trimmedAuthor, trimmedAuthorId));

            WriteReactions(annotation, reactions);
            annotation.Elements["/M"] = new PdfString(PdfDate(DateTimeOffset.Now));
        });
    }

    private static void ApplyHighlightQuadsAndAppearance(
        PdfDocument document, PdfDictionary annotation, PdfRect bounds, IReadOnlyList<PdfRect> areas, PdfColor ink)
    {
        var content = new StringBuilder("/GS0 gs ").Append(Rgb(ink)).Append(" rg ");
        foreach (var area in areas)
            content.Append(Num(area.Left)).Append(' ').Append(Num(area.Bottom)).Append(' ')
                .Append(Num(area.Width)).Append(' ').Append(Num(area.Height)).Append(" re f ");

        var state = new PdfDictionary(document);
        state.Elements.SetName("/Type", "/ExtGState");
        state.Elements.SetName("/BM", "/Multiply");
        var states = new PdfDictionary(document);
        states.Elements["/GS0"] = state;
        var resources = new PdfDictionary(document);
        resources.Elements["/ExtGState"] = states;

        // Ordem convencional de cada quadrilátero (a do Acrobat): superior esquerdo, superior direito,
        // inferior esquerdo, inferior direito.
        var quads = new PdfArray(document);
        foreach (var a in areas)
            foreach (var value in new[] { a.Left, a.Top, a.Right, a.Top, a.Left, a.Bottom, a.Right, a.Bottom })
                quads.Elements.Add(new PdfReal(value));
        annotation.Elements["/QuadPoints"] = quads;
        SetAppearance(document, annotation, bounds, matrix: null, resources, Encoding.ASCII.GetBytes(content.ToString()));
    }

    private static void ValidateFreeTextArgs(string text, double width, double fontSize)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("O texto está vazio.", nameof(text));
        if (!(fontSize > 0) || double.IsInfinity(fontSize))
            throw new ArgumentOutOfRangeException(nameof(fontSize), fontSize, "O tamanho da fonte deve ser positivo.");
        if (!(width > 2 * Padding) || double.IsInfinity(width))
            throw new ArgumentOutOfRangeException(nameof(width), width, "A caixa de texto é estreita demais.");
    }

    private static double ComputeBoxHeight(int lineCount, double fontSize)
    {
        var leading = fontSize * LineSpacing;
        return 2 * Padding + (lineCount - 1) * leading + (StandardFont.Ascent - StandardFont.Descent) * fontSize;
    }

    private static byte[] BuildFreeTextAppearance(List<string> lines, double fontSize, PdfColor ink, double boxLeft, double boxTop)
    {
        var leading = fontSize * LineSpacing;
        // Aparência: a primeira linha de base fica abaixo do topo pela altura das maiúsculas da Helvetica.
        var content = new StringBuilder();
        content.Append("/Tx BMC q BT ")
            .Append('/').Append(FontResourceName).Append(' ').Append(Num(fontSize)).Append(" Tf ")
            .Append(Rgb(ink)).Append(" rg ")
            .Append(Num(leading)).Append(" TL ")
            .Append(Num(boxLeft + Padding)).Append(' ')
            .Append(Num(boxTop - Padding - StandardFont.Ascent * fontSize)).Append(" Td ");
        var appearance = new List<byte>(Encoding.ASCII.GetBytes(content.ToString()));
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0) appearance.AddRange("T* "u8.ToArray());
            appearance.Add((byte)'(');
            appearance.AddRange(StandardFont.EncodeLiteral(lines[i]));
            appearance.AddRange(") Tj "u8.ToArray());
        }
        appearance.AddRange("ET Q EMC"u8.ToArray());
        return appearance.ToArray();
    }

    private static (PdfRect BBox, double[]? Matrix, byte[] Content) BuildVisualAppearance(
        List<string> lines, double visualWidth, double visualHeight, double fontSize, PdfColor ink, PdfRect pdfRect, int rotate)
    {
        if (rotate == 0)
            return (pdfRect, null, BuildFreeTextAppearance(lines, fontSize, ink, pdfRect.Left, pdfRect.Top));

        // Em páginas rotacionadas, desenhamos em espaço local [0, 0, W, H] e giramos a matriz da forma
        // no sentido oposto ao /Rotate da página, para o texto aparecer sempre em pé na tela.
        var localBBox = new PdfRect(0, 0, visualWidth, visualHeight);
        var content = BuildFreeTextAppearance(lines, fontSize, ink, 0, visualHeight);
        double[] matrix = rotate switch
        {
            90 => new[] { 0.0, 1.0, -1.0, 0.0, 0.0, 0.0 },
            180 => new[] { -1.0, 0.0, 0.0, -1.0, 0.0, 0.0 },
            270 => new[] { 0.0, -1.0, 1.0, 0.0, 0.0, 0.0 },
            _ => new[] { 1.0, 0.0, 0.0, 1.0, 0.0, 0.0 },
        };
        return (localBBox, matrix, content);
    }

    private static void ApplyFreeTextStyleAndAppearance(
        PdfDocument document,
        PdfDictionary annotation,
        PdfRect rect,
        PdfRect bbox,
        double[]? matrix,
        double fontSize,
        PdfColor ink,
        byte[] appearance)
    {
        var font = new PdfDictionary(document);
        font.Elements.SetName("/Type", "/Font");
        font.Elements.SetName("/Subtype", "/Type1");
        font.Elements.SetName("/BaseFont", "/Helvetica");
        font.Elements.SetName("/Encoding", "/WinAnsiEncoding");
        document.Internals.AddObject(font);

        var fonts = new PdfDictionary(document);
        fonts.Elements.SetReference("/" + FontResourceName, font);
        var resources = new PdfDictionary(document);
        resources.Elements["/Font"] = fonts;

        // Sem isto a borda padrão de uma FreeText é de 1 pt, e o Acrobat desenha um retângulo ao editar.
        var border = new PdfDictionary(document);
        border.Elements.SetInteger("/W", 0);
        annotation.Elements["/BS"] = border;
        annotation.Elements.SetString("/DA", $"/{FontResourceName} {Num(fontSize)} Tf {Rgb(ink)} rg");
        annotation.Elements.SetInteger("/Q", 0); // alinhado à esquerda
        SetAppearance(document, annotation, bbox, matrix, resources, appearance);
    }

    private static IReadOnlyList<FreeTextAnnotation> ReadPageFreeTexts(PdfPage page)
    {
        var annots = page.Elements.GetArray("/Annots");
        if (annots is null || annots.Elements.Count == 0)
            return Array.Empty<FreeTextAnnotation>();

        var geom = PageGeometry.From(page);
        var result = new List<FreeTextAnnotation>();
        for (var i = 0; i < annots.Elements.Count; i++)
        {
            var dict = ResolveDictionary(annots.Elements[i]);
            if (dict is null) continue;
            if (!string.Equals(dict.Elements.GetName("/Subtype"), "/FreeText", StringComparison.Ordinal))
                continue;

            var rectArray = dict.Elements.GetArray("/Rect");
            if (rectArray is null || rectArray.Elements.Count < 4)
                continue;

            var pdfRect = NormalizeRect(
                rectArray.Elements.GetReal(0),
                rectArray.Elements.GetReal(1),
                rectArray.Elements.GetReal(2),
                rectArray.Elements.GetReal(3));
            var (left, top, width, height) = geom.PdfToVisualRect(pdfRect);
            if (!(width > 0) || !(height > 0))
                continue;

            var nm = dict.Elements.GetString("/NM");
            var id = string.IsNullOrWhiteSpace(nm) ? $"{FallbackIdPrefix}{i}" : nm;
            var text = dict.Elements.GetString("/Contents") ?? "";
            var (fontSize, color) = ParseAppearanceStyle(dict);
            result.Add(new FreeTextAnnotation(id, left, top, width, height, text, fontSize, color));
        }

        return result;
    }

    private static IReadOnlyList<HighlightAnnotation> ReadPageHighlights(PdfPage page)
        => ReadPageHighlightsWithAnnotIndex(page).Select(e => e.Annotation).ToArray();

    private static List<(int AnnotIndex, HighlightAnnotation Annotation)> ReadPageHighlightsWithAnnotIndex(PdfPage page)
    {
        var annots = page.Elements.GetArray("/Annots");
        if (annots is null || annots.Elements.Count == 0)
            return new List<(int AnnotIndex, HighlightAnnotation Annotation)>();

        var geom = PageGeometry.From(page);
        var repliesByParent = new Dictionary<PdfDictionary, List<AnnotationReply>>(ReferenceEqualityComparer.Instance);
        var statusByParent = new Dictionary<PdfDictionary, (bool IsResolved, string? ResolvedBy)>(ReferenceEqualityComparer.Instance);

        for (var i = 0; i < annots.Elements.Count; i++)
        {
            var dict = ResolveDictionary(annots.Elements[i]);
            if (dict is null) continue;
            if (!string.Equals(dict.Elements.GetName("/Subtype"), "/Text", StringComparison.Ordinal))
                continue;
            if (!dict.Elements.TryGetValue("/IRT", out var irtItem) || irtItem is null || ResolveDictionary(irtItem) is not { } parentDict)
                continue;

            var childAuthor = dict.Elements.GetString("/T");
            var stateModel = dict.Elements.GetName("/StateModel");
            if (!string.IsNullOrEmpty(stateModel))
            {
                var state = dict.Elements.GetName("/State");
                var resolved = string.Equals(state, "/Marked", StringComparison.Ordinal)
                    || string.Equals(state, "/Completed", StringComparison.Ordinal);
                statusByParent[parentDict] = (resolved, resolved && !string.IsNullOrWhiteSpace(childAuthor) ? childAuthor : null);
                continue;
            }

            var replyText = dict.Elements.GetString("/Contents") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(replyText))
                continue;

            var replyNm = dict.Elements.GetString("/NM");
            var replyId = string.IsNullOrWhiteSpace(replyNm) ? $"{FallbackIdPrefix}{i}" : replyNm;
            var replyAuthorId = dict.Elements.GetString(AuthorIdKey);
            var replyDate = TryParsePdfDate(dict.Elements.GetString("/CreationDate"))
                ?? TryParsePdfDate(dict.Elements.GetString("/M"));
            if (!repliesByParent.TryGetValue(parentDict, out var list))
            {
                list = new List<AnnotationReply>();
                repliesByParent[parentDict] = list;
            }
            list.Add(new AnnotationReply(
                replyId,
                string.IsNullOrWhiteSpace(childAuthor) ? "Anônimo" : childAuthor,
                string.IsNullOrWhiteSpace(replyAuthorId) ? null : replyAuthorId,
                replyText,
                replyDate));
        }

        var result = new List<(int AnnotIndex, HighlightAnnotation Annotation)>();
        for (var i = 0; i < annots.Elements.Count; i++)
        {
            var dict = ResolveDictionary(annots.Elements[i]);
            if (dict is null) continue;
            if (!string.Equals(dict.Elements.GetName("/Subtype"), "/Highlight", StringComparison.Ordinal))
                continue;

            var pdfRects = ReadHighlightPdfRects(dict);
            if (pdfRects.Count == 0)
                continue;

            var quads = new List<VisualRect>(pdfRects.Count);
            foreach (var pdfRect in pdfRects)
            {
                var (left, top, width, height) = geom.PdfToVisualRect(pdfRect);
                if (width > 0 && height > 0)
                    quads.Add(new VisualRect(left, top, left + width, top + height));
            }

            if (quads.Count == 0)
                continue;

            var minLeft = quads.Min(q => q.Left);
            var minTop = quads.Min(q => q.Top);
            var maxRight = quads.Max(q => q.Right);
            var maxBottom = quads.Max(q => q.Bottom);

            var nm = dict.Elements.GetString("/NM");
            var id = string.IsNullOrWhiteSpace(nm) ? $"{FallbackIdPrefix}{i}" : nm;
            var text = dict.Elements.GetString("/Contents") ?? "";
            var color = ReadColorEntry(dict) ?? PdfColor.HighlightYellow;
            var author = dict.Elements.GetString("/T");
            var authorId = dict.Elements.GetString(AuthorIdKey);
            var modifiedAt = TryParsePdfDate(dict.Elements.GetString("/M"))
                ?? TryParsePdfDate(dict.Elements.GetString("/CreationDate"));
            statusByParent.TryGetValue(dict, out var status);
            repliesByParent.TryGetValue(dict, out var replies);
            var reactions = ReadReactions(dict);

            var annotation = new HighlightAnnotation(
                id,
                quads,
                minLeft,
                minTop,
                maxRight - minLeft,
                maxBottom - minTop,
                text,
                color,
                string.IsNullOrWhiteSpace(author) ? null : author,
                string.IsNullOrWhiteSpace(authorId) ? null : authorId,
                modifiedAt,
                status.IsResolved,
                status.ResolvedBy,
                replies is not null ? replies : Array.Empty<AnnotationReply>(),
                reactions);
            result.Add((i, annotation));
        }

        return result;
    }

    private static IReadOnlyList<PdfRect> ReadHighlightPdfRects(PdfDictionary dict)
    {
        var quadPoints = dict.Elements.GetArray("/QuadPoints");
        if (quadPoints is not null && quadPoints.Elements.Count >= 8)
        {
            var rects = new List<PdfRect>(quadPoints.Elements.Count / 8);
            for (var i = 0; i + 7 < quadPoints.Elements.Count; i += 8)
            {
                var xs = new[]
                {
                    quadPoints.Elements.GetReal(i),
                    quadPoints.Elements.GetReal(i + 2),
                    quadPoints.Elements.GetReal(i + 4),
                    quadPoints.Elements.GetReal(i + 6),
                };
                var ys = new[]
                {
                    quadPoints.Elements.GetReal(i + 1),
                    quadPoints.Elements.GetReal(i + 3),
                    quadPoints.Elements.GetReal(i + 5),
                    quadPoints.Elements.GetReal(i + 7),
                };

                var rect = NormalizeRect(xs.Min(), ys.Min(), xs.Max(), ys.Max());
                if (rect.Width > 0 && rect.Height > 0)
                    rects.Add(rect);
            }

            if (rects.Count > 0)
                return rects;
        }

        var rectArray = dict.Elements.GetArray("/Rect");
        if (rectArray is not null && rectArray.Elements.Count >= 4)
        {
            var pdfRect = NormalizeRect(
                rectArray.Elements.GetReal(0),
                rectArray.Elements.GetReal(1),
                rectArray.Elements.GetReal(2),
                rectArray.Elements.GetReal(3));
            if (pdfRect.Width > 0 && pdfRect.Height > 0)
                return new[] { pdfRect };
        }

        return Array.Empty<PdfRect>();
    }

    private static PdfColor? ReadColorEntry(PdfDictionary annotation)
    {
        var c = annotation.Elements.GetArray("/C");
        if (c is not null && c.Elements.Count >= 3)
        {
            return new PdfColor(
                ToByte(c.Elements.GetReal(0)),
                ToByte(c.Elements.GetReal(1)),
                ToByte(c.Elements.GetReal(2)));
        }

        if (c is not null && c.Elements.Count == 1)
        {
            var v = ToByte(c.Elements.GetReal(0));
            return new PdfColor(v, v, v);
        }

        return null;
    }

    private static (int Index, PdfDictionary Dictionary) FindAnnotationOrThrow(PdfPage page, string annotationId)
    {
        var annots = page.Elements.GetArray("/Annots");
        if (annots is not null)
        {
            if (annotationId.StartsWith(FallbackIdPrefix, StringComparison.Ordinal)
                && int.TryParse(annotationId[FallbackIdPrefix.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx)
                && idx >= 0 && idx < annots.Elements.Count)
            {
                var fallbackDict = ResolveDictionary(annots.Elements[idx]);
                if (fallbackDict is not null)
                    return (idx, fallbackDict);
            }

            for (var i = 0; i < annots.Elements.Count; i++)
            {
                var dict = ResolveDictionary(annots.Elements[i]);
                if (dict is null) continue;
                if (string.Equals(dict.Elements.GetString("/NM"), annotationId, StringComparison.Ordinal))
                    return (i, dict);
            }
        }

        throw new InvalidOperationException($"Anotação '{annotationId}' não encontrada na página.");
    }

    private static PdfDictionary? ResolveDictionary(PdfItem item) => item switch
    {
        PdfReference reference => reference.Value as PdfDictionary,
        PdfDictionary dictionary => dictionary,
        _ => null,
    };

    private static PdfRect NormalizeRect(double x1, double y1, double x2, double y2)
        => new(Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2));

    private static (double FontSize, PdfColor Color) ParseAppearanceStyle(PdfDictionary annotation)
    {
        var fontSize = 12.0;
        PdfColor? color = null;

        var da = annotation.Elements.GetString("/DA");
        if (!string.IsNullOrWhiteSpace(da))
        {
            var tokens = da.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < tokens.Length; i++)
            {
                if (tokens[i] == "Tf" && i >= 1
                    && double.TryParse(tokens[i - 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedSize)
                    && parsedSize > 0)
                {
                    fontSize = parsedSize;
                }
                else if (tokens[i] == "rg" && i >= 3
                    && TryParseChannel(tokens[i - 3], out var r)
                    && TryParseChannel(tokens[i - 2], out var g)
                    && TryParseChannel(tokens[i - 1], out var b))
                {
                    color = new PdfColor(r, g, b);
                }
                else if (tokens[i] == "g" && i >= 1 && TryParseChannel(tokens[i - 1], out var gray))
                {
                    color = new PdfColor(gray, gray, gray);
                }
            }
        }

        if (color is null)
        {
            var c = annotation.Elements.GetArray("/C");
            if (c is not null && c.Elements.Count >= 3)
            {
                color = new PdfColor(
                    ToByte(c.Elements.GetReal(0)),
                    ToByte(c.Elements.GetReal(1)),
                    ToByte(c.Elements.GetReal(2)));
            }
            else if (c is not null && c.Elements.Count == 1)
            {
                var v = ToByte(c.Elements.GetReal(0));
                color = new PdfColor(v, v, v);
            }
        }

        return (fontSize, color ?? PdfColor.Black);
    }

    private static bool TryParseChannel(string token, out byte value)
    {
        if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
        {
            value = ToByte(d);
            return true;
        }

        value = 0;
        return false;
    }

    private static byte ToByte(double unit) => (byte)Math.Clamp(Math.Round(unit * 255.0), 0, 255);

    /// <summary>Conversão entre coordenadas visuais (superior esquerdo) e espaço da página PDF (inferior esquerdo + rotação).</summary>
    internal readonly record struct PageGeometry(double BoxLeft, double BoxBottom, double BoxRight, double BoxTop, int Rotate)
    {
        public static PageGeometry From(PdfPage page)
        {
            // Lê as caixas sem as propriedades CropBox/MediaBox do PDFsharp: os getters delas CRIAM a chave quando ela
            // não existe, e um /CropBox [0 0 0 0] gravado no arquivo fazia o Acrobat imprimir a página em branco
            // (o PDFium ignora a caixa vazia na tela, por isso o defeito só aparecia ao imprimir).
            var box = ReadBox(page, "/CropBox");
            if (box.IsZero) box = ReadBox(page, "/MediaBox");
            if (box.IsZero) box = new PdfRectangle(new PdfSharp.Drawing.XRect(0, 0, 612, 792)); // sem MediaBox: o tamanho Carta, como o Acrobat
            var left = Math.Min(box.X1, box.X2);
            var right = Math.Max(box.X1, box.X2);
            var bottom = Math.Min(box.Y1, box.Y2);
            var top = Math.Max(box.Y1, box.Y2);
            var rotate = ((page.Rotate % 360) + 360) % 360;
            return new PageGeometry(left, bottom, right, top, rotate);
        }

        private static PdfRectangle ReadBox(PdfPage page, string key)
        {
            var box = page.Elements.ContainsKey(key) ? page.Elements.GetRectangle(key) : new PdfRectangle();
            return box.Width == 0 || box.Height == 0 ? new PdfRectangle() : box;
        }

        public PdfRect VisualToPdfRect(double left, double top, double width, double height) => Rotate switch
        {
            90 => new PdfRect(BoxLeft + top, BoxBottom + left, BoxLeft + top + height, BoxBottom + left + width),
            180 => new PdfRect(BoxRight - left - width, BoxBottom + top, BoxRight - left, BoxBottom + top + height),
            270 => new PdfRect(BoxRight - top - height, BoxTop - left - width, BoxRight - top, BoxTop - left),
            _ => new PdfRect(BoxLeft + left, BoxTop - top - height, BoxLeft + left + width, BoxTop - top),
        };

        public (double Left, double Top, double Width, double Height) PdfToVisualRect(PdfRect r) => Rotate switch
        {
            90 => (r.Bottom - BoxBottom, r.Left - BoxLeft, r.Height, r.Width),
            180 => (BoxRight - r.Right, r.Bottom - BoxBottom, r.Width, r.Height),
            270 => (BoxTop - r.Top, BoxRight - r.Right, r.Height, r.Width),
            _ => (r.Left - BoxLeft, BoxTop - r.Top, r.Width, r.Height),
        };
    }

    /// <summary>Abre o PDF com o PDFsharp, aplica <paramref name="edit"/> na página e devolve os bytes gravados.</summary>
    internal static byte[] Edit(ReadOnlyMemory<byte> pdf, int pageIndex, Action<PdfDocument, PdfPage> edit)
    {
        using var document = PdfSharpEditor.Open(pdf, PdfDocumentOpenMode.Modify);
        if (pageIndex < 0 || pageIndex >= document.PageCount)
            throw new ArgumentOutOfRangeException(
                nameof(pageIndex), pageIndex, $"Página fora do intervalo (0 a {document.PageCount - 1}).");

        try
        {
            RemoveEmptyCropBoxes(document);
            edit(document, document.Pages[pageIndex]);
        }
        catch (Exception ex) when (PdfSharpEditor.IsPdfSharpFailure(ex))
        {
            throw PdfSharpEditor.Wrap(ex);
        }
        return PdfSharpEditor.SaveToBytes(document);
    }

    /// <summary>
    /// Conserta arquivos gravados por versões anteriores do Quillio, que deixavam um <c>/CropBox [0 0 0 0]</c> na página
    /// anotada. Uma caixa de área zero é inválida e faz o Acrobat imprimir a página em branco; sem ela, vale a MediaBox.
    /// </summary>
    private static void RemoveEmptyCropBoxes(PdfDocument document)
    {
        foreach (var page in document.Pages)
        {
            if (!page.Elements.ContainsKey("/CropBox")) continue;
            var box = page.Elements.GetRectangle("/CropBox");
            if (box.Width == 0 || box.Height == 0)
                page.Elements.Remove("/CropBox");
        }
    }

    private const string AuthorIdKey = "/QuillioAuthorId";
    private const string ReactionsKey = "/QuillioReactions";

    /// <summary>Cria o dicionário comum às anotações e o acrescenta ao fim de <c>/Annots</c> da página.</summary>
    private static PdfDictionary NewAnnotation(
        PdfDocument document,
        PdfPage page,
        string subtype,
        PdfRect rect,
        PdfColor color,
        string? contents,
        string? id,
        string? author = null,
        string? authorId = null,
        DateTimeOffset? createdAt = null)
    {
        var when = createdAt ?? DateTimeOffset.Now;
        var dateString = PdfDate(when);
        var annotation = new PdfDictionary(document);
        annotation.Elements.SetName("/Type", "/Annot");
        annotation.Elements.SetName("/Subtype", subtype);
        annotation.Elements["/Rect"] = ToPdfArray(document, rect);
        annotation.Elements["/C"] = new PdfArray(document,
            new PdfReal(color.R / 255.0), new PdfReal(color.G / 255.0), new PdfReal(color.B / 255.0));
        annotation.Elements.SetInteger("/F", 4); // imprimir junto com a página
        annotation.Elements["/NM"] = new PdfString(id ?? Guid.NewGuid().ToString("D"));
        annotation.Elements["/CreationDate"] = new PdfString(dateString);
        annotation.Elements["/M"] = new PdfString(dateString);
        if (!string.IsNullOrWhiteSpace(author))
            annotation.Elements["/T"] = new PdfString(author.Trim(), PdfStringEncoding.Unicode);
        if (!string.IsNullOrWhiteSpace(authorId))
            annotation.Elements[AuthorIdKey] = new PdfString(authorId.Trim());
        if (contents is not null)
            annotation.Elements["/Contents"] = new PdfString(contents, PdfStringEncoding.Unicode);
        annotation.Elements.SetReference("/P", page);
        document.Internals.AddObject(annotation);

        // /Annots pode não existir, estar na própria página ou ser uma referência para um array compartilhado.
        var annots = page.Elements.GetArray("/Annots");
        if (annots is null)
        {
            annots = new PdfArray(document);
            page.Elements["/Annots"] = annots;
        }
        annots.Elements.Add(annotation.Reference!);
        return annotation;
    }

    private static bool ReferencesTarget(PdfDictionary candidate, PdfDictionary target)
        => candidate.Elements.TryGetValue("/IRT", out var item)
            && item is not null
            && ReferenceEquals(ResolveDictionary(item), target);

    private static bool IsSameAuthor(string authorA, string? authorIdA, string authorB, string? authorIdB)
    {
        if (!string.IsNullOrWhiteSpace(authorIdA) && !string.IsNullOrWhiteSpace(authorIdB))
            return string.Equals(authorIdA, authorIdB, StringComparison.Ordinal);

        return string.Equals(authorA.Trim(), authorB.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<AnnotationReaction> ReadReactions(PdfDictionary dict)
    {
        var raw = dict.Elements.GetString(ReactionsKey);
        if (string.IsNullOrWhiteSpace(raw))
            return Array.Empty<AnnotationReaction>();

        try
        {
            var parsed = JsonSerializer.Deserialize<List<AnnotationReaction>>(raw);
            return parsed is { Count: > 0 } ? DeduplicateReactions(parsed) : Array.Empty<AnnotationReaction>();
        }
        catch (JsonException)
        {
            return Array.Empty<AnnotationReaction>();
        }
    }

    private static void WriteReactions(PdfDictionary dict, IReadOnlyList<AnnotationReaction> reactions)
    {
        if (reactions.Count == 0)
        {
            dict.Elements.Remove(ReactionsKey);
            return;
        }

        var json = JsonSerializer.Serialize(reactions);
        dict.Elements[ReactionsKey] = new PdfString(json, PdfStringEncoding.Unicode);
    }

    private static List<AnnotationReaction> DeduplicateReactions(IEnumerable<AnnotationReaction> reactions)
    {
        var result = new List<AnnotationReaction>();
        foreach (var r in reactions)
        {
            if (string.IsNullOrWhiteSpace(r.Emoji) || string.IsNullOrWhiteSpace(r.Author))
                continue;
            if (!result.Any(existing =>
                string.Equals(existing.Emoji, r.Emoji, StringComparison.Ordinal)
                && IsSameAuthor(existing.Author, existing.AuthorId, r.Author, r.AuthorId)))
            {
                result.Add(r);
            }
        }
        return result;
    }

    private static PdfArray ToPdfArray(PdfDocument document, PdfRect rect)
        => new(document, new PdfReal(rect.Left), new PdfReal(rect.Bottom), new PdfReal(rect.Right), new PdfReal(rect.Top));

    /// <summary>
    /// Grava a aparência normal (<c>/AP /N</c>) como um XObject de formulário. Leitores que não geram aparência
    /// sozinhos (como o Poppler para <c>FreeText</c>) dependem disto.
    /// </summary>
    private static void SetAppearance(
        PdfDocument document, PdfDictionary annotation, PdfRect bbox, double[]? matrix, PdfDictionary resources, byte[] content)
    {
        var form = new PdfDictionary(document);
        form.Elements.SetName("/Type", "/XObject");
        form.Elements.SetName("/Subtype", "/Form");
        form.Elements["/BBox"] = ToPdfArray(document, bbox);
        if (matrix is not null)
        {
            var m = new PdfArray(document);
            foreach (var v in matrix) m.Elements.Add(new PdfReal(v));
            form.Elements["/Matrix"] = m;
        }
        form.Elements["/Resources"] = resources;
        form.CreateStream(content);
        document.Internals.AddObject(form);

        var appearance = new PdfDictionary(document);
        appearance.Elements.SetReference("/N", form);
        annotation.Elements["/AP"] = appearance;
    }

    private static string Num(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Rgb(PdfColor c) => $"{Num(c.R / 255.0)} {Num(c.G / 255.0)} {Num(c.B / 255.0)}";

    private static string PdfDate(DateTimeOffset when)
    {
        var offset = when.Offset;
        var sign = offset < TimeSpan.Zero ? '-' : '+';
        offset = offset.Duration();
        return $"D:{when:yyyyMMddHHmmss}{sign}{offset.Hours:00}'{offset.Minutes:00}'";
    }

    private static DateTimeOffset? TryParsePdfDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var s = raw.Trim();
        if (s.StartsWith("D:", StringComparison.Ordinal))
            s = s[2..];

        if (s.Length < 14)
            return null;

        if (!int.TryParse(s[..4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var year)
            || !int.TryParse(s[4..6], NumberStyles.Integer, CultureInfo.InvariantCulture, out var month)
            || !int.TryParse(s[6..8], NumberStyles.Integer, CultureInfo.InvariantCulture, out var day)
            || !int.TryParse(s[8..10], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hour)
            || !int.TryParse(s[10..12], NumberStyles.Integer, CultureInfo.InvariantCulture, out var minute)
            || !int.TryParse(s[12..14], NumberStyles.Integer, CultureInfo.InvariantCulture, out var second))
        {
            return null;
        }

        var offset = TimeSpan.Zero;
        if (s.Length > 14)
        {
            var tz = s[14..].Replace("'", string.Empty, StringComparison.Ordinal);
            if (tz.Length >= 3 && (tz[0] == '+' || tz[0] == '-'))
            {
                var sign = tz[0] == '-' ? -1 : 1;
                if (int.TryParse(tz[1..3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var tzH))
                {
                    var tzM = tz.Length >= 5 && int.TryParse(tz[3..5], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) ? m : 0;
                    offset = new TimeSpan(sign * tzH, sign * tzM, 0);
                }
            }
        }

        try
        {
            return new DateTimeOffset(year, month, day, hour, minute, second, offset);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>Métricas e codificação da Helvetica com WinAnsiEncoding (uma das 14 fontes padrão do PDF).</summary>
    internal static class StandardFont
    {
        /// <summary>Altura das maiúsculas acima da linha de base, em unidades da fonte (1 = tamanho da fonte).</summary>
        public const double Ascent = 0.718;

        /// <summary>Profundidade abaixo da linha de base (negativa).</summary>
        public const double Descent = -0.207;

        /// <summary>Larguras (milésimos do tamanho) dos códigos 32 a 255 da WinAnsiEncoding, da AFM da Helvetica.</summary>
        private static readonly short[] Widths =
        {
            278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278,
            556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
            1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778,
            667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
            333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556,
            556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584, 350,
            556, 350, 222, 556, 333, 1000, 556, 556, 333, 1000, 667, 333, 1000, 350, 611, 350,
            350, 222, 222, 333, 333, 350, 556, 1000, 333, 1000, 500, 333, 944, 350, 500, 667,
            278, 333, 556, 556, 556, 556, 260, 556, 333, 737, 370, 556, 584, 333, 737, 333,
            400, 584, 333, 333, 333, 556, 537, 278, 333, 333, 365, 556, 834, 834, 834, 611,
            667, 667, 667, 667, 667, 667, 1000, 722, 667, 667, 667, 667, 278, 278, 278, 278,
            722, 722, 778, 778, 778, 778, 778, 584, 778, 722, 722, 722, 722, 667, 667, 611,
            556, 556, 556, 556, 556, 556, 889, 500, 556, 556, 556, 556, 278, 278, 278, 278,
            556, 556, 556, 556, 556, 556, 556, 584, 611, 556, 556, 556, 556, 500, 556, 500,
        };

        /// <summary>
        /// Os códigos 0x80 a 0x9F da WinAnsiEncoding (iguais aos do Windows-1252). Fora dessa faixa, os códigos 0x20 a
        /// 0x7E e 0xA0 a 0xFF coincidem com o próprio caractere Unicode. Tabela própria para não depender do registro do
        /// provedor de páginas de código do .NET.
        /// </summary>
        private static readonly Dictionary<char, byte> Windows1252High = new()
        {
            ['€'] = 0x80, ['‚'] = 0x82, ['ƒ'] = 0x83, ['„'] = 0x84, ['…'] = 0x85, ['†'] = 0x86, ['‡'] = 0x87,
            ['ˆ'] = 0x88, ['‰'] = 0x89, ['Š'] = 0x8A, ['‹'] = 0x8B, ['Œ'] = 0x8C, ['Ž'] = 0x8E, ['‘'] = 0x91,
            ['’'] = 0x92, ['“'] = 0x93, ['”'] = 0x94, ['•'] = 0x95, ['–'] = 0x96, ['—'] = 0x97, ['˜'] = 0x98,
            ['™'] = 0x99, ['š'] = 0x9A, ['›'] = 0x9B, ['œ'] = 0x9C, ['ž'] = 0x9E, ['Ÿ'] = 0x9F,
        };

        /// <summary>Código WinAnsi do caractere, ou <c>?</c> quando ele não existe nessa codificação.</summary>
        public static byte Encode(char c)
        {
            if (c is >= ' ' and <= '~' or >= ' ' and <= 'ÿ') return (byte)c;
            if (c == '\t') return (byte)' ';
            return Windows1252High.TryGetValue(c, out var code) ? code : (byte)'?';
        }

        /// <summary>Largura do texto em pontos.</summary>
        public static double Measure(string text, double fontSize)
            => text.Sum(c => Widths[Encode(c) - 32]) * fontSize / 1000;

        /// <summary>Codifica a linha como o conteúdo de uma string literal do PDF, escapando <c>\ ( )</c>.</summary>
        public static byte[] EncodeLiteral(string line)
        {
            var bytes = new List<byte>(line.Length);
            foreach (var c in line)
            {
                var code = Encode(c);
                if (code is (byte)'\\' or (byte)'(' or (byte)')') bytes.Add((byte)'\\');
                bytes.Add(code);
            }
            return bytes.ToArray();
        }

        /// <summary>
        /// Quebra o texto em linhas que cabem em <paramref name="maxWidth"/> pontos, entre palavras. Uma palavra mais
        /// larga que a caixa é partida por caracteres. Parágrafos (<c>\n</c>) começam linha nova; linhas vazias ficam.
        /// </summary>
        public static List<string> Wrap(string text, double fontSize, double maxWidth)
        {
            var lines = new List<string>();
            foreach (var paragraph in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                var current = "";
                foreach (var word in paragraph.Split(' '))
                {
                    var candidate = current.Length == 0 ? word : current + " " + word;
                    if (Measure(candidate, fontSize) <= maxWidth)
                    {
                        current = candidate;
                        continue;
                    }

                    if (current.Length > 0) lines.Add(current);
                    current = word;
                    while (current.Length > 1 && Measure(current, fontSize) > maxWidth)
                    {
                        var fit = 1;
                        while (fit < current.Length && Measure(current[..(fit + 1)], fontSize) <= maxWidth) fit++;
                        lines.Add(current[..fit]);
                        current = current[fit..];
                    }
                }
                lines.Add(current);
            }
            return lines;
        }
    }
}
