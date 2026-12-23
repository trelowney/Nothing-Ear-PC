using System.Runtime.InteropServices;

namespace EarPC.Mac.App;

/// <summary>The one Objective-C object that receives everything macOS tells the app and passes it to <see cref="MacApp"/>.</summary>
internal static unsafe class MacDelegate
{
    private static MacApp _app = null!;
    private static readonly Dictionary<nint, Action> Actions = [];

    public static nint Instance { get; private set; }

    public static void Create(MacApp app)
    {
        _app = app;
        nint cls = ObjC.DefineClass("EarPCDelegate",
            ["NSApplicationDelegate", "NSWindowDelegate", "WKURLSchemeHandler", "WKScriptMessageHandler", "WKNavigationDelegate", "WKUIDelegate"],
            ("action:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&OnAction, "v@:@"),
            ("tick:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&OnTick, "v@:@"),
            ("applicationShouldTerminate:", (nint)(delegate* unmanaged<nint, nint, nint, nint>)&ShouldTerminate, "Q@:@"),
            ("applicationShouldHandleReopen:hasVisibleWindows:", (nint)(delegate* unmanaged<nint, nint, nint, byte, byte>)&Reopen, "B@:@B"),
            ("windowShouldClose:", (nint)(delegate* unmanaged<nint, nint, nint, byte>)&ShouldClose, "B@:@"),
            ("windowDidMove:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&WindowChanged, "v@:@"),
            ("windowDidResize:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&WindowChanged, "v@:@"),
            ("webView:startURLSchemeTask:", (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&StartTask, "v@:@@"),
            ("webView:stopURLSchemeTask:", (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&StopTask, "v@:@@"),
            ("userContentController:didReceiveScriptMessage:", (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&ScriptMessage, "v@:@@"),
            ("webView:didFinishNavigation:", (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&Finished, "v@:@@"),
            ("webViewWebContentProcessDidTerminate:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&WebProcessEnded, "v@:@"),
            ("webView:decidePolicyForNavigationAction:decisionHandler:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&DecidePolicy, "v@:@@@?"),
            ("webView:createWebViewWithConfiguration:forNavigationAction:windowFeatures:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint>)&NewWindow, "@@:@@@@"),
            ("webView:runJavaScriptAlertPanelWithMessage:initiatedByFrame:completionHandler:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, nint, void>)&Alert, "v@:@@@@?"),
            ("webView:runJavaScriptConfirmPanelWithMessage:initiatedByFrame:completionHandler:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, nint, void>)&Confirm, "v@:@@@@?"));
        Instance = ObjC.Send(ObjC.Send(cls, "alloc"), "init");
    }

    /// <summary>Lets a button or menu item run <paramref name="action"/>.</summary>
    public static void OnClick(nint control, Action action)
    {
        Actions[control] = action;
        ObjC.Send(control, "setTarget:", Instance);
        ObjC.Send(control, "setAction:", ObjC.Sel("action:"));
    }

    [UnmanagedCallersOnly]
    private static void OnAction(nint self, nint selector, nint sender)
    {
        if (Actions.TryGetValue(sender, out var action))
        {
            MainThread.Guard(action);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnTick(nint self, nint selector, nint timer) => MainThread.Guard(_app.OnEverySecond);

    [UnmanagedCallersOnly]
    private static nint ShouldTerminate(nint self, nint selector, nint sender)
    {
        MainThread.Guard(_app.Quit);
        return 2; // Later: Quit ends the process once the headphones got their settings back.
    }

    [UnmanagedCallersOnly]
    private static byte Reopen(nint self, nint selector, nint sender, byte visible)
    {
        MainThread.Guard(_app.ShowMainWindow);
        return 0;
    }

    [UnmanagedCallersOnly]
    private static byte ShouldClose(nint self, nint selector, nint window)
    {
        MainThread.Guard(() => _app.CloseWindow(window));
        return 0;
    }

    [UnmanagedCallersOnly]
    private static void WindowChanged(nint self, nint selector, nint notification) =>
        MainThread.Guard(() => _app.WindowChanged(ObjC.Send(notification, "object")));

    [UnmanagedCallersOnly]
    private static void StartTask(nint self, nint selector, nint webView, nint task) => MainThread.Guard(() => _app.Serve(task));

    [UnmanagedCallersOnly]
    private static void StopTask(nint self, nint selector, nint webView, nint task) { }

    [UnmanagedCallersOnly]
    private static void ScriptMessage(nint self, nint selector, nint controller, nint message)
    {
        string? json = ObjC.Text(ObjC.Send(message, "body"));
        MainThread.Guard(() => _app.OnWebMessage(json ?? ""));
    }

    [UnmanagedCallersOnly]
    private static void Finished(nint self, nint selector, nint webView, nint navigation) => MainThread.Guard(() => _app.PageLoaded(webView));

    [UnmanagedCallersOnly]
    private static void WebProcessEnded(nint self, nint selector, nint webView) => MainThread.Guard(() => ObjC.Send(webView, "reload"));

    [UnmanagedCallersOnly]
    private static void DecidePolicy(nint self, nint selector, nint webView, nint action, nint decision)
    {
        bool allow = MainThread.Guard(() => _app.AllowNavigation(webView, UrlOf(action)), false);
        ((delegate* unmanaged<nint, nint, void>)ObjC.BlockFunction(decision))(decision, allow ? 1 : 0);
    }

    [UnmanagedCallersOnly]
    private static nint NewWindow(nint self, nint selector, nint webView, nint configuration, nint action, nint features)
    {
        MainThread.Guard(() => _app.OpenLink(UrlOf(action)));
        return 0;
    }

    [UnmanagedCallersOnly]
    private static void Alert(nint self, nint selector, nint webView, nint message, nint frame, nint completed)
    {
        string text = ObjC.Text(message) ?? "";
        MainThread.Guard(() => _app.Ask(text, "OK"));
        ((delegate* unmanaged<nint, void>)ObjC.BlockFunction(completed))(completed);
    }

    [UnmanagedCallersOnly]
    private static void Confirm(nint self, nint selector, nint webView, nint message, nint frame, nint completed)
    {
        string text = ObjC.Text(message) ?? "";
        bool yes = MainThread.Guard(() => _app.Ask(text, "OK", EarPC.Bluetooth.UiText.T("Cancel")) == 0, false);
        ((delegate* unmanaged<nint, byte, void>)ObjC.BlockFunction(completed))(completed, yes ? (byte)1 : (byte)0);
    }

    private static string UrlOf(nint navigationAction) =>
        ObjC.Text(ObjC.Send(ObjC.Send(ObjC.Send(navigationAction, "request"), "URL"), "absoluteString")) ?? "";
}
