using System.Text.Json;
using Microsoft.Win32;

namespace PcGuardian.Core;

public static class ConfigStore
{
    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PcGuardian");

    public static string ConfigPath => Path.Combine(Folder, "config.json");
    public static string LogPath => Path.Combine(Folder, "atividade.log");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>Evita gravações simultâneas (painel x limpeza semanal em segundo plano).</summary>
    private static readonly object Gate = new();

    public static AppConfig Load()
    {
        try
        {
            lock (Gate)
            {
                if (File.Exists(ConfigPath))
                {
                    var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath), Options);
                    if (cfg is not null) return Normalize(cfg);
                }
            }
        }
        catch
        {
            // configuração corrompida: recomeça com os padrões
        }

        return new AppConfig();
    }

    public static void Save(AppConfig config)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(ConfigPath, JsonSerializer.Serialize(config, Options));
            }
        }
        catch
        {
            // não deixa uma falha de I/O derrubar o app
        }
    }

    /// <summary>Mantém valores dentro de faixas seguras, mesmo se o JSON for editado à mão.</summary>
    public static AppConfig Normalize(AppConfig c)
    {
        c.SampleIntervalMs = Math.Clamp(c.SampleIntervalMs, 500, 10000);

        c.Ram.Threshold = Math.Clamp(c.Ram.Threshold, 20, 98);
        c.Ram.Consecutive = Math.Clamp(c.Ram.Consecutive, 1, 30);
        c.Ram.CooldownSeconds = Math.Clamp(c.Ram.CooldownSeconds, 15, 3600);
        c.Ram.MinWorkingSetMb = Math.Clamp(c.Ram.MinWorkingSetMb, 8, 2048);

        c.Cpu.Threshold = Math.Clamp(c.Cpu.Threshold, 20, 98);
        c.Cpu.Consecutive = Math.Clamp(c.Cpu.Consecutive, 1, 30);
        c.Cpu.CooldownSeconds = Math.Clamp(c.Cpu.CooldownSeconds, 15, 3600);
        c.Cpu.ProcessCpuThreshold = Math.Clamp(c.Cpu.ProcessCpuThreshold, 2, 90);
        c.Cpu.MaxProcesses = Math.Clamp(c.Cpu.MaxProcesses, 1, 16);
        c.Cpu.RestorePriorityAfterSeconds = Math.Clamp(c.Cpu.RestorePriorityAfterSeconds, 15, 3600);

        c.Disk.Threshold = Math.Clamp(c.Disk.Threshold, 40, 99);
        c.Disk.Consecutive = Math.Clamp(c.Disk.Consecutive, 1, 30);
        c.Disk.CooldownSeconds = Math.Clamp(c.Disk.CooldownSeconds, 30, 7200);
        c.Disk.MinFileAgeHours = Math.Clamp(c.Disk.MinFileAgeHours, 0, 720);
        c.Disk.Drive = (c.Disk.Drive ?? "").Trim();

        c.WeeklyCleanup.IntervalDays = Math.Clamp(c.WeeklyCleanup.IntervalDays, 1, 30);
        c.WeeklyCleanup.LastResult ??= "";

        c.Widget.Opacity = Math.Clamp(
            c.Widget.Opacity > 0 ? c.Widget.Opacity : 0.9, 0.2, 1.0);

        c.Updates.CheckIntervalHours = Math.Clamp(c.Updates.CheckIntervalHours, 1, 168);
        c.Updates.LastResult ??= "";

        return c;
    }

    public const string RunKeyName = "PcGuardian";

    public static void ApplyStartup(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key is null) return;

            if (enabled && !string.IsNullOrWhiteSpace(Environment.ProcessPath))
                key.SetValue(RunKeyName, $"\"{Environment.ProcessPath}\" --tray");
            else if (!enabled)
                key.DeleteValue(RunKeyName, throwOnMissingValue: false);
        }
        catch
        {
            // política de grupo pode bloquear; não é crítico
        }
    }
}
