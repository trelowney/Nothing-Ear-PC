using System.Runtime.InteropServices;
using EarPC.Bluetooth;
using EarPC.Linux.App.Interop;
using static EarPC.Bluetooth.UiText;

namespace EarPC.Linux.App;

/// <summary>
/// Modal GTK3 device selection dialog for choosing paired/connected Nothing &amp; CMF RFCOMM devices.
/// Safely marshals creation and refresh updates onto the GTK main thread via <see cref="LinuxGtkInterop.g_idle_add"/>.
/// </summary>
internal sealed class LinuxDevicePicker : IDevicePicker
{
    private readonly Func<IntPtr> _getParentWindow;
    private readonly Func<bool> _isLightTheme;
    private readonly Action _openBluetoothSettings;
    private readonly Action<Action> _marshalToGtkThread;
    private readonly HashSet<PickerDialogSession> _activeSessions = [];

    public LinuxDevicePicker(
        Func<IntPtr> getParentWindow,
        Func<bool> isLightTheme,
        Action openBluetoothSettings,
        Action<Action> marshalToGtkThread)
    {
        _getParentWindow = getParentWindow;
        _isLightTheme = isLightTheme;
        _openBluetoothSettings = openBluetoothSettings;
        _marshalToGtkThread = marshalToGtkThread;
    }

    public Task<BluetoothDeviceChoice?> PickDeviceAsync(
        IReadOnlyList<BluetoothDeviceChoice> availableDevices,
        Func<Task<IReadOnlyList<BluetoothDeviceChoice>>> refreshAsync,
        CancellationToken cancellationToken = default)
    {
        var tcs = new TaskCompletionSource<BluetoothDeviceChoice?>(TaskCreationOptions.RunContinuationsAsynchronously);

        if (cancellationToken.CanBeCanceled)
        {
            cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        }

        _marshalToGtkThread(() =>
        {
            if (cancellationToken.IsCancellationRequested)
            {
                tcs.TrySetCanceled(cancellationToken);
                return;
            }

            try
            {
                PickerDialogSession? session = null;
                session = new PickerDialogSession(
                    _getParentWindow(),
                    _isLightTheme(),
                    availableDevices,
                    refreshAsync,
                    _openBluetoothSettings,
                    _marshalToGtkThread,
                    tcs,
                    () =>
                    {
                        if (session is not null)
                        {
                            _activeSessions.Remove(session);
                        }
                    });
                _activeSessions.Add(session);
                session.Show();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        return tcs.Task;
    }

    private sealed class PickerDialogSession
    {
        private readonly IntPtr _parentWindow;
        private readonly bool _isLight;
        private readonly Func<Task<IReadOnlyList<BluetoothDeviceChoice>>> _refreshAsync;
        private readonly Action _openBluetoothSettings;
        private readonly Action<Action> _marshalToGtk;
        private readonly TaskCompletionSource<BluetoothDeviceChoice?> _tcs;
        private readonly Action _onFinished;
        private readonly List<Delegate> _pinnedDelegates = [];
        private readonly List<IntPtr> _rowWidgets = [];

        private List<BluetoothDeviceChoice> _devices;
        private IntPtr _dialog;
        private IntPtr _listBox;
        private IntPtr _scrolled;
        private IntPtr _emptyLabel;
        private IntPtr _connectButton;
        private IntPtr _refreshButton;
        private bool _completed;

        public PickerDialogSession(
            IntPtr parentWindow,
            bool isLight,
            IReadOnlyList<BluetoothDeviceChoice> initialDevices,
            Func<Task<IReadOnlyList<BluetoothDeviceChoice>>> refreshAsync,
            Action openBluetoothSettings,
            Action<Action> marshalToGtk,
            TaskCompletionSource<BluetoothDeviceChoice?> tcs,
            Action onFinished)
        {
            _parentWindow = parentWindow;
            _isLight = isLight;
            _devices = initialDevices.ToList();
            _refreshAsync = refreshAsync;
            _openBluetoothSettings = openBluetoothSettings;
            _marshalToGtk = marshalToGtk;
            _tcs = tcs;
            _onFinished = onFinished;
        }

        public void Show()
        {
            _dialog = LinuxGtkInterop.gtk_window_new(LinuxGtkInterop.GtkWindowToplevel);
            LinuxGtkInterop.gtk_window_set_title(_dialog, "Connect Nothing / CMF Device");
            LinuxGtkInterop.gtk_window_set_default_size(_dialog, 460, 390);
            LinuxGtkInterop.gtk_window_set_resizable(_dialog, false);

            if (_parentWindow != IntPtr.Zero)
            {
                LinuxGtkInterop.gtk_window_set_transient_for(_dialog, _parentWindow);
                LinuxGtkInterop.gtk_window_set_position(_dialog, LinuxGtkInterop.GtkWindowPositionCenterOnParent);
            }
            else
            {
                LinuxGtkInterop.gtk_window_set_position(_dialog, LinuxGtkInterop.GtkWindowPositionCenter);
            }

            LinuxGtkInterop.gtk_window_set_modal(_dialog, true);

            var themeClass = _isLight ? "ear-light" : "ear-dark";
            AddCssClass(_dialog, themeClass);
            AddCssClass(_dialog, "ear-picker-window");

            var deleteCb = PinDelegate<LinuxGtkInterop.DeleteEventCallback>((_, _, _) =>
            {
                Finish(null);
                return false;
            });
            LinuxGtkInterop.g_signal_connect_data(
                _dialog,
                "delete-event",
                Marshal.GetFunctionPointerForDelegate(deleteCb),
                IntPtr.Zero,
                IntPtr.Zero,
                0);

            var root = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationVertical, 12);
            LinuxGtkInterop.gtk_widget_set_margin_start(root, 18);
            LinuxGtkInterop.gtk_widget_set_margin_end(root, 18);
            LinuxGtkInterop.gtk_widget_set_margin_top(root, 16);
            LinuxGtkInterop.gtk_widget_set_margin_bottom(root, 16);

            var heading = LinuxGtkInterop.gtk_label_new(T("Select your paired earbuds"));
            LinuxGtkInterop.gtk_label_set_xalign(heading, 0f);
            AddCssClass(heading, "ear-picker-heading");
            LinuxGtkInterop.gtk_box_pack_start(root, heading, false, false, 0);

            var subtitle = LinuxGtkInterop.gtk_label_new(
                T("Keep earbuds out of the case and connected via Linux Bluetooth Settings before connecting."));
            LinuxGtkInterop.gtk_label_set_xalign(subtitle, 0f);
            LinuxGtkInterop.gtk_label_set_line_wrap(subtitle, true);
            AddCssClass(subtitle, "ear-picker-subtitle");
            LinuxGtkInterop.gtk_box_pack_start(root, subtitle, false, false, 0);

            _scrolled = LinuxGtkInterop.gtk_scrolled_window_new(IntPtr.Zero, IntPtr.Zero);
            LinuxGtkInterop.gtk_scrolled_window_set_policy(
                _scrolled,
                LinuxGtkInterop.GtkPolicyNever,
                LinuxGtkInterop.GtkPolicyAutomatic);

            _listBox = LinuxGtkInterop.gtk_list_box_new();
            LinuxGtkInterop.gtk_list_box_set_selection_mode(_listBox, LinuxGtkInterop.GtkSelectionSingle);
            AddCssClass(_listBox, "ear-picker-list");

            var rowSelectedCb = PinDelegate<LinuxGtkInterop.RowSelectedCallback>((_, row, _) =>
            {
                LinuxGtkInterop.gtk_widget_set_sensitive(_connectButton, row != IntPtr.Zero);
            });
            LinuxGtkInterop.g_signal_connect_data(
                _listBox,
                "row-selected",
                Marshal.GetFunctionPointerForDelegate(rowSelectedCb),
                IntPtr.Zero,
                IntPtr.Zero,
                0);

            var rowActivatedCb = PinDelegate<LinuxGtkInterop.RowActivatedCallback>((_, row, _) =>
            {
                if (row == IntPtr.Zero)
                {
                    return;
                }

                var idx = LinuxGtkInterop.gtk_list_box_row_get_index(row);
                if (idx >= 0 && idx < _devices.Count)
                {
                    Finish(_devices[idx]);
                }
            });
            LinuxGtkInterop.g_signal_connect_data(
                _listBox,
                "row-activated",
                Marshal.GetFunctionPointerForDelegate(rowActivatedCb),
                IntPtr.Zero,
                IntPtr.Zero,
                0);

            LinuxGtkInterop.gtk_container_add(_scrolled, _listBox);
            LinuxGtkInterop.gtk_box_pack_start(root, _scrolled, true, true, 0);

            _emptyLabel = LinuxGtkInterop.gtk_label_new(
                T("No paired Nothing or CMF audio devices exposing RFCOMM services were found.\n" +
                "Pair your earbuds in Bluetooth Settings, take them out of the case, and click Refresh."));
            LinuxGtkInterop.gtk_label_set_line_wrap(_emptyLabel, true);
            LinuxGtkInterop.gtk_label_set_xalign(_emptyLabel, 0.5f);
            AddCssClass(_emptyLabel, "ear-picker-empty");
            LinuxGtkInterop.gtk_box_pack_start(root, _emptyLabel, true, true, 0);

            var footer = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 8);

            _refreshButton = CreateFooterButton(T("Refresh"), OnRefreshClicked);
            var btSettingsBtn = CreateFooterButton(T("Bluetooth Settings"), () => _openBluetoothSettings());
            var cancelBtn = CreateFooterButton(T("Cancel"), () => Finish(null));
            _connectButton = CreateFooterButton(T("Connect"), OnConnectClicked);
            AddCssClass(_connectButton, "ear-primary-btn");

            LinuxGtkInterop.gtk_box_pack_start(footer, _refreshButton, false, false, 0);
            LinuxGtkInterop.gtk_box_pack_start(footer, btSettingsBtn, false, false, 0);

            var spacer = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 0);
            LinuxGtkInterop.gtk_box_pack_start(footer, spacer, true, true, 0);

            LinuxGtkInterop.gtk_box_pack_start(footer, cancelBtn, false, false, 0);
            LinuxGtkInterop.gtk_box_pack_start(footer, _connectButton, false, false, 0);

            LinuxGtkInterop.gtk_box_pack_start(root, footer, false, false, 0);
            LinuxGtkInterop.gtk_container_add(_dialog, root);

            LinuxGtkInterop.gtk_widget_show_all(_dialog);
            BindDevices(_devices);
        }

        private IntPtr CreateFooterButton(string text, Action onClick)
        {
            var btn = LinuxGtkInterop.gtk_button_new_with_label(text);
            AddCssClass(btn, "ear-header-btn");

            var cb = PinDelegate<LinuxGtkInterop.ButtonClickedCallback>((_, _) => onClick());
            LinuxGtkInterop.g_signal_connect_data(
                btn,
                "clicked",
                Marshal.GetFunctionPointerForDelegate(cb),
                IntPtr.Zero,
                IntPtr.Zero,
                0);

            return btn;
        }

        private void OnConnectClicked()
        {
            var selectedRow = LinuxGtkInterop.gtk_list_box_get_selected_row(_listBox);
            if (selectedRow == IntPtr.Zero)
            {
                return;
            }

            var idx = LinuxGtkInterop.gtk_list_box_row_get_index(selectedRow);
            if (idx >= 0 && idx < _devices.Count)
            {
                Finish(_devices[idx]);
            }
        }

        private void OnRefreshClicked()
        {
            LinuxGtkInterop.gtk_widget_set_sensitive(_refreshButton, false);
            LinuxGtkInterop.gtk_button_set_label(_refreshButton, T("Scanning..."));

            _ = Task.Run(async () =>
            {
                try
                {
                    var refreshed = await _refreshAsync().ConfigureAwait(false);
                    _marshalToGtk(() =>
                    {
                        if (_completed)
                        {
                            return;
                        }

                        BindDevices(refreshed);
                        LinuxGtkInterop.gtk_button_set_label(_refreshButton, T("Refresh"));
                        LinuxGtkInterop.gtk_widget_set_sensitive(_refreshButton, true);
                    });
                }
                catch
                {
                    _marshalToGtk(() =>
                    {
                        if (_completed)
                        {
                            return;
                        }

                        LinuxGtkInterop.gtk_button_set_label(_refreshButton, T("Refresh"));
                        LinuxGtkInterop.gtk_widget_set_sensitive(_refreshButton, true);
                    });
                }
            });
        }

        private void BindDevices(IReadOnlyList<BluetoothDeviceChoice> devices)
        {
            _devices = devices.ToList();

            foreach (var oldRow in _rowWidgets)
            {
                LinuxGtkInterop.gtk_container_remove(_listBox, oldRow);
            }
            _rowWidgets.Clear();

            var hasDevices = _devices.Count > 0;
            if (!hasDevices)
            {
                LinuxGtkInterop.gtk_widget_hide(_scrolled);
                LinuxGtkInterop.gtk_widget_show(_emptyLabel);
                LinuxGtkInterop.gtk_widget_set_sensitive(_connectButton, false);
                return;
            }

            LinuxGtkInterop.gtk_widget_hide(_emptyLabel);
            LinuxGtkInterop.gtk_widget_show(_scrolled);

            IntPtr firstRow = IntPtr.Zero;
            foreach (var choice in _devices)
            {
                var row = LinuxGtkInterop.gtk_list_box_row_new();
                var rowBox = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 10);
                LinuxGtkInterop.gtk_widget_set_margin_start(rowBox, 10);
                LinuxGtkInterop.gtk_widget_set_margin_end(rowBox, 10);
                LinuxGtkInterop.gtk_widget_set_margin_top(rowBox, 8);
                LinuxGtkInterop.gtk_widget_set_margin_bottom(rowBox, 8);

                var infoBox = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationVertical, 2);
                var nameLabel = LinuxGtkInterop.gtk_label_new(choice.DeviceName);
                LinuxGtkInterop.gtk_label_set_xalign(nameLabel, 0f);
                AddCssClass(nameLabel, "ear-picker-name");

                var detailLabel = LinuxGtkInterop.gtk_label_new(
                    $"{choice.BluetoothAddress} · {choice.Ports.Count} RFCOMM endpoint{(choice.Ports.Count == 1 ? "" : "s")}");
                LinuxGtkInterop.gtk_label_set_xalign(detailLabel, 0f);
                AddCssClass(detailLabel, "ear-picker-detail");

                LinuxGtkInterop.gtk_box_pack_start(infoBox, nameLabel, false, false, 0);
                LinuxGtkInterop.gtk_box_pack_start(infoBox, detailLabel, false, false, 0);
                LinuxGtkInterop.gtk_box_pack_start(rowBox, infoBox, true, true, 0);

                var statusBadge = LinuxGtkInterop.gtk_label_new(choice.IsConnected ? "Connected" : "Paired");
                AddCssClass(statusBadge, choice.IsConnected ? "ear-status-connected" : "ear-status-paired");
                LinuxGtkInterop.gtk_box_pack_start(rowBox, statusBadge, false, false, 0);

                LinuxGtkInterop.gtk_container_add(row, rowBox);
                LinuxGtkInterop.gtk_container_add(_listBox, row);
                LinuxGtkInterop.gtk_widget_show_all(row);
                _rowWidgets.Add(row);

                if (firstRow == IntPtr.Zero)
                {
                    firstRow = row;
                }
            }

            if (firstRow != IntPtr.Zero)
            {
                LinuxGtkInterop.gtk_list_box_select_row(_listBox, firstRow);
                LinuxGtkInterop.gtk_widget_set_sensitive(_connectButton, true);
            }
        }

        private void Finish(BluetoothDeviceChoice? choice)
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            _tcs.TrySetResult(choice);

            if (_dialog != IntPtr.Zero)
            {
                var dlg = _dialog;
                _dialog = IntPtr.Zero;
                LinuxGtkInterop.gtk_widget_destroy(dlg);
            }
            _onFinished();
        }

        private TDelegate PinDelegate<TDelegate>(TDelegate del) where TDelegate : Delegate
        {
            _pinnedDelegates.Add(del);
            return del;
        }

        private static void AddCssClass(IntPtr widget, string className)
        {
            var context = LinuxGtkInterop.gtk_widget_get_style_context(widget);
            if (context != IntPtr.Zero)
            {
                LinuxGtkInterop.gtk_style_context_add_class(context, className);
            }
        }
    }
}
