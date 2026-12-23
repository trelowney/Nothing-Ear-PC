using System.Windows;
using EarPC.Bluetooth;

namespace EarPC.App;

public partial class App : System.Windows.Application
{
    private SingleInstanceManager? _singleInstance;

    public AppEnvironment EnvironmentConfig { get; private set; } = null!;
    public bool DebugMode { get; private set; }
    public bool SmokeTestMode { get; private set; }
    public bool MockBluetoothTestMode { get; private set; }
    public bool StartMinimizedToTray { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Any(a => string.Equals(a, "--help", StringComparison.OrdinalIgnoreCase) || string.Equals(a, "-h", StringComparison.OrdinalIgnoreCase)))
        {
            Console.WriteLine(IpcCommandProtocol.FormatCliHelp());
            Shutdown(0);
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--version", StringComparison.OrdinalIgnoreCase) || string.Equals(a, "-v", StringComparison.OrdinalIgnoreCase)))
        {
            Console.WriteLine($"Nothing Ear (PC) {EarPC.App.Services.AppThemeService.GetAppVersion()}");
            Shutdown(0);
            return;
        }

        if (e.Args.Length >= 3 && e.Args[0] == PortableUpdater.ApplyArg && int.TryParse(e.Args[2], out int oldProcessId))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            await PortableUpdater.ApplyAsync(Environment.ProcessPath!, e.Args[1], oldProcessId, e.Args.Contains("--startup"));
            Shutdown(0);
            return;
        }

        IpcCommandProtocol.TryParseCliArgs(e.Args, out var ipcRequest, out var ipcError);
        if (ipcError is not null)
        {
            Console.Error.WriteLine(ipcError);
            Shutdown(1);
            return;
        }

#if PORTABLE_BUILD
        const bool defaultPortable = true;
#else
        const bool defaultPortable = false;
#endif
        EnvironmentConfig = AppEnvironment.Resolve(e.Args, defaultPortable: defaultPortable);
        EnvironmentConfig.EnsureDirectoriesExist();

        DebugMode = e.Args.Any(a => string.Equals(a, "--debug", StringComparison.OrdinalIgnoreCase));
        SmokeTestMode = e.Args.Any(a => string.Equals(a, "--smoke-test", StringComparison.OrdinalIgnoreCase));
        MockBluetoothTestMode = e.Args.Any(a => string.Equals(a, "--mock-bt-test", StringComparison.OrdinalIgnoreCase));
        StartMinimizedToTray = e.Args.Any(a => string.Equals(a, "--startup", StringComparison.OrdinalIgnoreCase));

        bool automatedTest = SmokeTestMode || MockBluetoothTestMode;
        if (!automatedTest)
        {
            _singleInstance = SingleInstanceManager.Acquire();
            if (!_singleInstance.IsPrimary)
            {
                var reqToSend = ipcRequest ?? new IpcRequest { Command = IpcCommandProtocol.CmdActivate };
                var response = await _singleInstance.TrySendRequestAsync(reqToSend);
                if (ipcRequest is not null && response is not null)
                {
                    Console.WriteLine(IpcCommandProtocol.SerializeResponse(response));
                }
                _singleInstance.Dispose();
                _singleInstance = null;
                Shutdown(response is { Ok: true } || ipcRequest is null ? 0 : 1);
                return;
            }

            if (ipcRequest is not null &&
                !string.Equals(ipcRequest.Command, IpcCommandProtocol.CmdActivate, StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine(IpcCommandProtocol.SerializeResponse(IpcResponse.Fail("Nothing Ear (PC) is not currently running.")));
                _singleInstance.Dispose();
                _singleInstance = null;
                Shutdown(1);
                return;
            }
        }

        if (!automatedTest && EnvironmentConfig.IsPortable)
        {
            var updater = new PortableUpdater(EnvironmentConfig.DataDirectory);
            if (updater.FindReady(EarPC.App.Services.AppThemeService.GetAppVersion()) is { } readyUpdate &&
                AppSettingsStore.Load(EnvironmentConfig).CheckForUpdates)
            {
                PortableUpdater.StartApply(readyUpdate, Environment.ProcessPath!, StartMinimizedToTray);
                Shutdown(0);
                return;
            }
            updater.CleanUp();
        }

        UiText.Initialize(automatedTest ? "en" : AppSettingsStore.Load(EnvironmentConfig).Language);
        EarPC.App.Services.UiTranslator.Install();

        var window = new MainWindow(EnvironmentConfig, DebugMode, SmokeTestMode, MockBluetoothTestMode, StartMinimizedToTray);
        MainWindow = window;

        if (StartMinimizedToTray && !automatedTest)
        {
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.WindowState = WindowState.Minimized;
            window.Show();
            window.Hide();
        }
        else
        {
            window.Show();
        }

        _singleInstance?.StartListening(async req =>
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            {
                return IpcResponse.Fail("Application is shutting down.");
            }
            return await Dispatcher.InvokeAsync(() => window.HandleIpcRequestAsync(req)).Task.Unwrap();
        });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
