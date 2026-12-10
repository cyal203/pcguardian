using System.Text.Json;

namespace PcGuardian.Core;

/// <summary>Notas de uma versão, como publicadas na release do GitHub.</summary>
public sealed class ReleaseNotes
{
    public string Version { get; set; } = "";
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTime SavedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Já foram mostradas automaticamente depois de uma atualização?</summary>
    public bool AutoShown { get; set; }
}

/// <summary>
/// Guarda em <c>%APPDATA%\PcGuardian\novidades.json</c> as notas da versão que
/// acabou de ser instalada, para que o app possa mostrá-las ao abrir. Se o arquivo
/// não existir (instalação manual, por exemplo), as notas são buscadas na release.
/// </summary>
public static class ReleaseNotesStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly object Gate = new();

    public static string FilePath => Path.Combine(ConfigStore.Folder, "novidades.json");

    public static ReleaseNotes? Load()
    {
        try
        {
            lock (Gate)
            {
                if (!File.Exists(FilePath)) return null;
                return JsonSerializer.Deserialize<ReleaseNotes>(File.ReadAllText(FilePath), Json);
            }
        }
        catch
        {
            return null;
        }
    }

    public static void Save(ReleaseNotes notes)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(ConfigStore.Folder);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(notes, Json));
            }
        }
        catch
        {
            // as notas são um extra: falhar aqui não pode atrapalhar a atualização
        }
    }

    /// <summary>Há notas para esta versão que ainda não foram mostradas?</summary>
    public static bool ShouldAutoShow(string version)
    {
        var notes = Load();
        return notes is not null &&
               !notes.AutoShown &&
               SameVersion(notes.Version, version) &&
               !string.IsNullOrWhiteSpace(notes.Body);
    }

    /// <summary>Marca as notas desta versão como já exibidas automaticamente.</summary>
    public static void MarkAutoShown(string version)
    {
        var notes = Load();
        if (notes is null || notes.AutoShown || !SameVersion(notes.Version, version)) return;

        notes.AutoShown = true;
        Save(notes);
    }

    /// <summary>
    /// Devolve as notas salvas ou, quando não existem para esta versão, busca na
    /// release correspondente no GitHub. Nunca lança: em caso de falha devolve o
    /// que estiver em cache (pode ser nulo).
    /// </summary>
    public static async Task<ReleaseNotes?> EnsureAsync(string version, bool forceFetch = false)
    {
        var cached = Load();
        if (!forceFetch && cached is not null && SameVersion(cached.Version, version) &&
            !string.IsNullOrWhiteSpace(cached.Body))
        {
            return cached;
        }

        ReleaseNotes? fetched;
        try
        {
            fetched = await new UpdateService().FetchNotesAsync(version, CancellationToken.None);
        }
        catch
        {
            fetched = null;
        }

        if (fetched is null || string.IsNullOrWhiteSpace(fetched.Body))
        {
            // Sem internet, só reaproveita o cache se ele for desta mesma versão.
            // Mostrar as notas de outra versão confundiria o que mudou de verdade.
            return cached is not null && SameVersion(cached.Version, version) ? cached : null;
        }

        fetched.AutoShown = cached is not null && SameVersion(cached.Version, version) && cached.AutoShown;
        Save(fetched);
        return fetched;
    }

    private static bool SameVersion(string a, string b) =>
        string.Equals(a.TrimStart('v', 'V'), b.TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase);
}
