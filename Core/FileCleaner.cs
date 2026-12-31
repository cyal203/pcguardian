namespace PcGuardian.Core;

/// <summary>Medidas de uma limpeza (ou simulação) de uma pasta.</summary>
public sealed class CleanStats
{
    public long Bytes { get; set; }
    public int Files { get; set; }

    /// <summary>Arquivos mantidos por estarem em uso ou sem permissão.</summary>
    public int Skipped { get; set; }

    /// <summary>Falhas ao ler pastas (permissão, caminho longo).</summary>
    public int Errors { get; set; }

    /// <summary>Verdadeiro quando pelo menos uma das pastas existia.</summary>
    public bool Found { get; set; }

    /// <summary>Verdadeiro quando o limite de arquivos foi atingido.</summary>
    public bool Truncated { get; set; }

    public void Merge(CleanStats other)
    {
        Bytes += other.Bytes;
        Files += other.Files;
        Skipped += other.Skipped;
        Errors += other.Errors;
        Found |= other.Found;
        Truncated |= other.Truncated;
    }
}

/// <summary>
/// Percorre pastas apagando (ou apenas medindo) arquivos. Nunca segue junctions/symlinks e
/// nunca apaga nada mais novo que a idade mínima informada.
/// </summary>
internal static class FileCleaner
{
    public const int DefaultMaxFiles = 80_000;

    /// <summary>
    /// Pastas que nunca devem ser tocadas: quando o app roda da versão portátil, o .NET
    /// extrai os arquivos para uma pasta em %TEMP%. Apagar essa pasta poderia derrubar o app.
    /// </summary>
    private static readonly string[] ProtectedRoots = BuildProtectedRoots();

    public static CleanStats ProcessDirectory(
        string root,
        bool execute,
        TimeSpan minAge,
        int maxFiles = DefaultMaxFiles,
        bool pruneEmpty = true,
        string pattern = "*",
        bool recursive = true)
    {
        var stats = new CleanStats();
        if (string.IsNullOrWhiteSpace(root)) return stats;

        string full;
        try { full = Path.GetFullPath(root); }
        catch { return stats; }

        if (!Directory.Exists(full)) return stats;
        if (IsProtected(full)) return stats;

        stats.Found = true;

        var cutoff = minAge > TimeSpan.Zero ? DateTime.UtcNow - minAge : DateTime.MaxValue;
        var stack = new Stack<string>();
        var visited = new List<string>();

        stack.Push(full);

        while (stack.Count > 0 && stats.Files + stats.Skipped < maxFiles)
        {
            var dir = stack.Pop();
            visited.Add(dir);

            if (recursive)
            {
                foreach (var sub in SafeDirectories(dir, stats))
                {
                    try
                    {
                        // Junctions e links simbólicos podem apontar para fora da pasta de cache.
                        if (new DirectoryInfo(sub).Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;

                        var subFull = Path.GetFullPath(sub);
                        if (IsProtected(subFull)) continue;

                        stack.Push(subFull);
                    }
                    catch
                    {
                        stats.Errors++;
                    }
                }
            }

            foreach (var file in SafeFiles(dir, pattern, stats))
            {
                if (stats.Files + stats.Skipped >= maxFiles)
                {
                    stats.Truncated = true;
                    break;
                }

                try
                {
                    var info = new FileInfo(file);
                    if (!info.Exists) continue;
                    if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if (info.LastWriteTimeUtc > cutoff) continue;

                    var size = info.Length;

                    if (execute)
                    {
                        if (info.IsReadOnly) info.IsReadOnly = false;
                        info.Delete();
                    }

                    stats.Bytes += size;
                    stats.Files++;
                }
                catch
                {
                    // arquivo em uso, sem permissão ou já removido
                    stats.Skipped++;
                }
            }
        }

        if (execute && pruneEmpty)
        {
            // Deixa as pastas vazias limpas (de baixo para cima), preservando a raiz.
            for (var i = visited.Count - 1; i >= 0; i--)
            {
                var dir = visited[i];
                if (string.Equals(dir, full, StringComparison.OrdinalIgnoreCase)) continue;

                try
                {
                    if (IsDirectoryEmpty(dir))
                        Directory.Delete(dir);
                }
                catch
                {
                    // pasta em uso ou sem permissão
                }
            }
        }

        return stats;
    }

    private static IEnumerable<string> SafeDirectories(string dir, CleanStats stats)
    {
        IEnumerator<string>? enumerator = null;
        try
        {
            enumerator = Directory.EnumerateDirectories(dir).GetEnumerator();
        }
        catch
        {
            stats.Errors++;
            yield break;
        }

        try
        {
            while (true)
            {
                string current;
                try
                {
                    if (!enumerator.MoveNext()) yield break;
                    current = enumerator.Current;
                }
                catch
                {
                    stats.Errors++;
                    yield break;
                }

                yield return current;
            }
        }
        finally
        {
            enumerator.Dispose();
        }
    }

    private static IEnumerable<string> SafeFiles(string dir, string pattern, CleanStats stats)
    {
        IEnumerator<string>? enumerator = null;
        try
        {
            enumerator = Directory.EnumerateFiles(dir, pattern).GetEnumerator();
        }
        catch
        {
            stats.Errors++;
            yield break;
        }

        try
        {
            while (true)
            {
                string current;
                try
                {
                    if (!enumerator.MoveNext()) yield break;
                    current = enumerator.Current;
                }
                catch
                {
                    stats.Errors++;
                    yield break;
                }

                yield return current;
            }
        }
        finally
        {
            enumerator.Dispose();
        }
    }

    private static bool IsDirectoryEmpty(string dir)
    {
        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(dir).GetEnumerator();
            return !entries.MoveNext();
        }
        catch
        {
            return false;
        }
    }

    private static bool IsProtected(string path)
    {
        foreach (var root in ProtectedRoots)
        {
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    private static string[] BuildProtectedRoots()
    {
        try
        {
            var baseDir = Path.GetFullPath(AppContext.BaseDirectory);
            var temp = Path.GetFullPath(Path.GetTempPath());

            if (baseDir.StartsWith(temp, StringComparison.OrdinalIgnoreCase))
                return new[] { baseDir.TrimEnd('\\') };

            return Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }
}

