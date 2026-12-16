using System.Diagnostics;
using Microsoft.Win32;

namespace PcGuardian.Core;

public enum FindingSeverity
{
    Critical = 0,
    Warning = 1,
    Info = 2,
    Ok = 3
}

/// <summary>Um achado da verificação de lentidão (somente leitura).</summary>
public sealed class DiagnosticFinding
{
    public required FindingSeverity Severity { get; init; }
    public required string Category { get; init; }
    public required string Title { get; init; }
    public required string Detail { get; init; }
    public string Advice { get; init; } = "";
    public string? ActionId { get; init; }
    public string? ActionText { get; init; }
}

public sealed class DiagnosticReport
{
    public required DateTime ScannedAt { get; init; }
    public required IReadOnlyList<DiagnosticFinding> Findings { get; init; }

    public int CriticalCount => Findings.Count(f => f.Severity == FindingSeverity.Critical);
    public int WarningCount => Findings.Count(f => f.Severity == FindingSeverity.Warning);
    public int OkCount => Findings.Count(f => f.Severity is FindingSeverity.Ok or FindingSeverity.Info);

    public string Verdict
    {
        get
        {
            if (CriticalCount > 0)
            {
                return CriticalCount == 1
                    ? "1 ponto crítico pode estar deixando o PC lento"
                    : $"{CriticalCount} pontos críticos podem estar deixando o PC lento";
            }

            if (WarningCount > 0)
            {
                return WarningCount == 1
                    ? "1 ponto de atenção pode estar deixando o PC lento"
                    : $"{WarningCount} pontos de atenção podem estar deixando o PC lento";
            }

            return "Nenhum gargalo relevante encontrado agora";
        }
    }
}

/// <summary>
/// Verificação de lentidão: lê o estado atual do Windows e aponta o que pode estar
/// deixando o computador lento. Nada é alterado, desativado ou apagado — as ações
/// sugeridas apenas abrem as telas correspondentes do Guardião.
/// </summary>
public static class SlownessScanner
{
    private static readonly Guid PowerSaverGuid = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    private static readonly Guid BalancedGuid = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid HighPerformanceGuid = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    public static DiagnosticReport Scan(
        AppConfig config, IProgress<string>? progress = null, CancellationToken token = default)
    {
        return ScanAsync(config, progress, token).GetAwaiter().GetResult();
    }

    public static async Task<DiagnosticReport> ScanAsync(
        AppConfig config, IProgress<string>? progress = null, CancellationToken token = default)
    {
        var findings = new List<DiagnosticFinding>();

        RunStep(findings, "Inicialização", "Lendo programas de inicialização…", progress, token,
            () => CheckStartup(findings, progress, token));
        await RunStepAsync(findings, "CPU e memória", "Medindo CPU, memória e processos…", progress, token,
            () => CheckLoadAsync(findings, token)).ConfigureAwait(false);
        RunStep(findings, "Disco", "Verificando disco e espaço livre…", progress, token,
            () => CheckDisk(findings, token));
        RunStep(findings, "Energia", "Verificando plano de energia…", progress, token,
            () => CheckPower(findings, token));
        RunStep(findings, "Sistema", "Procurando reinício pendente e tempo ligado…", progress, token,
            () => CheckSystem(findings, token));
        RunStep(findings, "Limpeza", "Medindo temporários, caches e lixeira…", progress, token,
            () => CheckCleanup(findings, config, progress, token));

        // Ordena por gravidade mantendo a ordem original dentro de cada grupo.
        var ordered = findings.OrderBy(f => (int)f.Severity).ToList();

        progress?.Report("Verificação concluída.");
        return new DiagnosticReport { ScannedAt = DateTime.Now, Findings = ordered };
    }

    private static void RunStep(
        List<DiagnosticFinding> findings,
        string category,
        string status,
        IProgress<string>? progress,
        CancellationToken token,
        Action action)
    {
        progress?.Report(status);
        token.ThrowIfCancellationRequested();

        try
        {
            action();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            findings.Add(new DiagnosticFinding
            {
                Severity = FindingSeverity.Info,
                Category = category,
                Title = $"Não foi possível verificar: {category.ToLowerInvariant()}",
                Detail = ex.Message
            });
        }
    }

    private static async Task RunStepAsync(
        List<DiagnosticFinding> findings,
        string category,
        string status,
        IProgress<string>? progress,
        CancellationToken token,
        Func<Task> action)
    {
        progress?.Report(status);
        token.ThrowIfCancellationRequested();

        try
        {
            await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            findings.Add(new DiagnosticFinding
            {
                Severity = FindingSeverity.Info,
                Category = category,
                Title = $"Não foi possível verificar: {category.ToLowerInvariant()}",
                Detail = ex.Message
            });
        }
    }

    // ---------------------------------------------------------------- inicialização

    private static void CheckStartup(
        List<DiagnosticFinding> findings, IProgress<string>? progress, CancellationToken token)
    {
        var entries = StartupManager.Read();
        var enabled = entries.Where(e => e.Enabled && !e.Managed).ToList();

        var analyzed = new List<(StartupEntry Entry, StartupImpact Impact)>();

        foreach (var entry in enabled)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report($"Analisando inicialização: {entry.Name}…");
            analyzed.Add((entry, StartupAnalyzer.Analyze(entry)));
        }

        var broken = analyzed
            .Where(a => a.Impact.Level == StartupImpactLevel.Broken)
            .Select(a => a.Entry.Name)
            .ToList();

        var heavy = analyzed
            .Where(a => a.Impact.Level == StartupImpactLevel.Heavy)
            .Select(a => a.Entry.Name)
            .ToList();

        var updaters = analyzed
            .Where(a => a.Impact.Level == StartupImpactLevel.Updater)
            .Select(a => a.Entry.Name)
            .ToList();

        if (broken.Count > 0)
        {
            findings.Add(new DiagnosticFinding
            {
                Severity = FindingSeverity.Warning,
                Category = "Inicialização",
                Title = broken.Count == 1
                    ? "Entrada de inicialização quebrada"
                    : $"{broken.Count} entradas de inicialização quebradas",
                Detail = $"{JoinNames(broken)} — o arquivo de destino não existe mais, mas o Windows tenta abrir mesmo assim.",
                Advice = "Desative essas entradas na Inicialização do Windows: elas só atrasam o logon.",
                ActionId = "startup",
                ActionText = "Revisar inicialização"
            });
        }

        if (heavy.Count > 0)
        {
            findings.Add(new DiagnosticFinding
            {
                Severity = FindingSeverity.Warning,
                Category = "Inicialização",
                Title = heavy.Count == 1
                    ? "Programa pesado abrindo com o Windows"
                    : $"{heavy.Count} programas pesados abrindo com o Windows",
                Detail = $"{JoinNames(heavy)} — programas conhecidos por consumir CPU, RAM ou disco durante o logon.",
                Advice = "Desative os que você não usa todos os dias; eles continuam funcionando normalmente quando você abrir manualmente.",
                ActionId = "startup",
                ActionText = "Revisar inicialização"
            });
        }

        if (updaters.Count > 0)
        {
            findings.Add(new DiagnosticFinding
            {
                Severity = FindingSeverity.Info,
                Category = "Inicialização",
                Title = updaters.Count == 1
                    ? "Atualizador na inicialização"
                    : $"{updaters.Count} atualizadores na inicialização",
                Detail = $"{JoinNames(updaters)} — costumam rodar em segundo plano só para procurar atualizações.",
                Advice = "Podem ser desligados da inicialização; atualize esses programas manualmente quando quiser.",
                ActionId = "startup",
                ActionText = "Revisar inicialização"
            });
        }

        if (broken.Count > 0 || heavy.Count > 0) return;

        if (enabled.Count > 8)
        {
            findings.Add(new DiagnosticFinding
            {
                Severity = FindingSeverity.Info,
                Category = "Inicialização",
                Title = $"{enabled.Count} programas abrem com o Windows",
                Detail = "Nenhum é conhecido por ser pesado, mas cada item soma tempo ao logon.",
                Advice = "Desative o que você não usa com frequência para deixar a inicialização mais rápida.",
                ActionId = "startup",
                ActionText = "Revisar inicialização"
            });
        }
        else
        {
            findings.Add(new DiagnosticFinding
            {
                Severity = FindingSeverity.Ok,
                Category = "Inicialização",
                Title = "Inicialização saudável",
                Detail = enabled.Count == 0
                    ? "Nenhum programa do usuário abre junto com o Windows."
                    : $"{enabled.Count} programa(s) ativo(s), nenhum conhecido por pesar no logon e nenhuma entrada quebrada.",
                ActionId = "startup",
                ActionText = "Ver itens"
            });
        }
    }

    private static string JoinNames(IReadOnlyList<string> names, int max = 4)
    {
        var shown = string.Join(", ", names.Take(max));
        return names.Count > max ? $"{shown} e mais {names.Count - max}" : shown;
    }

    // ---------------------------------------------------------------- CPU e memória

    private sealed record ProcessSnapshot(int Pid, string Name, TimeSpan CpuTime, double RamMb, DateTime At);
    private sealed record ProcessUse(int Pid, string Name, double RamMb, double CpuPercent);

    private static async Task CheckLoadAsync(List<DiagnosticFinding> findings, CancellationToken token)
    {
        var cpuOk1 = NativeMethods.TryGetCpuTimes(out var idle1, out var kernel1, out var user1);
        var first = SnapshotProcesses();

        await Task.Delay(900, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        var cpuOk2 = NativeMethods.TryGetCpuTimes(out var idle2, out var kernel2, out var user2);
        var second = SnapshotProcesses();

        var processes = new List<ProcessUse>();
        if (cpuOk1 && cpuOk2)
        {
            var total = (kernel2 - kernel1) + (user2 - user1);
            var idle = idle2 - idle1;
            var cpu = total > 0 ? Math.Clamp((total - Math.Min(total, idle)) * 100.0 / total, 0, 100) : 0;

            var now = DateTime.UtcNow;
            var cores = Math.Max(1, Environment.ProcessorCount);

            foreach (var p in second)
            {
                var cpuPercent = 0.0;

                if (first.FirstOrDefault(x => x.Pid == p.Pid) is { } before)
                {
                    var seconds = (now - before.At).TotalSeconds;
                    if (seconds > 0.05)
                    {
                        var used = (p.CpuTime - before.CpuTime).TotalSeconds;
                        cpuPercent = Math.Clamp(used / seconds / cores * 100.0, 0, 100);
                    }
                }

                processes.Add(new ProcessUse(p.Pid, p.Name, p.RamMb, cpuPercent));
            }

            // CPU
            var topCpu = processes
                .OrderByDescending(p => p.CpuPercent)
                .ThenByDescending(p => p.RamMb)
                .Take(3)
                .Where(p => p.CpuPercent >= 0.5)
                .ToList();

            var cpuDetail = topCpu.Count > 0
                ? "Maior consumo agora: " + string.Join(", ", topCpu.Select(p => $"{p.Name} ({p.CpuPercent:0.#}%)")) + "."
                : "Nenhum processo se destaca neste instante.";

            if (cpu >= 85)
            {
                findings.Add(new DiagnosticFinding
                {
                    Severity = FindingSeverity.Warning,
                    Category = "CPU",
                    Title = $"Processador quase no limite ({cpu:0}% em uso)",
                    Detail = cpuDetail,
                    Advice = "Veja no painel quem está consumindo. O Guardião pode rebaixar a prioridade e ativar o modo eficiência dos processos que passam do limite.",
                    ActionId = "panel",
                    ActionText = "Abrir painel"
                });
            }
            else
            {
                findings.Add(new DiagnosticFinding
                {
                    Severity = FindingSeverity.Ok,
                    Category = "CPU",
                    Title = $"Processador tranquilo ({cpu:0}% em uso)",
                    Detail = cpuDetail,
                    Advice = "Picos passageiros podem não aparecer aqui; o painel acompanha em tempo real."
                });
            }
        }
        else
        {
            foreach (var p in second)
                processes.Add(new ProcessUse(p.Pid, p.Name, p.RamMb, 0));

            findings.Add(new DiagnosticFinding
            {
                Severity = FindingSeverity.Info,
                Category = "CPU",
                Title = "Não foi possível medir o uso da CPU",
                Detail = "O Windows não retornou os tempos de CPU nesta leitura.",
                Advice = "Tente verificar novamente. O painel em tempo real pode continuar funcionando."
            });
        }

        // RAM
        if (!NativeMethods.TryGetMemory(out var totalMem, out var availableMem) || totalMem == 0)
            return;

        var usedPct = (totalMem - availableMem) * 100.0 / totalMem;
        var usedGb = (totalMem - availableMem) / 1073741824.0;
        var totalGb = totalMem / 1073741824.0;

        var topRam = processes
            .OrderByDescending(p => p.RamMb)
            .Take(3)
            .Where(p => p.RamMb >= 200)
            .ToList();

        var ramDetail = $"{usedGb:F1} de {totalGb:F1} GB em uso ({usedPct:0}%)";

        if (topRam.Count > 0)
        {
            ramDetail += ". Maiores agora: " +
                         string.Join(", ", topRam.Select(p => $"{p.Name} ({p.RamMb:0} MB)")) + ".";
        }

        if (usedPct >= 90)
        {
            findings.Add(new DiagnosticFinding
            {
                Severity = FindingSeverity.Critical,
                Category = "Memória",
                Title = $"Memória quase esgotada ({usedPct:0}%)",
                Detail = ramDetail,
                Advice = "Feche programas que não está usando. Quando a RAM aperta, o Windows passa a usar o disco como memória e tudo fica lento.",
                ActionId = "panel",
                ActionText = "Abrir painel"
            });
        }
        else if (usedPct >= 80)
        {
            findings.Add(new DiagnosticFinding
            {
                Severity = FindingSeverity.Warning,
                Category = "Memória",
                Title = $"Memória sob pressão ({usedPct:0}%)",
                Detail = ramDetail,
                Advice = "Feche o que não está usando. Quando a RAM aperta, o Windows começa a usar o disco como memória e tudo fica mais lento.",
                ActionId = "panel",
                ActionText = "Abrir painel"
            });
        }
        else
        {
            findings.Add(new DiagnosticFinding
            {
                Severity = FindingSeverity.Ok,
                Category = "Memória",
                Title = $"Memória com folga ({usedPct:0}% em uso)",
                Detail = ramDetail
            });
        }
    }

    private static List<ProcessSnapshot> SnapshotProcesses()
    {
        var list = new List<ProcessSnapshot>();
        var at = DateTime.UtcNow;

        Process[] all;
        try { all = Process.GetProcesses(); }
        catch { return list; }

        foreach (var process in all)
        {
            try
            {
                var pid = process.Id;
                if (pid is 0 or 4) continue;

                list.Add(new ProcessSnapshot(pid, SafeName(process), process.TotalProcessorTime,
                    process.WorkingSet64 / 1048576d, at));
            }
            catch
            {
                // processo encerrou entre a enumeração e a leitura
            }
            finally
            {
                process.Dispose();
            }
        }

        return list;
    }

    private static string SafeName(Process process)
    {
        try { return process.ProcessName; }
        catch { return $"pid {process.Id}"; }
    }

    // ---------------------------------------------------------------- disco

    private static void CheckDisk(List<DiagnosticFinding> findings, CancellationToken token)
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var drive = new DriveInfo(root);

            if (drive.IsReady && drive.TotalSize > 0)
            {
                var total = drive.TotalSize;
                var free = drive.AvailableFreeSpace;
                var freeGb = free / 1073741824.0;
                var totalGb = total / 1073741824.0;
                var freePct = free * 100.0 / total;

                var critical = freePct < 5 || freeGb < 2;
                var warning = freePct < 12;

                var severity = critical
                    ? FindingSeverity.Critical
                    : warning ? FindingSeverity.Warning : FindingSeverity.Ok;

                findings.Add(new DiagnosticFinding
                {
                    Severity = severity,
                    Category = "Disco",
                    Title = critical
                        ? $"Disco do sistema quase cheio ({freePct:0}% livre)"
                        : warning
                            ? $"Pouco espaço livre no disco do sistema ({freePct:0}% livre)"
                            : $"Espaço em disco saudável ({freeGb:F1} GB livres)",
                    Detail = $"{drive.Name.TrimEnd('\\')} · {freeGb:F1} GB livres de {totalGb:F1} GB ({freePct:0}% livre).",
                    Advice = critical || warning
                        ? "Com pouco espaço livre o Windows não consegue atualizar nem usar bem o arquivo de paginação. Use a limpeza profunda e procure arquivos grandes."
                        : "",
                    ActionId = critical || warning ? "cleanup" : null,
                    ActionText = critical || warning ? "Abrir limpeza profunda" : null
                });
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            findings.Add(new DiagnosticFinding
            {
                Severity = FindingSeverity.Info,
                Category = "Disco",
                Title = "Não foi possível medir o espaço em disco",
                Detail = ex.Message
            });
        }

        token.ThrowIfCancellationRequested();

        if (!NativeMethods.TryGetSystemDriveSeekPenalty(out var incursSeekPenalty)) return;

        findings.Add(incursSeekPenalty
            ? new DiagnosticFinding
            {
                Severity = FindingSeverity.Warning,
                Category = "Disco",
                Title = "O disco do sistema é um HDD (mecânico)",
                Detail = "Discos mecânicos são o maior gargalo do Windows moderno: inicialização, abertura de programas e atualizações ficam bem mais lentos.",
                Advice = "Se possível, migre o sistema para um SSD. Enquanto isso, mantenha espaço livre e evite muitos programas abrindo com o Windows."
            }
            : new DiagnosticFinding
            {
                Severity = FindingSeverity.Ok,
                Category = "Disco",
                Title = "O disco do sistema é um SSD",
                Detail = "Armazenamento rápido: o disco não deve ser o gargalo do sistema."
            });
    }

    // ---------------------------------------------------------------- energia

    private static void CheckPower(List<DiagnosticFinding> findings, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!NativeMethods.TryGetActivePowerPlan(out var scheme, out var name)) return;

        if (string.IsNullOrWhiteSpace(name))
        {
            name = scheme == BalancedGuid ? "Equilibrado"
                : scheme == HighPerformanceGuid ? "Alto desempenho"
                : scheme == PowerSaverGuid ? "Economia de energia"
                : "Personalizado";
        }

        if (scheme == PowerSaverGuid)
        {
            findings.Add(new DiagnosticFinding
            {
                Severity = FindingSeverity.Warning,
                Category = "Energia",
                Title = $"Plano de energia: {name}",
                Detail = "O modo Economia de energia limita o desempenho do processador e pode deixar o PC visivelmente mais lento.",
                Advice = "Troque para Equilibrado ou Alto desempenho em Configurações → Sistema → Energia e bateria."
            });
        }
        else
        {
            findings.Add(new DiagnosticFinding
            {
                Severity = FindingSeverity.Ok,
                Category = "Energia",
                Title = $"Plano de energia: {name}",
                Detail = "O plano ativo não limita o desempenho do processador."
            });
        }
    }

    // ---------------------------------------------------------------- sistema

    private static void CheckSystem(List<DiagnosticFinding> findings, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var pending = GetPendingRebootReason();

        if (pending is not null)
        {
            findings.Add(new DiagnosticFinding
            {
                Severity = FindingSeverity.Info,
                Category = "Sistema",
                Title = "Reinício pendente para concluir atualizações",
                Detail = $"O Windows tem alterações aguardando reinício ({pending}).",
                Advice = "Reinicie o PC quando puder: atualizações pendentes podem deixar o sistema mais lento até concluir."
            });
        }

        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        var days = (int)uptime.TotalDays;

        if (days >= 7)
        {
            findings.Add(new DiagnosticFinding
            {
                Severity = FindingSeverity.Info,
                Category = "Sistema",
                Title = $"PC ligado há {days} dias",
                Detail = "Com o tempo o Windows acumula atualizações pendentes e recursos em uso; a suspensão não zera essa contagem.",
                Advice = "Reiniciar ajuda a concluir atualizações e liberar recursos. Não é obrigatório, mas costuma ajudar."
            });
        }
        else if (pending is null)
        {
            findings.Add(new DiagnosticFinding
            {
                Severity = FindingSeverity.Ok,
                Category = "Sistema",
                Title = "Sem reinício pendente",
                Detail = days == 0
                    ? $"Ligado há {Math.Max(1, (int)uptime.TotalHours)} hora(s)."
                    : $"Ligado há {days} dia(s), sem atualizações aguardando reinício."
            });
        }
    }

    private static string? GetPendingRebootReason()
    {
        try
        {
            using (var key = Registry.LocalMachine.OpenSubKey(
                       @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"))
            {
                if (key is not null) return "atualização do Windows";
            }

            using (var key = Registry.LocalMachine.OpenSubKey(
                       @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"))
            {
                if (key is not null) return "atualização do Windows";
            }

            using (var key = Registry.LocalMachine.OpenSubKey(
                       @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootInProgress"))
            {
                if (key is not null) return "instalação em andamento";
            }
        }
        catch
        {
            // sem permissão de leitura: apenas ignora
        }

        return null;
    }

    // ---------------------------------------------------------------- limpeza

    private static void CheckCleanup(
        List<DiagnosticFinding> findings, AppConfig config,
        IProgress<string>? progress, CancellationToken token)
    {
        try
        {
            var cleaner = new DeepCleaner(config);
            var minAge = TimeSpan.FromHours(Math.Max(1, config.Disk.MinFileAgeHours));

            long bytes = 0;
            var files = 0;

            foreach (var target in cleaner.Catalog())
            {
                if (target.Kind == CleanupKind.DnsCache) continue;
                token.ThrowIfCancellationRequested();

                progress?.Report($"Medindo temporários e caches: {target.Label}…");
                var result = cleaner.Scan(target, minAge);
                bytes += Math.Max(0, result.Stats.Bytes);
                files += Math.Max(0, result.Stats.Files);
            }

            var size = Optimizer.FormatBytes(bytes);

            if (bytes >= 5L * 1024 * 1024 * 1024)
            {
                findings.Add(new DiagnosticFinding
                {
                    Severity = FindingSeverity.Warning,
                    Category = "Limpeza",
                    Title = $"Muitos arquivos temporários e caches ({size})",
                    Detail = $"{files:N0} arquivo(s) em temporários, caches de navegadores, Windows Update e lixeira.",
                    Advice = "A limpeza profunda remove esses arquivos com segurança — documentos, senhas e favoritos não são tocados.",
                    ActionId = "cleanup",
                    ActionText = "Abrir limpeza profunda"
                });
            }
            else if (bytes >= 1L * 1024 * 1024 * 1024)
            {
                findings.Add(new DiagnosticFinding
                {
                    Severity = FindingSeverity.Info,
                    Category = "Limpeza",
                    Title = $"Temporários e caches somam {size}",
                    Detail = $"{files:N0} arquivo(s) em temporários, caches de navegadores, Windows Update e lixeira.",
                    Advice = "Não é um problema de desempenho, mas você pode liberar esse espaço quando quiser.",
                    ActionId = "cleanup",
                    ActionText = "Abrir limpeza profunda"
                });
            }
            else
            {
                findings.Add(new DiagnosticFinding
                {
                    Severity = FindingSeverity.Ok,
                    Category = "Limpeza",
                    Title = $"Poucos temporários acumulados ({size})",
                    Detail = $"{files:N0} arquivo(s) em temporários, caches e lixeira."
                });
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            findings.Add(new DiagnosticFinding
            {
                Severity = FindingSeverity.Info,
                Category = "Limpeza",
                Title = "Não foi possível medir temporários e caches",
                Detail = ex.Message
            });
        }
    }
}
