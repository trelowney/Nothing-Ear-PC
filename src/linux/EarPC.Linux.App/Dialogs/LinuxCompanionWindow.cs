using System.Runtime.InteropServices;
using EarPC.Linux.App.Interop;
using EarPC.Linux.Core;

namespace EarPC.Linux.App.Dialogs;

/// <summary>Window with one view of the shared companion page. The page is closed together with the window.</summary>
internal sealed class LinuxCompanionWindow
{
    private readonly List<Delegate> _pinned = [];
    private readonly Action _closed;
    private IntPtr _window;
    private IntPtr _webView;

    public LinuxCompanionWindow(
        IntPtr parent, IntPtr webContext, string view, string title, string bootstrapScript, bool light,
        bool softwareRendering, Action<string> onMessage, Action closed)
    {
        _closed = closed;
        _window = LinuxGtkInterop.gtk_window_new(LinuxGtkInterop.GtkWindowToplevel);
        LinuxGtkInterop.gtk_window_set_title(_window, title);
        LinuxGtkInterop.gtk_window_set_default_size(_window, 860, 640);
        LinuxGtkInterop.gtk_window_set_transient_for(_window, parent);
        LinuxGtkInterop.gtk_window_set_modal(_window, true);
        LinuxGtkInterop.gtk_window_set_position(_window, LinuxGtkInterop.GtkWindowPositionCenterOnParent);
        ApplyTheme(light);

        _webView = LinuxGtkInterop.webkit_web_view_new_with_context(webContext);
        if (softwareRendering)
        {
            LinuxGtkInterop.webkit_settings_set_hardware_acceleration_policy(
                LinuxGtkInterop.webkit_web_view_get_settings(_webView), LinuxGtkInterop.WebKitHardwareAccelerationPolicyNever);
        }
        var content = LinuxGtkInterop.webkit_web_view_get_user_content_manager(_webView);
        var script = LinuxGtkInterop.webkit_user_script_new(
            bootstrapScript, LinuxGtkInterop.WebKitUserContentInjectAllFrames,
            LinuxGtkInterop.WebKitUserScriptInjectAtDocumentStart, IntPtr.Zero, IntPtr.Zero);
        LinuxGtkInterop.webkit_user_content_manager_add_script(content, script);
        LinuxGtkInterop.webkit_user_script_unref(script);
        LinuxGtkInterop.webkit_user_content_manager_register_script_message_handler(content, "earHost");
        Connect(content, "script-message-received::earHost", new LinuxGtkInterop.ScriptMessageReceivedCallback((_, result, _) =>
        {
            if (LinuxGtkInterop.ReadScriptMessage(result) is { Length: > 0 } json)
            {
                onMessage(json);
            }
        }));
        Connect(_window, "delete-event", new LinuxGtkInterop.DeleteEventCallback((_, _, _) =>
        {
            Close();
            return true;
        }));

        LinuxGtkInterop.gtk_container_add(_window, _webView);
        LinuxGtkInterop.gtk_widget_show_all(_window);
        LinuxGtkInterop.webkit_web_view_load_uri(_webView, $"{LinuxVirtualAssetRouter.CustomOrigin}/companion.html#{view}");
    }

    public IntPtr Handle => _window;

    public void RunScript(string script)
    {
        if (_webView != IntPtr.Zero)
        {
            LinuxGtkInterop.webkit_web_view_run_javascript(_webView, script, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        }
    }

    public void ApplyTheme(bool light)
    {
        var context = LinuxGtkInterop.gtk_widget_get_style_context(_window);
        LinuxGtkInterop.gtk_style_context_remove_class(context, light ? "ear-dark" : "ear-light");
        LinuxGtkInterop.gtk_style_context_add_class(context, light ? "ear-light" : "ear-dark");
        RunScript($"window.earDesktop?.applyTheme('{(light ? "light" : "dark")}');");
    }

    public void Present() => LinuxGtkInterop.gtk_window_present(_window);

    public void Close()
    {
        if (_window == IntPtr.Zero)
        {
            return;
        }
        IntPtr window = _window;
        _window = _webView = IntPtr.Zero;
        LinuxGtkInterop.gtk_widget_destroy(window);
        _closed();
    }

    private void Connect(IntPtr target, string signal, Delegate handler)
    {
        _pinned.Add(handler);
        LinuxGtkInterop.g_signal_connect_data(
            target, signal, Marshal.GetFunctionPointerForDelegate(handler), IntPtr.Zero, IntPtr.Zero, 0);
    }
}
