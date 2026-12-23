using System.Text.Json;

namespace EarPC.Bluetooth;

public sealed class RememberedBluetoothDevice
{
    public string BluetoothAddress { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public string Sku { get; set; } = "";
    public string ModelBase { get; set; } = "";
    public string ModelJson { get; set; } = "";
    public DateTime LastConnectedUtc { get; set; }
    public int? CaseLevel { get; set; }
    public DateTime? CaseSeenUtc { get; set; }
}

public sealed class AppSettings
{
    public bool CloseToTray { get; set; } = true;
    public bool MinimizeToTray { get; set; } = false;
    public bool AutoReconnectPrompt { get; set; } = true;
    public bool StartWithWindows { get; set; } = true;
    public bool AutoConnectRemembered { get; set; } = true;
    public bool CheckForUpdates { get; set; } = true;
    public bool LowBatteryAlertsEnabled { get; set; } = true;
    public int LowBatteryThreshold { get; set; } = 20;
    public bool GlobalHotkeysEnabled { get; set; } = false;
    public string Language { get; set; } = "en";
    /// <summary>"system", "dark" or "light".</summary>
    public string Theme { get; set; } = "system";
    public string? LastDeviceName { get; set; }
    public string? LastDeviceAddress { get; set; }
    public List<RememberedBluetoothDevice> RememberedDevices { get; set; } = [];
    public bool AppProfilesEnabled { get; set; } = true;
    public bool PersonalSoundGuardEnabled { get; set; } = true;
    /// <summary>Last wanted personal sound profile state per headphones.</summary>
    public Dictionary<string, bool> PersonalSoundExpected { get; set; } = [];
    public WindowBounds? MainWindowBounds { get; set; }
    public List<AppProfile> AppProfiles { get; set; } = [];
    public List<EqProfile> EqProfiles { get; set; } = [];
    public Dictionary<string, string> Hotkeys { get; set; } = [];

    /// <summary>Tells whether the system uses light apps; dark is used where this is not known.</summary>
    public static Func<bool>? SystemUsesLightTheme { get; set; }

    public bool FollowsSystemTheme => !string.Equals(Theme, "light", StringComparison.OrdinalIgnoreCase) &&
                                      !string.Equals(Theme, "dark", StringComparison.OrdinalIgnoreCase);

    public bool IsLightTheme => FollowsSystemTheme
        ? SystemUsesLightTheme?.Invoke() ?? false
        : string.Equals(Theme, "light", StringComparison.OrdinalIgnoreCase);

    public RememberedBluetoothDevice? FindRememberedDevice(string? bluetoothAddress, string? deviceName = null)
    {
        if (!string.IsNullOrWhiteSpace(bluetoothAddress))
        {
            RememberedBluetoothDevice? byMac = RememberedDevices.FirstOrDefault(d =>
                string.Equals(d.BluetoothAddress, bluetoothAddress.Trim(), StringComparison.OrdinalIgnoreCase));
            if (byMac is not null)
            {
                return byMac;
            }
        }

        if (!string.IsNullOrWhiteSpace(deviceName))
        {
            return RememberedDevices
                .Where(d => string.Equals(d.DeviceName, deviceName.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(d => d.LastConnectedUtc)
                .FirstOrDefault();
        }

        return null;
    }

    public void UpsertRememberedDevice(
        string bluetoothAddress,
        string deviceName,
        string sku,
        string modelBase,
        string modelJson)
    {
        string mac = bluetoothAddress.Trim();
        string name = deviceName.Trim();
        if (string.IsNullOrWhiteSpace(sku) || string.IsNullOrWhiteSpace(modelJson))
        {
            return;
        }

        RememberedBluetoothDevice? existing = !string.IsNullOrWhiteSpace(mac)
            ? RememberedDevices.FirstOrDefault(d => string.Equals(d.BluetoothAddress, mac, StringComparison.OrdinalIgnoreCase))
            : RememberedDevices.FirstOrDefault(d => string.Equals(d.DeviceName, name, StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(d.BluetoothAddress));

        if (existing is null)
        {
            existing = new RememberedBluetoothDevice();
            RememberedDevices.Add(existing);
        }

        if (!string.IsNullOrWhiteSpace(mac))
        {
            existing.BluetoothAddress = mac;
            LastDeviceAddress = mac;
        }
        if (!string.IsNullOrWhiteSpace(name))
        {
            existing.DeviceName = name;
            LastDeviceName = name;
        }
        existing.Sku = sku.Trim();
        existing.ModelBase = modelBase.Trim();
        existing.ModelJson = modelJson;
        existing.LastConnectedUtc = DateTime.UtcNow;
    }

    public void ClearRememberedDevices()
    {
        LastDeviceName = null;
        LastDeviceAddress = null;
        RememberedDevices.Clear();
    }
}

public static class AppSettingsStore
{
    private static readonly object FileLock = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string GetSettingsPath(AppEnvironment env) =>
        Path.Combine(env.DataDirectory, "settings.json");

    public static AppSettings Load(AppEnvironment env)
    {
        lock (FileLock)
        {
            string path = GetSettingsPath(env);
            if (!File.Exists(path))
            {
                // A portable copy should not register itself for autostart unless asked to.
                return new AppSettings { StartWithWindows = !env.IsPortable };
            }

            try
            {
                string json = File.ReadAllText(path);
                AppSettings loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
                loaded.RememberedDevices ??= [];
                loaded.AppProfiles ??= [];
                loaded.EqProfiles ??= [];
                loaded.Hotkeys ??= [];
                return loaded;
            }
            catch
            {
                try
                {
                    string backupPath = path + ".bak";
                    File.Copy(path, backupPath, overwrite: true);
                }
                catch { }
                return new AppSettings();
            }
        }
    }

    public static void Save(AppEnvironment env, AppSettings settings)
    {
        lock (FileLock)
        {
            env.EnsureDirectoriesExist();
            string path = GetSettingsPath(env);
            string tmpPath = path + ".tmp";
            string json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, path, overwrite: true);
        }
    }
}
