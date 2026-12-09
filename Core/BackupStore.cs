using System.Diagnostics;

namespace PcGuardian.Core;

/// <summary>Uma versão guardada localmente para poder voltar atrás.</summary>
public sealed record BackupEntry(string Path, string Version, DateTime SavedAtUtc, long SizeBytes)
{
    public string SizeText => SizeBytes >= 1024L * 1024 * 1024
        ? $"{SizeBytes / 1024d / 1024d / 1024d:F2} GB"
        : $"{SizeBytes / 1024d / 1024d:F1} MB";
}

/// <summary>
/// Mantém cópias das versões em <c>%APPDATA%\PcGuardian\backups</c>. O atualizador
/// deixa o executável anterior como <c>.old</c>; ele é importado para os backups na
/// inicialização seguinte, formando um histórico local independente do GitHub.
/// </summary>
public static class BackupStore
{
    /// <summary>Quantas versões manter antes de apagar as mais antigas.</summary>
    public const int Keep = 6;

    private static readonly object Gate = new();

    public static string Folder => Path.Combine(ConfigStore.Folder, "backups");

    public static string FileFor(string version) =>
        Path.Combine(Folder, $"PcGuardian-v{Normalize(version)}.exe");

    /// <summary>Copia o executável em uso para os backups (se ainda não existir).</summary>
    public static string? SaveCurrent()
    {
        var current = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(current) || !File.Exists(current)) return null;

        return SaveFile(current, Updater.CurrentVersion);
    }

    /// <summary>Copia um arquivo para os backups com o nome da versão indicada.</summary>
    public static string? SaveFile(string sourcePath, string version)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);

                var destination = FileFor(version);
                if (File.Exists(destination)) return destination;
                if (!File.Exists(sourcePath)) return null;

                File.Copy(sourcePath, destination, overwrite: false);
                Prune();
                return destination;
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Importa os <c>.old</c> que o atualizador deixou na pasta do executável. Eles
    /// são exatamente a versão que estava rodando antes da atualização.
    /// </summary>
    public static void ImportOldFiles()
    {
        try
        {
            var target = Environment.ProcessPath;
            var folder = Path.GetDirectoryName(target ?? "");
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;

            foreach (var file in Directory.EnumerateFiles(folder, "PcGuardian*.old*"))
            {
                try
                {
                    var version = FileVersionOf(file);
                    if (version is null) continue;
                    SaveFile(file, version);
                }
                catch
                {
                    // arquivo ainda em uso ou corrompido: fica para a próxima
                }
            }
        }
        catch
        {
            // backup é best-effort
        }
    }

    public static IReadOnlyList<BackupEntry> List()
    {
        var list = new List<BackupEntry>();

        try
        {
            if (!Directory.Exists(Folder)) return list;

            foreach (var file in Directory.EnumerateFiles(Folder, "PcGuardian-v*.exe"))
            {
                try
                {
                    var info = new FileInfo(file);
                    var version = FileVersionOf(file) ?? VersionFromName(info.Name);
                    if (version is null) continue;

                    list.Add(new BackupEntry(file, version, info.LastWriteTimeUtc, info.Length));
                }
                catch
                {
                    // ignora arquivo ilegível
                }
            }
        }
        catch
        {
            return list;
        }

        return list
            .OrderByDescending(e => Version.TryParse(e.Version, out var v) ? v : new Version(0, 0))
            .ThenByDescending(e => e.SavedAtUtc)
            .ToList();
    }

    /// <summary>Apaga as cópias mais antigas mantendo as <see cref="Keep"/> mais recentes.</summary>
    public static void Prune()
    {
        try
        {
            var directory = new DirectoryInfo(Folder);
            if (!directory.Exists) return;

            var files = directory.GetFiles("PcGuardian-v*.exe");
            if (files.Length <= Keep) return;

            foreach (var file in files.OrderByDescending(f => f.LastWriteTimeUtc).Skip(Keep))
            {
                try { file.Delete(); } catch { }
            }
        }
        catch
        {
            // sem problema: o disco só fica com algumas cópias a mais
        }
    }

    private static string? FileVersionOf(string path)
    {
        try
        {
            var text = FileVersionInfo.GetVersionInfo(path).FileVersion;
            return string.IsNullOrWhiteSpace(text) ? null : Normalize(text);
        }
        catch
        {
            return null;
        }
    }

    private static string? VersionFromName(string name)
    {
        var start = name.IndexOf("-v", StringComparison.Ordinal);
        if (start < 0) return null;

        start += 2;
        var end = name.IndexOf(".exe", start, StringComparison.OrdinalIgnoreCase);
        return end > start ? Normalize(name[start..end]) : null;
    }

    public static string Normalize(string versionText)
    {
        var clean = versionText.Trim().TrimStart('v', 'V');
        if (!Version.TryParse(clean, out var version)) return clean;

        return $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
    }
}
