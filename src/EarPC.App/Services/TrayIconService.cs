using System.Drawing;
using System.Windows.Forms;
using EarPC.Bluetooth;

namespace EarPC.App.Services;

internal sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _statusItem;
    private readonly Icon _darkIcon;
    private readonly Icon _lightIcon;
    private readonly ThemedMenuRenderer _darkRenderer = new(isLight: false);
    private readonly ThemedMenuRenderer _lightRenderer = new(isLight: true);

    public event Action? FlyoutToggleRequested;
    public event Action? ShowRequested;
    public event Action? BluetoothSettingsRequested;
    public event Action? ExitRequested;

    public TrayIconService(bool initialIsLight = false)
    {
        _darkIcon = AppThemeService.CreateTrayIconFromEmbeddedPng("dark_mode.png") ?? (Icon)SystemIcons.Application.Clone();
        _lightIcon = AppThemeService.CreateTrayIconFromEmbeddedPng("light_mode.png") ?? (Icon)_darkIcon.Clone();

        _statusItem = new ToolStripMenuItem(LocalizationService.Get("tray_disconnected", UiText.LanguageSetting))
        {
            Enabled = false
        };

        _menu = new ContextMenuStrip
        {
            ShowImageMargin = false
        };

        var showItem = new ToolStripMenuItem(LocalizationService.Get("tray_show_app", UiText.LanguageSetting));
        showItem.Click += (_, _) => ShowRequested?.Invoke();

        var btItem = new ToolStripMenuItem(LocalizationService.Get("tray_bluetooth_settings", UiText.LanguageSetting));
        btItem.Click += (_, _) => BluetoothSettingsRequested?.Invoke();

        var exitItem = new ToolStripMenuItem(LocalizationService.Get("tray_quit", UiText.LanguageSetting));
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        _menu.Items.Add(_statusItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(showItem);
        _menu.Items.Add(btItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = initialIsLight ? _lightIcon : _darkIcon,
            Text = "Nothing Ear (PC)",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                FlyoutToggleRequested?.Invoke();
            }
        };

        SetTheme(initialIsLight);
    }

    public void SetTheme(bool isLight)
    {
        _notifyIcon.Icon = isLight ? _lightIcon : _darkIcon;
        _menu.Renderer = isLight ? _lightRenderer : _darkRenderer;
        _menu.BackColor = isLight ? Color.FromArgb(248, 248, 250) : Color.FromArgb(24, 24, 27);
        _menu.ForeColor = isLight ? Color.FromArgb(24, 24, 27) : Color.FromArgb(244, 244, 245);
    }

    public void UpdateStatus(string statusText)
    {
        string clean = string.IsNullOrWhiteSpace(statusText) ? LocalizationService.Get("tray_disconnected", UiText.LanguageSetting) : statusText.Trim();
        _statusItem.Text = clean;

        string tooltip = $"Nothing Ear (PC) · {clean}";
        _notifyIcon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
    }

    public void ShowNotification(string title, string message, ToolTipIcon icon = ToolTipIcon.Info)
    {
        try
        {
            _notifyIcon.ShowBalloonTip(5000, title, message, icon);
        }
        catch
        {
            // Notifications are best-effort.
        }
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _darkIcon.Dispose();
        _lightIcon.Dispose();
    }

    private sealed class ThemedMenuRenderer(bool isLight)
        : ToolStripProfessionalRenderer(isLight ? new LightColorTable() : new DarkColorTable())
    {
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = isLight
                ? (e.Item.Enabled ? Color.FromArgb(24, 24, 27) : Color.FromArgb(100, 100, 110))
                : (e.Item.Enabled ? Color.FromArgb(244, 244, 245) : Color.FromArgb(161, 161, 170));
            base.OnRenderItemText(e);
        }
    }

    private sealed class DarkColorTable : ProfessionalColorTable
    {
        public override Color MenuBorder => Color.FromArgb(46, 46, 52);
        public override Color ToolStripDropDownBackground => Color.FromArgb(24, 24, 27);
        public override Color MenuItemSelected => Color.FromArgb(42, 42, 48);
        public override Color MenuItemBorder => Color.FromArgb(63, 63, 70);
        public override Color SeparatorDark => Color.FromArgb(42, 42, 48);
        public override Color SeparatorLight => Color.FromArgb(42, 42, 48);
    }

    private sealed class LightColorTable : ProfessionalColorTable
    {
        public override Color MenuBorder => Color.FromArgb(220, 220, 226);
        public override Color ToolStripDropDownBackground => Color.FromArgb(248, 248, 250);
        public override Color MenuItemSelected => Color.FromArgb(232, 232, 238);
        public override Color MenuItemBorder => Color.FromArgb(208, 208, 216);
        public override Color SeparatorDark => Color.FromArgb(228, 228, 234);
        public override Color SeparatorLight => Color.FromArgb(228, 228, 234);
    }
}
