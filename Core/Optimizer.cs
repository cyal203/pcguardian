using System.Diagnostics;
using System.Security.Principal;

namespace PcGuardian.Core;

public sealed class OptimizationResult
{
    public required string Metric { get; init; }
    public required string Headline { get; init; }
    public required string Details { get; init; }
    public long FreedBytes { get; init; }
    public bool Success { get; init; } = true;
    public DateTime At { get; init; } = DateTime.Now;
}

/// <summary>
/// Executa as otimizações. Todas aceitam <c>execute: false</c> (simulação),
/// usada pelo autodiagnóstico para medir sem alterar nada no sistema.
/// </summary>
public sealed class Optimizer
{
    private const double Mb = 1024d * 1024d;

    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "system idle process", "idle", "registry", "memory compression", "secure system",
        "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost",
        "dwm", "audiodg", "sihost", "fontdrvhost", "ctfmon", "explorer", "searchhost",
        "startmenuexperiencehost", "shellexperiencehost", "textinputhost", "runtimebroker",
        "taskmgr", "msmpeng", "securityhealthservice", "nissrv"
    };

    /// <summary>Nomes extras que nunca devem ser tocados (o app não toca em si mesmo).</summary>
    private static readonly HashSet<string> EverProtected = new(StringComparer.OrdinalIgnoreCase)
    {
        "pcguardian"
    };

    private readonly AppConfig _config;
    private readonly List<ThrottleEntry> _throttled = new();
    private readonly object _throttleLock = new();

    public Optimizer(AppConfig config) => _config = config;

    public static bool IsElevated
    {
        get
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }
    }

    // ------------------------------------------------------------------ RAM

    public OptimizationResult RamOptimize(bool execute = true)
    {
        var rule = _config.Ram;
        var trimmedCount = 0;
        var candidates = 0;

        var hasBaseline = NativeMethods.TryGetMemory(out var totalBefore, out var availableBefore);
        var usedBefore = hasBaseline ? (long)totalBefore - (long)availableBefore : 0;

        if (rule.TrimWorkingSets)
        {
            var minBytes = Math.Max(8, rule.MinWorkingSetMb) * Mb;

            foreach (var process in SafeGetProcesses())
            {
                try
                {
                    if (process.Id <= 4) continue;
                    if (process.Id == Environment.ProcessId) continue;

                    var name = SafeName(process);
                    if (ProtectedNames.Contains(name) || EverProtected.Contains(name)) continue;

                    long before = process.WorkingSet64;
                    if (before < minBytes) continue;
                    if (!process.Responding) continue;

                    candidates++;

                    if (!execute) continue; // simulação só conta candidatos

                    if (!NativeMethods.TryEmptyWorkingSet(process.Id)) continue;

                    trimmedCount++;
                }
                catch
                {
                    // processo saiu no meio do caminho
                }
                finally
                {
                    process.Dispose();
                }
            }
        }

        var standbyStatus = -1;
        if (rule.PurgeStandbyList && execute)
            standbyStatus = NativeMethods.PurgeStandbyList();

        // Dá tempo para o gerenciador de memória contabilizar as páginas movidas.
        if (execute && (trimmedCount > 0 || standbyStatus == 0))
            Thread.Sleep(350);

        // Ganho real: diferença de memória física em uso (o working set reduzido
        // aparece como standby). Somar deltas por processo contaria páginas compartilhadas.
        long freed = 0;
        if (execute && hasBaseline && NativeMethods.TryGetMemory(out var totalAfter, out var availableAfter))
        {
            var usedAfter = (long)totalAfter - (long)availableAfter;
            freed = Math.Max(0, usedBefore - usedAfter);
        }

        var parts = new List<string>();

        if (rule.TrimWorkingSets)
            parts.Add(execute
                ? $"{trimmedCount} processo(s) com working set reduzido"
                : $"{candidates} processo(s) seriam reduzidos");

        if (rule.PurgeStandbyList)
            parts.Add(standbyStatus switch
            {
                0 => "lista de standby liberada",
                -1 when !execute => "lista de standby seria liberada (requer administrador)",
                -1 => "liberação da lista de standby desativada",
                unchecked((int)0xC0000061) => "lista de standby: requer administrador",
                _ => $"lista de standby: Windows recusou (0x{standbyStatus:X8})"
            });

        if (parts.Count == 0) parts.Add("nenhuma opção de RAM habilitada");

        return new OptimizationResult
        {
            Metric = "RAM",
            Headline = execute && freed > 0
                ? $"Memória otimizada: ~{FormatBytes(freed)} recuperados"
                : "Rotina de memória executada",
            Details = string.Join(" · ", parts),
            FreedBytes = freed,
            Success = standbyStatus is 0 or -1 || trimmedCount > 0 || !execute
        };
    }

    // ------------------------------------------------------------------ CPU

    public OptimizationResult CpuOptimize(bool execute = true)
    {
        var rule = _config.Cpu;

        if (!rule.LowerPriority)
        {
            return new OptimizationResult
            {
                Metric = "CPU",
                Headline = "Nenhuma ação de CPU habilitada",
                Details = "Ative \"reduzir prioridade dos processos de maior consumo\" nas configurações.",
                Success = true
            };
        }

        var foreground = NativeMethods.GetForegroundProcessId();
        var first = CaptureCpuTimes();
        Thread.Sleep(800);
        var second = CaptureCpuTimes();

        var offenders = new List<(int Pid, string Name, double Cpu, DateTime Start, ProcessPriorityClass Original)>();

        foreach (var (pid, sample) in second)
        {
            if (!first.TryGetValue(pid, out var before)) continue;
            if (pid <= 4 || pid == Environment.ProcessId || pid == foreground) continue;

            var name = sample.Name;
            if (ProtectedNames.Contains(name) || EverProtected.Contains(name)) continue;

            var seconds = (sample.At - before.At).TotalSeconds;
            if (seconds <= 0.05) continue;

            var used = (sample.Cpu - before.Cpu).TotalSeconds;
            var percent = Math.Clamp(used / seconds / Math.Max(1, Environment.ProcessorCount) * 100.0, 0, 100);
            if (percent < rule.ProcessCpuThreshold) continue;

            offenders.Add((pid, name, percent, sample.Start, sample.Priority));
        }

        var targets = offenders
            .OrderByDescending(o => o.Cpu)
            .Take(Math.Max(1, rule.MaxProcesses))
            .ToList();

        var changed = new List<string>();

        if (execute)
        {
            foreach (var target in targets)
            {
                try
                {
                    using var process = Process.GetProcessById(target.Pid);
                    if (process.StartTime != target.Start) continue;
                    if (Rank(process.PriorityClass) < Rank(ProcessPriorityClass.Normal)) continue;

                    process.PriorityClass = ProcessPriorityClass.BelowNormal;

                    var efficiency = rule.UseEfficiencyMode &&
                                     NativeMethods.TrySetEfficiencyMode(target.Pid, true);

                    lock (_throttleLock)
                    {
                        _throttled.RemoveAll(t => t.Pid == target.Pid && t.Start == target.Start);
                        _throttled.Add(new ThrottleEntry(
                            target.Pid, target.Start, target.Original,
                            DateTime.UtcNow.AddSeconds(Math.Max(15, rule.RestorePriorityAfterSeconds)),
                            efficiency));
                    }

                    changed.Add($"{target.Name} ({target.Cpu:F0}%)" + (efficiency ? " ⚡" : ""));
                }
                catch
                {
                    // processo protegido ou já encerrado
                }
            }
        }

        var summary = execute
            ? changed.Count > 0
                ? "prioridade reduzida em " + string.Join(", ", changed)
                : "nenhum processo acima do limite individual no momento"
            : targets.Count > 0
                ? "seriam afetados: " + string.Join(", ", targets.Select(t => $"{t.Name} ({t.Cpu:F0}%)"))
                : "nenhum processo acima do limite individual";

        return new OptimizationResult
        {
            Metric = "CPU",
            Headline = execute
                ? targets.Count > 0
                    ? $"CPU aliviada em {targets.Count} processo(s)"
                    : "Nenhum processo precisou de alívio"
                : targets.Count > 0
                    ? "Simulação de alívio de CPU"
                    : "Nenhum processo acima do limite individual",
            Details = summary,
            Success = true
        };
    }

    /// <summary>Devolve a prioridade original dos processos aliviados após o tempo configurado.</summary>
    public int RestoreExpiredPriorities()
    {
        List<ThrottleEntry> expired;
        lock (_throttleLock)
        {
            if (_throttled.Count == 0) return 0;

            expired = _throttled.Where(t => t.RestoreAt <= DateTime.UtcNow).ToList();
            if (expired.Count == 0) return 0;
            foreach (var entry in expired) _throttled.Remove(entry);
        }

        var restored = 0;
        foreach (var entry in expired)
        {
            try
            {
                using var process = Process.GetProcessById(entry.Pid);
                if (process.StartTime != entry.Start) continue;
                process.PriorityClass = entry.Original;
                if (entry.Efficiency) NativeMethods.TrySetEfficiencyMode(entry.Pid, false);
                restored++;
            }
            catch
            {
                // processo já encerrado
            }
        }

        return restored;
    }

    /// <summary>Devolve a prioridade original de todos os processos que foram aliviados.</summary>
    public int RestoreAllThrottled()
    {
        List<ThrottleEntry> pending;
        lock (_throttleLock)
        {
            pending = _throttled.ToList();
            _throttled.Clear();
        }

        var restored = 0;
        foreach (var entry in pending)
        {
            try
            {
                using var process = Process.GetProcessById(entry.Pid);
                if (process.StartTime != entry.Start) continue;
                process.PriorityClass = entry.Original;
                if (entry.Efficiency) NativeMethods.TrySetEfficiencyMode(entry.Pid, false);
                restored++;
            }
            catch
            {
                // processo já encerrado
            }
        }

        return restored;
    }

    // ------------------------------------------------------------------ DISCO

    public OptimizationResult DiskOptimize(bool execute = true)
    {
        var rule = _config.Disk;
        var minAge = TimeSpan.FromHours(Math.Max(0, rule.MinFileAgeHours));
        long freed = 0;
        var parts = new List<string>();

        if (rule.CleanUserTemp)
        {
            var before = freed;
            var stats = FileCleaner.ProcessDirectory(Path.GetTempPath(), execute, minAge);
            freed += stats.Bytes;
            parts.Add($"{LabelUserTemp()}: {FormatBytes(freed - before)} ({stats.Files} arquivo(s))");
        }

        if (rule.CleanWindowsTemp)
        {
            var windowsTemp = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
            var before = freed;
            var stats = FileCleaner.ProcessDirectory(windowsTemp, execute, minAge);
            freed += stats.Bytes;
            parts.Add($"Temp do Windows: {FormatBytes(freed - before)} ({stats.Files} arquivo(s))");
        }

        if (rule.CleanBrowserCaches)
        {
            var cleaner = new DeepCleaner(_config);
            var targets = cleaner.Catalog()
                .Where(t => t.Group == CleanupCatalog.BrowserGroup)
                .ToList();

            if (targets.Count > 0)
            {
                var before = freed;
                var count = 0;
                var blocked = 0;

                foreach (var target in targets)
                {
                    // Com o navegador aberto o cache está em uso: a categoria é adiada.
                    var result = execute
                        ? cleaner.Clean(target, minAge)
                        : cleaner.Scan(target, minAge);

                    if (result.Blocked)
                    {
                        blocked++;
                        continue;
                    }

                    freed += result.Stats.Bytes;
                    count += result.Stats.Files;
                }

                var suffix = blocked > 0 ? $" · {blocked} navegador(es) aberto(s)" : "";
                parts.Add($"Caches de navegadores: {FormatBytes(freed - before)} " +
                          $"({count} arquivo(s)){suffix}");
            }
        }

        if (rule.EmptyRecycleBin)
        {
            if (execute)
            {
                parts.Add(NativeMethods.EmptyRecycleBin() switch
                {
                    NativeMethods.RecycleBinOutcome.Emptied => "Lixeira esvaziada",
                    NativeMethods.RecycleBinOutcome.AlreadyEmpty => "Lixeira já estava vazia",
                    _ => "Lixeira: não foi possível esvaziar"
                });
            }
            else
            {
                parts.Add("Lixeira seria esvaziada");
            }
        }

        if (parts.Count == 0) parts.Add("nenhuma opção de disco habilitada");

        return new OptimizationResult
        {
            Metric = "Disco",
            Headline = execute
                ? $"Disco limpo: {FormatBytes(freed)} liberados"
                : "Simulação de limpeza de disco",
            Details = string.Join(" · ", parts),
            FreedBytes = freed,
            Success = true
        };
    }

    private static string LabelUserTemp()
    {
        var path = Path.GetTempPath().TrimEnd('\\');
        var user = Path.GetFileName(path);
        return string.IsNullOrWhiteSpace(user) ? "Temp do usuário" : $"Temp do usuário ({user})";
    }

    // ------------------------------------------------------------------ auxiliares

    public OptimizationResult OptimizeAll(bool execute = true)
    {
        var ram = RamOptimize(execute);
        var cpu = CpuOptimize(execute);
        var disk = DiskOptimize(execute);

        return new OptimizationResult
        {
            Metric = "Tudo",
            Headline = execute ? "Otimização completa executada" : "Simulação completa",
            Details = $"{ram.Headline} · {cpu.Headline} · {disk.Headline}",
            FreedBytes = ram.FreedBytes + disk.FreedBytes,
            Success = ram.Success && cpu.Success && disk.Success
        };
    }

    private sealed record ThrottleEntry(
        int Pid, DateTime Start, ProcessPriorityClass Original, DateTime RestoreAt, bool Efficiency);

    private static IEnumerable<Process> SafeGetProcesses()
    {
        try { return Process.GetProcesses(); }
        catch { return Array.Empty<Process>(); }
    }

    private static string SafeName(Process process)
    {
        try { return process.ProcessName; }
        catch { return "desconhecido"; }
    }

    private static int Rank(ProcessPriorityClass priority) => priority switch
    {
        ProcessPriorityClass.Idle => 0,
        ProcessPriorityClass.BelowNormal => 1,
        ProcessPriorityClass.Normal => 2,
        ProcessPriorityClass.AboveNormal => 3,
        ProcessPriorityClass.High => 4,
        ProcessPriorityClass.RealTime => 5,
        _ => 2
    };

    private sealed record CpuCapture(TimeSpan Cpu, DateTime At, string Name, DateTime Start, ProcessPriorityClass Priority);

    private static Dictionary<int, CpuCapture> CaptureCpuTimes()
    {
        var map = new Dictionary<int, CpuCapture>();
        var now = DateTime.UtcNow;

        foreach (var process in SafeGetProcesses())
        {
            try
            {
                map[process.Id] = new CpuCapture(
                    process.TotalProcessorTime, now, process.ProcessName, process.StartTime, process.PriorityClass);
            }
            catch
            {
                // ignora processos que não permitem leitura
            }
            finally
            {
                process.Dispose();
            }
        }

        return map;
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024d:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / 1024d / 1024:F1} MB";
        return $"{bytes / 1024d / 1024 / 1024:F2} GB";
    }
}
