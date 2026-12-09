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

    // ---------- Lista de standby ----------

    private const int SystemMemoryListInformation = 80;
    private const int MemoryPurgeStandbyList = 4;

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(
        int systemInformationClass, IntPtr systemInformation, int systemInformationLength);

    /// <summary>Esvazia a lista de standby. Retorna 0 em caso de sucesso.</summary>
    public static int PurgeStandbyList()
    {
        EnablePrivilege("SeProfileSingleProcessPrivilege");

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

    private static bool EnablePrivilege(string name)
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out var token))
            return false;

        try
        {
            if (!LookupPrivilegeValue(null, name, out var luid)) return false;

            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Privilege = new LUID_AND_ATTRIBUTES { Luid = luid, Attributes = SE_PRIVILEGE_ENABLED }
            };

            return AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)
                   && Marshal.GetLastWin32Error() == 0;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    // ---------- Lixeira ----------

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);

    /// <summary>Esvazia a lixeira sem confirmação, som ou barra de progresso.</summary>
    public static bool TryEmptyRecycleBin()
    {
        const uint NO_CONFIRMATION = 0x1, NO_PROGRESS_UI = 0x2, NO_SOUND = 0x4;
        try
        {
            return SHEmptyRecycleBin(IntPtr.Zero, null, NO_CONFIRMATION | NO_PROGRESS_UI | NO_SOUND) == 0;
        }
        catch
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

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
