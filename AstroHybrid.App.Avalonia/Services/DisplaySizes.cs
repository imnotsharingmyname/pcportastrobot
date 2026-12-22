using System;
using System.IO;
using System.Linq;

namespace AstroHybrid.App.Avalonia.Services;

internal readonly record struct DisplaySize(int Width, int Height, string? LabelSuffix = null)
{
    public override string ToString() => LabelSuffix == null
        ? $"{Width} x {Height}"
        : $"{Width} x {Height} ({LabelSuffix})";
}

internal static class DisplaySizes
{
    private static readonly DisplaySize[] Widescreen =
    [
        new(960, 540, "540p"), new(1280, 720), new(1600, 900), new(1920, 1080), new(2560, 1440),
    ];

    private static readonly DisplaySize[] Ultrawide =
    [
        .. Widescreen, new(2560, 1080, "21:9"), new(3440, 1440, "21:9"),
    ];

    /// <summary>Listed when the display offers it (#625); the renderer gets WindowSizeOptions.PictureSize of it.</summary>
    internal static readonly DisplaySize SixteenByTen = new(1920, 1200, "16:10");

    internal static (DisplaySize[] Choices, int SelectedIndex) ForSavedSize(int width, int height,
        bool ultrawideAvailable, bool sixteenByTenOffered = false)
    {
        var choices = ultrawideAvailable ? Ultrawide : Widescreen;
        if (sixteenByTenOffered) choices = [.. choices, SixteenByTen];
        int index = Array.FindIndex(choices, choice => choice.Width == width && choice.Height == height);
        if (index >= 0) return (choices, index);
        if (width <= 0 || height <= 0)
            return (choices, Array.FindIndex(choices, choice => choice.Width == 1920 && choice.Height == 1080));
        return ([.. choices, new DisplaySize(width, height, "saved")], choices.Length);
    }

    /// <summary>
    /// Whether a connected display lists the size: one "1920x1200" line per mode in the kernel's
    /// card*-connector/modes files, which X11 and Wayland sessions share. False where there are none.
    /// </summary>
    internal static bool ConnectedDisplayOffers(DisplaySize size, string drm = "/sys/class/drm")
    {
        try
        {
            if (!Directory.Exists(drm)) return false;
            var mode = $"{size.Width}x{size.Height}";
            foreach (var connector in Directory.EnumerateDirectories(drm, "card*-*"))
            {
                var modes = Path.Combine(connector, "modes");
                var status = Path.Combine(connector, "status");
                if (File.Exists(modes) && File.Exists(status) && File.ReadAllText(status).Trim() == "connected" &&
                    File.ReadLines(modes).Any(line => line.Trim() == mode))
                    return true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A display unplugged while its files are read: the desktop's own size still counts.
        }
        return false;
    }

    internal static DisplaySize BestFit(double width, double height)
    {
        var best = Widescreen[0];
        foreach (var candidate in Widescreen)
        {
            if (candidate.Width <= width && candidate.Height <= height)
                best = candidate;
        }
        return best;
    }
}
