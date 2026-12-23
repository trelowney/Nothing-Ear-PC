using System.IO;
using System.Security;
using EarPC.Bluetooth;
using Microsoft.Win32;

namespace EarPC.App.Services;

/// <summary>Reads the Alternative A2DP Driver's current state. Returns null when the driver is not used.</summary>
internal static class A2dpStatusReader
{
    public static A2dpStatus? Read(string? address)
    {
        if (A2dpStatus.KeyName(address) is not { } name)
        {
            return null;
        }
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey($@"{A2dpStatus.DevicesKey}\{name}");
            return key is null ? null : A2dpStatus.Decode(value => key.GetValue(value) as int?);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
