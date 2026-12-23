using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace EarPC.App.Services;

/// <summary>Reads which program owns the active window and which programs are running.</summary>
internal static class ProgramMonitor
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private delegate bool EnumChildProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumChildProc callback, IntPtr lParam);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>Executable name without extension, or null when it cannot be determined.</summary>
    public static string? GetForegroundProgram()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            return null;
        }
        GetWindowThreadProcessId(hwnd, out uint pid);
        string? name = GetProgramName(pid);
        if (!string.Equals(name, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
        {
            return name;
        }

        // Store apps are hosted in a frame window; the real process owns one of its children.
        uint appPid = 0;
        EnumChildWindows(hwnd, (child, _) =>
        {
            GetWindowThreadProcessId(child, out uint childPid);
            if (childPid != pid)
            {
                appPid = childPid;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return appPid != 0 ? GetProgramName(appPid) : name;
    }

    public static HashSet<string> GetRunningPrograms()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Process p in Process.GetProcesses())
        {
            using (p)
            {
                try { names.Add(p.ProcessName); } catch (InvalidOperationException) { }
            }
        }
        return names;
    }

    /// <summary>Programs with a visible main window, for the picker in the profile editor.</summary>
    public static List<string> GetWindowedPrograms()
    {
        var names = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (Process p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.MainWindowHandle != IntPtr.Zero && p.Id != Environment.ProcessId)
                    {
                        names.Add(p.ProcessName);
                    }
                }
                catch (InvalidOperationException) { }
            }
        }
        return names.ToList();
    }

    private static string? GetProgramName(uint pid)
    {
        IntPtr process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            var path = new StringBuilder(1024);
            uint size = (uint)path.Capacity;
            return QueryFullProcessImageName(process, 0, path, ref size)
                ? Path.GetFileNameWithoutExtension(path.ToString())
                : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }
}
