using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace PcGuardian.Core;

/// <summary>Versão publicada detectada no GitHub Releases.</summary>
public sealed record UpdateInfo(
    string Version,
    string DownloadUrl,
    string ReleaseUrl,
    string? Digest,
    string Title = "",
    string Notes = "");

/// <summary>
/// Consulta as Releases do repositório no GitHub e baixa o executável mais recente.
/// Só aceita o arquivo <c>PcGuardian.exe</c> da própria release e confere o
/// SHA-256 publicado pelo GitHub quando disponível.
/// </summary>
public sealed class UpdateService
{
    public const string Repository = "cyal203/pcguardian";
    public const string AssetName = "PcGuardian.exe";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PcGuardian-Updater/1.1");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    /// <summary>Retorna a versão mais nova publicada, ou nulo se já estamos atualizados.</summary>
    public async Task<UpdateInfo?> CheckAsync(CancellationToken token)
    {
        var url = $"https://api.github.com/repos/{Repository}/releases/latest";

        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);

        var root = document.RootElement;
        if (!root.TryGetProperty("tag_name", out var tagElement)) return null;

        var tag = tagElement.GetString() ?? "";
        var latest = ParseVersion(tag);
        if (!IsNewer(latest, Updater.CurrentVersionNumber)) return null;

        string? download = null;
        string? digest = null;

        if (root.TryGetProperty("assets", out var assets))
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (!string.Equals(name, AssetName, StringComparison.OrdinalIgnoreCase)) continue;

                download = asset.TryGetProperty("browser_download_url", out var d)
                    ? d.GetString()
                    : null;
                digest = asset.TryGetProperty("digest", out var dg) ? dg.GetString() : null;
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(download)) return null;

        var releaseUrl = root.TryGetProperty("html_url", out var h) ? h.GetString() : null;

        return new UpdateInfo(
            Format(latest),
            download,
            releaseUrl ?? $"https://github.com/{Repository}/releases/latest",
            digest,
            ReadString(root, "name"),
            ReadString(root, "body"));
    }

    /// <summary>
    /// Busca as notas publicadas para uma versão específica (<c>vX.Y.Z</c>).
    /// Devolve nulo quando a release/tag não existe ou não tem texto.
    /// </summary>
    public async Task<ReleaseNotes?> FetchNotesAsync(string version, CancellationToken token)
    {
        var tag = "v" + version.TrimStart('v', 'V');
        var url = $"https://api.github.com/repos/{Repository}/releases/tags/{tag}";

        using var response = await Http.GetAsync(url, token);
        if (!response.IsSuccessStatusCode) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);

        var root = document.RootElement;
        var body = ReadString(root, "body");
        if (string.IsNullOrWhiteSpace(body)) return null;

        return new ReleaseNotes
        {
            Version = version.TrimStart('v', 'V'),
            Title = ReadString(root, "name"),
            Url = ReadString(root, "html_url"),
            Body = body,
            SavedUtc = DateTime.UtcNow
        };
    }

    private static string ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) ? value.GetString() ?? "" : "";

    /// <summary>Baixa o executável para a pasta temporária e devolve o caminho local.</summary>
    public async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken token)
    {
        var folder = Path.Combine(Path.GetTempPath(), "PcGuardian-update");
        Directory.CreateDirectory(folder);

        var file = Path.Combine(folder, $"PcGuardian-{info.Version}.exe");

        try
        {
            using var response = await Http.GetAsync(info.DownloadUrl,
                HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();

            var total = response.Content.Headers.ContentLength;

            await using (var source = await response.Content.ReadAsStreamAsync(token))
            await using (var destination = File.Create(file))
            {
                var buffer = new byte[81920];
                long received = 0;
                int read;

                while ((read = await source.ReadAsync(buffer, token)) > 0)
                {
                    await destination.WriteAsync(buffer.AsMemory(0, read), token);
                    received += read;

                    if (total is > 0) progress?.Report((double)received / total.Value);
                }
            }

            if (!string.IsNullOrWhiteSpace(info.Digest))
                await VerifyDigestAsync(file, info.Digest, token);

            return file;
        }
        catch
        {
            try { if (File.Exists(file)) File.Delete(file); } catch { }
            throw;
        }
    }

    private static async Task VerifyDigestAsync(string file, string digest, CancellationToken token)
    {
        var expected = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
            ? digest[7..]
            : digest;

        await using var stream = File.OpenRead(file);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, token));

        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(file); } catch { }
            throw new InvalidDataException("O arquivo baixado não confere com o publicado no GitHub.");
        }
    }

    // ---------------------------------------------------------------- versões

    public static Version ParseVersion(string tag)
    {
        var text = (tag ?? "").Trim();
        if (text.StartsWith('v') || text.StartsWith('V')) text = text[1..];

        var dash = text.IndexOf('-');
        if (dash > 0) text = text[..dash];

        return Version.TryParse(text, out var version) ? version : new Version(0, 0, 0);
    }

    private static bool IsNewer(Version candidate, Version current) =>
        candidate.Major > current.Major ||
        (candidate.Major == current.Major && candidate.Minor > current.Minor) ||
        (candidate.Major == current.Major && candidate.Minor == current.Minor &&
         candidate.Build > current.Build);

    private static string Format(Version version) =>
        $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
}

/// <summary>
/// Troca o executável em uso pela versão baixada. O Windows não deixa sobrescrever
/// um .exe em execução, mas permite renomeá-lo; então o arquivo atual vira
/// <c>*.old</c>, o novo assume o caminho original e o app é reiniciado.
/// </summary>
public static class Updater
{
    public static string CurrentVersion
    {
        get
        {
            var version = typeof(Updater).Assembly.GetName().Version ?? new Version(1, 0, 0);
            return $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
        }
    }

    public static Version CurrentVersionNumber =>
        typeof(Updater).Assembly.GetName().Version ?? new Version(1, 0, 0);

    /// <summary>
    /// Aplica a atualização. <paramref name="beforeStart"/> roda depois da troca e
    /// antes de abrir o novo processo (usado para liberar a instância única).
    /// <paramref name="deleteSource"/> apaga o arquivo de origem depois da troca —
    /// falso ao restaurar um backup, que precisa continuar guardado.
    /// </summary>
    public static bool TryApply(string downloadedPath, Action? beforeStart, out string error,
        string arguments = "--tray --updated", bool deleteSource = true)
    {
        error = "";

        var target = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(target) || !File.Exists(target))
        {
            error = "Não foi possível localizar o executável em uso.";
            return false;
        }

        var backup = target + ".old";

        try
        {
            try
            {
                if (File.Exists(backup)) File.SetAttributes(backup, FileAttributes.Normal);
                File.Delete(backup);
            }
            catch
            {
                backup = target + "." + DateTime.Now.Ticks + ".old";
            }

            // Renomeia o .exe em execução (permitido no Windows), preservando um backup.
            MoveWithRetry(target, backup);

            try
            {
                File.Copy(downloadedPath, target, overwrite: true);
            }
            catch
            {
                // restaura o executável antigo para não deixar o app quebrado
                try { File.Move(backup, target, overwrite: true); } catch { }
                throw;
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }

        try
        {
            if (deleteSource)
            {
                try { File.Delete(downloadedPath); } catch { }
            }

            beforeStart?.Invoke();

            var start = new ProcessStartInfo(target)
            {
                Arguments = arguments,
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(target) ?? Environment.CurrentDirectory
            };

            Process.Start(start);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Remove sobras de atualizações anteriores (melhor esforço).</summary>
    public static void CleanupOldFiles()
    {
        try
        {
            var target = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(target)) return;

            var folder = Path.GetDirectoryName(target);
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;

            foreach (var file in Directory.EnumerateFiles(folder, "PcGuardian*.old*"))
            {
                try
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                }
                catch
                {
                    // ainda em uso: some na próxima inicialização
                }
            }
        }
        catch
        {
            // não é crítico
        }
    }

    private static void MoveWithRetry(string source, string destination)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(source, destination, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 6)
            {
                Thread.Sleep(250);
            }
            catch (UnauthorizedAccessException) when (attempt < 6)
            {
                Thread.Sleep(250);
            }
        }
    }
}
