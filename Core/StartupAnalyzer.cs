using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace PcGuardian.Core;

/// <summary>Veredito da análise de um item de inicialização.</summary>
public enum StartupImpactLevel
{
    Normal,
    Heavy,
    Broken,
    Keep,
    Updater,
    Managed
}

/// <summary>
/// Análise somente leitura de um programa que abre com o Windows: para onde aponta,
/// se o arquivo existe, se é assinado e se costuma pesar no logon.
/// </summary>
public sealed record StartupImpact(
    StartupImpactLevel Level,
    string Badge,
    string Reason,
    string TargetText);

public static class StartupAnalyzer
{
    private static readonly string[] KeepKeywords =
    {
        "securityhealth", "windowsdefender", "defender", "msseces",
        "avast", "avgui", "avgnt", "avgtray", "kaspersky", "eset", "nod32", "egui",
        "bitdefender", "mcafee", "norton", "webroot", "malwarebytes", "sophos", "trend micro",
        "realtek", "rtkngui", "rtkaud", "ravcpl", "audio", "nahimic", "dolby", "maxxaudio", "waves",
        "nvidia", "nvdisplay", "nvcontainer", "nvcpl", "nvtray", "nvbackend", "nvsphelper",
        "radeon", "amde", "igfx", "intel", "synaptics", "elan", "alps", "touchpad",
        "ctfmon", "inputpersonalization", "killer", "rundll32", "msiexec"
    };

    private static readonly string[] UpdaterKeywords =
    {
        "update", "updater", "upgrade", "googleupdate", "jusched", "sunjava",
        "adobeupdater", "ccupdate", "liveupdate", "autoupdate", "softwareupdate",
        "dell", "lenovo", "asus", "msi", "acer", "hpup", "hp support"
    };

    private static readonly string[] HeavyKeywords =
    {
        "discord", "teams", "skype", "slack", "telegram", "whatsapp", "zoom",
        "steam", "epicgames", "gog", "origin", "eadesktop", "eaapp", "battle.net",
        "riotclient", "riot", "rockstar", "ubisoft", "uplay", "galaxyclient",
        "spotify", "itunes", "adobe", "acrobat", "creative cloud", "ccxprocess",
        "onedrive", "dropbox", "googledrive", "google drive", "icloud", "mega", "nextcloud",
        "chrome", "msedge", "firefox", "opera", "brave", "vivaldi",
        "qbittorrent", "utorrent", "bittorrent", "transmission",
        "teamviewer", "anydesk", "rustdesk",
        "obs64", "obs32", "davinci", "lightroom", "photoshop"
    };

    private static readonly Regex ExePattern = new(
        @"^(.+?\.(?:exe|com|bat|cmd))(?:\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static StartupImpact Analyze(StartupEntry entry)
    {
        if (entry.Managed)
        {
            return new StartupImpact(StartupImpactLevel.Managed, "Gerenciado",
                "Controlado em Configurações → Iniciar com o Windows.", "");
        }

        var target = ResolveTarget(entry, out var explicitPath, out var isShortcut);

        if (target is null)
        {
            if (isShortcut && string.IsNullOrWhiteSpace(explicitPath))
            {
                return new StartupImpact(StartupImpactLevel.Broken, "Quebrado",
                    "O atalho não aponta para nenhum arquivo — a entrada só atrasa o logon.",
                    entry.FilePath ?? "");
            }

            if (!string.IsNullOrWhiteSpace(explicitPath) && !File.Exists(explicitPath))
            {
                return new StartupImpact(StartupImpactLevel.Broken, "Quebrado",
                    "O arquivo de destino não existe mais — a entrada só atrasa o logon.",
                    explicitPath);
            }

            if (IsSystemCommand(entry.Command))
            {
                return new StartupImpact(StartupImpactLevel.Keep, "Manter ativo",
                    "Componente do Windows — não desative.", "");
            }

            return new StartupImpact(StartupImpactLevel.Normal, "Normal",
                "Não foi possível identificar o executável; confira o comando antes de mexer.", "");
        }

        if (!File.Exists(target))
        {
            return new StartupImpact(StartupImpactLevel.Broken, "Quebrado",
                "O arquivo de destino não existe mais — a entrada só atrasa o logon.", target);
        }

        var isExe = target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        var signer = isExe ? GetSigner(target) : null;
        var targetText = isExe
            ? $"{target} · {(signer is null ? "sem assinatura digital" : "assinado por " + signer)}"
            : target;

        var fileStem = Path.GetFileNameWithoutExtension(target);
        var haystack = entry.Name + " " + fileStem;

        if (Matches(haystack, KeepKeywords))
        {
            return new StartupImpact(StartupImpactLevel.Keep, "Manter ativo",
                "Driver, segurança, áudio ou componente do Windows — desativar pode causar problemas.",
                targetText);
        }

        if (Matches(haystack, UpdaterKeywords))
        {
            return new StartupImpact(StartupImpactLevel.Updater, "Atualizador",
                "Costuma rodar em segundo plano só para atualizar; pode ser desligado e atualizado manualmente.",
                targetText);
        }

        if (Matches(haystack, HeavyKeywords))
        {
            return new StartupImpact(StartupImpactLevel.Heavy, "Pesado",
                "Programa conhecido por consumir CPU, RAM ou disco no logon. Desative se não usa todos os dias.",
                targetText);
        }

        return new StartupImpact(StartupImpactLevel.Normal, "Normal",
            "Não está entre os programas conhecidos por pesar no logon. Confira se você ainda usa.",
            targetText);
    }

    // ---------------------------------------------------------------- destino

    /// <summary>Devolve o executável resolvido, ou nulo quando não há um caminho confiável.</summary>
    private static string? ResolveTarget(StartupEntry entry, out string? explicitPath, out bool isShortcut)
    {
        explicitPath = null;
        isShortcut = false;

        if (!string.IsNullOrWhiteSpace(entry.FilePath))
        {
            var file = entry.FilePath;

            if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
                file.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
            {
                isShortcut = true;

                if (file.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
                {
                    // Atalho da internet: não há executável para analisar e não está quebrado.
                    isShortcut = false;
                    return null;
                }

                var resolved = ResolveShortcut(file);
                explicitPath = resolved;
                if (string.IsNullOrWhiteSpace(resolved)) return null;

                return resolved;
            }

            explicitPath = file;
            return File.Exists(file) ? file : null;
        }

        var path = ExtractExecutablePath(entry.Command);
        explicitPath = path;

        if (string.IsNullOrWhiteSpace(path)) return null;

        // Caminhos só de DLL (rundll32 etc.) não são um executável próprio.
        if (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) return null;

        if (!File.Exists(path) && !path.Contains('\\') && !path.Contains('/'))
        {
            var inSystem = Path.Combine(Environment.SystemDirectory, path);
            if (File.Exists(inSystem)) return inSystem;
        }

        return path;
    }

    public static string? ExtractExecutablePath(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;

        var cmd = Environment.ExpandEnvironmentVariables(command.Trim());

        if (cmd.StartsWith('"'))
        {
            var end = cmd.IndexOf('"', 1);
            return end > 1 ? cmd[1..end] : cmd.Trim('"');
        }

        var first = cmd.Split(new[] { ' ', '\t' }, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? cmd;

        if (File.Exists(first))
            return first;

        // Caminho com espaços e sem aspas: pega até a extensão executável.
        var match = ExePattern.Match(cmd);
        if (match.Success)
            return match.Groups[1].Value.Trim('"', ' ');

        return first.Trim('"');
    }

    private static bool IsSystemCommand(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return true;
        if (command.Contains("rundll32", StringComparison.OrdinalIgnoreCase)) return true;
        if (command.Contains("msiexec", StringComparison.OrdinalIgnoreCase)) return true;
        if (command.Contains("\\Windows\\System32\\", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static string? ResolveShortcut(string lnkPath)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return ResolveShortcutCore(lnkPath);

        string? result = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { result = ResolveShortcutCore(lnkPath); }
            catch (Exception ex) { failure = ex; }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(2)))
            return null;

        if (failure is not null)
            return null;

        return result;
    }

    private static string? ResolveShortcutCore(string lnkPath)
    {
        object? shell = null;

        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type is null) return null;

            shell = Activator.CreateInstance(type);
            if (shell is null) return null;

            var shortcut = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod,
                null, shell, new object[] { lnkPath });

            if (shortcut is null) return null;

            var target = shortcut.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty,
                null, shortcut, null) as string;

            if (Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut);

            return string.IsNullOrWhiteSpace(target) ? null : Environment.ExpandEnvironmentVariables(target);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (shell is not null && Marshal.IsComObject(shell))
                Marshal.FinalReleaseComObject(shell);
        }
    }

    // ---------------------------------------------------------------- assinatura

    private static string? GetSigner(string path)
    {
        try
        {
            // O X509CertificateLoader não tem equivalente para o certificado embutido
            // em um executável assinado (Authenticode); aqui só lemos o nome do signatário.
#pragma warning disable SYSLIB0057
            using var cert = X509Certificate2.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            var subject = cert.Subject ?? string.Empty;

            foreach (var part in subject.Split(','))
            {
                var piece = part.Trim();
                if (!piece.StartsWith("CN=", StringComparison.OrdinalIgnoreCase)) continue;

                var cn = piece[3..].Trim().Trim('"');
                if (cn.Length > 0) return cn;
            }

            return "assinatura válida";
        }
        catch
        {
            return null;
        }
    }

    private static bool Matches(string haystack, string[] keywords) =>
        keywords.Any(k => haystack.Contains(k, StringComparison.OrdinalIgnoreCase));
}
