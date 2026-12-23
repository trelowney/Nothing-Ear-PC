using System.Runtime.InteropServices;

namespace EarPC.Linux.App.Interop;

/// <summary>
/// Direct P/Invoke bindings for GTK3, GLib/GObject/GIO, GdkPixbuf, and WebKitGTK (4.1 with 4.0 fallback).
/// All callback delegates passed to native signals or timers must be rooted by the caller.
/// </summary>
internal static class LinuxGtkInterop
{
    private const string GtkLib = "gtk3";
    private const string GdkLib = "gdk3";
    private const string GdkPixbufLib = "gdk_pixbuf";
    private const string GLibLib = "glib";
    private const string GObjectLib = "gobject";
    private const string GioLib = "gio";
    private const string WebKitLib = "webkit2gtk";
    private const string JscLib = "javascriptcoregtk";

    private static readonly object ResolverLock = new();
    private static bool _resolverInitialized;
    private static bool _usingWebKit41 = true;

    public const int GtkWindowToplevel = 0;
    public const int GtkWindowPositionCenter = 1;
    public const int GtkWindowPositionCenterOnParent = 4;
    public const int GtkOrientationHorizontal = 0;
    public const int GtkOrientationVertical = 1;
    public const int GtkSelectionSingle = 1;
    public const int GtkPolicyAutomatic = 1;
    public const int GtkPolicyNever = 2;
    public const int GtkStyleProviderPriorityApplication = 600;
    public const int GtkAlignFill = 0;
    public const int GtkAlignStart = 1;
    public const int GtkAlignEnd = 2;
    public const int GtkAlignCenter = 3;
    public const int GtkDialogModal = 1;
    public const int GtkMessageInfo = 0;
    public const int GtkButtonsOk = 1;
    public const int GtkButtonsYesNo = 4;
    public const int GtkResponseAccept = -3;
    public const int GtkResponseYes = -8;
    public const uint GdkWindowStateIconified = 1 << 1;
    public const uint GdkEventWindowStateMaskChanged = 1 << 1;

    public const int GdkInterpBilinear = 2;

    public const int WebKitUserContentInjectAllFrames = 0;
    public const int WebKitUserScriptInjectAtDocumentStart = 0;
    public const int WebKitHardwareAccelerationPolicyNever = 2;

    public const int WebKitLoadFinished = 3;
    public const int WebKitPolicyDecisionTypeNavigationAction = 0;
    public const int WebKitPolicyDecisionTypeNewWindowAction = 1;

    // ---------------------------------------------------------------------
    // Unmanaged callback delegate types (explicit Cdecl on Linux)
    // ---------------------------------------------------------------------

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void DestroyCallback(IntPtr widget, IntPtr userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool DeleteEventCallback(IntPtr widget, IntPtr gdkEvent, IntPtr userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool FocusOutEventCallback(IntPtr widget, IntPtr gdkEvent, IntPtr userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool WindowStateEventCallback(IntPtr widget, IntPtr gdkEventWindowState, IntPtr userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void ToggledCallback(IntPtr toggleButton, IntPtr userData);

    [StructLayout(LayoutKind.Sequential)]
    public struct GdkRectangle
    {
        public int X;
        public int Y;
        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GdkEventWindowState
    {
        public int Type;
        public IntPtr Window;
        public sbyte SendEvent;
        public uint ChangedMask;
        public uint NewWindowState;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RowSelectedCallback(IntPtr box, IntPtr row, IntPtr userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RowActivatedCallback(IntPtr box, IntPtr row, IntPtr userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void ButtonClickedCallback(IntPtr button, IntPtr userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int SourceFunc(IntPtr userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void UriSchemeRequestCallback(IntPtr request, IntPtr userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void ScriptMessageReceivedCallback(IntPtr manager, IntPtr jsResult, IntPtr userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void LoadChangedCallback(IntPtr webView, int loadEvent, IntPtr userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool DecidePolicyCallback(IntPtr webView, IntPtr decision, int decisionType, IntPtr userData);

    public static void EnsureInitialized()
    {
        lock (ResolverLock)
        {
            if (_resolverInitialized)
            {
                return;
            }

            NativeLibrary.SetDllImportResolver(typeof(LinuxGtkInterop).Assembly, ResolveNativeLibrary);
            _resolverInitialized = true;
        }
    }

    public static bool IsWebKit41Active
    {
        get
        {
            ProbeWebKitVersion();
            return _usingWebKit41;
        }
    }

    private static void ProbeWebKitVersion()
    {
        if (NativeLibrary.TryLoad("libwebkit2gtk-4.1.so.0", out var handle41))
        {
            NativeLibrary.Free(handle41);
            _usingWebKit41 = true;
            return;
        }

        if (NativeLibrary.TryLoad("libwebkit2gtk-4.0.so.37", out var handle40))
        {
            NativeLibrary.Free(handle40);
            _usingWebKit41 = false;
        }
    }

    private static IntPtr ResolveNativeLibrary(string libraryName, System.Reflection.Assembly assembly, DllImportSearchPath? searchPath)
    {
        return libraryName switch
        {
            GtkLib => TryLoadAny("libgtk-3.so.0", "libgtk-3.so") ?? ThrowMissing(libraryName, "libgtk-3-0 / gtk3"),
            GdkLib => TryLoadAny("libgdk-3.so.0", "libgdk-3.so") ?? ThrowMissing(libraryName, "libgtk-3-0 / gtk3"),
            GdkPixbufLib => TryLoadAny("libgdk_pixbuf-2.0.so.0", "libgdk_pixbuf-2.0.so") ?? ThrowMissing(libraryName, "libgdk-pixbuf-2.0-0 / gdk-pixbuf2"),
            GLibLib => TryLoadAny("libglib-2.0.so.0", "libglib-2.0.so") ?? ThrowMissing(libraryName, "libglib2.0-0 / glib2"),
            GObjectLib => TryLoadAny("libgobject-2.0.so.0", "libgobject-2.0.so") ?? ThrowMissing(libraryName, "libglib2.0-0 / glib2"),
            GioLib => TryLoadAny("libgio-2.0.so.0", "libgio-2.0.so") ?? ThrowMissing(libraryName, "libglib2.0-0 / glib2"),
            WebKitLib => ResolveWebKit(),
            JscLib => ResolveJavaScriptCore(),
            _ => IntPtr.Zero
        };
    }

    private static IntPtr ResolveWebKit()
    {
        if (NativeLibrary.TryLoad("libwebkit2gtk-4.1.so.0", out var h41))
        {
            _usingWebKit41 = true;
            return h41;
        }

        if (NativeLibrary.TryLoad("libwebkit2gtk-4.0.so.37", out var h40))
        {
            _usingWebKit41 = false;
            return h40;
        }

        return ThrowMissing(
            "webkit2gtk",
            "libwebkit2gtk-4.1-0 (Ubuntu/Debian), webkit2gtk4.1 (Fedora), or webkit2gtk-4.1 (Arch)");
    }

    private static IntPtr ResolveJavaScriptCore()
    {
        if (_usingWebKit41 && NativeLibrary.TryLoad("libjavascriptcoregtk-4.1.so.0", out var j41))
        {
            return j41;
        }

        if (NativeLibrary.TryLoad("libjavascriptcoregtk-4.0.so.18", out var j40))
        {
            return j40;
        }

        if (NativeLibrary.TryLoad("libjavascriptcoregtk-4.1.so.0", out var fallback41))
        {
            return fallback41;
        }

        return ThrowMissing(
            "javascriptcoregtk",
            "libjavascriptcoregtk-4.1-0 (Ubuntu/Debian) or libwebkit2gtk-4.1-0");
    }

    private static IntPtr? TryLoadAny(params string[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (NativeLibrary.TryLoad(candidate, out var handle))
            {
                return handle;
            }
        }

        return null;
    }

    private static IntPtr ThrowMissing(string logicalName, string packageHint)
    {
        throw new DllNotFoundException(
            $"Unable to load native Linux library '{logicalName}'. Install {packageHint} for your distribution.");
    }

    private static IntPtr? _gFreeExport;

    public static IntPtr GetGFreePointer()
    {
        if (_gFreeExport is { } cached && cached != IntPtr.Zero)
        {
            return cached;
        }

        if (NativeLibrary.TryLoad("libglib-2.0.so.0", out var glib) ||
            NativeLibrary.TryLoad("libglib-2.0.so", out glib))
        {
            var ptr = NativeLibrary.GetExport(glib, "g_free");
            _gFreeExport = ptr;
            return ptr;
        }

        return IntPtr.Zero;
    }

    // ---------------------------------------------------------------------
    // GLib / GObject / GIO
    // ---------------------------------------------------------------------

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_get_size(IntPtr window, out int width, out int height);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_get_position(IntPtr window, out int x, out int y);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool gtk_window_is_maximized(IntPtr window);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_maximize(IntPtr window);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_resize(IntPtr window, int width, int height);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool gtk_widget_get_visible(IntPtr widget);

    [DllImport(GdkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int gdk_display_get_n_monitors(IntPtr display);

    [DllImport(GdkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gdk_display_get_monitor(IntPtr display, int index);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_settings_get_default();

    [DllImport(GObjectLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_object_get_property(IntPtr obj, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, IntPtr value);

    [DllImport(GObjectLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_value_get_string(IntPtr value);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_file_chooser_native_new([MarshalAs(UnmanagedType.LPUTF8Str)] string title, IntPtr parent, int action, IntPtr accept, IntPtr cancel);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int gtk_native_dialog_run(IntPtr dialog);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_file_chooser_get_filename(IntPtr chooser);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_file_chooser_set_current_name(IntPtr chooser, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_file_chooser_set_do_overwrite_confirmation(IntPtr chooser, int confirm);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_settings_get_all_features();

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern nuint webkit_feature_list_get_length(IntPtr list);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_feature_list_get(IntPtr list, nuint index);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_feature_list_unref(IntPtr list);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_feature_get_identifier(IntPtr feature);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_settings_set_feature_enabled(IntPtr settings, IntPtr feature, int enabled);

    /// <summary>Text of a message a page sent, or null.</summary>
    public static string? ReadScriptMessage(IntPtr jsResult)
    {
        var value = webkit_javascript_result_get_js_value(jsResult);
        var text = value == IntPtr.Zero ? IntPtr.Zero : jsc_value_to_string(value);
        if (text == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            return Marshal.PtrToStringUTF8(text);
        }
        finally
        {
            g_free(text);
        }
    }

    /// <summary>
    /// The page keeps talking to the headphones while the window is hidden. WebKit would slow its timers down there
    /// and the tray panel would show old values. Older WebKitGTK versions have no such switch.
    /// </summary>
    public static void KeepTimersRunningWhileHidden(IntPtr settings)
    {
        try
        {
            var list = webkit_settings_get_all_features();
            for (nuint i = 0; i < webkit_feature_list_get_length(list); i++)
            {
                var feature = webkit_feature_list_get(list, i);
                if (Marshal.PtrToStringUTF8(webkit_feature_get_identifier(feature)) is
                    "HiddenPageDOMTimerThrottlingEnabled" or "HiddenPageDOMTimerThrottlingAutoIncreases" or "PageVisibilityBasedProcessSuppressionEnabled")
                {
                    webkit_settings_set_feature_enabled(settings, feature, 0);
                }
            }
            webkit_feature_list_unref(list);
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    [DllImport(GLibLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_malloc(nuint nBytes);

    [DllImport(GLibLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_free(IntPtr mem);

    [DllImport(GLibLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint g_idle_add(SourceFunc function, IntPtr data);

    [DllImport(GLibLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint g_timeout_add(uint intervalMs, SourceFunc function, IntPtr data);

    [DllImport(GLibLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint g_quark_from_string([MarshalAs(UnmanagedType.LPUTF8Str)] string str);

    [DllImport(GLibLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_error_new_literal(uint domain, int code, [MarshalAs(UnmanagedType.LPUTF8Str)] string message);

    [DllImport(GLibLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_error_free(IntPtr error);

    [DllImport(GObjectLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern ulong g_signal_connect_data(
        IntPtr instance,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string detailedSignal,
        IntPtr cHandler,
        IntPtr data,
        IntPtr destroyData,
        int connectFlags);

    [DllImport(GObjectLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_object_ref(IntPtr obj);

    [DllImport(GObjectLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_object_unref(IntPtr obj);

    [DllImport(GObjectLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_object_new_with_properties(
        nuint objectType,
        uint nProperties,
        IntPtr[] names,
        IntPtr values);

    [DllImport(GObjectLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_value_init(IntPtr value, nuint gType);

    [DllImport(GObjectLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_value_set_string(IntPtr value, [MarshalAs(UnmanagedType.LPUTF8Str)] string vString);

    [DllImport(GObjectLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_value_unset(IntPtr value);

    [DllImport(GioLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_memory_input_stream_new_from_data(IntPtr data, nint len, IntPtr destroyNotify);

    // ---------------------------------------------------------------------
    // GTK3 & GDK3 & GdkPixbuf
    // ---------------------------------------------------------------------

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool gtk_init_check(ref int argc, ref IntPtr argv);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_main();

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_main_quit();

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_window_new(int type);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_title(IntPtr window, [MarshalAs(UnmanagedType.LPUTF8Str)] string title);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_default_size(IntPtr window, int width, int height);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_position(IntPtr window, int position);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_titlebar(IntPtr window, IntPtr titlebar);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_icon(IntPtr window, IntPtr iconPixbuf);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_set_size_request(IntPtr widget, int width, int height);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_show_all(IntPtr widget);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_show(IntPtr widget);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_hide(IntPtr widget);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_destroy(IntPtr widget);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_set_sensitive(IntPtr widget, [MarshalAs(UnmanagedType.I1)] bool sensitive);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_set_margin_start(IntPtr widget, int margin);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_set_margin_end(IntPtr widget, int margin);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_set_margin_top(IntPtr widget, int margin);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_set_margin_bottom(IntPtr widget, int margin);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_set_halign(IntPtr widget, int align);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_set_valign(IntPtr widget, int align);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_transient_for(IntPtr window, IntPtr parent);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_modal(IntPtr window, [MarshalAs(UnmanagedType.I1)] bool modal);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_resizable(IntPtr window, [MarshalAs(UnmanagedType.I1)] bool resizable);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_container_remove(IntPtr container, IntPtr widget);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_label_set_xalign(IntPtr label, float xalign);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_label_set_line_wrap(IntPtr label, [MarshalAs(UnmanagedType.I1)] bool wrap);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_scrolled_window_new(IntPtr hadjustment, IntPtr vadjustment);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_scrolled_window_set_policy(IntPtr scrolledWindow, int hscrollbarPolicy, int vscrollbarPolicy);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_list_box_new();

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_list_box_set_selection_mode(IntPtr box, int mode);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_list_box_select_row(IntPtr box, IntPtr row);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_list_box_get_selected_row(IntPtr box);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_list_box_row_new();

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int gtk_list_box_row_get_index(IntPtr row);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_present(IntPtr window);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_move(IntPtr window, int x, int y);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_decorated(IntPtr window, [MarshalAs(UnmanagedType.I1)] bool setting);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_skip_taskbar_hint(IntPtr window, [MarshalAs(UnmanagedType.I1)] bool setting);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_skip_pager_hint(IntPtr window, [MarshalAs(UnmanagedType.I1)] bool setting);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_keep_above(IntPtr window, [MarshalAs(UnmanagedType.I1)] bool setting);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_check_button_new_with_label([MarshalAs(UnmanagedType.LPUTF8Str)] string label);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_radio_button_new_with_label_from_widget(IntPtr radioGroupMember, [MarshalAs(UnmanagedType.LPUTF8Str)] string label);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool gtk_toggle_button_get_active(IntPtr toggleButton);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_toggle_button_set_active(IntPtr toggleButton, [MarshalAs(UnmanagedType.I1)] bool isActive);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_set_opacity(IntPtr widget, double opacity);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_scale_new_with_range(int orientation, double min, double max, double step);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_scale_set_draw_value(IntPtr scale, bool drawValue);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_range_set_increments(IntPtr range, double step, double page);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern double gtk_range_get_value(IntPtr range);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_range_set_value(IntPtr range, double value);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_progress_bar_new();

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_progress_bar_set_fraction(IntPtr pbar, double fraction);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_separator_new(int orientation);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_text_view_new();

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_text_view_set_editable(IntPtr textView, [MarshalAs(UnmanagedType.I1)] bool setting);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_text_view_set_monospace(IntPtr textView, [MarshalAs(UnmanagedType.I1)] bool monospace);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_text_view_get_buffer(IntPtr textView);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_text_buffer_set_text(IntPtr buffer, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, int len);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_switch_new();

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_switch_set_active(IntPtr sw, [MarshalAs(UnmanagedType.I1)] bool isActive);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool gtk_switch_get_active(IntPtr sw);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_combo_box_text_new();

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_combo_box_text_append(
        IntPtr comboBox,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string id,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string text);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool gtk_combo_box_set_active_id(
        IntPtr comboBox,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string activeId);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_combo_box_get_active_id(IntPtr comboBox);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_list_box_insert(IntPtr listBox, IntPtr child, int position);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_clipboard_get(IntPtr selection);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_clipboard_set_text(IntPtr clipboard, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, int len);

    [DllImport(GdkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gdk_atom_intern([MarshalAs(UnmanagedType.LPUTF8Str)] string atomName, [MarshalAs(UnmanagedType.I1)] bool onlyIfExists);

    [DllImport(GdkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int gdk_event_get_keyval(IntPtr gdkEvent, out uint keyval);

    [DllImport(GdkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gdk_display_get_default();

    [DllImport(GdkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gdk_display_get_default_seat(IntPtr display);

    [DllImport(GdkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gdk_seat_get_pointer(IntPtr seat);

    [DllImport(GdkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gdk_device_get_position(IntPtr device, out IntPtr screen, out int x, out int y);

    [DllImport(GdkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gdk_display_get_monitor_at_point(IntPtr display, int x, int y);

    [DllImport(GdkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gdk_display_get_primary_monitor(IntPtr display);

    [DllImport(GdkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gdk_monitor_get_workarea(IntPtr monitor, out GdkRectangle workarea);

    [DllImport(GdkPixbufLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gdk_pixbuf_get_pixels(IntPtr pixbuf);

    [DllImport(GdkPixbufLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int gdk_pixbuf_get_width(IntPtr pixbuf);

    [DllImport(GdkPixbufLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int gdk_pixbuf_get_height(IntPtr pixbuf);

    [DllImport(GdkPixbufLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int gdk_pixbuf_get_rowstride(IntPtr pixbuf);

    [DllImport(GdkPixbufLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int gdk_pixbuf_get_n_channels(IntPtr pixbuf);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_set_tooltip_text(IntPtr widget, [MarshalAs(UnmanagedType.LPUTF8Str)] string text);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_widget_get_style_context(IntPtr widget);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_style_context_add_class(IntPtr context, [MarshalAs(UnmanagedType.LPUTF8Str)] string className);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_style_context_remove_class(IntPtr context, [MarshalAs(UnmanagedType.LPUTF8Str)] string className);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_box_new(int orientation, int spacing);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_box_pack_start(IntPtr box, IntPtr child, [MarshalAs(UnmanagedType.I1)] bool expand, [MarshalAs(UnmanagedType.I1)] bool fill, uint padding);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_container_add(IntPtr container, IntPtr widget);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_header_bar_new();

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_header_bar_set_show_close_button(IntPtr bar, [MarshalAs(UnmanagedType.I1)] bool setting);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_header_bar_pack_start(IntPtr bar, IntPtr child);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_header_bar_pack_end(IntPtr bar, IntPtr child);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_header_bar_set_custom_title(IntPtr bar, IntPtr titleWidget);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_label_new([MarshalAs(UnmanagedType.LPUTF8Str)] string str);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_label_set_text(IntPtr label, [MarshalAs(UnmanagedType.LPUTF8Str)] string str);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_button_new_with_label([MarshalAs(UnmanagedType.LPUTF8Str)] string label);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_button_set_label(IntPtr button, [MarshalAs(UnmanagedType.LPUTF8Str)] string label);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_image_new_from_pixbuf(IntPtr pixbuf);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_image_set_from_pixbuf(IntPtr image, IntPtr pixbuf);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_css_provider_new();

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool gtk_css_provider_load_from_data(
        IntPtr provider,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string data,
        nint length,
        out IntPtr error);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_style_context_add_provider_for_screen(IntPtr screen, IntPtr provider, uint priority);

    [DllImport(GdkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gdk_screen_get_default();

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_message_dialog_new(
        IntPtr parent,
        int flags,
        int type,
        int buttons,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string messageFormat,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string arg);

    [DllImport(GtkLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int gtk_dialog_run(IntPtr dialog);

    [DllImport(GdkPixbufLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gdk_pixbuf_loader_new();

    [DllImport(GdkPixbufLib, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool gdk_pixbuf_loader_write(IntPtr loader, byte[] buf, nuint count, out IntPtr error);

    [DllImport(GdkPixbufLib, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool gdk_pixbuf_loader_close(IntPtr loader, out IntPtr error);

    [DllImport(GdkPixbufLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gdk_pixbuf_loader_get_pixbuf(IntPtr loader);

    [DllImport(GdkPixbufLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gdk_pixbuf_scale_simple(IntPtr src, int destWidth, int destHeight, int interpType);

    // ---------------------------------------------------------------------
    // WebKitGTK 4.1 / 4.0 & JavaScriptCore
    // ---------------------------------------------------------------------

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern nuint webkit_website_data_manager_get_type();

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_website_data_manager_new_ephemeral();

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_web_context_new_with_website_data_manager(IntPtr manager);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_web_context_new_ephemeral();

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_web_context_register_uri_scheme(
        IntPtr context,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string scheme,
        UriSchemeRequestCallback callback,
        IntPtr userData,
        IntPtr destroyNotify);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_web_context_get_security_manager(IntPtr context);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_security_manager_register_uri_scheme_as_secure(
        IntPtr securityManager,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string scheme);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_security_manager_register_uri_scheme_as_cors_enabled(
        IntPtr securityManager,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string scheme);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_uri_scheme_request_get_uri(IntPtr request);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_uri_scheme_request_finish(
        IntPtr request,
        IntPtr stream,
        long streamLength,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string contentType);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_uri_scheme_request_finish_error(IntPtr request, IntPtr error);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_web_view_new_with_context(IntPtr context);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_web_view_get_user_content_manager(IntPtr webView);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_web_view_get_settings(IntPtr webView);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_settings_set_enable_developer_extras(
        IntPtr settings,
        [MarshalAs(UnmanagedType.I1)] bool enabled);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_settings_set_hardware_acceleration_policy(
        IntPtr settings,
        int policy);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_web_view_get_inspector(IntPtr webView);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_web_inspector_show(IntPtr inspector);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_web_view_get_uri(IntPtr webView);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_web_view_load_uri(
        IntPtr webView,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string uri);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_web_view_reload(IntPtr webView);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_web_view_run_javascript(
        IntPtr webView,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string script,
        IntPtr cancellable,
        IntPtr callback,
        IntPtr userData);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool webkit_user_content_manager_register_script_message_handler(
        IntPtr manager,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_user_script_new(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        int injectedFrames,
        int injectionTime,
        IntPtr allowList,
        IntPtr blockList);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_user_content_manager_add_script(IntPtr manager, IntPtr script);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_user_script_unref(IntPtr script);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_javascript_result_get_js_value(IntPtr jsResult);

    [DllImport(JscLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr jsc_value_to_string(IntPtr value);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_navigation_policy_decision_get_navigation_action(IntPtr decision);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_navigation_action_get_request(IntPtr action);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_uri_request_get_uri(IntPtr request);

    [DllImport(WebKitLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_policy_decision_ignore(IntPtr decision);
}
