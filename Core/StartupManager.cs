using Microsoft.Win32;

namespace PcGuardian.Core;

/// <summary>De onde o programa de inicialização vem.</summary>
public enum StartupSource
{
    UserRun,
    MachineRun,
    UserFolder,
    MachineFolder
}

/// <summary>Um programa que abre junto com o Windows.</summary>
public sealed class StartupEntry
{
    public required string Name { get; init; }
    public required string Command { get; init; }
    public required StartupSource Source { get; init; }
    public bool Enabled { get; init; }

    /// <summary>Entrada do próprio Guardião: controlada em Configurações.</summary>
    public bool Managed { get; init; }

    public string? ValueName { get; init; }
    public string? FilePath { get; init; }

    /// <summary>Estava na chave de desativados (registro) ou com sufixo .disabled (pasta).</summary>
    public bool IsDisabledVariant { get; init; }

    public bool RequiresAdmin => Source is StartupSource.MachineRun or StartupSource.MachineFolder;

    public bool CanToggle => !Managed && !RequiresAdmin;

    public string SourceText => Source switch
    {
        StartupSource.UserRun => "Usuário · registro",
        StartupSource.MachineRun => "Todos os usuários · registro",
        StartupSource.UserFolder => "Usuário · pasta Inicializar",
        _ => "Todos os usuários · pasta Inicializar"
    };

    public string StatusText => Managed
        ? "gerenciado pelo app"
        : RequiresAdmin
            ? "requer administrador"
            : Enabled
                ? "ativo"
                : "desativado";

    public string ToggleText => Enabled ? "Desativar" : "Ativar";

    public string CommandText => Command.Length > 220 ? Command[..217] + "..." : Command;
}

/// <summary>
/// Lê e ativa/desativa programas de inicialização do usuário. Nada é apagado:
/// a entrada do registro vai para uma chave de backup e os atalhos ganham o sufixo
/// <c>.disabled</c>, então dá para reverter com um clique.
/// </summary>
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunWowKey = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string BackupKey = @"Software\PcGuardian\DisabledStartup";

    public static IReadOnlyList<StartupEntry> Read()
    {
        var list = new List<StartupEntry>();

        ReadRun(list, Registry.CurrentUser, RunKey, StartupSource.UserRun);
        ReadRun(list, Registry.LocalMachine, RunKey, StartupSource.MachineRun);
        ReadRun(list, Registry.LocalMachine, RunWowKey, StartupSource.MachineRun);
        ReadBackup(list);
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            StartupSource.UserFolder);
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
            StartupSource.MachineFolder);

        return list
            .GroupBy(e => e.Name + "|" + e.Source + "|" + e.ValueName, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderByDescending(e => e.Enabled)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Ativa ou desativa uma entrada do usuário. Devolve falso com o motivo.</summary>
    public static bool SetEnabled(StartupEntry entry, bool enabled, out string error)
    {
        error = "";

        if (entry.Managed)
        {
            error = "O Guardião é controlado em Configurações → Iniciar com o Windows.";
            return false;
        }

        if (entry.RequiresAdmin)
        {
            error = "Esta entrada pertence a todos os usuários. Abra o Guardião como administrador para alterá-la.";
            return false;
        }

        try
        {
            return entry.Source switch
            {
                StartupSource.UserRun => SetRunEnabled(entry, enabled, out error),
                StartupSource.UserFolder => SetFolderEnabled(entry, enabled, out error),
                _ => Fail("Origem não suportada.", out error)
            };
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    // ---------------------------------------------------------------- registro

    private static void ReadRun(
        List<StartupEntry> list, RegistryKey hive, string path, StartupSource source)
    {
        try
        {
            using var key = hive.OpenSubKey(path);
            if (key is null) return;

            foreach (var name in key.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(name)) continue;

                var value = key.GetValue(name) as string ?? "";
                var managed = source == StartupSource.UserRun &&
                              name.Equals("PcGuardian", StringComparison.OrdinalIgnoreCase);

                list.Add(new StartupEntry
                {
                    Name = name,
                    Command = value,
                    Source = source,
                    Enabled = true,
                    Managed = managed,
                    ValueName = name
                });
            }
        }
        catch
        {
            // chave inexistente ou sem permissão de leitura
        }
    }

    private static void ReadBackup(List<StartupEntry> list)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(BackupKey);
            if (key is null) return;

            foreach (var name in key.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(name)) continue;

                list.Add(new StartupEntry
                {
                    Name = name,
                    Command = key.GetValue(name) as string ?? "",
                    Source = StartupSource.UserRun,
                    Enabled = false,
                    ValueName = name,
                    IsDisabledVariant = true
                });
            }
        }
        catch
        {
            // sem a chave de backup ainda
        }
    }

    private static bool SetRunEnabled(StartupEntry entry, bool enabled, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(entry.ValueName)) return Fail("Entrada sem nome.", out error);

        using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true) ??
                        Registry.CurrentUser.CreateSubKey(RunKey, writable: true);

        using var backup = Registry.CurrentUser.CreateSubKey(BackupKey, writable: true);

        if (run is null || backup is null) return Fail("Não foi possível abrir o registro.", out error);

        if (enabled)
        {
            var command = entry.Command;
            run.SetValue(entry.ValueName, command, RegistryValueKind.String);
            backup.DeleteValue(entry.ValueName, throwOnMissingValue: false);
        }
        else
        {
            run.DeleteValue(entry.ValueName, throwOnMissingValue: false);
            backup.SetValue(entry.ValueName, entry.Command, RegistryValueKind.String);
        }

        return true;
    }

    // ---------------------------------------------------------------- atalhos

    private static void ReadFolder(List<StartupEntry> list, string folder, StartupSource source)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;

        try
        {
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                var name = Path.GetFileName(file);

                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;

                var disabled = name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                var display = disabled ? name[..^".disabled".Length] : name;

                if (!IsStartupFile(display)) continue;

                list.Add(new StartupEntry
                {
                    Name = Path.GetFileNameWithoutExtension(display),
                    Command = disabled ? display : file,
                    Source = source,
                    Enabled = !disabled,
                    FilePath = file,
                    IsDisabledVariant = disabled
                });
            }
        }
        catch
        {
            // pasta sem acesso
        }
    }

    private static bool IsStartupFile(string name) =>
        name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".url", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);

    private static bool SetFolderEnabled(StartupEntry entry, bool enabled, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(entry.FilePath) || !File.Exists(entry.FilePath))
            return Fail("O atalho não existe mais.", out error);

        var current = entry.FilePath;

        if (enabled)
        {
            if (!current.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                return true;

            var target = current[..^".disabled".Length];
            if (File.Exists(target)) return Fail("Já existe um atalho com esse nome.", out error);

            File.Move(current, target);
        }
        else
        {
            if (current.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) return true;

            File.Move(current, current + ".disabled");
        }

        return true;
    }

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}
