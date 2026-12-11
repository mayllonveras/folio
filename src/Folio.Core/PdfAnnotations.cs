using System.Globalization;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Folio.Core;

/// <summary>Cor RGB de uma anotação (0 a 255 por canal).</summary>
public readonly record struct PdfColor(byte R, byte G, byte B)
{
    public static PdfColor Black { get; } = new(0, 0, 0);

    /// <summary>Amarelo do destaque, próximo ao do Preview.</summary>
    public static PdfColor HighlightYellow { get; } = new(255, 230, 0);
}

/// <summary>
/// Retângulo em pontos no espaço da página do PDF: origem no canto <b>inferior</b> esquerdo, y cresce para cima.
/// Quem converte da tela (pixels, zoom, rotação) é a interface (#11).
/// </summary>
public readonly record struct PdfRect(double Left, double Bottom, double Right, double Top)
{
    public double Width => Right - Left;
    public double Height => Top - Bottom;
}

/// <summary>
/// Grava anotações padrão do PDF (destaque e texto livre) para que apareçam e continuem editáveis em outros leitores.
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

    /// <summary>
    /// Acrescenta uma caixa de texto (<c>/FreeText</c>) com o canto superior esquerdo em (<paramref name="left"/>,
    /// <paramref name="top"/>) e largura <paramref name="width"/>. O texto quebra linhas sozinho e a altura da caixa
    /// cresce conforme o texto, como no Preview. Quebras de linha do próprio texto (<c>\n</c>) são respeitadas.
    /// </summary>
    public static byte[] AddFreeText(
        ReadOnlyMemory<byte> pdf, int pageIndex, double left, double top, double width, string text,
        double fontSize = 12, PdfColor? color = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("O texto está vazio.", nameof(text));
        if (!(fontSize > 0) || double.IsInfinity(fontSize))
            throw new ArgumentOutOfRangeException(nameof(fontSize), fontSize, "O tamanho da fonte deve ser positivo.");
        if (!(width > 2 * Padding) || double.IsInfinity(width))
            throw new ArgumentOutOfRangeException(nameof(width), width, "A caixa de texto é estreita demais.");

        var ink = color ?? PdfColor.Black;
        var lines = StandardFont.Wrap(text, fontSize, width - 2 * Padding);
        var leading = fontSize * LineSpacing;
        var height = 2 * Padding + (lines.Count - 1) * leading + (StandardFont.Ascent - StandardFont.Descent) * fontSize;
        var rect = new PdfRect(left, top - height, left + width, top);

        // Aparência: a primeira linha de base fica abaixo do topo pela altura das maiúsculas da Helvetica.
        var content = new StringBuilder();
        content.Append("/Tx BMC q BT ")
            .Append('/').Append(FontResourceName).Append(' ').Append(Num(fontSize)).Append(" Tf ")
            .Append(Rgb(ink)).Append(" rg ")
            .Append(Num(leading)).Append(" TL ")
            .Append(Num(rect.Left + Padding)).Append(' ')
            .Append(Num(rect.Top - Padding - StandardFont.Ascent * fontSize)).Append(" Td ");
        var appearance = new List<byte>(Encoding.ASCII.GetBytes(content.ToString()));
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0) appearance.AddRange("T* "u8.ToArray());
            appearance.Add((byte)'(');
            appearance.AddRange(StandardFont.EncodeLiteral(lines[i]));
            appearance.AddRange(") Tj "u8.ToArray());
        }
        appearance.AddRange("ET Q EMC"u8.ToArray());

        return Edit(pdf, pageIndex, (document, page) =>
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

            var annotation = NewAnnotation(document, page, "/FreeText", rect, ink, text);
            // Sem isto a borda padrão de uma FreeText é de 1 pt, e o Acrobat desenha um retângulo ao editar.
            var border = new PdfDictionary(document);
            border.Elements.SetInteger("/W", 0);
            annotation.Elements["/BS"] = border;
            annotation.Elements.SetString("/DA", $"/{FontResourceName} {Num(fontSize)} Tf {Rgb(ink)} rg");
            annotation.Elements.SetInteger("/Q", 0); // alinhado à esquerda
            SetAppearance(document, annotation, rect, resources, appearance.ToArray());
        });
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
            var state = new PdfDictionary(document);
            state.Elements.SetName("/Type", "/ExtGState");
            state.Elements.SetName("/BM", "/Multiply");
            var states = new PdfDictionary(document);
            states.Elements["/GS0"] = state;
            var resources = new PdfDictionary(document);
            resources.Elements["/ExtGState"] = states;

            var annotation = NewAnnotation(document, page, "/Highlight", bounds, ink, contents: null);
            // Ordem convencional de cada quadrilátero (a do Acrobat): superior esquerdo, superior direito,
            // inferior esquerdo, inferior direito.
            var quads = new PdfArray(document);
            foreach (var a in areas)
                foreach (var value in new[] { a.Left, a.Top, a.Right, a.Top, a.Left, a.Bottom, a.Right, a.Bottom })
                    quads.Elements.Add(new PdfReal(value));
            annotation.Elements["/QuadPoints"] = quads;
            SetAppearance(document, annotation, bounds, resources, Encoding.ASCII.GetBytes(content.ToString()));
        });
    }

    /// <summary>Abre o PDF com o PDFsharp, aplica <paramref name="edit"/> na página e devolve os bytes gravados.</summary>
    private static byte[] Edit(ReadOnlyMemory<byte> pdf, int pageIndex, Action<PdfDocument, PdfPage> edit)
    {
        using var document = PdfOperations.Open(pdf, PdfDocumentOpenMode.Modify);
        if (pageIndex < 0 || pageIndex >= document.PageCount)
            throw new ArgumentOutOfRangeException(
                nameof(pageIndex), pageIndex, $"Página fora do intervalo (0 a {document.PageCount - 1}).");

        try
        {
            edit(document, document.Pages[pageIndex]);
        }
        catch (Exception ex) when (PdfOperations.IsPdfSharpFailure(ex))
        {
            throw PdfOperations.Wrap(ex);
        }
        return PdfOperations.SaveToBytes(document);
    }

    /// <summary>Cria o dicionário comum às anotações e o acrescenta ao fim de <c>/Annots</c> da página.</summary>
    private static PdfDictionary NewAnnotation(
        PdfDocument document, PdfPage page, string subtype, PdfRect rect, PdfColor color, string? contents)
    {
        var annotation = new PdfDictionary(document);
        annotation.Elements.SetName("/Type", "/Annot");
        annotation.Elements.SetName("/Subtype", subtype);
        annotation.Elements["/Rect"] = new PdfArray(document,
            new PdfReal(rect.Left), new PdfReal(rect.Bottom), new PdfReal(rect.Right), new PdfReal(rect.Top));
        annotation.Elements["/C"] = new PdfArray(document,
            new PdfReal(color.R / 255.0), new PdfReal(color.G / 255.0), new PdfReal(color.B / 255.0));
        annotation.Elements.SetInteger("/F", 4); // imprimir junto com a página
        annotation.Elements["/NM"] = new PdfString(Guid.NewGuid().ToString("D"));
        annotation.Elements["/M"] = new PdfString(PdfDate(DateTimeOffset.Now));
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

    /// <summary>
    /// Grava a aparência normal (<c>/AP /N</c>) como um XObject de formulário. O <c>/BBox</c> é o próprio retângulo da
    /// anotação, então o conteúdo usa as coordenadas da página. Leitores que não geram aparência sozinhos (como o
    /// Poppler para <c>FreeText</c>) dependem disto.
    /// </summary>
    private static void SetAppearance(
        PdfDocument document, PdfDictionary annotation, PdfRect rect, PdfDictionary resources, byte[] content)
    {
        var form = new PdfDictionary(document);
        form.Elements.SetName("/Type", "/XObject");
        form.Elements.SetName("/Subtype", "/Form");
        form.Elements["/BBox"] = new PdfArray(document,
            new PdfReal(rect.Left), new PdfReal(rect.Bottom), new PdfReal(rect.Right), new PdfReal(rect.Top));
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
