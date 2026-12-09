using System.Text;

namespace PcGuardian.Core;

/// <summary>Grava o histórico de otimizações em %APPDATA%\PcGuardian\atividade.log.</summary>
public sealed class ActionLogger
{
    private const long MaxBytes = 2 * 1024 * 1024;
    private readonly object _gate = new();

    public string FilePath => ConfigStore.LogPath;

    public void Write(OptimizationResult result)
    {
        var line = new StringBuilder()
            .Append(result.At.ToString("yyyy-MM-dd HH:mm:ss"))
            .Append(" [").Append(result.Metric).Append("] ")
            .Append(result.Headline)
            .Append(" — ").Append(result.Details)
            .Append(result.Success ? "" : " (falha)")
            .AppendLine()
            .ToString();

        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(ConfigStore.Folder);

                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > MaxBytes)
                {
                    var backup = FilePath + ".old";
                    File.Delete(backup);
                    File.Move(FilePath, backup);
                }

                File.AppendAllText(FilePath, line, Encoding.UTF8);
            }
            catch
            {
                // log é opcional
            }
        }
    }

    public void Write(string message)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(ConfigStore.Folder);
                File.AppendAllText(FilePath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [app] {message}{Environment.NewLine}", Encoding.UTF8);
            }
            catch
            {
                // log é opcional
            }
        }
    }
}
