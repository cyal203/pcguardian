using System.Text;

namespace PcGuardian.Core;

/// <summary>
/// Autodiagnóstico sem interface (`PcGuardian.exe --selftest`):
/// coleta métricas e simula as otimizações sem alterar nada no sistema.
/// Grava o resultado em %TEMP%\pcguardian-selftest.txt.
/// </summary>
public static class SelfTest
{
    public static void Run(string[] args)
    {
        var output = args
            .FirstOrDefault(a => a.StartsWith("--out=", StringComparison.OrdinalIgnoreCase))
            ?.Substring("--out=".Length);

        var scanCleanup = args.Any(a => a.Equals("--scan-cleanup", StringComparison.OrdinalIgnoreCase));

        output ??= Path.Combine(Path.GetTempPath(),
            scanCleanup ? "pcguardian-limpeza.txt" : "pcguardian-selftest.txt");

        if (scanCleanup)
        {
            RunCleanupScan(output);
            return;
        }

        var report = new StringBuilder();
        report.AppendLine("PcGuardian — autodiagnóstico");
        report.AppendLine($"Data: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        report.AppendLine($"Administrador: {(Optimizer.IsElevated ? "sim" : "não")}");
        report.AppendLine($"Framework: {Environment.Version} · máquina: {Environment.MachineName}");
        report.AppendLine($"Núcleos: {Environment.ProcessorCount}");
        report.AppendLine();

        try
        {
            var config = new AppConfig();
            var monitor = new SystemMonitor(config);
            var optimizer = new Optimizer(config);

            for (var i = 0; i < 3; i++)
            {
                var sample = monitor.Sample();
                report.AppendLine(
                    $"amostra {i + 1}: cpu={sample.CpuPercent:F1}% " +
                    $"ram={sample.RamPercent:F1}% ({sample.RamUsedMb:F0}/{sample.RamTotalMb:F0} MB) " +
                    $"disco={sample.DiskUsedPercent:F1}% livre={sample.DiskFreeGb:F1} GB " +
                    $"processos={sample.ProcessCount}");

                if (i == 0)
                {
                    report.AppendLine("  top RAM: " + string.Join(", ",
                        sample.TopProcesses.Take(4).Select(p => $"{p.Name}={p.RamMb:F0}MB")));
                }

                Thread.Sleep(1000);
            }

            report.AppendLine();

            var ram = optimizer.RamOptimize(execute: false);
            report.AppendLine($"[simulação RAM] {ram.Headline} — {ram.Details}");

            var cpu = optimizer.CpuOptimize(execute: false);
            report.AppendLine($"[simulação CPU] {cpu.Headline} — {cpu.Details}");

            var disk = optimizer.DiskOptimize(execute: false);
            report.AppendLine($"[simulação disco] {disk.Headline} — {disk.Details}");

            var cleaner = new DeepCleaner(config);
            var targets = cleaner.Catalog();
            report.AppendLine($"[limpeza profunda] {targets.Count} categoria(s) detectada(s): " +
                              string.Join(", ", targets.Select(t => t.Label)));

            report.AppendLine();
            report.AppendLine($"Config: {ConfigStore.ConfigPath}");
            report.AppendLine($"Log:    {ConfigStore.LogPath}");
            report.AppendLine("OK");
        }
        catch (Exception ex)
        {
            report.AppendLine("FALHA: " + ex);
            Environment.ExitCode = 1;
        }

        try
        {
            File.WriteAllText(output, report.ToString(), Encoding.UTF8);
        }
        catch
        {
            Environment.ExitCode = 2;
        }
    }

    /// <summary>
    /// Diagnóstico da limpeza profunda: mede todas as categorias sem apagar nada.
    /// Uso: <c>PcGuardian.exe --scan-cleanup [--out=arquivo]</c>.
    /// </summary>
    private static void RunCleanupScan(string output)
    {
        var report = new StringBuilder();
        report.AppendLine("PcGuardian — simulação de limpeza profunda (nada é apagado)");
        report.AppendLine($"Data: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        report.AppendLine($"Administrador: {(Optimizer.IsElevated ? "sim" : "não")}");
        report.AppendLine();

        try
        {
            var config = ConfigStore.Load();
            var cleaner = new DeepCleaner(config);
            var minAge = TimeSpan.FromHours(Math.Max(1, config.Disk.MinFileAgeHours));

            long total = 0;
            var totalFiles = 0;
            var targets = 0;

            foreach (var target in cleaner.Catalog())
            {
                targets++;
                var result = cleaner.Scan(target, minAge);
                total += result.Stats.Bytes;
                totalFiles += result.Stats.Files;

                var status = result.Blocked
                    ? $"{Optimizer.FormatBytes(result.Stats.Bytes)} [pulado: {result.Note}]"
                    : result.Stats.Found
                        ? $"{Optimizer.FormatBytes(result.Stats.Bytes)} ({result.Stats.Files:N0} arquivo(s))"
                        : "não encontrado";

                if (!string.IsNullOrWhiteSpace(result.Note) && !result.Blocked)
                    status += $" [{result.Note}]";

                report.AppendLine($"- [{target.Group}] {target.Label}: {status}");
            }

            report.AppendLine();
            report.AppendLine($"Categorias: {targets}");
            report.AppendLine($"Total: {Optimizer.FormatBytes(total)} em {totalFiles:N0} arquivo(s)");
            report.AppendLine("OK");
        }
        catch (Exception ex)
        {
            report.AppendLine("FALHA: " + ex);
            Environment.ExitCode = 1;
        }

        try
        {
            File.WriteAllText(output, report.ToString(), Encoding.UTF8);
        }
        catch
        {
            Environment.ExitCode = 2;
        }
    }
}
