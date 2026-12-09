using System.Diagnostics;

namespace PcGuardian.Core;

/// <summary>Resultado de uma categoria (simulação ou limpeza real).</summary>
public sealed class CleanupItemResult
{
    public required CleanupTarget Target { get; init; }
    public CleanStats Stats { get; init; } = new();

    /// <summary>Categoria adiada porque o programa dono do cache está aberto.</summary>
    public bool Blocked { get; init; }

    public bool Success { get; init; } = true;
    public string? Note { get; init; }
}

/// <summary>Relatório completo de uma limpeza profunda.</summary>
public sealed class DeepCleanReport
{
    public required IReadOnlyList<CleanupItemResult> Items { get; init; }
    public bool Execute { get; init; }
    public TimeSpan Duration { get; init; }

    public long Bytes => Items.Sum(i => i.Stats.Bytes);
    public int Files => Items.Sum(i => i.Stats.Files);
    public int Skipped => Items.Sum(i => i.Stats.Skipped);

    public OptimizationResult ToOptimizationResult(string label = "Limpeza profunda")
    {
        var parts = new List<string>();

        foreach (var item in Items)
        {
            if (item.Blocked)
            {
                if (!string.IsNullOrWhiteSpace(item.Note))
                    parts.Add($"{item.Target.Label}: {item.Note}");

                continue;
            }

            if (!item.Stats.Found) continue;

            if (item.Stats.Bytes <= 0)
            {
                if (!string.IsNullOrWhiteSpace(item.Note))
                    parts.Add($"{item.Target.Label}: {item.Note}");

                continue;
            }

            var text = $"{item.Target.Label}: {Optimizer.FormatBytes(item.Stats.Bytes)} " +
                       $"({item.Stats.Files} arquivo(s))";

            if (item.Stats.Skipped > 0) text += $" · {item.Stats.Skipped} em uso";
            if (!string.IsNullOrWhiteSpace(item.Note)) text += " · " + item.Note;

            parts.Add(text);
        }

        if (parts.Count == 0) parts.Add("nada para limpar");

        const int maxParts = 10;
        if (parts.Count > maxParts)
        {
            var rest = parts.Count - maxParts;
            parts.RemoveRange(maxParts, rest);
            parts.Add($"mais {rest} categoria(s)");
        }

        var headline = Bytes > 0
            ? Execute
                ? $"{label}: {Optimizer.FormatBytes(Bytes)} liberados"
                : $"Simulação de limpeza: {Optimizer.FormatBytes(Bytes)} seriam liberados"
            : Execute
                ? $"{label}: nada para limpar"
                : "Limpeza profunda: nada a limpar";

        return new OptimizationResult
        {
            Metric = "Limpeza",
            Headline = headline,
            Details = string.Join(" · ", parts),
            FreedBytes = Bytes,
            Success = Items.All(i => i.Success)
        };
    }
}

/// <summary>
/// Executa a limpeza profunda. Só apaga conteúdo de pastas conhecidas de temporários/caches;
/// cookies, senhas, favoritos e históricos não entram no catálogo.
/// </summary>
public sealed class DeepCleaner
{
    private readonly AppConfig _config;

    public DeepCleaner(AppConfig config) => _config = config;

    public IReadOnlyList<CleanupTarget> Catalog() => CleanupCatalog.Build();

    /// <summary>Mede sem apagar nada.</summary>
    public CleanupItemResult Scan(CleanupTarget target, TimeSpan minAge) =>
        Run(target, execute: false, minAge);

    /// <summary>Apaga de verdade (arquivos em uso são mantidos).</summary>
    public CleanupItemResult Clean(CleanupTarget target, TimeSpan minAge) =>
        Run(target, execute: true, minAge);

    private CleanupItemResult Run(CleanupTarget target, bool execute, TimeSpan minAge)
    {
        var open = IsRunning(target.ProcessNames);

        // Com o navegador aberto o cache está em uso: pode medir, mas não apagar.
        if (open && execute)
        {
            return new CleanupItemResult
            {
                Target = target,
                Blocked = true,
                Note = $"{target.Label} está aberto — feche para limpar"
            };
        }

        var result = target.Kind switch
        {
            CleanupKind.RecycleBin => RunRecycleBin(target, execute),
            CleanupKind.DnsCache => RunDnsCache(target, execute),
            _ => RunFolders(target, execute, minAge)
        };

        if (!open) return result;

        return new CleanupItemResult
        {
            Target = target,
            Stats = result.Stats,
            Blocked = true,
            Success = result.Success,
            Note = $"{target.Label} está aberto — feche para limpar"
        };
    }

    private static CleanupItemResult RunFolders(CleanupTarget target, bool execute, TimeSpan minAge)
    {
        var stats = new CleanStats();
        var age = target.IgnoreAge ? TimeSpan.Zero : minAge;

        foreach (var path in target.Paths)
            stats.Merge(FileCleaner.ProcessDirectory(path,
                execute: execute, minAge: age,
                pattern: target.Pattern, recursive: target.Recursive));

        string? note = null;

        if (target.RequiresAdmin && !Optimizer.IsElevated)
            note = "requer administrador";
        else if (stats.Truncated)
            note = $"limite de {FileCleaner.DefaultMaxFiles:N0} arquivos por pasta atingido";
        else if (execute && stats.Skipped > 0)
            note = $"{stats.Skipped} arquivo(s) em uso";

        return new CleanupItemResult
        {
            Target = target,
            Stats = stats,
            Note = note
        };
    }

    private static CleanupItemResult RunRecycleBin(CleanupTarget target, bool execute)
    {
        if (!NativeMethods.TryGetRecycleBinInfo(out var bytes, out var items))
        {
            return new CleanupItemResult
            {
                Target = target,
                Success = false,
                Note = "não foi possível consultar a lixeira"
            };
        }

        if (!execute)
        {
            return new CleanupItemResult
            {
                Target = target,
                Stats = new CleanStats
                {
                    Found = true,
                    Bytes = bytes,
                    Files = (int)Math.Min(items, int.MaxValue)
                }
            };
        }

        if (bytes <= 0)
        {
            return new CleanupItemResult
            {
                Target = target,
                Stats = new CleanStats { Found = true },
                Note = "já está vazia"
            };
        }

        if (!NativeMethods.TryEmptyRecycleBin())
        {
            return new CleanupItemResult
            {
                Target = target,
                Success = false,
                Note = "não foi possível esvaziar"
            };
        }

        return new CleanupItemResult
        {
            Target = target,
            Stats = new CleanStats
            {
                Found = true,
                Bytes = bytes,
                Files = (int)Math.Min(items, int.MaxValue)
            }
        };
    }

    private static CleanupItemResult RunDnsCache(CleanupTarget target, bool execute)
    {
        if (!execute)
        {
            return new CleanupItemResult
            {
                Target = target,
                Stats = new CleanStats { Found = true },
                Note = "o cache será esvaziado ao limpar"
            };
        }

        var ok = NativeMethods.FlushDnsCache();

        return new CleanupItemResult
        {
            Target = target,
            Stats = new CleanStats { Found = true },
            Success = ok,
            Note = ok ? "cache DNS esvaziado" : "o Windows recusou esvaziar o cache DNS"
        };
    }

    private static bool IsRunning(IReadOnlyList<string> names)
    {
        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;

            try
            {
                var processes = Process.GetProcessesByName(name);
                if (processes.Length == 0) continue;

                foreach (var process in processes) process.Dispose();
                return true;
            }
            catch
            {
                // processo encerrou no meio da consulta
            }
        }

        return false;
    }
}
