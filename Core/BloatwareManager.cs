using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace PcGuardian.Core;

public sealed class AppxBloat
{
    public required string Name { get; init; }
    public required string PackageFullName { get; init; }
    public string Publisher { get; init; } = "";
    public bool NonRemovable { get; init; }
    public bool Framework { get; init; }
    public bool IsProvisioned { get; init; }
    public bool Recommended { get; init; }
    public string Display => Pretty(Name);
    public string Status => IsProvisioned ? "instalado + provisionado" : "instalado";
    public string Note => Recommended ? "bloatware comum (seguro remover)" : "app da Microsoft (confira antes)";

    private static string Pretty(string name)
    {
        var n = name;
        var dot = n.LastIndexOf('.');
        if (dot > 0 && dot < n.Length - 1) n = n[(dot + 1)..];
        n = n.Replace("Zune", "").Replace("Windows", "Windows ").Trim();
        return string.IsNullOrWhiteSpace(n) ? name : n;
    }
}

public static class BloatwareManager
{
    // Apps Microsoft comumente indesejados (terceiros/jogos/preinstalados). Não inclui loja/edge/segurança/sistema.
    private static readonly string[] RecommendedPatterns =
    {
        "Microsoft.3DBuilder", "Microsoft.BingNews", "Microsoft.BingWeather", "Microsoft.BingFinance", "Microsoft.BingSports",
        "Microsoft.GetHelp", "Microsoft.Getstarted", "Microsoft.MicrosoftOfficeHub", "Microsoft.MicrosoftSolitaireCollection",
        "Microsoft.MixedReality.Portal", "Microsoft.Office.OneNote", "Microsoft.People", "Microsoft.SkypeApp",
        "Microsoft.Todos", "Microsoft.PowerAutomateDesktop", "Microsoft.ZuneMusic", "Microsoft.ZuneVideo",
        "Microsoft.WindowsFeedbackHub", "Microsoft.WindowsMaps", "Microsoft.YourPhone", "MicrosoftCorporationII.MicrosoftFamily",
        "MicrosoftTeams", "Microsoft.Windows.DevHome", "Microsoft.OutlookForWindows", "Microsoft.MicrosoftJournal",
        "Microsoft.549981C3F5F10", "Clipchamp.Clipchamp", "Disney.", "SpotifyAB.", "BytedancePte.Ltd.TikTok",
        "Facebook", "5319275A.WhatsAppDesktop", "king.com", "C27EB4BA.DropboxOEM"
    };

    private static readonly string[] NeverRemoveContains =
    {
        "WindowsStore", "StorePurchaseApp", "DesktopAppInstaller", "SecHealthUI", "Windows.Security",
        "WindowsTerminal", "WindowsCalculator", "Photos", "ScreenSketch", "Paint", "Notepad",
        "WebExperience", "XboxGameCallableUI", "VCLibs", "NET.Native", "UI.Xaml", "HEIFImageExtension",
        "VP9VideoExtensions", "WebMediaExtensions", "WebpImageExtension", "HEVCVideoExtension"
    };

    public static async Task<IReadOnlyList<AppxBloat>> ListAsync(CancellationToken ct)
    {
        var installed = await ListInstalledAsync(ct);
        var provisioned = await ListProvisionedAsync(ct);

        var list = new List<AppxBloat>();
        foreach (var p in installed)
        {
            var name = p.GetProperty("Name");
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (NeverRemoveContains.Any(x => name.Contains(x, StringComparison.OrdinalIgnoreCase))) continue;
            var full = p.GetProperty("PackageFullName");
            var pub = p.GetProperty("Publisher");
            var nonRem = p.GetBool("NonRemovable");
            var fw = p.GetBool("IsFramework");
            var isProv = provisioned.Contains(name);
            var recommended = RecommendedPatterns.Any(x => name.StartsWith(x, StringComparison.OrdinalIgnoreCase) ||
                                                           name.Contains(x, StringComparison.OrdinalIgnoreCase));
            // skip pure frameworks unless explicitly recommended (rare)
            if (fw && !recommended) continue;
            // não listar apps que o sistema marca como não removíveis
            if (nonRem && !recommended) continue;
            list.Add(new AppxBloat
            {
                Name = name,
                PackageFullName = full,
                Publisher = pub,
                NonRemovable = nonRem,
                Framework = fw,
                IsProvisioned = isProv,
                Recommended = recommended
            });
        }

        return list
            .OrderByDescending(x => x.Recommended)
            .ThenBy(x => x.Display, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static async Task<(bool ok, string message)> CreateRestorePointAsync(string description, CancellationToken ct)
    {
        if (!MonitorEngine.IsElevated)
            return (false, "Criar ponto de restauração exige executar o Guardião como administrador.");

        var safe = description.Replace("'", "''");
        var script = $@"
$ErrorActionPreference='Stop';
Enable-ComputerRestore -Drive 'C:\' -ErrorAction SilentlyContinue;
Checkpoint-Computer -Description '{safe}' -RestorePointType 'MODIFY_SETTINGS' -ErrorAction Stop;
'OK'";
        var (ok, output, err) = await RunPowerShellAsync(script, ct, timeoutMs: 300000);
        if (ok && output.Contains("OK", StringComparison.OrdinalIgnoreCase))
            return (true, "Ponto de restauração criado.");

        var msg = !string.IsNullOrWhiteSpace(err) ? err : output;
        if (msg.Contains("frequency", StringComparison.OrdinalIgnoreCase) || msg.Contains("24", StringComparison.Ordinal))
            return (false, "O Windows só permite um ponto de restauração a cada 24 horas (já existe um recente)." );
        if (msg.Contains("disabled", StringComparison.OrdinalIgnoreCase) || msg.Contains("desabilit", StringComparison.OrdinalIgnoreCase))
            return (false, "A proteção do sistema está desativada neste PC. Ative em Propriedades do Sistema → Proteção do Sistema.");
        return (false, "Não foi possível criar o ponto: " + Trim(msg));
    }

    public static async Task<(int removed, List<string> failed)> RemoveAsync(IEnumerable<AppxBloat> apps, bool removeProvisioned, CancellationToken ct)
    {
        var removed = 0;
        var failed = new List<string>();
        foreach (var app in apps)
        {
            ct.ThrowIfCancellationRequested();
            var name = app.Name.Replace("'", "''");
            var full = app.PackageFullName.Replace("'", "''");
            var script = $@"
$ErrorActionPreference='Stop';
Get-AppxPackage -AllUsers -Name '{name}' | Remove-AppxPackage -AllUsers -ErrorAction Stop;
'OK'";
            var (ok, output, err) = await RunPowerShellAsync(script, ct, 180000);
            if (!ok || !output.Contains("OK", StringComparison.OrdinalIgnoreCase))
            {
                // retry current user
                var script2 = $"$ErrorActionPreference='Stop'; Get-AppxPackage -Name '{name}' | Remove-AppxPackage -ErrorAction Stop; 'OK'";
                var (ok2, o2, e2) = await RunPowerShellAsync(script2, ct, 180000);
                if (!ok2 || !o2.Contains("OK", StringComparison.OrdinalIgnoreCase))
                {
                    failed.Add(app.Display + ": " + Trim(!string.IsNullOrWhiteSpace(e2) ? e2 : err));
                    continue;
                }
            }

            if (removeProvisioned)
            {
                var prov = $"$ErrorActionPreference='SilentlyContinue'; Get-AppxProvisionedPackage -Online | Where-Object DisplayName -eq '{name}' | Remove-AppxProvisionedPackage -Online | Out-Null; 'OK'";
                await RunPowerShellAsync(prov, ct, 180000);
            }

            removed++;
        }
        return (removed, failed);
    }

    private static async Task<List<Dictionary<string, object?>>> ListInstalledAsync(CancellationToken ct)
    {
        const string script = "Get-AppxPackage -AllUsers | Select-Object Name,PackageFullName,Publisher,NonRemovable,IsFramework | ConvertTo-Json -Compress -Depth 3";
        var (ok, output, _) = await RunPowerShellAsync(script, ct, 120000);
        if (!ok) { var (ok2, o2, _) = await RunPowerShellAsync("Get-AppxPackage | Select-Object Name,PackageFullName,Publisher,NonRemovable,IsFramework | ConvertTo-Json -Compress -Depth 3", ct, 120000); output = o2; ok = ok2; }
        return ParseJsonArray(output);
    }

    private static async Task<HashSet<string>> ListProvisionedAsync(CancellationToken ct)
    {
        const string script = "Get-AppxProvisionedPackage -Online | Select-Object DisplayName | ConvertTo-Json -Compress -Depth 2";
        var (_, output, _) = await RunPowerShellAsync(script, ct, 120000);
        var items = ParseJsonArray(output);
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in items)
        {
            var n = it.GetProperty("DisplayName");
            if (!string.IsNullOrWhiteSpace(n)) set.Add(n);
        }
        return set;
    }

    private static List<Dictionary<string, object?>> ParseJsonArray(string json)
    {
        var list = new List<Dictionary<string, object?>>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        json = json.Trim();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                    if (el.ValueKind == JsonValueKind.Object) list.Add(ToDict(el));
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                list.Add(ToDict(doc.RootElement));
            }
        }
        catch { }
        return list;
    }

    private static Dictionary<string, object?> ToDict(JsonElement el)
    {
        var d = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in el.EnumerateObject())
        {
            d[p.Name] = p.Value.ValueKind switch
            {
                JsonValueKind.String => p.Value.GetString(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number => p.Value.TryGetInt64(out var n) ? n : p.Value.GetDouble(),
                _ => p.Value.ToString()
            };
        }
        return d;
    }

    private static string GetProperty(this Dictionary<string, object?> d, string name)
        => d.TryGetValue(name, out var v) && v is not null ? v.ToString() ?? "" : "";

    private static bool GetBool(this Dictionary<string, object?> d, string name)
        => d.TryGetValue(name, out var v) && v is bool b && b;

    private static async Task<(bool ok, string output, string err)> RunPowerShellAsync(string script, CancellationToken ct, int timeoutMs)
    {
        try
        {
            var bytes = Encoding.Unicode.GetBytes(script);
            var encoded = Convert.ToBase64String(bytes);
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            using var p = Process.Start(psi);
            if (p is null) return (false, "", "não foi possível iniciar o PowerShell");
            var stdoutTask = p.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = p.StandardError.ReadToEndAsync(ct);
            var waitTask = p.WaitForExitAsync(ct);
            var completed = await Task.WhenAny(waitTask, Task.Delay(timeoutMs, ct));
            if (completed != waitTask)
            {
                try { p.Kill(true); } catch { }
                return (false, "", "tempo esgotado");
            }
            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            return (p.ExitCode == 0, stdout ?? "", stderr ?? "");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (false, "", ex.Message);
        }
    }

    private static string Trim(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "sem detalhes";
        var t = s.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return t.Length > 220 ? t[..220] + "…" : t;
    }
}
