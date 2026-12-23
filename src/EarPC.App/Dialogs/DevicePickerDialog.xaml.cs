using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using EarPC.App.Interop;
using EarPC.Bluetooth;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace EarPC.App.Dialogs;

public partial class DevicePickerDialog : Window
{
    private readonly Func<Task<IReadOnlyList<BluetoothDeviceChoice>>> _refreshAsync;

    public BluetoothDeviceChoice? SelectedDevice { get; private set; }

    public DevicePickerDialog(
        IReadOnlyList<BluetoothDeviceChoice> initialDevices,
        Func<Task<IReadOnlyList<BluetoothDeviceChoice>>> refreshAsync)
    {
        _refreshAsync = refreshAsync;
        InitializeComponent();

        SourceInitialized += (_, _) => NativeWindowChrome.ApplyThemeFrame(this, System.Windows.Application.Current?.Resources["ThemeWindowBgBrush"] is SolidColorBrush b && b.Color.R > 200);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && ConnectButton.IsEnabled)
            {
                ConnectButton_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                CancelButton_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is FrameworkElement)
            {
                try { DragMove(); } catch { }
            }
        };

        BindDevices(initialDevices);
    }

    private void BindDevices(IReadOnlyList<BluetoothDeviceChoice> devices)
    {
        var items = devices.Select(d => new DeviceItemViewModel(d)).ToList();
        DevicesListBox.ItemsSource = items;

        bool hasDevices = items.Count > 0;
        DevicesListBox.Visibility = hasDevices ? Visibility.Visible : Visibility.Collapsed;
        EmptyStatePanel.Visibility = hasDevices ? Visibility.Collapsed : Visibility.Visible;

        if (hasDevices)
        {
            DevicesListBox.SelectedIndex = 0;
        }
        ConnectButton.IsEnabled = DevicesListBox.SelectedItem is DeviceItemViewModel;
    }

    private void DevicesListBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        ConnectButton.IsEnabled = DevicesListBox.SelectedItem is DeviceItemViewModel;
    }

    private void DevicesListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DevicesListBox.SelectedItem is DeviceItemViewModel vm)
        {
            SelectedDevice = vm.Choice;
            DialogResult = true;
            Close();
        }
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshButton.IsEnabled = false;
        RefreshButton.Content = UiText.T("Scanning...");
        try
        {
            IReadOnlyList<BluetoothDeviceChoice> refreshed = await _refreshAsync();
            BindDevices(refreshed);
        }
        finally
        {
            RefreshButton.Content = UiText.T("Refresh");
            RefreshButton.IsEnabled = true;
        }
    }

    private void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (DevicesListBox.SelectedItem is DeviceItemViewModel vm)
        {
            SelectedDevice = vm.Choice;
            DialogResult = true;
            Close();
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        SelectedDevice = null;
        DialogResult = false;
        Close();
    }

    private void OpenBluetoothSettings_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true });
    }

    private sealed class DeviceItemViewModel
    {
        private static readonly Brush ConnectedBg = new SolidColorBrush(Color.FromArgb(40, 34, 197, 94));
        private static readonly Brush ConnectedFg = new SolidColorBrush(Color.FromRgb(74, 222, 128));
        private static readonly Brush PairedBg = new SolidColorBrush(Color.FromArgb(35, 161, 161, 170));
        private static readonly Brush PairedFg = new SolidColorBrush(Color.FromRgb(161, 161, 170));

        public DeviceItemViewModel(BluetoothDeviceChoice choice)
        {
            Choice = choice;
        }

        public BluetoothDeviceChoice Choice { get; }
        public string DeviceName => Choice.DeviceName;
        public string BluetoothAddress => Choice.BluetoothAddress;
        public string StatusLabel => Choice.IsConnected ? UiText.T("CONNECTED") : UiText.T("PAIRED");
        public Brush StatusBackground => Choice.IsConnected ? ConnectedBg : PairedBg;
        public Brush StatusForeground => Choice.IsConnected ? ConnectedFg : PairedFg;
    }
}
