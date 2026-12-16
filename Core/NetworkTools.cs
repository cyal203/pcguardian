using System.Diagnostics;
using System.Text;

namespace PcGuardian.Core;

public static class NetworkTools
{
    public static OptimizationResult RenewIp()
    {
        var (ok1, out1) = Run("ipconfig.exe", "/release");
        var (ok2, out2) = Run("ipconfig.exe", "/renew");
        var ok3 = NativeMethods.FlushDnsCache();

        var ok = ok2 || ok3; // renew is the key step; release may fail if no adapter
        var parts = new List<string>();
        parts.Add(ok1 ? "IP liberado" : "liberar IP: " + Trim(out1));
        parts.Add(ok2 ? "IP renovado" : "renovar IP: " + Trim(out2));
        parts.Add(ok3 ? "DNS limpo" : "DNS: não foi possível limpar");

        return new OptimizationResult
        {
            Metric = "Rede",
            Success = ok,
            Headline = ok ? "Conexão de rede renovada" : "Não foi possível renovar a conexão",
            Details = string.Join(" · ", parts),
            FreedBytes = 0
        };
    }

    public static OptimizationResult ResetStack()
    {
        var (ok1, out1) = Run("netsh.exe", "winsock reset");
        var (ok2, out2) = Run("netsh.exe", "int ip reset");
        NativeMethods.FlushDnsCache();

        var ok = ok1 && ok2;
        var details = (ok1 ? "Winsock redefinido" : "Winsock: " + Trim(out1))
                      + " · " + (ok2 ? "TCP/IP redefinido" : "TCP/IP: " + Trim(out2));

        if (!ok && !MonitorEngine.IsElevated)
            details += " · Dica: execute o Guardião como administrador.";

        return new OptimizationResult
        {
            Metric = "Rede",
            Success = ok,
            Headline = ok ? "Pilha de rede redefinida" : "Redefinição de rede incompleta",
            Details = details,
            FreedBytes = 0
        };
    }

    private static (bool ok, string output) Run(string file, string args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = file,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.GetEncoding(850),
                StandardErrorEncoding = Encoding.GetEncoding(850)
            };

            using var p = Process.Start(psi);
            if (p is null) return (false, "não foi possível iniciar");

            var stdout = p.StandardOutput.ReadToEnd();
            var stderr = p.StandardError.ReadToEnd();
            p.WaitForExit(30000);

            var text = string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
            return (p.ExitCode == 0, text ?? "");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static string Trim(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "sem detalhes";
        var t = s.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return t.Length > 140 ? t[..140] + "…" : t;
    }
}
