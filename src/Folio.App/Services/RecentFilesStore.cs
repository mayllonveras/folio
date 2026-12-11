using System.IO;
using System.Text.Json;

namespace Folio.App.Services;

/// <summary>Registro de um PDF aberto recentemente no Folio.</summary>
public sealed record RecentFileEntry(string FilePath, DateTimeOffset LastOpenedUtc);

/// <summary>
/// Persiste a lista de PDFs abertos recentemente em JSON na pasta local do usuário.
/// Falhas de leitura/gravação são ignoradas para não impedir a abertura de documentos.
/// </summary>
public sealed class RecentFilesStore
{
    public const int DefaultMaxItems = 8;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    private readonly string _storagePath;
    private readonly int _maxItems;

    public RecentFilesStore(string? storagePath = null, int maxItems = DefaultMaxItems)
    {
        if (maxItems < 1)
            throw new ArgumentOutOfRangeException(nameof(maxItems), maxItems, "O limite deve ser pelo menos 1.");

        _storagePath = string.IsNullOrWhiteSpace(storagePath)
            ? GetDefaultStoragePath()
            : storagePath;
        _maxItems = maxItems;
    }

    public static string GetDefaultStoragePath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Folio", "recent-files.json");
    }

    /// <summary>Carrega os arquivos recentes que ainda existem no disco, do mais recente para o mais antigo.</summary>
    public IReadOnlyList<RecentFileEntry> Load()
    {
        var raw = ReadRawEntries();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<RecentFileEntry>();

        foreach (var entry in raw)
        {
            if (string.IsNullOrWhiteSpace(entry.FilePath))
                continue;

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(entry.FilePath);
            }
            catch (Exception)
            {
                continue;
            }

            if (!seen.Add(fullPath) || !File.Exists(fullPath))
                continue;

            result.Add(entry with { FilePath = fullPath });
            if (result.Count >= _maxItems)
                break;
        }

        return result;
    }

    /// <summary>Registra <paramref name="filePath"/> no topo da lista e grava o histórico atualizado.</summary>
    public IReadOnlyList<RecentFileEntry> Record(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return Load();

        var fullPath = Path.GetFullPath(filePath);
        var entries = ReadRawEntries()
            .Where(e => !string.IsNullOrWhiteSpace(e.FilePath)
                && !string.Equals(SafeFullPath(e.FilePath), fullPath, StringComparison.OrdinalIgnoreCase))
            .ToList();

        entries.Insert(0, new RecentFileEntry(fullPath, DateTimeOffset.UtcNow));
        if (entries.Count > _maxItems)
            entries.RemoveRange(_maxItems, entries.Count - _maxItems);

        WriteRawEntries(entries);
        return Load();
    }

    /// <summary>Remove <paramref name="filePath"/> da lista de recentes e grava o histórico atualizado.</summary>
    public IReadOnlyList<RecentFileEntry> Remove(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return Load();

        var fullPath = Path.GetFullPath(filePath);
        var entries = ReadRawEntries()
            .Where(e => !string.IsNullOrWhiteSpace(e.FilePath)
                && !string.Equals(SafeFullPath(e.FilePath), fullPath, StringComparison.OrdinalIgnoreCase))
            .ToList();

        WriteRawEntries(entries);
        return Load();
    }

    /// <summary>Limpa toda a lista de arquivos recentes.</summary>
    public void Clear()
    {
        WriteRawEntries(Array.Empty<RecentFileEntry>());
    }

    private List<RecentFileEntry> ReadRawEntries()
    {
        try
        {
            if (!File.Exists(_storagePath))
                return new List<RecentFileEntry>();

            var json = File.ReadAllText(_storagePath);
            return JsonSerializer.Deserialize<List<RecentFileEntry>>(json, JsonOptions) ?? new List<RecentFileEntry>();
        }
        catch (Exception)
        {
            return new List<RecentFileEntry>();
        }
    }

    private void WriteRawEntries(IReadOnlyList<RecentFileEntry> entries)
    {
        try
        {
            var dir = Path.GetDirectoryName(_storagePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var json = JsonSerializer.Serialize(entries, JsonOptions);
            var tempPath = _storagePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _storagePath, overwrite: true);
        }
        catch (Exception)
        {
            // Não impede o uso do aplicativo se o disco estiver protegido ou indisponível.
        }
    }

    private static string SafeFullPath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch (Exception) { return path; }
    }
}
