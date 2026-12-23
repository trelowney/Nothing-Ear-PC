using System.Text.Json.Serialization;

namespace EarPC.Bluetooth;

/// <summary>Position and size of the main window in physical screen pixels.</summary>
public sealed record WindowBounds(int Left, int Top, int Width, int Height, bool Maximized = false)
{
    private const int TitleBarHeight = 44;
    private const int MinVisibleWidth = 120;

    [JsonIgnore]
    public int Right => Left + Width;
    [JsonIgnore]
    public int Bottom => Top + Height;

    /// <summary>
    /// Keeps the window where it was while enough of its title bar is still on some monitor to be dragged.
    /// Otherwise, for example after unplugging that monitor, centers it on the primary one.
    /// </summary>
    public WindowBounds FitTo(IEnumerable<WindowBounds> workAreas, WindowBounds primary)
    {
        bool reachable = workAreas.Any(a =>
            Math.Min(Right, a.Right) - Math.Max(Left, a.Left) >= MinVisibleWidth &&
            Top >= a.Top - TitleBarHeight / 2 && Top + TitleBarHeight <= a.Bottom);
        if (reachable)
        {
            return this;
        }
        int width = Math.Min(Width, primary.Width);
        int height = Math.Min(Height, primary.Height);
        return this with
        {
            Left = primary.Left + (primary.Width - width) / 2,
            Top = primary.Top + (primary.Height - height) / 2,
            Width = width,
            Height = height
        };
    }
}
