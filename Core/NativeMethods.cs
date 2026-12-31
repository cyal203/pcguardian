using System.Runtime.InteropServices;

namespace PcGuardian.Core;

internal static class NativeMethods
{
    // ---------- Memória física ----------

    [StructLayout(LayoutKind.Sequential)]
    internal struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    public static bool TryGetMemory(out ulong total, out ulong available)
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref status))
        {
            total = status.ullTotalPhys;
            available = status.ullAvailPhys;
            return true;
        }

        total = 0;
        available = 0;
        return false;
    }

    // ---------- CPU ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

    private static ulong ToUInt64(FILETIME ft) => ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

    public static bool TryGetCpuTimes(out ulong idle, out ulong kernel, out ulong user)
    {
        if (GetSystemTimes(out var i, out var k, out var u))
        {
            idle = ToUInt64(i);
            kernel = ToUInt64(k);
            user = ToUInt64(u);
            return true;
        }

        idle = kernel = user = 0;
        return false;
    }

    // ---------- Working set ----------

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint PROCESS_SET_QUOTA = 0x0100;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    public static bool TryEmptyWorkingSet(int processId)
    {
        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_QUOTA, false, processId);
        if (handle == IntPtr.Zero) return false;

        try
        {
            return EmptyWorkingSet(handle);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    // ---------- Suspender/retomar processo (congelar) ----------

    private const uint PROCESS_SUSPEND_RESUME = 0x0800;

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr processHandle);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr processHandle);

    public static bool TrySuspendProcess(int processId)
    {
        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SUSPEND_RESUME, false, processId);
        if (handle == IntPtr.Zero) return false;

        try { return NtSuspendProcess(handle) == 0; }
        catch { return false; }
        finally { CloseHandle(handle); }
    }

    public static bool TryResumeProcess(int processId)
    {
        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SUSPEND_RESUME, false, processId);
        if (handle == IntPtr.Zero) return false;

        try { return NtResumeProcess(handle) == 0; }
        catch { return false; }
        finally { CloseHandle(handle); }
    }

    // ---------- Modo eficiência (EcoQoS) ----------

    private const uint PROCESS_SET_INFORMATION = 0x0200;
    private const int ProcessPowerThrottling = 4;
    private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
    private const uint PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(
        IntPtr hProcess, int informationClass,
        ref PROCESS_POWER_THROTTLING_STATE information, int informationLength);

    /// <summary>
    /// Liga/desliga o "modo eficiência" do Windows (EcoQoS): o processo continua rodando,
    /// mas o escalonador prefere núcleos de baixo consumo e reduz a frequência.
    /// </summary>
    public static bool TrySetEfficiencyMode(int processId, bool enabled)
    {
        var handle = OpenProcess(
            PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_INFORMATION, false, processId);
        if (handle == IntPtr.Zero) return false;

        try
        {
            // Alguns builds do Windows 10 aceitam apenas o bit de velocidade de execução.
            // Tentamos primeiro a máscara completa; se a API recusar, tentamos só o bit
            // de execução para manter compatibilidade sem silenciar a prioridade reduzida.
            var fullMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED |
                           PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION;
            var executionOnly = PROCESS_POWER_THROTTLING_EXECUTION_SPEED;

            if (TryApplyPowerThrottling(handle, fullMask, enabled))
                return true;

            return TryApplyPowerThrottling(handle, executionOnly, enabled);
        }
        catch
        {
            return false;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static bool TryApplyPowerThrottling(IntPtr handle, uint mask, bool enabled)
    {
        var state = new PROCESS_POWER_THROTTLING_STATE
        {
            Version = 1,
            ControlMask = mask,
            StateMask = enabled ? mask : 0
        };

        return SetProcessInformation(
            handle, ProcessPowerThrottling, ref state,
            Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
    }

    // ---------- Lista de standby ----------

    private const int SystemMemoryListInformation = 80;
    private const int MemoryPurgeStandbyList = 4;

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(
        int systemInformationClass, IntPtr systemInformation, int systemInformationLength);

    /// <summary>Esvazia a lista de standby. Retorna 0 em caso de sucesso.</summary>
    public static int PurgeStandbyList()
    {
        var enabled = EnablePrivilege("SeProfileSingleProcessPrivilege");

        var buffer = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            Marshal.WriteInt32(buffer, MemoryPurgeStandbyList);
            return NtSetSystemInformation(SystemMemoryListInformation, buffer, sizeof(int));
        }
        catch (DllNotFoundException)
        {
            return unchecked((int)0xC0000002);
        }
        catch (EntryPointNotFoundException)
        {
            return unchecked((int)0xC0000002);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);

            // Higiene: o privilégio só é necessário durante a chamada. Devolver o
            // token ao estado anterior evita deixá-lo habilitado no processo inteiro.
            if (enabled) DisablePrivilege("SeProfileSingleProcessPrivilege");
        }
    }

    // ---------- Privilégios ----------

    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID_AND_ATTRIBUTES
    {
        public LUID Luid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID_AND_ATTRIBUTES Privilege;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string? systemName, string name, out LUID luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle, bool disableAllPrivileges, ref TOKEN_PRIVILEGES newState,
        int bufferLength, IntPtr previousState, IntPtr returnLength);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    private static bool EnablePrivilege(string name) => SetPrivilege(name, SE_PRIVILEGE_ENABLED);

    /// <summary>Desabilita um privilégio que a própria chamada habilitou.</summary>
    private static bool DisablePrivilege(string name) => SetPrivilege(name, 0);

    private static bool SetPrivilege(string name, uint attributes)
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out var token))
            return false;

        try
        {
            if (!LookupPrivilegeValue(null, name, out var luid)) return false;

            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Privilege = new LUID_AND_ATTRIBUTES { Luid = luid, Attributes = attributes }
            };

            return AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)
                   && Marshal.GetLastWin32Error() == 0;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    // ---------- Cache DNS ----------

    [DllImport("dnsapi.dll")]
    private static extern bool DnsFlushResolverCache();

    /// <summary>Esvazia o cache de resolução de nomes do Windows.</summary>
    public static bool FlushDnsCache()
    {
        try { return DnsFlushResolverCache(); }
        catch { return false; }
    }

    // ---------- Lixeira ----------

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);

    internal enum RecycleBinOutcome
    {
        Emptied,
        AlreadyEmpty,
        Failed
    }

    /// <summary>
    /// Esvazia a lixeira sem confirmação, som ou barra de progresso.
    /// Com a lixeira já vazia o Windows devolve <c>E_UNEXPECTED</c> (0x8000FFFF);
    /// isso não é falha — confirmamos o estado e devolvemos <c>AlreadyEmpty</c>.
    /// </summary>
    public static RecycleBinOutcome EmptyRecycleBin()
    {
        const uint NO_CONFIRMATION = 0x1, NO_PROGRESS_UI = 0x2, NO_SOUND = 0x4;

        try
        {
            if (TryGetRecycleBinInfo(out var bytes, out var items) && bytes <= 0 && items <= 0)
                return RecycleBinOutcome.AlreadyEmpty;

            var result = SHEmptyRecycleBin(
                IntPtr.Zero, null, NO_CONFIRMATION | NO_PROGRESS_UI | NO_SOUND);

            if (result == 0) return RecycleBinOutcome.Emptied;

            // Corrida: algo pode ter esvaziado a lixeira entre a consulta e a chamada.
            if (TryGetRecycleBinInfo(out bytes, out items) && bytes <= 0 && items <= 0)
                return RecycleBinOutcome.AlreadyEmpty;

            return RecycleBinOutcome.Failed;
        }
        catch
        {
            return RecycleBinOutcome.Failed;
        }
    }

    /// <summary>Verdadeiro quando a lixeira ficou vazia (esvaziada agora ou já estava).</summary>
    public static bool TryEmptyRecycleBin() => EmptyRecycleBin() != RecycleBinOutcome.Failed;

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    // ---------- Enviar arquivo para a lixeira ----------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    private const uint FO_DELETE = 3;

    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT fileOp);

    /// <summary>Envia um arquivo para a lixeira (recuperável), sem confirmação do Windows.</summary>
    public static bool TryRecycleFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;

        try
        {
            var operation = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = path + "\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI
            };

            return SHFileOperation(ref operation) == 0 && !operation.fAnyOperationsAborted;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Mede a lixeira de todas as unidades (tamanho e quantidade de itens).</summary>
    public static bool TryGetRecycleBinInfo(out long bytes, out long items)
    {
        bytes = 0;
        items = 0;

        try
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBin(null, ref info) != 0) return false;

            bytes = Math.Max(0, info.i64Size);
            items = Math.Max(0, info.i64NumItems);
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ---------- Plano de energia ----------

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadFriendlyName(
        IntPtr rootPowerKey, ref Guid schemeGuid, IntPtr subGroupOfPowerSettingsGuid,
        IntPtr powerSettingGuid, IntPtr buffer, ref uint bufferSize);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    /// <summary>Lê o plano de energia ativo (somente leitura).</summary>
    public static bool TryGetActivePowerPlan(out Guid scheme, out string name)
    {
        scheme = Guid.Empty;
        name = "";

        var ptr = IntPtr.Zero;
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out ptr) != 0 || ptr == IntPtr.Zero) return false;

            scheme = Marshal.PtrToStructure<Guid>(ptr);

            uint size = 0;
            PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref size);
            if (size == 0) return scheme != Guid.Empty;

            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, buffer, ref size) == 0)
                    name = Marshal.PtrToStringUni(buffer) ?? "";
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }

            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (ptr != IntPtr.Zero) LocalFree(ptr);
        }
    }

    // ---------- Tipo do disco do sistema (SSD x HDD) ----------

    private const uint IoctlStorageQueryProperty = 0x002D1400;
    private const int StorageDeviceSeekPenaltyProperty = 7;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(
        string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        IntPtr device, uint ioctl, IntPtr inBuffer, int inSize,
        IntPtr outBuffer, int outSize, out int returned, IntPtr overlapped);

    /// <summary>
    /// Consulta se o disco do sistema tem penalidade de busca (HDD). Somente leitura;
    /// devolve falso quando o driver/controladora não informa.
    /// </summary>
    public static bool TryGetSystemDriveSeekPenalty(out bool incursSeekPenalty)
    {
        incursSeekPenalty = false;

        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var devicePath = @"\\.\" + root.TrimEnd('\\');

            var handle = CreateFileW(devicePath, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return false;

            var inBuffer = Marshal.AllocHGlobal(12);
            var outBuffer = Marshal.AllocHGlobal(16);
            try
            {
                for (var i = 0; i < 12; i++) Marshal.WriteByte(inBuffer, i, 0);
                Marshal.WriteInt32(inBuffer, 0, StorageDeviceSeekPenaltyProperty);
                Marshal.WriteInt32(inBuffer, 4, 0); // PropertyStandardQuery

                if (!DeviceIoControl(handle, IoctlStorageQueryProperty, inBuffer, 12,
                        outBuffer, 16, out var returned, IntPtr.Zero) || returned < 9)
                    return false;

                incursSeekPenalty = Marshal.ReadByte(outBuffer, 8) != 0;
                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(inBuffer);
                Marshal.FreeHGlobal(outBuffer);
                CloseHandle(handle);
            }
        }
        catch
        {
            return false;
        }
    }

    // ---------- Título escuro / janela em primeiro plano ----------

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void UseDarkTitleBar(IntPtr hwnd)
    {
        int enabled = 1;
        // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE (Windows 10 2004+), 19 = builds antigos
        if (DwmSetWindowAttribute(hwnd, 20, ref enabled, sizeof(int)) != 0)
            DwmSetWindowAttribute(hwnd, 19, ref enabled, sizeof(int));
    }

    // ---------- Janela ferramenta (widget) ----------

    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong32(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong32(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hwnd, int index, IntPtr value);

    /// <summary>
    /// Marca a janela como "ferramenta": some do Alt+Tab, mantendo o widget discreto
    /// e sem ocupar espaço na barra de tarefas.
    /// </summary>
    public static void MakeToolWindow(IntPtr hwnd)
    {
        try
        {
            if (IntPtr.Size == 8)
            {
                var style = GetWindowLongPtr64(hwnd, GwlExStyle).ToInt64();
                SetWindowLongPtr64(hwnd, GwlExStyle, new IntPtr(style | WsExToolWindow));
            }
            else
            {
                var style = GetWindowLong32(hwnd, GwlExStyle);
                SetWindowLong32(hwnd, GwlExStyle, style | WsExToolWindow);
            }
        }
        catch
        {
            // sem o estilo a janela continua funcionando, só aparece no Alt+Tab
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    public static int GetForegroundProcessId()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return 0;
            GetWindowThreadProcessId(hwnd, out var pid);
            return (int)pid;
        }
        catch
        {
            return 0;
        }
    }

    // ---------- Segunda instância: pedir para abrir a janela ----------

    public const string ShowRequestEventName = @"Local\PcGuardian.ShowRequest";

    /// <summary>Sinaliza a instância já em execução para trazer o painel de volta.</summary>
    public static bool RequestShowExisting()
    {
        try
        {
            using var handle = EventWaitHandle.OpenExisting(ShowRequestEventName);
            handle.Set();
            return true;
        }
        catch
        {
            return false;
        }
    }
}
