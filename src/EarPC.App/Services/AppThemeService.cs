using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Color = System.Windows.Media.Color;

namespace EarPC.App.Services;

internal static class AppThemeService
{
    private const int TransitionMs = 220;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static BitmapSource? LoadEmbeddedPngBitmap(string fileName)
    {
        try
        {
            Assembly asm = typeof(AppThemeService).Assembly;
            string expectedSuffix = $"desktop-ui/icons/{fileName}";
            string? resName = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.Replace('\\', '/').Equals(expectedSuffix, StringComparison.OrdinalIgnoreCase));

            if (resName is null)
            {
                return null;
            }

            using Stream? stream = asm.GetManifestResourceStream(resName);
            if (stream is null)
            {
                return null;
            }

            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            ms.Position = 0;

            var decoder = new PngBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0)
            {
                return null;
            }

            BitmapFrame frame = decoder.Frames[0];
            frame.Freeze();
            return frame;
        }
        catch
        {
            return null;
        }
    }

    public static Icon? CreateTrayIconFromEmbeddedPng(string fileName, int size = 32)
    {
        try
        {
            Assembly asm = typeof(AppThemeService).Assembly;
            string expectedSuffix = $"desktop-ui/icons/{fileName}";
            string? resName = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.Replace('\\', '/').Equals(expectedSuffix, StringComparison.OrdinalIgnoreCase));

            if (resName is null)
            {
                return null;
            }

            using Stream? stream = asm.GetManifestResourceStream(resName);
            if (stream is null)
            {
                return null;
            }

            using var sourceImg = Image.FromStream(stream);
            using var resizedBmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(resizedBmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(System.Drawing.Color.Transparent);
                g.DrawImage(sourceImg, 0, 0, size, size);
            }

            IntPtr hIcon = resizedBmp.GetHicon();
            try
            {
                using Icon rawIcon = Icon.FromHandle(hIcon);
                return (Icon)rawIcon.Clone();
            }
            finally
            {
                DestroyIcon(hIcon);
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The app color mode chosen in Windows Settings.</summary>
    public static bool WindowsUsesLightApps()
    {
        try
        {
            return Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", null) is int and not 0;
        }
        catch (Exception ex) when (ex is IOException or System.Security.SecurityException)
        {
            return false;
        }
    }

    public static string GetAppVersion()
    {
        Version? ver = typeof(AppThemeService).Assembly.GetName().Version;
        return ver is not null ? $"{ver.Major}.{ver.Minor}.{ver.Build}" : "2.0.0";
    }

    public static void AnimateBrush(SolidColorBrush brush, Color targetColor, bool animate)
    {
        if (brush.IsFrozen)
        {
            return;
        }

        if (!animate)
        {
            brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
            brush.Color = targetColor;
            return;
        }

        var anim = new ColorAnimation(targetColor, TimeSpan.FromMilliseconds(TransitionMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        brush.BeginAnimation(SolidColorBrush.ColorProperty, anim);
    }

    public static void CrossFadeIconPair(UIElement darkIcon, UIElement lightIcon, bool isLight, bool animate)
    {
        double targetDark = isLight ? 0.0 : 1.0;
        double targetLight = isLight ? 1.0 : 0.0;

        if (!animate)
        {
            darkIcon.BeginAnimation(UIElement.OpacityProperty, null);
            lightIcon.BeginAnimation(UIElement.OpacityProperty, null);
            darkIcon.Opacity = targetDark;
            lightIcon.Opacity = targetLight;
            return;
        }

        var easing = new CubicEase { EasingMode = EasingMode.EaseInOut };
        darkIcon.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(targetDark, TimeSpan.FromMilliseconds(TransitionMs)) { EasingFunction = easing });
        lightIcon.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(targetLight, TimeSpan.FromMilliseconds(TransitionMs)) { EasingFunction = easing });
    }

    public static void AnimateResourceBrushes(
        ResourceDictionary resources,
        IReadOnlyDictionary<string, (Color Dark, Color Light)> map,
        bool isLight,
        bool animate)
    {
        foreach ((string key, (Color dark, Color light)) in map)
        {
            Color target = isLight ? light : dark;
            if (resources[key] is SolidColorBrush existing && !existing.IsFrozen)
            {
                AnimateBrush(existing, target, animate);
                continue;
            }

            // Brushes consumed by sealed WPF Styles/ControlTemplates freeze upon lookup.
            // Attach the animation BEFORE inserting into resources (an animated Freezable cannot be frozen),
            // and fall back to an explicit target-colored brush if WPF still freezes it synchronously.
            if (!animate)
            {
                resources[key] = new SolidColorBrush(target);
                continue;
            }

            Color startColor = resources[key] is SolidColorBrush prev ? prev.Color : (isLight ? dark : light);
            var mutable = new SolidColorBrush(startColor);
            AnimateBrush(mutable, target, animate: true);
            resources[key] = mutable;
            if (mutable.IsFrozen)
            {
                resources[key] = new SolidColorBrush(target);
            }
        }
    }

    public static void ApplyApplicationBrushes(bool isLight, bool animate)
    {
        ResourceDictionary? resources = System.Windows.Application.Current?.Resources;
        if (resources is null)
        {
            return;
        }

        var map = new Dictionary<string, (Color Dark, Color Light)>
        {
            ["ThemeWindowBgBrush"] = (Color.FromRgb(0x09, 0x09, 0x0B), Color.FromRgb(0xF1, 0xF2, 0xF5)),
            ["ThemeChromeBgBrush"] = (Color.FromRgb(0x10, 0x10, 0x14), Color.FromRgb(0xFC, 0xFC, 0xFE)),
            ["ThemeCardBgBrush"] = (Color.FromRgb(0x17, 0x17, 0x1C), Color.FromRgb(0xFF, 0xFF, 0xFF)),
            ["ThemeElevatedBgBrush"] = (Color.FromRgb(0x1F, 0x1F, 0x26), Color.FromRgb(0xEC, 0xED, 0xF2)),
            ["ThemeBorderBrush"] = (Color.FromRgb(0x26, 0x26, 0x2E), Color.FromRgb(0xDD, 0xDF, 0xE7)),
            ["ThemeStrongBorderBrush"] = (Color.FromRgb(0x3E, 0x3E, 0x4B), Color.FromRgb(0xC2, 0xC5, 0xD0)),
            ["ThemePillBgBrush"] = (Color.FromRgb(0x1A, 0x1A, 0x20), Color.FromRgb(0xED, 0xEE, 0xF3)),
            ["ThemeHoverBgBrush"] = (Color.FromRgb(0x24, 0x24, 0x2C), Color.FromRgb(0xE3, 0xE5, 0xEC)),
            ["ThemePressedBgBrush"] = (Color.FromRgb(0x30, 0x30, 0x39), Color.FromRgb(0xD4, 0xD6, 0xE0)),
            ["ThemeTextPrimaryBrush"] = (Color.FromRgb(0xF4, 0xF4, 0xF5), Color.FromRgb(0x11, 0x11, 0x14)),
            ["ThemeTextSecondaryBrush"] = (Color.FromRgb(0xD4, 0xD4, 0xD8), Color.FromRgb(0x3F, 0x3F, 0x46)),
            ["ThemeTextMutedBrush"] = (Color.FromRgb(0xA1, 0xA1, 0xAA), Color.FromRgb(0x52, 0x52, 0x5B)),
            ["ThemeAccentBtnBgBrush"] = (Color.FromRgb(0xF4, 0xF4, 0xF5), Color.FromRgb(0x11, 0x11, 0x14)),
            ["ThemeAccentBtnFgBrush"] = (Color.FromRgb(0x09, 0x09, 0x0B), Color.FromRgb(0xFF, 0xFF, 0xFF)),
            ["ThemeBatteryFgBrush"] = (Color.FromRgb(0x4A, 0xDE, 0x80), Color.FromRgb(0x15, 0x80, 0x3D)),
            ["ThemeInputBgBrush"] = (Color.FromRgb(0x0E, 0x0E, 0x12), Color.FromRgb(0xF6, 0xF7, 0xFA)),
            ["ThemeSelectedItemBgBrush"] = (Color.FromRgb(0x26, 0x17, 0x19), Color.FromRgb(0xFE, 0xE2, 0xE2))
        };

        AnimateResourceBrushes(resources, map, isLight, animate);
    }
}
