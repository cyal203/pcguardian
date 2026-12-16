using System.Text.Json;

namespace PcGuardian.Core;

/// <summary>Configuração persistida em %APPDATA%\PcGuardian\config.json.</summary>
public sealed class AppConfig
{
    public int SampleIntervalMs { get; set; } = 1000;
    public bool StartWithWindows { get; set; } = true;
    public bool StartMinimized { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool NotifyOnAction { get; set; } = true;

    public RamRule Ram { get; set; } = new();
    public CpuRule Cpu { get; set; } = new();
    public DiskRule Disk { get; set; } = new();
    public WeeklyCleanupRule WeeklyCleanup { get; set; } = new();
    public WidgetRule Widget { get; set; } = new();
    public UpdateRule Updates { get; set; } = new();

    public AppConfig Clone() =>
        JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(this)) ?? new AppConfig();
}

public sealed class RamRule
{
    public bool Enabled { get; set; } = true;
    public double Threshold { get; set; } = 70;
    public int Consecutive { get; set; } = 3;
    public int CooldownSeconds { get; set; } = 180;

    /// <summary>Pede ao Windows para mover páginas dos processos de volta ao standby/pagefile.</summary>
    public bool TrimWorkingSets { get; set; } = true;

    /// <summary>Esvazia a lista de standby (cache de páginas). Exige privilégio de administrador.</summary>
    public bool PurgeStandbyList { get; set; } = true;

    /// <summary>Só mexe em processos acima deste working set.</summary>
    public int MinWorkingSetMb { get; set; } = 40;
}

public sealed class CpuRule
{
    public bool Enabled { get; set; } = true;
    public double Threshold { get; set; } = 70;
    public int Consecutive { get; set; } = 3;
    public int CooldownSeconds { get; set; } = 180;

    /// <summary>Reduz a prioridade dos processos que mais consomem CPU.</summary>
    public bool LowerPriority { get; set; } = true;

    /// <summary>
    /// Aplica o "modo eficiência" do Windows (EcoQoS) aos processos aliviados.
    /// Windows 11/10 recente: o processo roda em núcleos de baixo consumo.
    /// </summary>
    public bool UseEfficiencyMode { get; set; } = true;

    /// <summary>Consumo mínimo por processo para ser afetado.</summary>
    public double ProcessCpuThreshold { get; set; } = 12;

    public int MaxProcesses { get; set; } = 4;
    public int RestorePriorityAfterSeconds { get; set; } = 90;
}

public sealed class DiskRule
{
    public bool Enabled { get; set; } = true;
    public double Threshold { get; set; } = 85;
    public int Consecutive { get; set; } = 2;
    public int CooldownSeconds { get; set; } = 300;

    /// <summary>Unidade monitorada. Vazio = unidade do sistema.</summary>
    public string Drive { get; set; } = "";

    public bool CleanUserTemp { get; set; } = true;
    public bool CleanWindowsTemp { get; set; } = true;
    public bool EmptyRecycleBin { get; set; } = true;

    /// <summary>Inclui os caches dos navegadores na limpeza automática de disco.</summary>
    public bool CleanBrowserCaches { get; set; } = true;

    /// <summary>Idade mínima dos arquivos temporários para serem apagados.</summary>
    public int MinFileAgeHours { get; set; } = 24;
}

/// <summary>Limpeza profunda automática a cada N dias.</summary>
public sealed class WeeklyCleanupRule
{
    public bool Enabled { get; set; } = true;

    /// <summary>Intervalo em dias. Padrão: 7 (uma vez por semana).</summary>
    public int IntervalDays { get; set; } = 7;

    /// <summary>Inclui a lixeira na limpeza automática.</summary>
    public bool IncludeRecycleBin { get; set; } = true;

    /// <summary>Última execução em UTC. Nulo = agenda começa a contar agora.</summary>
    public DateTime? LastRunUtc { get; set; }

    /// <summary>Resumo da última execução (para exibir nas configurações).</summary>
    public string LastResult { get; set; } = "";

    public TimeSpan Interval => TimeSpan.FromDays(Math.Clamp(IntervalDays, 1, 30));

    public DateTime? NextRunUtc => LastRunUtc?.Add(Interval);

    /// <summary>Verdadeiro quando já passou do intervalo desde a última execução.</summary>
    public bool IsDue(DateTime utcNow) =>
        Enabled && LastRunUtc is not null && utcNow >= NextRunUtc;
}

/// <summary>Widget flutuante com os medidores de CPU, RAM e disco.</summary>
public sealed class WidgetRule
{
    /// <summary>Visível ao iniciar (a última escolha do usuário fica salva).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Fica sobre as outras janelas.</summary>
    public bool AlwaysOnTop { get; set; } = true;

    /// <summary>Transparência da janela: 0,2 (bem apagado) a 1,0 (opaco).</summary>
    public double Opacity { get; set; } = 0.9;

    /// <summary>
    /// Recolhido no canto: mostra só os três indicadores e o botão de expandir.
    /// Desmarcado, mostra os medidores grandes (modo fixo).
    /// </summary>
    public bool Collapsed { get; set; } = true;

    /// <summary>Quando expandido, recolhe automaticamente no canto mais próximo ao tirar o mouse.</summary>
    public bool AutoDock { get; set; } = true;

    /// <summary>Posição no modo expandido. Nulo = canto inferior direito.</summary>
    public double? Left { get; set; }
    public double? Top { get; set; }

    /// <summary>Posição no modo recolhido. Nulo = canto mais próximo.</summary>
    public double? CollapsedLeft { get; set; }
    public double? CollapsedTop { get; set; }
}

/// <summary>Atualizações automáticas a partir das Releases do GitHub.</summary>
public sealed class UpdateRule
{
    public bool Enabled { get; set; } = true;

    /// <summary>De quantas em quantas horas procurar uma versão nova.</summary>
    public int CheckIntervalHours { get; set; } = 12;

    /// <summary>Última verificação (UTC), para não consultar o GitHub a cada minuto.</summary>
    public DateTime? LastCheckUtc { get; set; }

    /// <summary>Resumo da última verificação (para exibir nas configurações).</summary>
    public string LastResult { get; set; } = "";

    /// <summary>
    /// Versão que o usuário escolheu manter depois de restaurar um backup. Enquanto
    /// for igual à versão em uso, a checagem automática fica pausada (a manual continua).
    /// </summary>
    public string? PinnedVersion { get; set; }
}
