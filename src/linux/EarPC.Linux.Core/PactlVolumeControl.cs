using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using EarPC.Bluetooth;

namespace EarPC.Linux.Core;

/// <summary>
/// Uses pactl, which works with both PipeWire and PulseAudio. Their Bluetooth outputs carry the address in the name:
/// "bluez_output.AA_BB_CC_DD_EE_FF.1" or "bluez_sink.AA_BB_CC_DD_EE_FF.a2dp_sink".
/// </summary>
public sealed partial class PactlVolumeControl : IVolumeControl
{
    public VolumeState? Read(string address) => Find(address)?.State;

    public void Write(string address, int? percent, bool? muted)
    {
        if (Find(address) is not { } sink)
        {
            return;
        }
        if (percent is { } p)
        {
            Run("set-sink-volume", sink.Name, $"{p}%");
        }
        if (muted is { } m)
        {
            Run("set-sink-mute", sink.Name, m ? "1" : "0");
        }
    }

    private static (string Name, VolumeState State)? Find(string address) => Parse(Run("list", "sinks"), address);

    /// <summary>Reads the output of "pactl list sinks" in English.</summary>
    public static (string Name, VolumeState State)? Parse(string output, string address)
    {
        string wanted = address.Replace(':', '_').Replace('-', '_');
        foreach (string sink in SinkStart().Split(output))
        {
            if (wanted.Length > 0 && SinkName().Match(sink) is { Success: true } name && name.Groups[1].Value.Contains(wanted, StringComparison.OrdinalIgnoreCase)
                && SinkVolume().Match(sink) is { Success: true } volume)
            {
                // The system allows more than 100 %, the slider ends there.
                return (name.Groups[1].Value, new VolumeState(Math.Min(100, int.Parse(volume.Groups[1].Value)), SinkMuted().IsMatch(sink)));
            }
        }
        return null;
    }

    private static string Run(params string[] arguments)
    {
        var info = new ProcessStartInfo("pactl", arguments) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        info.Environment["LC_ALL"] = "C";
        try
        {
            using Process process = Process.Start(info)!;
            process.ErrorDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(3000))
            {
                process.Kill();
                return "";
            }
            return process.ExitCode == 0 ? output.GetAwaiter().GetResult() : "";
        }
        catch (Win32Exception)
        {
            throw new InvalidOperationException("The volume slider needs the pactl program (package pulseaudio-utils or libpulse).");
        }
    }

    [GeneratedRegex(@"^Sink #", RegexOptions.Multiline)] private static partial Regex SinkStart();
    [GeneratedRegex(@"^\s*Name:\s*(\S+)", RegexOptions.Multiline)] private static partial Regex SinkName();
    [GeneratedRegex(@"^\s*Volume:.*?(\d+)%", RegexOptions.Multiline)] private static partial Regex SinkVolume();
    [GeneratedRegex(@"^\s*Mute:\s*yes", RegexOptions.Multiline)] private static partial Regex SinkMuted();
}
