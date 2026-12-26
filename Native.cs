using System.Runtime.InteropServices;

namespace BgWatch;

/// <summary>Appels Win32 bruts : instantané des processus, compteurs, lecture de console.</summary>
internal static class Native
{
    public const uint TH32CS_SNAPPROCESS = 0x00000002;
    public const uint PROCESS_TERMINATE = 0x0001;
    public const uint PROCESS_VM_READ = 0x0010;
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    public const uint SYNCHRONIZE = 0x00100000;
    public const uint STILL_ACTIVE = 259;
    public const uint WAIT_TIMEOUT = 0x102;
    public const uint GENERIC_READ = 0x80000000;
    public const uint GENERIC_WRITE = 0x40000000;
    public const uint FILE_SHARE_READ = 1;
    public const uint FILE_SHARE_WRITE = 2;
    public const uint OPEN_EXISTING = 3;
    public static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROCESS_MEMORY_COUNTERS
    {
        public uint cb;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize, WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage;
        public UIntPtr QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage;
        public UIntPtr PagefileUsage, PeakPagefileUsage;
    }

    [StructLayout(LayoutKind.Sequential)] public struct COORD { public short X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct SMALL_RECT { public short Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct CONSOLE_SCREEN_BUFFER_INFO
    {
        public COORD dwSize;
        public COORD dwCursorPosition;
        public ushort wAttributes;
        public SMALL_RECT srWindow;
        public COORD dwMaximumWindowSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UNICODE_STRING { public ushort Length; public ushort MaximumLength; public IntPtr Buffer; }

    public delegate bool ConsoleCtrlHandler(uint ctrlType);

    [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetProcessIoCounters(IntPtr h, out IO_COUNTERS counters);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool K32GetProcessMemoryInfo(IntPtr h, out PROCESS_MEMORY_COUNTERS counters, uint cb);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetExitCodeProcess(IntPtr h, out uint code);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr h, int cls, IntPtr buf, int len, out int retLen);

    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool AttachConsole(uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool FreeConsole();
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetConsoleCtrlHandler(ConsoleCtrlHandler handler, bool add);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetConsoleScreenBufferInfo(IntPtr h, out CONSOLE_SCREEN_BUFFER_INFO info);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool ReadConsoleOutputCharacterW(IntPtr h, [Out] char[] buf, uint len, COORD coord, out uint read);

    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
    [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(uint pid);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_NOREPEAT = 0x4000;
    public const int WM_HOTKEY = 0x0312;
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hwnd, int index);
    public static readonly IntPtr HWND_TOPMOST = new(-1), HWND_NOTOPMOST = new(-2);
    public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
    public const int GWL_EXSTYLE = -20, WS_EX_TOPMOST = 0x8;
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool IsWow64Process(IntPtr h, out bool wow64);

    /// <summary>
    /// Dossier de travail d'un processus 64 bits (pour nommer le projet) ; null si illisible.
    /// PEB → RTL_USER_PROCESS_PARAMETERS (offset 0x20) → CurrentDirectory.DosPath (offset 0x38).
    /// </summary>
    public static string? GetCurrentDirectory(uint pid)
    {
        // Version 32 bits : uniquement sur un Windows 32 bits (lire un processus 64 bits depuis WOW64 demanderait d'autres API).
        if (!Environment.Is64BitProcess)
            return Environment.Is64BitOperatingSystem ? null : GetCurrentDirectory32(pid);
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_VM_READ, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            if (IsWow64Process(h, out bool wow) && wow) return null;
            IntPtr pbi = Marshal.AllocHGlobal(48);
            IntPtr peb;
            try
            {
                if (NtQueryInformationProcess(h, 0, pbi, 48, out _) != 0) return null;
                peb = Marshal.ReadIntPtr(pbi, 8);
            }
            finally { Marshal.FreeHGlobal(pbi); }
            var b8 = new byte[8];
            if (!ReadProcessMemory(h, peb + 0x20, b8, 8, out _)) return null;
            IntPtr pars = (IntPtr)BitConverter.ToInt64(b8);
            var us = new byte[16];
            if (!ReadProcessMemory(h, pars + 0x38, us, 16, out _)) return null;
            int len = BitConverter.ToUInt16(us, 0);
            IntPtr buf = (IntPtr)BitConverter.ToInt64(us, 8);
            if (len == 0 || len > 4096 || buf == IntPtr.Zero) return null;
            var chars = new byte[len];
            if (!ReadProcessMemory(h, buf, chars, len, out _)) return null;
            return System.Text.Encoding.Unicode.GetString(chars).TrimEnd('\\');
        }
        catch { return null; }
        finally { CloseHandle(h); }
    }

    /// <summary>Windows 32 bits : PEB (+0x10) → RTL_USER_PROCESS_PARAMETERS → CurrentDirectory.DosPath (+0x24).</summary>
    static string? GetCurrentDirectory32(uint pid)
    {
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_VM_READ, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            IntPtr pbi = Marshal.AllocHGlobal(24);
            IntPtr peb;
            try
            {
                if (NtQueryInformationProcess(h, 0, pbi, 24, out _) != 0) return null;
                peb = (IntPtr)Marshal.ReadInt32(pbi, 4);
            }
            finally { Marshal.FreeHGlobal(pbi); }
            var b4 = new byte[4];
            if (!ReadProcessMemory(h, peb + 0x10, b4, 4, out _)) return null;
            IntPtr pars = (IntPtr)BitConverter.ToInt32(b4);
            var us = new byte[8];
            if (!ReadProcessMemory(h, pars + 0x24, us, 8, out _)) return null;
            int len = BitConverter.ToUInt16(us, 0);
            IntPtr buf = (IntPtr)BitConverter.ToInt32(us, 4);
            if (len == 0 || len > 4096 || buf == IntPtr.Zero) return null;
            var chars = new byte[len];
            if (!ReadProcessMemory(h, buf, chars, len, out _)) return null;
            return System.Text.Encoding.Unicode.GetString(chars).TrimEnd('\\');
        }
        catch { return null; }
        finally { CloseHandle(h); }
    }

    public readonly record struct ProcEntry(uint Pid, uint Ppid, string Name);

    public static List<ProcEntry> SnapshotProcesses()
    {
        var list = new List<ProcEntry>(512);
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == INVALID_HANDLE_VALUE || snap == IntPtr.Zero) return list;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (Process32FirstW(snap, ref e))
            {
                do { list.Add(new ProcEntry(e.th32ProcessID, e.th32ParentProcessID, e.szExeFile ?? "")); }
                while (Process32NextW(snap, ref e));
            }
        }
        finally { CloseHandle(snap); }
        return list;
    }

    /// <summary>Ligne de commande d'un processus (ProcessCommandLineInformation, Windows 8.1+).</summary>
    public static string? GetCommandLine(IntPtr h)
    {
        int size = 2048;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                int status = NtQueryInformationProcess(h, 60, buf, size, out int ret);
                if (status == 0)
                {
                    var us = Marshal.PtrToStructure<UNICODE_STRING>(buf);
                    if (us.Buffer == IntPtr.Zero || us.Length == 0) return "";
                    return Marshal.PtrToStringUni(us.Buffer, us.Length / 2);
                }
                if ((uint)status == 0xC0000004 && ret > size) { size = ret; continue; }
                return null;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return null;
    }
}
