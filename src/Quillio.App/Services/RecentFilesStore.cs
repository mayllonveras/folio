using System.IO;
using System.Text.Json;

namespace Quillio.App.Services;

/// <summary>Registro de um PDF aberto recentemente no Quillio.</summary>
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

        if (string.IsNullOrWhiteSpace(storagePath))
        {
            _storagePath = GetDefaultStoragePath();
            CopyLegacyFileIfMissing(GetLegacyStoragePath(), _storagePath);
        }
        else
        {
            _storagePath = storagePath;
        }
        _maxItems = maxItems;
    }

    public static string GetDefaultStoragePath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Quillio", "recent-files.json");
    }

    /// <summary>Onde a lista ficava quando o app se chamava Folio (até dezembro de 2026).</summary>
    public static string GetLegacyStoragePath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Folio", "recent-files.json");
    }

    /// <summary>
    /// Traz a lista de recentes do nome antigo do app na primeira execução com o nome novo, para o usuário não
    /// perder o histórico com a troca de nome. A pasta antiga fica como está.
    /// </summary>
    public static void CopyLegacyFileIfMissing(string legacyPath, string storagePath)
    {
        try
        {
            if (File.Exists(storagePath) || !File.Exists(legacyPath))
                return;

            var dir = Path.GetDirectoryName(storagePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.Copy(legacyPath, storagePath, overwrite: false);
        }
        catch (Exception)
        {
            // Sem o histórico antigo o app funciona normalmente.
        }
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
