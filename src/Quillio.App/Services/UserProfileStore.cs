using System.IO;
using System.Text.Json;

namespace Quillio.App.Services;

/// <summary>Identidade local do autor usada ao comentar, responder, reagir e resolver marcações no PDF.</summary>
public sealed record UserProfile(string AuthorId, string DisplayName);

/// <summary>
/// Persiste o perfil local do usuário em <c>%LOCALAPPDATA%\Quillio\profile.json</c> sem exigir login.
/// O <c>AuthorId</c> (GUID) distingue autores com o mesmo nome no Quillio, enquanto o <c>DisplayName</c>
/// vai para a chave padrão <c>/T</c> do PDF para compatibilidade com Acrobat Reader e outros leitores.
/// </summary>
public sealed class UserProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    private readonly string _storagePath;

    public UserProfileStore(string? storagePath = null)
    {
        _storagePath = string.IsNullOrWhiteSpace(storagePath)
            ? GetDefaultStoragePath()
            : storagePath;
    }

    public static string GetDefaultStoragePath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Quillio", "profile.json");
    }

    public UserProfile Load()
    {
        try
        {
            if (File.Exists(_storagePath))
            {
                var json = File.ReadAllText(_storagePath);
                var loaded = JsonSerializer.Deserialize<UserProfile>(json);
                if (loaded is not null
                    && !string.IsNullOrWhiteSpace(loaded.AuthorId)
                    && !string.IsNullOrWhiteSpace(loaded.DisplayName))
                {
                    return new UserProfile(loaded.AuthorId.Trim(), loaded.DisplayName.Trim());
                }
            }
        }
        catch (Exception)
        {
            // Arquivo inacessível ou corrompido: recria um perfil válido abaixo.
        }

        var created = new UserProfile(Guid.NewGuid().ToString("D"), GetDefaultDisplayName());
        Save(created);
        return created;
    }

    public UserProfile SaveDisplayName(string displayName)
    {
        var current = Load();
        var trimmed = string.IsNullOrWhiteSpace(displayName) ? GetDefaultDisplayName() : displayName.Trim();
        var updated = current with { DisplayName = trimmed };
        Save(updated);
        return updated;
    }

    private void Save(UserProfile profile)
    {
        try
        {
            var dir = Path.GetDirectoryName(_storagePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(_storagePath, JsonSerializer.Serialize(profile, JsonOptions));
        }
        catch (Exception)
        {
            // Falha de gravação local não deve impedir o uso do aplicativo.
        }
    }

    private static string GetDefaultDisplayName()
    {
        var name = Environment.UserName;
        return string.IsNullOrWhiteSpace(name) ? "Usuário" : name.Trim();
    }
}
