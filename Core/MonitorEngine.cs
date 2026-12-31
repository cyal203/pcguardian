namespace PcGuardian.Core;

/// <summary>
/// Laço de monitoramento: coleta métricas, aplica histerese (amostras consecutivas),
/// respeita o tempo de espera de cada regra e dispara as otimizações em segundo plano.
/// </summary>
public sealed class MonitorEngine : IDisposable
{
    private readonly AppConfig _config;
    private SystemMonitor _monitor;
    private Optimizer _optimizer;
    private readonly ActionLogger _logger = new();
    private readonly SemaphoreSlim _manualGate = new(1, 1);

    private readonly Dictionary<string, int> _streak = new();
    private readonly Dictionary<string, DateTime> _lastRun = new();
    private readonly HashSet<string> _running = new();
    private readonly object _stateLock = new();

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private readonly object _lifecycle = new();

    private bool _weeklyRunning;
    private bool _weeklyWasEnabled;
    private DateTime _nextWeeklyCheckUtc = DateTime.MinValue;
    private bool _trackProcesses = true;

    public MonitorEngine(AppConfig config)
    {
        _config = config;
        _monitor = new SystemMonitor(config) { TrackProcesses = _trackProcesses };
        _optimizer = new Optimizer(config);
        _weeklyWasEnabled = config.WeeklyCleanup.Enabled;
    }

    public event Action<SystemSnapshot>? SampleReady;
    public event Action<OptimizationResult>? Optimized;
    public event Action<string>? Notice;

    public bool AutomationEnabled { get; set; } = true;
    public bool IsRunning { get; private set; }
    public AppConfig Config => _config;

    /// <summary>
    /// Liga a leitura da lista de processos (ranking do painel). O painel desliga
    /// enquanto está na bandeja para não gastar CPU com uma lista que ninguém vê.
    /// </summary>
    public bool TrackProcesses
    {
        get => _trackProcesses;
        set
        {
            _trackProcesses = value;
            _monitor.TrackProcesses = value;
        }
    }

    public string DriveRoot => _monitor.DriveRoot;
    public static bool IsElevated => Optimizer.IsElevated;

    public void Start()
    {
        lock (_lifecycle)
        {
            if (_loop is not null && !_loop.IsCompleted) return;

            _cts = new CancellationTokenSource();
            IsRunning = true;
            _loop = Task.Run(() => LoopAsync(_cts.Token));
        }
    }

    public void Stop()
    {
        lock (_lifecycle)
        {
            if (_cts is null) return;

            try { _cts.Cancel(); } catch { }
            try { _loop?.Wait(1500); } catch { }

            _cts.Dispose();
            _cts = null;
            _loop = null;
            IsRunning = false;
        }
    }

    /// <summary>Recria o laço para aplicar um novo intervalo de amostragem.</summary>
    public void Restart()
    {
        Stop();
        Start();
    }

    /// <summary>Aplica mudanças que afetam a coleta (unidade de disco, intervalo).</summary>
    public void ApplyConfig()
    {
        Stop();
        _monitor = new SystemMonitor(_config) { TrackProcesses = _trackProcesses };
        _optimizer = new Optimizer(_config);
        _lastRun.Clear();
        _streak.Clear();
        Start();
    }

    public Task OptimizeRamNow() => Task.Run(() =>
    {
        lock (_stateLock)
        {
            if (!_running.Add("RAM")) return;
        }

        try { Execute("RAM", () => _optimizer.RamOptimize(true)); }
        finally { lock (_stateLock) _running.Remove("RAM"); }
    });

    public Task OptimizeCpuNow() => Task.Run(() =>
    {
        lock (_stateLock)
        {
            if (!_running.Add("CPU")) return;
        }

        try { Execute("CPU", () => _optimizer.CpuOptimize(true)); }
        finally { lock (_stateLock) _running.Remove("CPU"); }
    });
    public void OptimizeNow()
    {
        if (!_manualGate.Wait(0)) return;

        Task.Run(() =>
        {
            try
            {
                Execute("RAM", () => _optimizer.RamOptimize(true));
                Execute("CPU", () => _optimizer.CpuOptimize(true));
                Execute("Disco", () => _optimizer.DiskOptimize(true));
            }
            finally
            {
                _manualGate.Release();
            }
        });
    }

    /// <summary>Publica um resultado produzido fora do laço (por exemplo, a limpeza profunda).</summary>
    public void ReportResult(OptimizationResult result)
    {
        _logger.Write(result);
        Raise(Optimized, result);
    }

    private async Task LoopAsync(CancellationToken token)
    {
        var interval = TimeSpan.FromMilliseconds(Math.Clamp(_config.SampleIntervalMs, 500, 10000));

        try
        {
            using var timer = new PeriodicTimer(interval);

            do
            {
                SystemSnapshot snapshot;
                try
                {
                    snapshot = _monitor.Sample();
                }
                catch (Exception ex)
                {
                    Raise(Notice, "Falha ao ler métricas: " + ex.Message);
                    continue;
                }

                Raise(SampleReady, snapshot);

                // Sempre devolve prioridades expiradas, mesmo com a automação pausada,
                // para não deixar processos aliviados presos em baixa prioridade.
                _optimizer.RestoreExpiredPriorities();

                if (AutomationEnabled)
                {
                    Evaluate(snapshot);
                    CheckWeeklyCleanup();
                }
            }
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // parada normal
        }
        catch (Exception ex)
        {
            Raise(Notice, "Monitoramento interrompido: " + ex.Message);
        }
        finally
        {
            IsRunning = false;
        }
    }

    // ---------------------------------------------------------------- limpeza semanal

    /// <summary>
    /// Verifica a cada cinco minutos se a limpeza profunda semanal está vencida.
    /// A data da última execução fica em UTC no config.json; se o PC estava desligado
    /// na hora, a limpeza roda na próxima inicialização do app.
    /// </summary>
    private void CheckWeeklyCleanup()
    {
        var rule = _config.WeeklyCleanup;

        // Religar a limpeza semanal recomeça a contagem: sem isso, uma última execução
        // antiga (de antes de desligar) faria a limpeza rodar em minutos, ao contrário
        // do que a tela de configurações promete ("7 dias após a ativação").
        if (rule.Enabled && !_weeklyWasEnabled)
        {
            _weeklyWasEnabled = true;
            rule.LastRunUtc = DateTime.UtcNow;
            ConfigStore.Save(_config);
        }
        else if (!rule.Enabled)
        {
            _weeklyWasEnabled = false;
            return;
        }

        if (!rule.Enabled || _weeklyRunning) return;

        var now = DateTime.UtcNow;
        if (now < _nextWeeklyCheckUtc) return;
        _nextWeeklyCheckUtc = now.AddMinutes(5);

        if (rule.LastRunUtc is null)
        {
            // Primeira vez: começa a contar agora (a próxima execução em 7 dias).
            rule.LastRunUtc = now;
            ConfigStore.Save(_config);
            return;
        }

        if (!rule.IsDue(now)) return;

        _weeklyRunning = true;
        var started = now;

        Task.Run(() => RunWeeklyCleanup(started));
    }

    private void RunWeeklyCleanup(DateTime started)
    {
        var items = new List<CleanupItemResult>();

        try
        {
            var cleaner = new DeepCleaner(_config);
            var minAge = TimeSpan.FromHours(Math.Max(0, _config.Disk.MinFileAgeHours));
            var includeRecycleBin = _config.WeeklyCleanup.IncludeRecycleBin;

            // Sem administrador, as categorias do sistema são deixadas de fora
            // (mesmo comportamento da tela de limpeza profunda).
            var targets = cleaner.Catalog()
                .Where(t => !t.RequiresAdmin || IsElevated)
                .Where(t => t.Kind != CleanupKind.RecycleBin || includeRecycleBin)
                // O cache DNS não ocupa espaço nem se acumula: só faz sentido sob demanda.
                .Where(t => t.Kind != CleanupKind.DnsCache)
                .ToList();

            foreach (var target in targets)
            {
                try
                {
                    items.Add(cleaner.Clean(target, minAge));
                }
                catch (Exception ex)
                {
                    items.Add(new CleanupItemResult
                    {
                        Target = target,
                        Success = false,
                        Note = ex.Message
                    });
                }
            }

            var report = new DeepCleanReport
            {
                Items = items,
                Execute = true,
                Duration = DateTime.UtcNow - started
            };

            var result = report.ToOptimizationResult("Limpeza semanal");
            _logger.Write(result);
            Raise(Optimized, result);

            _config.WeeklyCleanup.LastResult = result.Headline;
        }
        catch (Exception ex)
        {
            var failure = new OptimizationResult
            {
                Metric = "Limpeza",
                Headline = "Falha na limpeza semanal",
                Details = ex.Message,
                Success = false
            };

            _logger.Write(failure);
            Raise(Optimized, failure);

            _config.WeeklyCleanup.LastResult = failure.Headline;
        }
        finally
        {
            // Conta o intervalo a partir do término, mesmo se parte das categorias falhou.
            _config.WeeklyCleanup.LastRunUtc = DateTime.UtcNow;
            ConfigStore.Save(_config);

            _weeklyRunning = false;
        }
    }

    private void Evaluate(SystemSnapshot snapshot)
    {
        var ram = _config.Ram;
        EvaluateRule("RAM", snapshot.RamPercent, ram.Enabled, ram.Threshold,
            ram.Consecutive, ram.CooldownSeconds, () => _optimizer.RamOptimize(true));

        var cpu = _config.Cpu;
        EvaluateRule("CPU", snapshot.CpuPercent, cpu.Enabled, cpu.Threshold,
            cpu.Consecutive, cpu.CooldownSeconds, () => _optimizer.CpuOptimize(true));

        var disk = _config.Disk;
        EvaluateRule("Disco", snapshot.DiskUsedPercent, disk.Enabled, disk.Threshold,
            disk.Consecutive, disk.CooldownSeconds, () => _optimizer.DiskOptimize(true));
    }

    private void EvaluateRule(
        string key, double value, bool enabled, double threshold,
        int consecutive, int cooldownSeconds, Func<OptimizationResult> action)
    {
        if (!enabled)
        {
            lock (_stateLock) _streak[key] = 0;
            return;
        }

        if (value < threshold)
        {
            lock (_stateLock) _streak[key] = 0;
            return;
        }

        lock (_stateLock)
        {
            _streak.TryGetValue(key, out var count);
            count++;
            _streak[key] = count;

            if (count < Math.Max(1, consecutive)) return;
            if (_running.Contains(key)) return;

            if (_lastRun.TryGetValue(key, out var last) &&
                (DateTime.UtcNow - last).TotalSeconds < Math.Max(15, cooldownSeconds))
                return;

            _lastRun[key] = DateTime.UtcNow;
            _running.Add(key);
            _streak[key] = 0;
        }

        Task.Run(() => Execute(key, action));
    }

    private void Execute(string metric, Func<OptimizationResult> action)
    {
        try
        {
            var result = action();
            if (result.Metric != metric) result = Relabel(result, metric);

            _logger.Write(result);
            Raise(Optimized, result);
        }
        catch (Exception ex)
        {
            var failure = new OptimizationResult
            {
                Metric = metric,
                Headline = $"Falha ao otimizar {metric}",
                Details = ex.Message,
                Success = false
            };

            _logger.Write(failure);
            Raise(Optimized, failure);
        }
        finally
        {
            lock (_stateLock) _running.Remove(metric);
        }
    }

    /// <summary>Nunca deixa uma exceção na interface derrubar o laço de monitoramento.</summary>
    private void Raise<T>(Action<T>? handler, T value)
    {
        if (handler is null) return;

        try
        {
            handler(value);
        }
        catch (Exception ex)
        {
            _logger.Write("Manipulador de evento falhou: " + ex.Message);
        }
    }

    /// <summary>Mantém o rótulo curto da métrica mesmo quando a ação pertence a "Tudo".</summary>
    private static OptimizationResult Relabel(OptimizationResult source, string metric) => new()
    {
        Metric = metric,
        Headline = source.Headline,
        Details = source.Details,
        FreedBytes = source.FreedBytes,
        Success = source.Success,
        At = source.At
    };

    public void Dispose()
    {
        Stop();
        try { _optimizer.RestoreAllThrottled(); } catch { }
        _manualGate.Dispose();
    }
}
