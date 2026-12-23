using System.Text.Json;
using System.Text.Json.Serialization;

namespace EarPC.Bluetooth;

public sealed class IpcRequest
{
    public string Command { get; set; } = string.Empty;
    public string? Value { get; set; }
    public int? IntValue { get; set; }
    public bool? BoolValue { get; set; }
}

public sealed class IpcResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string? Message { get; set; }
    public FlyoutState? State { get; set; }
    public string? Version { get; set; }

    public static IpcResponse Success(string? message = null, FlyoutState? state = null, string? version = null) =>
        new() { Ok = true, Message = message, State = state, Version = version };

    public static IpcResponse Fail(string error) =>
        new() { Ok = false, Error = error };
}

/// <summary>
/// Shared CLI/IPC control protocol for controlling a running Nothing Ear (PC) instance
/// from scripts, Wayland desktop shortcut bindings, or terminal commands.
/// </summary>
public static class IpcCommandProtocol
{
    public const string CmdActivate = "ACTIVATE";
    public const string CmdStatus = "STATUS";
    public const string CmdFlyout = "FLYOUT";
    public const string CmdQuit = "QUIT";
    public const string CmdRun = "RUN";
    public const string CmdOpen = "OPEN";
    public const string CmdAnc = "ANC";
    public const string CmdAncStrength = "ANC_STRENGTH";
    public const string CmdBass = "BASS";
    public const string CmdEq = "EQ";
    public const string CmdLowLatency = "LOW_LATENCY";
    public const string CmdInEar = "IN_EAR";
    public const string CmdSpatial = "SPATIAL";
    public const string CmdFindBuds = "FIND_BUDS";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static bool TryParseCliArgs(string[] args, out IpcRequest? request, out string? error)
    {
        request = null;
        error = null;
        if (args.Length == 0)
        {
            return false;
        }

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            var next = i + 1 < args.Length ? args[i + 1] : null;

            if (arg.Equals("--status", StringComparison.OrdinalIgnoreCase))
            {
                request = new IpcRequest { Command = CmdStatus };
                return true;
            }
            if (arg.Equals("--show", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--activate", StringComparison.OrdinalIgnoreCase))
            {
                request = new IpcRequest { Command = CmdActivate };
                return true;
            }
            if (arg.Equals("--flyout", StringComparison.OrdinalIgnoreCase))
            {
                request = new IpcRequest { Command = CmdFlyout };
                return true;
            }
            if (arg.Equals("--quit", StringComparison.OrdinalIgnoreCase))
            {
                request = new IpcRequest { Command = CmdQuit };
                return true;
            }
            if (arg.Equals("--open", StringComparison.OrdinalIgnoreCase))
            {
                if (next?.ToLowerInvariant() is "profiles" or "settings")
                {
                    request = new IpcRequest { Command = CmdOpen, Value = next.ToLowerInvariant() };
                    return true;
                }
                error = "Expected --open <profiles|settings>.";
                return false;
            }
            if (arg.Equals("--run", StringComparison.OrdinalIgnoreCase))
            {
                if (HotkeyActions.All.FirstOrDefault(a => a.Id.Equals(next, StringComparison.OrdinalIgnoreCase)).Id is { } action)
                {
                    request = new IpcRequest { Command = CmdRun, Value = action };
                    return true;
                }
                error = $"Expected --run <{string.Join('|', HotkeyActions.All.Select(a => a.Id))}>.";
                return false;
            }
            if (arg.Equals("--anc", StringComparison.OrdinalIgnoreCase))
            {
                var mode = next?.Trim().ToLowerInvariant();
                if (mode is "on" or "off" or "transparency" or "adaptive")
                {
                    request = new IpcRequest { Command = CmdAnc, Value = mode };
                    return true;
                }
                error = "Expected --anc <on|off|transparency|adaptive>.";
                return false;
            }
            if (arg.Equals("--anc-strength", StringComparison.OrdinalIgnoreCase))
            {
                var strength = next?.Trim().ToLowerInvariant();
                if (strength is "low" or "mid" or "high" or "adaptive")
                {
                    request = new IpcRequest { Command = CmdAncStrength, Value = strength };
                    return true;
                }
                error = "Expected --anc-strength <low|mid|high|adaptive>.";
                return false;
            }
            if (arg.Equals("--bass", StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseToggle(next, out var enabled))
                {
                    request = new IpcRequest { Command = CmdBass, BoolValue = enabled };
                    return true;
                }
                if (int.TryParse(next, out var level) && level is >= 0 and <= 5)
                {
                    request = new IpcRequest { Command = CmdBass, IntValue = level };
                    return true;
                }
                error = "Expected --bass <on|off|0-5>.";
                return false;
            }
            if (arg.Equals("--eq", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(next, out var idx) && idx >= 0)
                {
                    request = new IpcRequest { Command = CmdEq, IntValue = idx };
                    return true;
                }
                error = "Expected --eq <preset-index>.";
                return false;
            }
            if (arg.Equals("--low-latency", StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseToggle(next, out var enabled))
                {
                    request = new IpcRequest { Command = CmdLowLatency, BoolValue = enabled };
                    return true;
                }
                error = "Expected --low-latency <on|off>.";
                return false;
            }
            if (arg.Equals("--in-ear", StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseToggle(next, out var enabled))
                {
                    request = new IpcRequest { Command = CmdInEar, BoolValue = enabled };
                    return true;
                }
                error = "Expected --in-ear <on|off>.";
                return false;
            }
            if (arg.Equals("--spatial", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(next, out var idx) && idx >= 0)
                {
                    request = new IpcRequest { Command = CmdSpatial, IntValue = idx };
                    return true;
                }
                error = "Expected --spatial <mode-index>.";
                return false;
            }
            if (arg.Equals("--find-buds", StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseToggle(next, out var enabled))
                {
                    request = new IpcRequest { Command = CmdFindBuds, BoolValue = enabled };
                    return true;
                }
                error = "Expected --find-buds <on|off>.";
                return false;
            }
        }

        return false;
    }

    private static bool TryParseToggle(string? value, out bool enabled)
    {
        enabled = false;
        if (string.Equals(value, "on", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
        {
            enabled = true;
            return true;
        }
        if (string.Equals(value, "off", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "false", StringComparison.OrdinalIgnoreCase))
        {
            enabled = false;
            return true;
        }
        return false;
    }

    public static string SerializeRequest(IpcRequest request)
    {
        if (string.Equals(request.Command, CmdActivate, StringComparison.OrdinalIgnoreCase))
        {
            return CmdActivate;
        }

        return JsonSerializer.Serialize(request, JsonOptions);
    }

    public static bool TryParseRequest(string? rawLine, out IpcRequest? request)
    {
        request = null;
        if (string.IsNullOrWhiteSpace(rawLine))
        {
            return false;
        }

        var trimmed = rawLine.Trim();
        if (string.Equals(trimmed, CmdActivate, StringComparison.OrdinalIgnoreCase))
        {
            request = new IpcRequest { Command = CmdActivate };
            return true;
        }

        if (!trimmed.StartsWith('{'))
        {
            return false;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<IpcRequest>(trimmed, JsonOptions);
            if (parsed is null || string.IsNullOrWhiteSpace(parsed.Command))
            {
                return false;
            }
            parsed.Command = parsed.Command.Trim().ToUpperInvariant();
            request = parsed;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string SerializeResponse(IpcResponse response) =>
        JsonSerializer.Serialize(response, JsonOptions);

    public static bool TryParseResponse(string? rawLine, out IpcResponse? response)
    {
        response = null;
        if (string.IsNullOrWhiteSpace(rawLine))
        {
            return false;
        }

        try
        {
            response = JsonSerializer.Deserialize<IpcResponse>(rawLine.Trim(), JsonOptions);
            return response is not null;
        }
        catch
        {
            return false;
        }
    }

    public static object? ToFlyoutCommand(IpcRequest request, FlyoutState currentState)
    {
        return request.Command.ToUpperInvariant() switch
        {
            CmdAnc when request.Value == "adaptive" =>
                new { action = "setAnc", value = "adaptive" },
            CmdAnc when request.Value is not null =>
                new { action = "setAncMode", mode = request.Value },
            CmdAncStrength when request.Value is not null =>
                new { action = "setAncStrength", strength = request.Value },
            CmdBass when request.IntValue.HasValue =>
                new { action = "setBassLevel", level = request.IntValue.Value },
            CmdBass when request.BoolValue.HasValue && currentState.Bass.Enabled != request.BoolValue.Value =>
                new { action = "toggleBassEnhance" },
            CmdEq when request.IntValue.HasValue =>
                new { action = "setEqMode", index = request.IntValue.Value },
            CmdLowLatency when request.BoolValue.HasValue && currentState.QuickSettings.LowLatencyEnabled != request.BoolValue.Value =>
                new { action = "toggleLowLatency" },
            CmdInEar when request.BoolValue.HasValue && currentState.QuickSettings.InEarEnabled != request.BoolValue.Value =>
                new { action = "toggleInEar" },
            CmdSpatial when request.IntValue.HasValue =>
                new { action = "setSpatialAudio", index = request.IntValue.Value },
            CmdFindBuds when request.BoolValue.HasValue && currentState.QuickSettings.IsRinging != request.BoolValue.Value =>
                new { action = "toggleFindBuds" },
            _ => null
        };
    }

    public static string FormatCliHelp() =>
        """
        Nothing Ear (PC) CLI options:
          --version, -v                     Print app version
          --portable                        Use ./data/ beside the executable
          --debug                           Enable WebView DevTools / verbose logs
          --startup                         Start minimized to tray
          --status                          Print running instance status JSON
          --show | --activate               Restore the main window
          --flyout                          Toggle the tray quick-control panel
          --open <profiles|settings>        Open that window
          --run <action>                    Run a shortcut action: cycleAnc, ancOn, transparency, ancOff,
                                            toggleBass, toggleLowLatency, nextEqProfile, toggleFlyout
          --anc <on|off|transparency|adaptive>
          --anc-strength <low|mid|high|adaptive>
          --bass <on|off|0-5>               Toggle or set Ultra Bass level
          --eq <preset-index>               Switch Equalizer preset
          --low-latency <on|off>            Toggle Low Latency mode
          --in-ear <on|off>                 Toggle In-Ear Detection
          --spatial <mode-index>            Set Spatial Audio mode
          --find-buds <on|off>              Start or stop Find My Earbuds
          --quit                            Quit the running instance
        """;
}
