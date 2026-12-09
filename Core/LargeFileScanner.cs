namespace PcGuardian.Core;

/// <summary>Um arquivo grande encontrado na análise de disco.</summary>
public sealed record LargeFile(string Path, long Bytes, DateTime Modified)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string SizeText => Optimizer.FormatBytes(Bytes);
    public string ModifiedText => Modified.ToString("dd/MM/yyyy");
    public string Detail => $"{Folder} · modificado em {ModifiedText}";
}

/// <summary>
/// Encontra os maiores arquivos de uma pasta. Pula AppData, lixeira, pontos de junção
/// e pastas de sistema — o objetivo é achar mídia, backups e instaladores esquecidos.
/// </summary>
public static class LargeFileScanner
{
    private static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "AppData",
        "$Recycle.Bin",
        "System Volume Information",
        "node_modules",
        ".git",
        ".nuget",
        ".gradle",
        "Windows",
        "Program Files",
        "Program Files (x86)"
    };

    public static List<LargeFile> Scan(
        string root, long minBytes, int limit, CancellationToken token,
        IProgress<long>? progress = null)
    {
        var results = new List<LargeFile>();
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return results;

        var stack = new Stack<string>();
        stack.Push(root);
        long visited = 0;

        while (stack.Count > 0)
        {
            token.ThrowIfCancellationRequested();

            var dir = stack.Pop();

            foreach (var sub in SafeDirectories(dir))
            {
                token.ThrowIfCancellationRequested();

                try
                {
                    var info = new DirectoryInfo(sub);
                    if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if (SkipNames.Contains(info.Name)) continue;

                    stack.Push(sub);
                }
                catch
                {
                    // pasta sem acesso
                }
            }

            foreach (var path in SafeFiles(dir))
            {
                visited++;
                if ((visited & 0x3FF) == 0) progress?.Report(visited);

                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists) continue;
                    if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if (info.Length < minBytes) continue;

                    results.Add(new LargeFile(path, info.Length, info.LastWriteTime));
                }
                catch
                {
                    // arquivo removido no meio da varredura
                }
            }
        }

        progress?.Report(visited);

        return results
            .OrderByDescending(f => f.Bytes)
            .Take(limit)
            .ToList();
    }

    private static string[] SafeDirectories(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch { return Array.Empty<string>(); }
    }

    private static string[] SafeFiles(string dir)
    {
        try { return Directory.GetFiles(dir); }
        catch { return Array.Empty<string>(); }
    }
}
