using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TermFold.Desktop.Platform;

/// <summary>
/// Reads descendant process command lines on Windows using Win32 Toolhelp + NtQueryInformationProcess
/// with zero external process spawns.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsProcessInspector
{
    private const uint Th32csSnapProcess = 0x00000002;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint ProcessVmRead = 0x0010;
    private const int ProcessCommandLineInformation = 60;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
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
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref ProcessEntry32 lppe);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref ProcessEntry32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr processHandle, int processInformationClass, IntPtr processInformation, int processInformationLength, out int returnLength);

    public static string? TryFindDescendantCommandLine(int rootPid, string exeFileName)
    {
        if (!OperatingSystem.IsWindows() || rootPid <= 0 || string.IsNullOrWhiteSpace(exeFileName)) return null;
        var snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1)) return null;
        try
        {
            var children = new Dictionary<uint, List<(uint Pid, string Exe)>>();
            var entry = new ProcessEntry32 { dwSize = (uint)Marshal.SizeOf<ProcessEntry32>() };
            if (Process32FirstW(snapshot, ref entry))
            {
                do
                {
                    if (!children.TryGetValue(entry.th32ParentProcessID, out var list))
                    {
                        list = new List<(uint, string)>();
                        children[entry.th32ParentProcessID] = list;
                    }
                    list.Add((entry.th32ProcessID, entry.szExeFile ?? ""));
                } while (Process32NextW(snapshot, ref entry));
            }

            var queue = new Queue<uint>();
            var visited = new HashSet<uint> { (uint)rootPid };
            queue.Enqueue((uint)rootPid);
            while (queue.Count > 0)
            {
                var pid = queue.Dequeue();
                if (!children.TryGetValue(pid, out var list)) continue;
                foreach (var (childPid, exe) in list)
                {
                    if (!visited.Add(childPid)) continue;
                    if (string.Equals(exe, exeFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        var cmd = TryReadCommandLine(childPid);
                        if (!string.IsNullOrWhiteSpace(cmd)) return cmd;
                    }
                    queue.Enqueue(childPid);
                }
            }
            return null;
        }
        catch { return null; }
        finally { CloseHandle(snapshot); }
    }

    private static string? TryReadCommandLine(uint pid)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation | ProcessVmRead, false, pid);
        if (handle == IntPtr.Zero) handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var size = 4096;
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                var status = NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, size, out var needed);
                if (status != 0 && needed > size && needed <= 65536)
                {
                    Marshal.FreeHGlobal(buffer);
                    size = needed;
                    buffer = Marshal.AllocHGlobal(size);
                    status = NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, size, out _);
                }
                if (status != 0) return null;
                var us = Marshal.PtrToStructure<UnicodeString>(buffer);
                if (us.Buffer == IntPtr.Zero || us.Length == 0) return null;
                return Marshal.PtrToStringUni(us.Buffer, us.Length / 2);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch (Win32Exception) { return null; }
        finally { CloseHandle(handle); }
    }
}
