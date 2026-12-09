using System.Diagnostics;

namespace PcGuardian.Core;

public sealed record ProcessSample(int Pid, string Name, double RamMb, double CpuPercent, bool Responding);

public sealed class SystemSnapshot
{
    public required double CpuPercent { get; init; }
    public required double RamPercent { get; init; }
    public required double RamUsedMb { get; init; }
    public required double RamTotalMb { get; init; }
    public required double DiskUsedPercent { get; init; }
    public required double DiskFreeGb { get; init; }
    public required double DiskTotalGb { get; init; }
    public required string DiskName { get; init; }
    public required int ProcessCount { get; init; }
    public required int CpuCores { get; init; }
    public required TimeSpan Uptime { get; init; }
    public required IReadOnlyList<ProcessSample> TopProcesses { get; init; }
}

/// <summary>Lê CPU, memória, disco e os processos que mais consomem.</summary>
public sealed class SystemMonitor
{
    private const double Mb = 1024d * 1024d;

    private readonly string _driveRoot;
    private ulong _prevIdle, _prevKernel, _prevUser;
    private readonly Dictionary<int, (TimeSpan Cpu, DateTime At)> _processCache = new();
    private bool _hasCpuBaseline;

    public SystemMonitor(AppConfig config)
    {
        _driveRoot = ResolveDrive(config.Disk.Drive);

        // Baseline: a primeira amostra precisa de um intervalo de referência.
        if (NativeMethods.TryGetCpuTimes(out var idle, out var kernel, out var user))
        {
            (_prevIdle, _prevKernel, _prevUser) = (idle, kernel, user);
            _hasCpuBaseline = true;
        }
    }

    public string DriveRoot => _driveRoot;

    public static string ResolveDrive(string? configured)
    {
        var candidate = string.IsNullOrWhiteSpace(configured)
            ? Path.GetPathRoot(Environment.SystemDirectory)
            : configured.Trim();

        if (string.IsNullOrWhiteSpace(candidate)) return "C:\\";
        if (candidate.Length == 1) candidate += ":";
        if (!candidate.EndsWith("\\", StringComparison.Ordinal)) candidate += "\\";

        return candidate;
    }

    public SystemSnapshot Sample()
    {
        var now = DateTime.UtcNow;

        var cpu = SampleCpu();
        var (ramUsed, ramTotal) = SampleMemory();
        var (diskUsed, diskFree, diskTotal) = SampleDisk();
        var processes = SampleProcesses(now);

        var ramPercent = ramTotal > 0 ? ramUsed / ramTotal * 100.0 : 0;

        return new SystemSnapshot
        {
            CpuPercent = cpu,
            RamPercent = Math.Clamp(ramPercent, 0, 100),
            RamUsedMb = ramUsed / Mb,
            RamTotalMb = ramTotal / Mb,
            DiskUsedPercent = diskUsed,
            DiskFreeGb = diskFree / Mb / 1024d,
            DiskTotalGb = diskTotal / Mb / 1024d,
            DiskName = _driveRoot,
            ProcessCount = processes.Count,
            CpuCores = Environment.ProcessorCount,
            Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64),
            TopProcesses = processes
                .OrderByDescending(p => p.RamMb)
                .Take(9)
                .ToList()
        };
    }

    private double SampleCpu()
    {
        if (!_hasCpuBaseline) return 0;

        if (!NativeMethods.TryGetCpuTimes(out var idle, out var kernel, out var user))
            return 0;

        var idleDelta = idle - _prevIdle;
        var kernelDelta = kernel - _prevKernel;
        var userDelta = user - _prevUser;

        (_prevIdle, _prevKernel, _prevUser) = (idle, kernel, user);

        // O tempo de kernel já inclui o tempo ocioso.
        var total = kernelDelta + userDelta;
        if (total == 0) return 0;

        var busy = total > idleDelta ? total - idleDelta : 0;
        return Math.Clamp(busy * 100.0 / total, 0, 100);
    }

    private static (double Used, double Total) SampleMemory()
    {
        if (!NativeMethods.TryGetMemory(out var total, out var available) || total == 0)
            return (0, 0);

        return (total > available ? total - available : 0, total);
    }

    private (double UsedPercent, double Free, double Total) SampleDisk()
    {
        try
        {
            var info = new DriveInfo(_driveRoot);
            if (!info.IsReady) return (0, 0, 0);

            var total = info.TotalSize;
            var free = info.AvailableFreeSpace;
            var used = total > 0 ? (total - free) * 100.0 / total : 0;
            return (Math.Clamp(used, 0, 100), free, total);
        }
        catch
        {
            return (0, 0, 0);
        }
    }

    private List<ProcessSample> SampleProcesses(DateTime now)
    {
        var result = new List<ProcessSample>(400);
        var seen = new HashSet<int>();
        var cores = Math.Max(1, Environment.ProcessorCount);

        Process[] all;
        try { all = Process.GetProcesses(); }
        catch { return result; }

        foreach (var process in all)
        {
            var pid = process.Id;
            try
            {
                seen.Add(pid);

                double cpuPercent = 0;
                var cpuTime = process.TotalProcessorTime;

                if (_processCache.TryGetValue(pid, out var previous))
                {
                    var seconds = (now - previous.At).TotalSeconds;
                    if (seconds > 0.05)
                    {
                        var used = (cpuTime - previous.Cpu).TotalSeconds;
                        cpuPercent = Math.Clamp(used / seconds / cores * 100.0, 0, 100);
                    }
                }

                _processCache[pid] = (cpuTime, now);

                result.Add(new ProcessSample(
                    pid,
                    SafeName(process),
                    process.WorkingSet64 / Mb,
                    cpuPercent,
                    SafeResponding(process)));
            }
            catch
            {
                // processo terminou entre a enumeração e a leitura
            }
            finally
            {
                process.Dispose();
            }
        }

        foreach (var dead in _processCache.Keys.Where(pid => !seen.Contains(pid)).ToList())
            _processCache.Remove(dead);

        return result;
    }

    private static string SafeName(Process process)
    {
        try { return process.ProcessName; }
        catch { return $"pid {process.Id}"; }
    }

    private static bool SafeResponding(Process process)
    {
        try { return process.Responding; }
        catch { return true; }
    }
}
