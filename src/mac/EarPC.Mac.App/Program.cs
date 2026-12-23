using EarPC.Bluetooth;
using EarPC.Linux.Core;

namespace EarPC.Mac.App;

public static class Program
{
    public static int Main(string[] args)
    {
        bool Has(string name) => args.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (Has("--help") || Has("-h"))
        {
            Console.WriteLine(IpcCommandProtocol.FormatCliHelp());
            return 0;
        }
        if (Has("--version") || Has("-v"))
        {
            Console.WriteLine($"Nothing Ear (PC) {LinuxDesktopBridgeHelpers.GetAppVersion()}");
            return 0;
        }
        if (!OperatingSystem.IsMacOS())
        {
            Console.Error.WriteLine("[EarPC macOS] This program requires macOS.");
            return 1;
        }
        IpcCommandProtocol.TryParseCliArgs(args, out var request, out var error);
        if (error is not null)
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        ObjC.Load("AppKit", "WebKit", "IOBluetooth", "UserNotifications");
        MainThread.Initialize();
        if (Has("--self-test"))
        {
            return MacSelfTest.Run();
        }

        // A portable copy keeps its data in a folder next to the app, never inside it: that would break its signature.
        var environment = AppEnvironment.Resolve(args, baseDirectoryOverride: FolderOfApp());
        bool smokeTest = Has("--smoke-test");
        LinuxSingleInstanceManager? single = null;
        if (!smokeTest)
        {
            // The temporary folder of macOS belongs to the user and keeps the socket path short enough.
            single = LinuxSingleInstanceManager.Acquire(Path.GetTempPath(), replaceStaleInstance: request is null);
            if (!single.IsPrimary)
            {
                var answer = single.TrySendRequestAsync(request ?? new IpcRequest { Command = IpcCommandProtocol.CmdActivate }).GetAwaiter().GetResult();
                if (request is not null && answer is not null)
                {
                    Console.WriteLine(IpcCommandProtocol.SerializeResponse(answer));
                }
                return answer is { Ok: true } || request is null ? 0 : 1;
            }
            if (request is not null && request.Command != IpcCommandProtocol.CmdActivate)
            {
                Console.WriteLine(IpcCommandProtocol.SerializeResponse(IpcResponse.Fail("Nothing Ear (PC) is not currently running.")));
                single.Dispose();
                return 1;
            }
            AppDomain.CurrentDomain.ProcessExit += (_, _) => single.Dispose();
        }

        var app = new MacApp(environment, Has("--mock"), Has("--startup"), smokeTest);
        if (single is not null)
        {
            single.ActivationRequested += () => MainThread.Post(app.ShowMainWindow);
            single.CommandHandler = app.HandleRequestAsync;
        }
        return app.Run();
    }

    private static string FolderOfApp()
    {
        string folder = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        int bundle = folder.IndexOf(".app/Contents/MacOS", StringComparison.Ordinal);
        return bundle < 0 ? folder : Path.GetDirectoryName(folder[..(bundle + 4)]) ?? folder;
    }
}
