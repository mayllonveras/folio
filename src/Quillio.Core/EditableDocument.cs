namespace Quillio.Core;

/// <summary>
/// Documento PDF mantido em memória que aceita operações de edição, reabre o <see cref="PdfRenderer"/>
/// com os novos bytes sem usar arquivos temporários e notifica quais páginas mudaram.
/// </summary>
public sealed class EditableDocument : IDisposable
{
    /// <summary>Limite padrão de passos mantidos na pilha de desfazer por documento.</summary>
    public const int DefaultMaxUndoSteps = 50;

    /// <summary>Limite padrão de memória do histórico (desfazer + refazer) por documento: 128 MB.</summary>
    public const long DefaultMaxHistoryBytes = 128L * 1024 * 1024;

    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _editGate = new(1, 1);
    private readonly IPdfEditor _editor;
    private readonly int _maxUndoSteps;
    private readonly long _maxHistoryBytes;
    private readonly List<HistoryEntry> _undoStack = new();
    private readonly List<HistoryEntry> _redoStack = new();

    // Sempre alocado no heap de objetos fixados e nunca modificado após criado,
    // podendo ser compartilhado com segurança com o PdfRenderer atual.
    private byte[] _bytes;
    private PdfRenderer? _renderer;
    private string? _filePath;
    private long _historyBytes;
    private long _currentStateId;
    private long _savedStateId;
    private long _nextStateId = 1;
    private bool _disposed;

    private sealed record HistoryEntry(byte[] Bytes, long StateId, DocumentChange ForwardChange);

    private EditableDocument(
        byte[] pinnedBytes,
        PdfRenderer renderer,
        string? filePath,
        IPdfEditor editor,
        int maxUndoSteps,
        long maxHistoryBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxUndoSteps);
        ArgumentOutOfRangeException.ThrowIfNegative(maxHistoryBytes);

        _bytes = pinnedBytes;
        _renderer = renderer;
        _filePath = filePath;
        _editor = editor;
        _maxUndoSteps = maxUndoSteps;
        _maxHistoryBytes = maxHistoryBytes;
    }

    /// <summary>
    /// Motor usado quando nenhum é informado: o PDFsharp primeiro e, se ele não conseguir processar o PDF,
    /// o PDFium (ver <see cref="FallbackPdfEditor"/>).
    /// </summary>
    public static IPdfEditor DefaultEditor { get; } =
        new FallbackPdfEditor(PdfSharpEditor.Instance, PdfiumEditor.Instance);

    /// <summary>Motor que executa as edições deste documento.</summary>
    public IPdfEditor Editor => _editor;

    /// <summary>
    /// Disparado logo após uma edição ser aplicada ao estado do documento. O evento roda com o documento ainda
    /// "ocupado" (o semáforo de edição só é liberado depois): para encadear outra edição a partir do tratador,
    /// apenas inicie o método <c>...Async</c> sem aguardá-lo nem bloqueá-lo de forma síncrona.
    /// </summary>
    public event EventHandler<DocumentChangedEventArgs>? Changed;

    /// <summary>
    /// Disparado após o documento ser gravado em disco (<see cref="Save"/>, <see cref="SaveAs"/> e versões
    /// assíncronas) ou marcado como salvo (<see cref="MarkSaved"/>).
    /// </summary>
    public event EventHandler? Saved;

    /// <summary>Caminho de origem no disco, ou <c>null</c> se o documento foi aberto só a partir de bytes.</summary>
    public string? FilePath
    {
        get { lock (_stateLock) return _filePath; }
    }

    /// <summary>Indica se o estado atual difere da abertura ou da última gravação.</summary>
    public bool HasUnsavedChanges
    {
        get { lock (_stateLock) return _currentStateId != _savedStateId; }
    }

    /// <summary>Indica se há ao menos uma edição disponível para desfazer.</summary>
    public bool CanUndo
    {
        get { lock (_stateLock) return !_disposed && _undoStack.Count > 0; }
    }

    /// <summary>Indica se há ao menos uma edição desfeita disponível para refazer.</summary>
    public bool CanRedo
    {
        get { lock (_stateLock) return !_disposed && _redoStack.Count > 0; }
    }

    /// <summary>Quantidade de passos atualmente armazenados na pilha de desfazer.</summary>
    public int UndoCount
    {
        get { lock (_stateLock) return _undoStack.Count; }
    }

    /// <summary>Quantidade de passos atualmente armazenados na pilha de refazer.</summary>
    public int RedoCount
    {
        get { lock (_stateLock) return _redoStack.Count; }
    }

    /// <summary>Total aproximado de bytes retidos pelo histórico de desfazer e refazer.</summary>
    public long HistoryBytes
    {
        get { lock (_stateLock) return _historyBytes; }
    }

    /// <summary>Número atual de páginas.</summary>
    public int PageCount => PageSizes.Count;

    /// <summary>Tamanho atual de cada página em pontos.</summary>
    public IReadOnlyList<PdfPageSize> PageSizes
    {
        get
        {
            lock (_stateLock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _renderer!.PageSizes;
            }
        }
    }

    /// <summary>Visão somente leitura dos bytes atuais do PDF em memória.</summary>
    public ReadOnlyMemory<byte> CurrentBytes
    {
        get
        {
            lock (_stateLock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _bytes;
            }
        }
    }

    /// <summary>
    /// Abre um PDF do disco para edição em memória. Lança <see cref="PdfOpenException"/> se não for possível abrir.
    /// <paramref name="editor"/> é o motor das edições; o padrão é o <see cref="DefaultEditor"/>.
    /// </summary>
    public static EditableDocument Open(
        string path,
        IPdfEditor? editor = null,
        int maxUndoSteps = DefaultMaxUndoSteps,
        long maxHistoryBytes = DefaultMaxHistoryBytes)
    {
        var pinned = PdfRenderer.ReadPinnedFile(path);
        var renderer = PdfRenderer.OpenPinned(pinned);
        return new EditableDocument(pinned, renderer, path, editor ?? DefaultEditor, maxUndoSteps, maxHistoryBytes);
    }

    /// <summary>Abre um PDF a partir de bytes já em memória. Lança <see cref="PdfOpenException"/> se não for possível abrir.</summary>
    public static EditableDocument Open(
        ReadOnlySpan<byte> pdfBytes,
        string? filePath = null,
        IPdfEditor? editor = null,
        int maxUndoSteps = DefaultMaxUndoSteps,
        long maxHistoryBytes = DefaultMaxHistoryBytes)
    {
        if (pdfBytes.IsEmpty)
            throw new PdfOpenException(PdfOpenFailure.InvalidFormat, "O arquivo está vazio.");

        var pinned = PdfRenderer.PinCopy(pdfBytes);
        var renderer = PdfRenderer.OpenPinned(pinned);
        return new EditableDocument(pinned, renderer, filePath, editor ?? DefaultEditor, maxUndoSteps, maxHistoryBytes);
    }

    /// <summary>Renderiza a página <paramref name="pageIndex"/> usando o <see cref="PdfRenderer"/> atual.</summary>
    public RenderedPage RenderPage(int pageIndex, double scale)
    {
        PdfRenderer renderer;
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            renderer = _renderer!;
        }

        return renderer.Render(pageIndex, scale);
    }

    /// <summary>Renderiza apenas uma área retangular da página <paramref name="pageIndex"/> em pontos do PDF.</summary>
    public RenderedPage RenderPageArea(
        int pageIndex,
        double leftPoints,
        double topPoints,
        double widthPoints,
        double heightPoints,
        double scale)
    {
        PdfRenderer renderer;
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            renderer = _renderer!;
        }

        return renderer.RenderArea(pageIndex, leftPoints, topPoints, widthPoints, heightPoints, scale);
    }

    /// <summary>Seleciona o texto entre dois pontos visuais da página <paramref name="pageIndex"/>.</summary>
    public PageTextSelection SelectText(
        int pageIndex, double startX, double startY, double endX, double endY)
    {
        PdfRenderer renderer;
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            renderer = _renderer!;
        }

        return renderer.SelectText(pageIndex, startX, startY, endX, endY);
    }

    /// <summary>Verifica se há texto sob o ponto visual informado e retorna a linha correspondente.</summary>
    public PageTextSelection HitTestTextAt(int pageIndex, double visualX, double visualY)
    {
        PdfRenderer renderer;
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            renderer = _renderer!;
        }

        return renderer.HitTestTextAt(pageIndex, visualX, visualY);
    }

    /// <summary>Abre um <see cref="PdfRenderer"/> independente a partir do estado atual em memória.</summary>
    public PdfRenderer OpenRenderer()
    {
        byte[] bytes;
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            bytes = _bytes;
        }

        return PdfRenderer.OpenPinned(bytes);
    }

    /// <summary>
    /// Grava o estado atual de forma atômica no próprio <see cref="FilePath"/>.
    /// Lança <see cref="InvalidOperationException"/> se o documento não tiver caminho, ou
    /// <see cref="PdfSaveException"/> em caso de falha de disco (sem perder as edições em memória).
    /// </summary>
    public void Save() => SaveCore(targetPath: null);

    /// <summary>Versão assíncrona de <see cref="Save"/>: grava em segundo plano e dispara <see cref="Saved"/> no contexto do chamador.</summary>
    public Task SaveAsync(CancellationToken cancellationToken = default)
        => SaveCoreAsync(targetPath: null, cancellationToken);

    /// <summary>
    /// Grava o estado atual de forma atômica em <paramref name="path"/> e passa a apontar <see cref="FilePath"/>
    /// para esse caminho, sem alterar o arquivo anterior. Lança <see cref="PdfSaveException"/> em caso de falha.
    /// </summary>
    public void SaveAs(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        SaveCore(targetPath: path);
    }

    /// <summary>Versão assíncrona de <see cref="SaveAs"/>: grava em segundo plano e dispara <see cref="Saved"/> no contexto do chamador.</summary>
    public Task SaveAsAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return SaveCoreAsync(targetPath: path, cancellationToken);
    }

    /// <summary>Marca o estado atual como salvo e opcionalmente atualiza <see cref="FilePath"/> (por exemplo, após Salvar como).</summary>
    public void MarkSaved(string? newFilePath = null)
    {
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _savedStateId = _currentStateId;
            if (newFilePath is not null)
                _filePath = newFilePath;
        }

        Saved?.Invoke(this, EventArgs.Empty);
    }

    private void SaveCore(string? targetPath)
    {
        var (bytes, stateId, destination) = CaptureSaveSnapshot(targetPath);
        AtomicFileWriter.Write(destination, bytes);
        CommitSaved(stateId, targetPath);
    }

    private async Task SaveCoreAsync(string? targetPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (bytes, stateId, destination) = CaptureSaveSnapshot(targetPath);
        await Task.Run(() => AtomicFileWriter.Write(destination, bytes), cancellationToken);
        CommitSaved(stateId, targetPath);
    }

    private (byte[] Bytes, long StateId, string Destination) CaptureSaveSnapshot(string? targetPath)
    {
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var destination = targetPath ?? _filePath;
            if (string.IsNullOrWhiteSpace(destination))
            {
                throw new InvalidOperationException(
                    "O documento ainda não tem um caminho de arquivo. Use SaveAs para escolher onde salvar.");
            }

            return (_bytes, _currentStateId, destination);
        }
    }

    private void CommitSaved(long savedStateId, string? newFilePath)
    {
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (newFilePath is not null)
                _filePath = newFilePath;

            // Registra o identificador que foi para o disco: se nenhuma edição entrou no meio do caminho,
            // HasUnsavedChanges vira false; se entrou e depois o usuário desfizer até este ponto, também volta a false.
            _savedStateId = savedStateId;
        }

        Saved?.Invoke(this, EventArgs.Empty);
    }

    // ---- Operações de página integradas ----

    /// <summary>Remove as páginas indicadas fora da thread chamadora e aplica o novo estado ao retornar.</summary>
    public Task<DocumentChange> RemovePagesAsync(IEnumerable<int> pageIndexes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pageIndexes);
        var indexes = pageIndexes.Distinct().OrderBy(i => i).ToArray();

        return ApplyAsync((bytes, oldPageCount) =>
        {
            var updated = _editor.RemovePages(bytes, indexes);
            return (updated, DocumentChange.ForRemovedPages(oldPageCount, indexes));
        }, markUnsaved: true, cancellationToken);
    }

    /// <summary>Insere uma página em branco em <paramref name="atIndex"/> com o tamanho da página vizinha, fora da thread chamadora.</summary>
    public Task<DocumentChange> InsertBlankPageAsync(int atIndex, CancellationToken cancellationToken = default)
        => ApplyAsync((bytes, oldPageCount) =>
        {
            var updated = _editor.InsertBlankPage(bytes, atIndex);
            return (updated, DocumentChange.ForInsertedPages(oldPageCount, atIndex, insertedCount: 1));
        }, markUnsaved: true, cancellationToken);

    /// <summary>Copia páginas de <paramref name="sourcePdfBytes"/> para a posição <paramref name="atIndex"/> fora da thread chamadora.</summary>
    public Task<DocumentChange> InsertPagesFromAsync(
        ReadOnlyMemory<byte> sourcePdfBytes,
        IEnumerable<int> sourcePageIndexes,
        int atIndex,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourcePageIndexes);
        var indexes = sourcePageIndexes.ToArray();

        return ApplyAsync((bytes, oldPageCount) =>
        {
            var updated = _editor.InsertPagesFrom(bytes, sourcePdfBytes, indexes, atIndex);
            return (updated, DocumentChange.ForInsertedPages(oldPageCount, atIndex, indexes.Length));
        }, markUnsaved: true, cancellationToken);
    }

    /// <summary>Copia páginas do arquivo <paramref name="sourcePath"/> para a posição <paramref name="atIndex"/> fora da thread chamadora.</summary>
    public Task<DocumentChange> InsertPagesFromAsync(
        string sourcePath,
        IEnumerable<int> sourcePageIndexes,
        int atIndex,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourcePageIndexes);
        var indexes = sourcePageIndexes.ToArray();

        return ApplyAsync((bytes, oldPageCount) =>
        {
            var sourceBytes = ReadSourceBytes(sourcePath);
            var updated = _editor.InsertPagesFrom(bytes, sourceBytes, indexes, atIndex);
            return (updated, DocumentChange.ForInsertedPages(oldPageCount, atIndex, indexes.Length));
        }, markUnsaved: true, cancellationToken);
    }

    /// <summary>Insere uma imagem na página <paramref name="pageIndex"/> em coordenadas visuais fora da thread chamadora.</summary>
    public Task<DocumentChange> InsertImageAsync(
        int pageIndex,
        ReadOnlyMemory<byte> imageBytes,
        double left,
        double top,
        double width,
        double height,
        CancellationToken cancellationToken = default)
        => ApplyAsync((bytes, oldPageCount) =>
        {
            var updated = PdfImages.InsertImageVisual(bytes, pageIndex, imageBytes, left, top, width, height);
            return (updated, DocumentChange.ForModifiedPages(oldPageCount, new[] { pageIndex }));
        }, markUnsaved: true, cancellationToken);

    // ---- Anotações ----

    /// <summary>Lista as anotações de texto livre (<c>/FreeText</c>) da página em coordenadas visuais.</summary>
    public IReadOnlyList<FreeTextAnnotation> GetFreeTextAnnotations(int pageIndex)
        => PdfAnnotations.GetFreeTextAnnotations(CurrentBytes, pageIndex);

    /// <summary>Lista as anotações de texto livre (<c>/FreeText</c>) de todas as páginas em coordenadas visuais.</summary>
    public Dictionary<int, IReadOnlyList<FreeTextAnnotation>> GetAllFreeTextAnnotations()
        => PdfAnnotations.GetAllFreeTextAnnotations(CurrentBytes);

    /// <summary>Acrescenta uma caixa de texto em coordenadas visuais fora da thread chamadora e re-renderiza só a página editada.</summary>
    public async Task<(DocumentChange Change, FreeTextAnnotation Annotation)> AddFreeTextAsync(
        int pageIndex, double left, double top, double width, string text,
        double fontSize = 12, PdfColor? color = null, CancellationToken cancellationToken = default)
    {
        FreeTextAnnotation? created = null;
        var change = await ApplyAsync((bytes, oldPageCount) =>
        {
            var (updated, annotation) = PdfAnnotations.AddFreeTextVisual(bytes, pageIndex, left, top, width, text, fontSize, color);
            created = annotation;
            return (updated, DocumentChange.ForModifiedPages(oldPageCount, new[] { pageIndex }));
        }, markUnsaved: true, cancellationToken);

        return (change, created!);
    }

    /// <summary>Atualiza texto, posição, largura ou estilo de uma caixa de texto existente fora da thread chamadora.</summary>
    public async Task<(DocumentChange Change, FreeTextAnnotation Annotation)> UpdateFreeTextAsync(
        int pageIndex, string annotationId, double left, double top, double width, string text,
        double fontSize = 12, PdfColor? color = null, CancellationToken cancellationToken = default)
    {
        FreeTextAnnotation? updatedAnnotation = null;
        var change = await ApplyAsync((bytes, oldPageCount) =>
        {
            var (updated, annotation) = PdfAnnotations.UpdateFreeTextVisual(
                bytes, pageIndex, annotationId, left, top, width, text, fontSize, color);
            updatedAnnotation = annotation;
            return (updated, DocumentChange.ForModifiedPages(oldPageCount, new[] { pageIndex }));
        }, markUnsaved: true, cancellationToken);

        return (change, updatedAnnotation!);
    }

    /// <summary>Remove a anotação indicada da página fora da thread chamadora.</summary>
    public Task<DocumentChange> RemoveAnnotationAsync(
        int pageIndex, string annotationId, CancellationToken cancellationToken = default)
        => ApplyAsync((bytes, oldPageCount) =>
        {
            var updated = PdfAnnotations.RemoveAnnotation(bytes, pageIndex, annotationId);
            return (updated, DocumentChange.ForModifiedPages(oldPageCount, new[] { pageIndex }));
        }, markUnsaved: true, cancellationToken);

    /// <summary>Lista os destaques (<c>/Highlight</c>) da página em coordenadas visuais.</summary>
    public IReadOnlyList<HighlightAnnotation> GetHighlightAnnotations(int pageIndex)
        => PdfAnnotations.GetHighlightAnnotations(CurrentBytes, pageIndex);

    /// <summary>Lista os destaques (<c>/Highlight</c>) de todas as páginas em coordenadas visuais.</summary>
    public Dictionary<int, IReadOnlyList<HighlightAnnotation>> GetAllHighlightAnnotations()
        => PdfAnnotations.GetAllHighlightAnnotations(CurrentBytes);

    /// <summary>Acrescenta um destaque (<c>/Highlight</c>) em coordenadas visuais fora da thread chamadora.</summary>
    public async Task<(DocumentChange Change, HighlightAnnotation Annotation)> AddHighlightAsync(
        int pageIndex,
        IReadOnlyList<VisualRect> visualAreas,
        PdfColor? color = null,
        string? text = null,
        string? author = null,
        string? authorId = null,
        CancellationToken cancellationToken = default)
    {
        HighlightAnnotation? created = null;
        var change = await ApplyAsync((bytes, oldPageCount) =>
        {
            var (updated, annotation) = PdfAnnotations.AddHighlightVisual(
                bytes, pageIndex, visualAreas, color, text, author, authorId);
            created = annotation;
            return (updated, DocumentChange.ForModifiedPages(oldPageCount, new[] { pageIndex }));
        }, markUnsaved: true, cancellationToken);

        return (change, created!);
    }

    /// <summary>Atualiza a cor de um destaque (<c>/Highlight</c>) existente fora da thread chamadora.</summary>
    public Task<DocumentChange> UpdateHighlightColorAsync(
        int pageIndex,
        string annotationId,
        PdfColor color,
        CancellationToken cancellationToken = default)
        => ApplyAsync((bytes, oldPageCount) =>
        {
            var updated = PdfAnnotations.UpdateHighlightColor(bytes, pageIndex, annotationId, color);
            return (updated, DocumentChange.ForModifiedPages(oldPageCount, new[] { pageIndex }));
        }, markUnsaved: true, cancellationToken);

    /// <summary>Atualiza o comentário (<c>/Contents</c>) de um destaque (<c>/Highlight</c>) existente.</summary>
    public Task<DocumentChange> UpdateHighlightCommentAsync(
        int pageIndex,
        string annotationId,
        string comment,
        string? author = null,
        string? authorId = null,
        CancellationToken cancellationToken = default)
        => ApplyAsync((bytes, oldPageCount) =>
        {
            var updated = PdfAnnotations.UpdateHighlightComment(bytes, pageIndex, annotationId, comment, author, authorId);
            return (updated, DocumentChange.ForModifiedPages(oldPageCount, new[] { pageIndex }));
        }, markUnsaved: true, cancellationToken);

    /// <summary>Acrescenta uma resposta em thread a um destaque existente.</summary>
    public async Task<(DocumentChange Change, AnnotationReply Reply)> AddHighlightReplyAsync(
        int pageIndex,
        string parentAnnotationId,
        string replyText,
        string author,
        string? authorId = null,
        CancellationToken cancellationToken = default)
    {
        AnnotationReply? created = null;
        var change = await ApplyAsync((bytes, oldPageCount) =>
        {
            var (updated, reply) = PdfAnnotations.AddHighlightReply(
                bytes, pageIndex, parentAnnotationId, replyText, author, authorId);
            created = reply;
            return (updated, DocumentChange.ForModifiedPages(oldPageCount, new[] { pageIndex }));
        }, markUnsaved: true, cancellationToken);

        return (change, created!);
    }

    /// <summary>Marca um destaque como resolvido ou reaberto no padrão PDF (<c>/StateModel /Marked</c>).</summary>
    public Task<DocumentChange> SetHighlightResolvedAsync(
        int pageIndex,
        string parentAnnotationId,
        bool resolved,
        string author,
        string? authorId = null,
        CancellationToken cancellationToken = default)
        => ApplyAsync((bytes, oldPageCount) =>
        {
            var updated = PdfAnnotations.SetHighlightResolved(
                bytes, pageIndex, parentAnnotationId, resolved, author, authorId);
            return (updated, DocumentChange.ForModifiedPages(oldPageCount, new[] { pageIndex }));
        }, markUnsaved: true, cancellationToken);

    /// <summary>Alterna a reação de emoji do usuário em um destaque.</summary>
    public Task<DocumentChange> ToggleHighlightReactionAsync(
        int pageIndex,
        string annotationId,
        string emoji,
        string author,
        string? authorId = null,
        CancellationToken cancellationToken = default)
        => ApplyAsync((bytes, oldPageCount) =>
        {
            var updated = PdfAnnotations.ToggleHighlightReaction(
                bytes, pageIndex, annotationId, emoji, author, authorId);
            return (updated, DocumentChange.ForModifiedPages(oldPageCount, new[] { pageIndex }));
        }, markUnsaved: true, cancellationToken);

    // ---- Ponto de extensão para operações futuras (girar, reordenar, anotar, desfazer/refazer) ----

    /// <summary>
    /// Aplica uma transformação arbitrária sobre os bytes atuais em segundo plano, reabre o <see cref="PdfRenderer"/>
    /// com o resultado e dispara <see cref="Changed"/> no contexto do chamador (por exemplo, a thread da interface no
    /// WPF). Se a operação ou a reabertura falhar, o documento permanece inalterado.
    /// </summary>
    public async Task<DocumentChange> ApplyAsync(
        Func<ReadOnlyMemory<byte>, int, (byte[] NewBytes, DocumentChange Change)> edit,
        bool markUnsaved = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);

        await _editGate.WaitAsync(cancellationToken);
        try
        {
            var (snapshot, oldPageCount) = CaptureSnapshot();
            var (pinnedBytes, newRenderer, change) = await Task.Run(
                () => BuildNextState(snapshot, oldPageCount, edit),
                cancellationToken);

            var oldRenderer = Commit(pinnedBytes, newRenderer, change, markUnsaved);
            try
            {
                Changed?.Invoke(this, new DocumentChangedEventArgs(change));
            }
            finally
            {
                await Task.Run(oldRenderer.Dispose, CancellationToken.None);
            }

            return change;
        }
        finally
        {
            _editGate.Release();
        }
    }

    /// <summary>
    /// Desfaz a última edição fora da thread chamadora, restaura o <see cref="PdfRenderer"/> para o estado anterior
    /// e dispara <see cref="Changed"/> com a mudança inversa. Devolve <c>null</c> se não houver o que desfazer.
    /// </summary>
    public async Task<DocumentChange?> UndoAsync(CancellationToken cancellationToken = default)
    {
        await _editGate.WaitAsync(cancellationToken);
        try
        {
            HistoryEntry? target;
            byte[] currentBytes;
            long currentStateId;
            lock (_stateLock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_undoStack.Count == 0)
                    return null;

                target = _undoStack[^1];
                currentBytes = _bytes;
                currentStateId = _currentStateId;
            }

            var newRenderer = await Task.Run(() => PdfRenderer.OpenPinned(target.Bytes), cancellationToken);
            var inverseChange = target.ForwardChange.Invert();

            PdfRenderer oldRenderer;
            lock (_stateLock)
            {
                if (_disposed)
                {
                    newRenderer.Dispose();
                    throw new ObjectDisposedException(nameof(EditableDocument));
                }

                _undoStack.RemoveAt(_undoStack.Count - 1);
                _historyBytes -= target.Bytes.Length;

                var redoEntry = new HistoryEntry(currentBytes, currentStateId, target.ForwardChange);
                _redoStack.Add(redoEntry);
                _historyBytes += redoEntry.Bytes.Length;
                TrimRedoToMemoryLimitLocked();

                oldRenderer = _renderer!;
                _bytes = target.Bytes;
                _renderer = newRenderer;
                _currentStateId = target.StateId;
            }

            try
            {
                Changed?.Invoke(this, new DocumentChangedEventArgs(inverseChange));
            }
            finally
            {
                await Task.Run(oldRenderer.Dispose, CancellationToken.None);
            }

            return inverseChange;
        }
        finally
        {
            _editGate.Release();
        }
    }

    /// <summary>
    /// Refaz a última edição desfeita fora da thread chamadora, restaura o <see cref="PdfRenderer"/> e dispara
    /// <see cref="Changed"/> com a mudança original. Devolve <c>null</c> se não houver o que refazer.
    /// </summary>
    public async Task<DocumentChange?> RedoAsync(CancellationToken cancellationToken = default)
    {
        await _editGate.WaitAsync(cancellationToken);
        try
        {
            HistoryEntry? target;
            byte[] currentBytes;
            long currentStateId;
            lock (_stateLock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_redoStack.Count == 0)
                    return null;

                target = _redoStack[^1];
                currentBytes = _bytes;
                currentStateId = _currentStateId;
            }

            var newRenderer = await Task.Run(() => PdfRenderer.OpenPinned(target.Bytes), cancellationToken);

            PdfRenderer oldRenderer;
            lock (_stateLock)
            {
                if (_disposed)
                {
                    newRenderer.Dispose();
                    throw new ObjectDisposedException(nameof(EditableDocument));
                }

                _redoStack.RemoveAt(_redoStack.Count - 1);
                _historyBytes -= target.Bytes.Length;

                PushUndoLocked(new HistoryEntry(currentBytes, currentStateId, target.ForwardChange));

                oldRenderer = _renderer!;
                _bytes = target.Bytes;
                _renderer = newRenderer;
                _currentStateId = target.StateId;
            }

            try
            {
                Changed?.Invoke(this, new DocumentChangedEventArgs(target.ForwardChange));
            }
            finally
            {
                await Task.Run(oldRenderer.Dispose, CancellationToken.None);
            }

            return target.ForwardChange;
        }
        finally
        {
            _editGate.Release();
        }
    }

    public void Dispose()
    {
        PdfRenderer? renderer;
        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
            renderer = _renderer;
            _renderer = null;
            ClearUndoStackLocked();
            ClearRedoStackLocked();
        }

        renderer?.Dispose();
    }

    private (byte[] Snapshot, int PageCount) CaptureSnapshot()
    {
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return (_bytes, _renderer!.PageCount);
        }
    }

    private static (byte[] PinnedBytes, PdfRenderer Renderer, DocumentChange Change) BuildNextState(
        byte[] snapshot,
        int oldPageCount,
        Func<ReadOnlyMemory<byte>, int, (byte[] NewBytes, DocumentChange Change)> edit)
    {
        var (rawBytes, change) = edit(snapshot, oldPageCount);
        ArgumentNullException.ThrowIfNull(rawBytes);
        ArgumentNullException.ThrowIfNull(change);

        if (change.OldPageCount != oldPageCount)
            throw new InvalidOperationException(
                $"A alteração informou {change.OldPageCount} páginas anteriores, mas o documento tinha {oldPageCount}.");

        var pinned = PdfRenderer.PinCopy(rawBytes);
        var renderer = PdfRenderer.OpenPinned(pinned);

        if (change.NewPageCount != renderer.PageCount)
        {
            renderer.Dispose();
            throw new InvalidOperationException(
                $"A alteração informou {change.NewPageCount} páginas novas, mas o PDF resultante tem {renderer.PageCount}.");
        }

        return (pinned, renderer, change);
    }

    private PdfRenderer Commit(byte[] pinnedBytes, PdfRenderer newRenderer, DocumentChange change, bool markUnsaved)
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                newRenderer.Dispose();
                throw new ObjectDisposedException(nameof(EditableDocument));
            }

            var previousBytes = _bytes;
            var previousStateId = _currentStateId;
            var newStateId = _nextStateId++;

            var oldRenderer = _renderer!;
            _bytes = pinnedBytes;
            _renderer = newRenderer;
            _currentStateId = newStateId;
            if (!markUnsaved && _savedStateId == previousStateId)
                _savedStateId = newStateId;

            ClearRedoStackLocked();
            PushUndoLocked(new HistoryEntry(previousBytes, previousStateId, change));

            return oldRenderer;
        }
    }

    private void PushUndoLocked(HistoryEntry entry)
    {
        if (_maxUndoSteps <= 0 || entry.Bytes.Length > _maxHistoryBytes)
        {
            // Um passo maior que o orçamento inteiro não pode ser guardado sem furar a sequência;
            // limpamos os mais antigos para nunca desfazer pulando estados intermediários.
            ClearUndoStackLocked();
            return;
        }

        _undoStack.Add(entry);
        _historyBytes += entry.Bytes.Length;
        TrimUndoToLimitsLocked();
    }

    private void TrimUndoToLimitsLocked()
    {
        while (_undoStack.Count > _maxUndoSteps || (_historyBytes > _maxHistoryBytes && _undoStack.Count > 0))
        {
            _historyBytes -= _undoStack[0].Bytes.Length;
            _undoStack.RemoveAt(0);
        }
    }

    private void TrimRedoToMemoryLimitLocked()
    {
        while (_historyBytes > _maxHistoryBytes && _redoStack.Count > 0)
        {
            _historyBytes -= _redoStack[0].Bytes.Length;
            _redoStack.RemoveAt(0);
        }
    }

    private void ClearUndoStackLocked()
    {
        foreach (var entry in _undoStack)
            _historyBytes -= entry.Bytes.Length;
        _undoStack.Clear();
    }

    private void ClearRedoStackLocked()
    {
        foreach (var entry in _redoStack)
            _historyBytes -= entry.Bytes.Length;
        _redoStack.Clear();
    }

    private static byte[] ReadSourceBytes(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0)
                throw new PdfOpenException(PdfOpenFailure.InvalidFormat, "O arquivo está vazio.");
            return bytes;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new PdfOpenException(PdfOpenFailure.Unreadable, "O arquivo não foi encontrado.", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PdfOpenException(PdfOpenFailure.Unreadable, $"Não foi possível ler o arquivo: {ex.Message}", ex);
        }
    }
}
