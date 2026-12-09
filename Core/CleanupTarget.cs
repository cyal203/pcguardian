namespace PcGuardian.Core;

public enum CleanupKind
{
    Folder,
    RecycleBin,

    /// <summary>Não apaga arquivos: pede ao Windows para esvaziar o cache de nomes (DNS).</summary>
    DnsCache
}

/// <summary>Uma categoria da limpeza profunda.</summary>
public sealed class CleanupTarget
{
    public required string Id { get; init; }
    public required string Label { get; init; }
    public required string Group { get; init; }
    public string Description { get; init; } = "";
    public CleanupKind Kind { get; init; } = CleanupKind.Folder;

    /// <summary>Pastas cujo conteúdo pode ser apagado.</summary>
    public IReadOnlyList<string> Paths { get; init; } = Array.Empty<string>();

    /// <summary>Se algum destes processos estiver aberto, a limpeza é adiada.</summary>
    public IReadOnlyList<string> ProcessNames { get; init; } = Array.Empty<string>();

    public bool RequiresAdmin { get; init; }

    /// <summary>Caches são recriados pelo programa: podem ser apagados em qualquer idade.</summary>
    public bool IgnoreAge { get; init; }

    /// <summary>Máscara dos arquivos que podem ser apagados (ex.: <c>thumbcache_*.db</c>).</summary>
    public string Pattern { get; init; } = "*";

    /// <summary>Falso quando só os arquivos da própria pasta interessam (sem subpastas).</summary>
    public bool Recursive { get; init; } = true;
}

/// <summary>Monta a lista de categorias conhecidas de temporários, caches e restos de sistema.</summary>
public static class CleanupCatalog
{
    public const string BrowserGroup = "Navegadores";
    public const string AppGroup = "Aplicativos";
    public const string TempGroup = "Temporários e caches";
    public const string SystemGroup = "Sistema";

    private static string LocalAppData =>
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    private static string RoamingAppData =>
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    private static string WindowsDir =>
        Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    private static string CommonAppData =>
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    /// <summary>Subpastas de cache dos navegadores Chromium/Opera.</summary>
    private static readonly string[] ChromiumCacheDirs =
    {
        "Cache",
        "Code Cache",
        "GPUCache",
        "DawnCache",
        "DawnGraphiteCache",
        "DawnWebGPUCache",
        "GrShaderCache",
        "ShaderCache",
        "Media Cache",
        Path.Combine("Service Worker", "CacheStorage"),
        Path.Combine("Service Worker", "ScriptCache")
    };

    /// <summary>Subpastas de cache do Firefox (dentro de cada perfil).</summary>
    private static readonly string[] FirefoxCacheDirs =
    {
        "cache2",
        "startupCache",
        "shader-cache",
        "thumbnails",
        "jumpListCache",
        "OfflineCache"
    };

    public static IReadOnlyList<CleanupTarget> Build()
    {
        var targets = new List<CleanupTarget>();
        targets.AddRange(BuildBrowsers());
        targets.AddRange(BuildApplications());
        targets.AddRange(BuildTemporary());
        targets.AddRange(BuildSystem());
        return targets;
    }

    // ------------------------------------------------------------- navegadores

    private static IEnumerable<CleanupTarget> BuildBrowsers()
    {
        var list = new List<CleanupTarget>();

        AddChromium(list, "chrome", "Google Chrome",
            Path.Combine(LocalAppData, @"Google\Chrome\User Data"), "chrome");

        AddChromium(list, "edge", "Microsoft Edge",
            Path.Combine(LocalAppData, @"Microsoft\Edge\User Data"), "msedge");

        AddChromium(list, "brave", "Brave",
            Path.Combine(LocalAppData, @"BraveSoftware\Brave-Browser\User Data"), "brave");

        AddChromium(list, "vivaldi", "Vivaldi",
            Path.Combine(LocalAppData, @"Vivaldi\User Data"), "vivaldi");

        AddOpera(list, "opera", "Opera",
            Path.Combine(RoamingAppData, @"Opera Software\Opera Stable"), "opera");

        AddOpera(list, "opera-gx", "Opera GX",
            Path.Combine(RoamingAppData, @"Opera Software\Opera GX Stable"), "opera");

        AddFirefox(list);

        return list;
    }

    private static void AddChromium(
        List<CleanupTarget> list, string id, string label, string userData, params string[] processes)
    {
        var paths = new List<string>();

        foreach (var profile in ChromiumProfiles(userData))
        {
            foreach (var relative in ChromiumCacheDirs)
                paths.Add(Path.Combine(profile, relative));
        }

        AddBrowserTarget(list, id, label,
            "Cache de páginas, cache de código e service worker. Cookies, senhas e histórico ficam intactos.",
            paths, processes);
    }

    private static void AddOpera(
        List<CleanupTarget> list, string id, string label, string userData, params string[] processes)
    {
        var paths = ChromiumCacheDirs
            .Select(relative => Path.Combine(userData, relative))
            .ToList();

        AddBrowserTarget(list, id, label,
            "Cache de páginas, cache de código e service worker. Cookies, senhas e histórico ficam intactos.",
            paths, processes);
    }

    private static void AddFirefox(List<CleanupTarget> list)
    {
        var roots = new[]
        {
            Path.Combine(LocalAppData, @"Mozilla\Firefox\Profiles"),
            Path.Combine(RoamingAppData, @"Mozilla\Firefox\Profiles")
        };

        var paths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            foreach (var profile in SafeDirectories(root))
            {
                foreach (var relative in FirefoxCacheDirs)
                {
                    var path = Path.Combine(profile, relative);
                    if (seen.Add(path)) paths.Add(path);
                }
            }
        }

        AddBrowserTarget(list, "firefox", "Mozilla Firefox",
            "Cache de páginas, cache de inicialização e miniaturas. Cookies, senhas e histórico ficam intactos.",
            paths, "firefox");
    }

    private static void AddBrowserTarget(
        List<CleanupTarget> list, string id, string label, string description,
        List<string> paths, params string[] processes)
    {
        var existing = paths
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (existing.Count == 0) return;

        list.Add(new CleanupTarget
        {
            Id = id,
            Label = label,
            Group = BrowserGroup,
            Description = description,
            Paths = existing,
            ProcessNames = processes,
            IgnoreAge = true
        });
    }

    private static IEnumerable<string> ChromiumProfiles(string userData)
    {
        foreach (var dir in SafeDirectories(userData))
        {
            var name = Path.GetFileName(dir);

            if (name.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Guest Profile", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("System Profile", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase))
            {
                yield return dir;
            }
        }
    }

    // ------------------------------------------------------------- aplicativos

    /// <summary>
    /// Caches de aplicativos que usam a mesma estrutura dos navegadores (Chromium/Electron).
    /// Só a pasta de cache é apagada: conversas, arquivos enviados e login ficam intactos.
    /// </summary>
    private static IEnumerable<CleanupTarget> BuildApplications()
    {
        var list = new List<CleanupTarget>();

        AddAppCache(list, "discord", "Discord",
            Path.Combine(RoamingAppData, "discord"), "discord");

        AddAppCache(list, "slack", "Slack",
            Path.Combine(RoamingAppData, "Slack"), "slack");

        AddAppCache(list, "teams-classic", "Microsoft Teams (clássico)",
            Path.Combine(RoamingAppData, @"Microsoft\Teams"), "Teams");

        return list;
    }

    private static void AddAppCache(
        List<CleanupTarget> list, string id, string label, string root, params string[] processes)
    {
        var paths = ChromiumCacheDirs
            .Select(relative => Path.Combine(root, relative))
            .ToList();

        var existing = paths
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (existing.Count == 0) return;

        list.Add(new CleanupTarget
        {
            Id = id,
            Label = label,
            Group = AppGroup,
            Description = "Cache de páginas e de código do aplicativo. Conversas, arquivos e login ficam intactos.",
            Paths = existing,
            ProcessNames = processes,
            IgnoreAge = true
        });
    }

    // ------------------------------------------------------------- temporários

    private static IEnumerable<CleanupTarget> BuildTemporary()
    {
        var list = new List<CleanupTarget>();

        var temp = Path.GetTempPath().TrimEnd('\\');
        if (Directory.Exists(temp))
        {
            list.Add(new CleanupTarget
            {
                Id = "temp-user",
                Label = "Temporários do usuário",
                Group = TempGroup,
                Description = "Arquivos temporários criados por programas e instaladores.",
                Paths = new[] { temp }
            });
        }

        AddFolderTarget(list, "wer-user", "Relatórios de erro (usuário)", TempGroup,
            "Relatórios e despejos gerados pelo Windows Error Reporting.",
            new[]
            {
                Path.Combine(LocalAppData, @"Microsoft\Windows\WER\ReportArchive"),
                Path.Combine(LocalAppData, @"Microsoft\Windows\WER\ReportQueue"),
                Path.Combine(LocalAppData, @"Microsoft\Windows\WER\Temp")
            });

        AddFolderTarget(list, "crash-dumps", "Despejos de falhas de programas", TempGroup,
            "Arquivos de diagnóstico deixados por programas que travaram.",
            new[] { Path.Combine(LocalAppData, @"CrashDumps") });

        AddFolderTarget(list, "gpu-cache", "Caches de shaders da placa de vídeo", TempGroup,
            "Caches DirectX/NVIDIA/AMD/Intel; o driver os recria quando necessário.",
            new[]
            {
                Path.Combine(LocalAppData, @"D3DSCache"),
                Path.Combine(LocalAppData, @"NVIDIA\DXCache"),
                Path.Combine(LocalAppData, @"NVIDIA\GLCache"),
                Path.Combine(LocalAppData, @"AMD\DxCache"),
                Path.Combine(LocalAppData, @"AMD\GLCache"),
                Path.Combine(LocalAppData, @"AMD\DxcCache"),
                Path.Combine(LocalAppData, @"Intel\ShaderCache")
            });

        AddFolderTarget(list, "thumbnails", "Miniaturas de pastas", TempGroup,
            "Pré-visualizações de imagens e vídeos (thumbcache). O Explorer recria conforme você navega.",
            new[] { Path.Combine(LocalAppData, @"Microsoft\Windows\Explorer") },
            ignoreAge: true, pattern: "thumbcache_*.db");

        AddFolderTarget(list, "inetcache", "Cache de Internet de aplicativos", TempGroup,
            "Cache HTTP usado por aplicativos e pelo antigo Internet Explorer (INetCache).",
            new[] { Path.Combine(LocalAppData, @"Microsoft\Windows\INetCache") },
            ignoreAge: true);

        AddFolderTarget(list, "rdp-cache", "Cache de área de trabalho remota", TempGroup,
            "Miniaturas e bitmaps de sessões RDP; são baixados de novo ao reconectar.",
            new[] { Path.Combine(LocalAppData, @"Microsoft\Terminal Server Client\Cache") },
            ignoreAge: true);

        AddFolderTarget(list, "store-cache", "Cache da Microsoft Store", TempGroup,
            "Catálogo e imagens da loja. Não afeta aplicativos instalados nem sua conta.",
            new[] { Path.Combine(LocalAppData, @"Packages\Microsoft.WindowsStore_8wekyb3d8bbwe\LocalCache") },
            ignoreAge: true);

        return list;
    }

    // ------------------------------------------------------------- sistema

    private static IEnumerable<CleanupTarget> BuildSystem()
    {
        var list = new List<CleanupTarget>();

        AddFolderTarget(list, "temp-windows", "Temp do Windows", SystemGroup,
            "Temporários do sistema. Exige administrador para apagar.",
            new[] { Path.Combine(WindowsDir, "Temp") },
            requiresAdmin: true);

        AddFolderTarget(list, "wer-system", "Relatórios de erro (sistema)", SystemGroup,
            "Relatórios de falhas de serviços e do kernel.",
            new[]
            {
                Path.Combine(CommonAppData, @"Microsoft\Windows\WER\ReportArchive"),
                Path.Combine(CommonAppData, @"Microsoft\Windows\WER\ReportQueue"),
                Path.Combine(WindowsDir, @"LiveKernelReports")
            },
            requiresAdmin: true);

        AddFolderTarget(list, "windows-update", "Cache do Windows Update", SystemGroup,
            "Arquivos baixados para atualizações já instaladas. Não apague durante uma atualização.",
            new[]
            {
                Path.Combine(WindowsDir, @"SoftwareDistribution\Download"),
                Path.Combine(CommonAppData, @"Microsoft\Windows\DeliveryOptimization\Cache")
            },
            requiresAdmin: true,
            processes: new[] { "TiWorker", "TrustedInstaller" });

        AddFolderTarget(list, "minidumps", "Despejos de memória do Windows", SystemGroup,
            "Minidespejos gravados quando o Windows ou um driver falha (pasta Minidump).",
            new[] { Path.Combine(WindowsDir, "Minidump") },
            requiresAdmin: true, pattern: "*.dmp");

        var memoryDump = Path.Combine(WindowsDir, "MEMORY.DMP");
        if (File.Exists(memoryDump))
        {
            AddFolderTarget(list, "memory-dump", "Despejo completo de memória", SystemGroup,
                "Arquivo MEMORY.DMP gerado por uma tela azul; pode ter o tamanho da sua RAM.",
                new[] { WindowsDir },
                requiresAdmin: true, pattern: "MEMORY.DMP", recursive: false);
        }

        AddFolderTarget(list, "cbs-logs", "Logs de manutenção do Windows", SystemGroup,
            "Histórico de CBS/DISM usado para diagnosticar atualizações. O Windows recria os arquivos.",
            new[]
            {
                Path.Combine(WindowsDir, @"Logs\CBS"),
                Path.Combine(WindowsDir, @"Logs\DISM")
            },
            requiresAdmin: true, pattern: "*.log");

        list.Add(new CleanupTarget
        {
            Id = "dns-cache",
            Label = "Cache DNS",
            Group = SystemGroup,
            Description = "Esvazia o cache de nomes do Windows. Útil quando um site mudou de endereço " +
                          "ou há erro de rede. Não libera espaço em disco.",
            Kind = CleanupKind.DnsCache
        });

        list.Add(new CleanupTarget
        {
            Id = "recycle-bin",
            Label = "Lixeira",
            Group = SystemGroup,
            Description = "Esvazia a lixeira de todas as unidades.",
            Kind = CleanupKind.RecycleBin
        });

        return list;
    }

    private static void AddFolderTarget(
        List<CleanupTarget> list, string id, string label, string group, string description,
        IEnumerable<string> paths, bool requiresAdmin = false, string[]? processes = null,
        bool ignoreAge = false, string pattern = "*", bool recursive = true)
    {
        var existing = paths.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (existing.Count == 0) return;

        list.Add(new CleanupTarget
        {
            Id = id,
            Label = label,
            Group = group,
            Description = description,
            Paths = existing,
            RequiresAdmin = requiresAdmin,
            ProcessNames = processes ?? Array.Empty<string>(),
            IgnoreAge = ignoreAge,
            Pattern = pattern,
            Recursive = recursive
        });
    }

    private static string[] SafeDirectories(string root)
    {
        try { return Directory.GetDirectories(root); }
        catch { return Array.Empty<string>(); }
    }
}
