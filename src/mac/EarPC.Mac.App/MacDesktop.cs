using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using EarPC.Bluetooth;

namespace EarPC.Mac.App;

/// <summary>Small pieces of macOS around the app: programs, dark mode, login item, notifications, opening things.</summary>
internal static unsafe class MacDesktop
{
    private const string LoginItemName = "io.github.trelowney.nothing-ear-pc";
    private static nint _permissionBlock;

    public static bool UsesLightTheme() =>
        !string.Equals(ObjC.Text(ObjC.Send(ObjC.Send(ObjC.Class("NSUserDefaults"), "standardUserDefaults"), "stringForKey:", "AppleInterfaceStyle")),
            "Dark", StringComparison.OrdinalIgnoreCase);

    // ---- Programs ----

    /// <summary>Name of the active program, or null while it is this app.</summary>
    public static string? ActiveProgram()
    {
        nint app = ObjC.Send(Workspace, "frontmostApplication");
        return app == 0 || (int)ObjC.Send(app, "processIdentifier") == Environment.ProcessId ? null : NameOf(app);
    }

    /// <summary>Programs with windows, for choosing one in the profile editor.</summary>
    public static IEnumerable<string> UserPrograms() =>
        Applications().Where(a => ObjC.Send(a, "activationPolicy") == 0 && (int)ObjC.Send(a, "processIdentifier") != Environment.ProcessId)
            .Select(NameOf).OfType<string>().ToList();

    public static HashSet<string> RunningPrograms()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (nint app in Applications())
        {
            foreach (string? name in new[] { NameOf(app), FileName(ObjC.Send(app, "executableURL")) })
            {
                if (name is not null)
                {
                    names.Add(name);
                }
            }
        }
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                try { names.Add(process.ProcessName); }
                catch (InvalidOperationException) { }
            }
        }
        return names;
    }

    private static nint Workspace => ObjC.Send(ObjC.Class("NSWorkspace"), "sharedWorkspace");
    private static IEnumerable<nint> Applications() => ObjC.Items(ObjC.Send(Workspace, "runningApplications"));

    /// <summary>The name shown in Finder: "Discord" for /Applications/Discord.app.</summary>
    private static string? NameOf(nint app) => FileName(ObjC.Send(app, "bundleURL")) ?? FileName(ObjC.Send(app, "executableURL"));

    private static string? FileName(nint url)
    {
        string? name = url == 0 ? null : ObjC.Text(ObjC.Send(url, "lastPathComponent"));
        name = name?.EndsWith(".app", StringComparison.OrdinalIgnoreCase) == true ? name[..^4] : name;
        return string.IsNullOrWhiteSpace(name) ? null : AppProfile.NormalizeProgram(name);
    }

    // ---- Start at login ----

    public static string LoginItemPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", LoginItemName + ".plist");

    public static void SetStartAtLogin(bool enabled)
    {
        if (!enabled)
        {
            File.Delete(LoginItemPath);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(LoginItemPath)!);
        File.WriteAllText(LoginItemPath, $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>Label</key><string>{LoginItemName}</string>
              <key>ProgramArguments</key>
              <array><string>{SecurityElement.Escape(Environment.ProcessPath)}</string><string>--startup</string></array>
              <key>RunAtLoad</key><true/>
              <key>LimitLoadToSessionType</key><string>Aqua</string>
            </dict>
            </plist>

            """);
    }

    // ---- Notifications ----

    private static nint NotificationCenter =>
        // Exists only for a program started from its app bundle; asking elsewhere would end the process.
        ObjC.Send(ObjC.Send(ObjC.Class("NSBundle"), "mainBundle"), "bundleIdentifier") == 0
            ? 0
            : ObjC.Send(ObjC.Class("UNUserNotificationCenter"), "currentNotificationCenter");

    public static void Notify(string title, string text)
    {
        nint center = NotificationCenter;
        if (center == 0)
        {
            return;
        }
        if (_permissionBlock == 0)
        {
            _permissionBlock = ObjC.GlobalBlock((nint)(delegate* unmanaged<nint, byte, nint, void>)&PermissionAnswered);
        }
        // macOS asks the user only the first time and queues what is added meanwhile.
        ObjC.Send(center, "requestAuthorizationWithOptions:completionHandler:", 4, _permissionBlock);
        nint content = ObjC.New("UNMutableNotificationContent");
        ObjC.Send(content, "setTitle:", title);
        ObjC.Send(content, "setBody:", text);
        nint request = ObjC.Send(ObjC.Class("UNNotificationRequest"), "requestWithIdentifier:content:trigger:",
            ObjC.Str(Guid.NewGuid().ToString()), content, 0);
        ObjC.Send(center, "addNotificationRequest:withCompletionHandler:", request, 0);
        ObjC.Release(content);
    }

    [UnmanagedCallersOnly]
    private static void PermissionAnswered(nint block, byte granted, nint error) { }

    // ---- Opening things ----

    public static void Open(string target)
    {
        using var _ = Process.Start(new ProcessStartInfo("/usr/bin/open", [target]) { UseShellExecute = false });
    }

    public static void OpenBluetoothSettings() => Open("x-apple.systempreferences:com.apple.BluetoothSettings");

    public static void Copy(string text)
    {
        nint board = ObjC.Send(ObjC.Class("NSPasteboard"), "generalPasteboard");
        ObjC.Send(board, "clearContents");
        ObjC.Send(board, "setString:forType:", ObjC.Str(text), ObjC.Str("public.utf8-plain-text"));
    }

    public static string? ChooseFile(bool save, string suggestedName)
    {
        nint panel = save ? ObjC.Send(ObjC.Class("NSSavePanel"), "savePanel") : ObjC.Send(ObjC.Class("NSOpenPanel"), "openPanel");
        if (save)
        {
            ObjC.Send(panel, "setNameFieldStringValue:", suggestedName);
        }
        return ObjC.Send(panel, "runModal") == 1 ? ObjC.Text(ObjC.Send(ObjC.Send(panel, "URL"), "path")) : null;
    }
}
