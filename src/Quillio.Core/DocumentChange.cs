namespace Quillio.Core;

/// <summary>
/// Descreve o que mudou nas páginas de um <see cref="EditableDocument"/> após uma operação,
/// permitindo que a interface atualize apenas as páginas afetadas sem re-renderizar o resto.
/// </summary>
public sealed class DocumentChange
{
    public DocumentChange(
        int oldPageCount,
        int newPageCount,
        IReadOnlyList<int> newToOldPageMap,
        IReadOnlyList<int> removedIndexes,
        IReadOnlyList<int> insertedIndexes,
        IReadOnlyList<int> modifiedIndexes)
    {
        ArgumentNullException.ThrowIfNull(newToOldPageMap);
        ArgumentNullException.ThrowIfNull(removedIndexes);
        ArgumentNullException.ThrowIfNull(insertedIndexes);
        ArgumentNullException.ThrowIfNull(modifiedIndexes);

        if (oldPageCount < 0)
            throw new ArgumentOutOfRangeException(nameof(oldPageCount), oldPageCount, "O número anterior de páginas não pode ser negativo.");
        if (newPageCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(newPageCount), newPageCount, "O número novo de páginas deve ser positivo.");
        if (newToOldPageMap.Count != newPageCount)
            throw new ArgumentException("O mapa de páginas deve ter o mesmo tamanho do novo número de páginas.", nameof(newToOldPageMap));

        OldPageCount = oldPageCount;
        NewPageCount = newPageCount;
        NewToOldPageMap = newToOldPageMap;
        RemovedIndexes = removedIndexes;
        InsertedIndexes = insertedIndexes;
        ModifiedIndexes = modifiedIndexes;
        PagesToRender = insertedIndexes.Count == 0
            ? modifiedIndexes
            : modifiedIndexes.Count == 0
                ? insertedIndexes
                : insertedIndexes.Concat(modifiedIndexes).Distinct().OrderBy(i => i).ToArray();
    }

    /// <summary>Número de páginas antes da edição.</summary>
    public int OldPageCount { get; }

    /// <summary>Número de páginas depois da edição.</summary>
    public int NewPageCount { get; }

    /// <summary>
    /// Para cada índice no documento novo, o índice correspondente no documento anterior,
    /// ou <c>-1</c> quando a página foi inserida nesta operação.
    /// </summary>
    public IReadOnlyList<int> NewToOldPageMap { get; }

    /// <summary>Índices (no documento anterior, ordenados) das páginas removidas.</summary>
    public IReadOnlyList<int> RemovedIndexes { get; }

    /// <summary>Índices (no documento novo, ordenados) das páginas inseridas.</summary>
    public IReadOnlyList<int> InsertedIndexes { get; }

    /// <summary>Índices (no documento novo, ordenados) das páginas existentes cujo conteúdo ou tamanho mudou.</summary>
    public IReadOnlyList<int> ModifiedIndexes { get; }

    /// <summary>
    /// Índices (no documento novo, ordenados) das páginas que precisam ser renderizadas
    /// (inseridas ou modificadas). Páginas apenas deslocadas ou reordenadas não aparecem aqui.
    /// </summary>
    public IReadOnlyList<int> PagesToRender { get; }

    /// <summary>Cria a descrição de uma remoção de páginas.</summary>
    public static DocumentChange ForRemovedPages(int oldPageCount, IEnumerable<int> removedIndexes)
    {
        ArgumentNullException.ThrowIfNull(removedIndexes);

        var removed = removedIndexes.Distinct().OrderBy(i => i).ToArray();
        var removedSet = new HashSet<int>(removed);
        var map = new List<int>(Math.Max(0, oldPageCount - removed.Length));
        for (var i = 0; i < oldPageCount; i++)
        {
            if (!removedSet.Contains(i))
                map.Add(i);
        }

        return new DocumentChange(
            oldPageCount,
            map.Count,
            map.ToArray(),
            removed,
            Array.Empty<int>(),
            Array.Empty<int>());
    }

    /// <summary>Cria a descrição de uma inserção contígua de <paramref name="insertedCount"/> páginas em <paramref name="insertIndex"/>.</summary>
    public static DocumentChange ForInsertedPages(int oldPageCount, int insertIndex, int insertedCount)
    {
        if (insertIndex < 0 || insertIndex > oldPageCount)
            throw new ArgumentOutOfRangeException(nameof(insertIndex), insertIndex, $"Posição fora do intervalo (0 a {oldPageCount}).");
        if (insertedCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(insertedCount), insertedCount, "A quantidade inserida deve ser positiva.");

        var newPageCount = oldPageCount + insertedCount;
        var map = new int[newPageCount];
        var inserted = new int[insertedCount];

        for (var i = 0; i < insertIndex; i++)
            map[i] = i;

        for (var i = 0; i < insertedCount; i++)
        {
            map[insertIndex + i] = -1;
            inserted[i] = insertIndex + i;
        }

        for (var i = insertIndex; i < oldPageCount; i++)
            map[i + insertedCount] = i;

        return new DocumentChange(
            oldPageCount,
            newPageCount,
            map,
            Array.Empty<int>(),
            inserted,
            Array.Empty<int>());
    }

    /// <summary>Cria a descrição de alterações no lugar (como girar ou anotar páginas específicas).</summary>
    public static DocumentChange ForModifiedPages(int pageCount, IEnumerable<int> modifiedIndexes)
    {
        ArgumentNullException.ThrowIfNull(modifiedIndexes);

        var modified = modifiedIndexes.Distinct().OrderBy(i => i).ToArray();
        foreach (var index in modified)
        {
            if (index < 0 || index >= pageCount)
                throw new ArgumentOutOfRangeException(nameof(modifiedIndexes), index, $"Página fora do intervalo (0 a {pageCount - 1}).");
        }

        var map = new int[pageCount];
        for (var i = 0; i < pageCount; i++)
            map[i] = i;

        return new DocumentChange(
            pageCount,
            pageCount,
            map,
            Array.Empty<int>(),
            Array.Empty<int>(),
            modified);
    }

    /// <summary>Cria a descrição de uma reordenação das páginas existentes sem alterar seu conteúdo.</summary>
    public static DocumentChange ForReorderedPages(int pageCount, IReadOnlyList<int> newToOldPageMap)
    {
        ArgumentNullException.ThrowIfNull(newToOldPageMap);
        if (newToOldPageMap.Count != pageCount)
            throw new ArgumentException("A permutação deve conter todas as páginas do documento.", nameof(newToOldPageMap));

        var seen = new bool[pageCount];
        var copy = new int[pageCount];
        for (var i = 0; i < pageCount; i++)
        {
            var oldIndex = newToOldPageMap[i];
            if (oldIndex < 0 || oldIndex >= pageCount || seen[oldIndex])
                throw new ArgumentException("O mapa de reordenação não é uma permutação válida das páginas.", nameof(newToOldPageMap));

            seen[oldIndex] = true;
            copy[i] = oldIndex;
        }

        return new DocumentChange(
            pageCount,
            pageCount,
            copy,
            Array.Empty<int>(),
            Array.Empty<int>(),
            Array.Empty<int>());
    }

    /// <summary>Cria a descrição de uma substituição completa do documento (todas as páginas precisam ser recriadas).</summary>
    public static DocumentChange ForFullReplacement(int oldPageCount, int newPageCount)
    {
        var map = new int[newPageCount];
        Array.Fill(map, -1);

        var removed = new int[oldPageCount];
        for (var i = 0; i < oldPageCount; i++)
            removed[i] = i;

        var inserted = new int[newPageCount];
        for (var i = 0; i < newPageCount; i++)
            inserted[i] = i;

        return new DocumentChange(
            oldPageCount,
            newPageCount,
            map,
            removed,
            inserted,
            Array.Empty<int>());
    }

    /// <summary>
    /// Produz a mudança inversa desta (de <see cref="NewPageCount"/> de volta para <see cref="OldPageCount"/>),
    /// usada ao desfazer uma operação para atualizar só as páginas afetadas na interface.
    /// </summary>
    public DocumentChange Invert()
    {
        var map = new int[OldPageCount];
        Array.Fill(map, -1);
        for (var newIndex = 0; newIndex < NewToOldPageMap.Count; newIndex++)
        {
            var oldIndex = NewToOldPageMap[newIndex];
            if (oldIndex >= 0)
                map[oldIndex] = newIndex;
        }

        var inserted = new List<int>();
        for (var oldIndex = 0; oldIndex < map.Length; oldIndex++)
        {
            if (map[oldIndex] < 0)
                inserted.Add(oldIndex);
        }

        var removed = new List<int>();
        for (var newIndex = 0; newIndex < NewToOldPageMap.Count; newIndex++)
        {
            if (NewToOldPageMap[newIndex] < 0)
                removed.Add(newIndex);
        }

        var modified = new List<int>();
        foreach (var newIndex in ModifiedIndexes)
        {
            var oldIndex = NewToOldPageMap[newIndex];
            if (oldIndex >= 0)
                modified.Add(oldIndex);
        }
        modified.Sort();

        return new DocumentChange(
            NewPageCount,
            OldPageCount,
            map,
            removed.ToArray(),
            inserted.ToArray(),
            modified.ToArray());
    }
}

/// <summary>Argumentos do evento <see cref="EditableDocument.Changed"/>.</summary>
public sealed class DocumentChangedEventArgs : EventArgs
{
    public DocumentChangedEventArgs(DocumentChange change) => Change = change;

    public DocumentChange Change { get; }
}
