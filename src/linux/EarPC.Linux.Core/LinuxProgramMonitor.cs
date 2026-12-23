namespace EarPC.Linux.Core;

/// <summary>Reads running programs from /proc. Names match what the user would type: "firefox", "game" for "game.exe".</summary>
public static class LinuxProgramMonitor
{
    /// <summary>These only run other programs, so their own name says nothing.</summary>
    private static readonly string[] Launchers =
        ["python", "bash", "sh", "dash", "zsh", "perl", "ruby", "node", "java", "electron", "gjs", "wine", "wine64", "mono", "dotnet", "bwrap"];

    public static string? GetProgramName(int pid, string procRoot = "/proc")
    {
        string dir = Path.Combine(procRoot, pid.ToString());
        return ChooseName(ReadExecutable(dir), ReadArguments(dir), ReadText(Path.Combine(dir, "comm")));
    }

    /// <summary>Every name a process can be recognized by, for all processes that may be read.</summary>
    public static HashSet<string> GetRunningPrograms(string procRoot = "/proc")
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string dir in ProcessDirectories(procRoot))
        {
            string? exe = ReadExecutable(dir);
            string[] args = ReadArguments(dir);
            string? comm = ReadText(Path.Combine(dir, "comm"));
            foreach (string? name in new[] { ChooseName(exe, args, comm), BaseName(exe), BaseName(comm) })
            {
                if (name is not null)
                {
                    names.Add(name);
                }
            }
        }
        return names;
    }

    /// <summary>Programs the desktop started for the user, for choosing one in the profile editor.</summary>
    public static IEnumerable<string> GetUserPrograms(string procRoot = "/proc")
    {
        var apps = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        var all = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (string dir in ProcessDirectories(procRoot))
        {
            string? exe = ReadExecutable(dir);
            if (exe is null || Path.GetFileName(dir) == Environment.ProcessId.ToString() ||
                ChooseName(exe, ReadArguments(dir), ReadText(Path.Combine(dir, "comm"))) is not { } name)
            {
                continue;
            }
            all.Add(name);
            string group = ReadText(Path.Combine(dir, "cgroup")) ?? "";
            if (group.Contains("/app.slice/app-", StringComparison.Ordinal) && !group.Contains("autostart", StringComparison.Ordinal))
            {
                apps.Add(name);
            }
        }
        return apps.Count > 0 ? apps : all;
    }

    internal static string? ChooseName(string? exe, string[] args, string? comm)
    {
        // Programs run by Wine appear under their Windows name.
        string? windows = args.Take(2).Append(comm).FirstOrDefault(a => a?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true);
        if (windows is not null)
        {
            return BaseName(windows);
        }
        string? name = BaseName(exe);
        if (name is null || IsLauncher(name))
        {
            string? script = args.Skip(1).FirstOrDefault(a => a.Length > 0 && a[0] != '-');
            return BaseName(name is not null && script?.Contains('/') == true ? script : comm) ?? name;
        }
        return name;
    }

    private static bool IsLauncher(string name) =>
        Launchers.Contains(name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '.', '-'), StringComparer.OrdinalIgnoreCase);

    private static string? BaseName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }
        string name = EarPC.Bluetooth.AppProfile.NormalizeProgram(path.Replace(" (deleted)", "", StringComparison.Ordinal));
        return name.Length > 0 ? name : null;
    }

    private static IEnumerable<string> ProcessDirectories(string procRoot)
    {
        try
        {
            return Directory.GetDirectories(procRoot).Where(d => Path.GetFileName(d).All(char.IsAsciiDigit));
        }
        catch (IOException)
        {
            return [];
        }
    }

    private static string? ReadExecutable(string dir)
    {
        // Only readable for the user's own processes.
        try { return File.ResolveLinkTarget(Path.Combine(dir, "exe"), false)?.FullName; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string[] ReadArguments(string dir) => (ReadText(Path.Combine(dir, "cmdline")) ?? "").Split('\0');

    private static string? ReadText(string path)
    {
        try { return File.ReadAllText(path).TrimEnd('\n'); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
