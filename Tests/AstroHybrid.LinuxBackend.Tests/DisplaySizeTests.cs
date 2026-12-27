using System;
using System.IO;
using AstroHybrid.App.Avalonia.Services;

internal static class DisplaySizeTests
{
    internal static void Check()
    {
        var custom = DisplaySizes.ForSavedSize(3840, 2160, ultrawideAvailable: false);
        Require(custom.Choices[custom.SelectedIndex] == new DisplaySize(3840, 2160, "saved"),
            "The saved 4K dimensions were replaced by a preset");

        var standard = DisplaySizes.ForSavedSize(2560, 1440, ultrawideAvailable: true);
        Require(standard.Choices.Length == 7 && standard.Choices[standard.SelectedIndex] == new DisplaySize(2560, 1440),
            "A built-in preset should stay selected");

        var lowRes = DisplaySizes.ForSavedSize(960, 540, ultrawideAvailable: false);
        Require(lowRes.Choices[lowRes.SelectedIndex] == new DisplaySize(960, 540, "540p"),
            "540p preset should be selectable as a built-in resolution");

        var missingVariant = DisplaySizes.ForSavedSize(3440, 1440, ultrawideAvailable: false);
        Require(missingVariant.Choices[missingVariant.SelectedIndex] == new DisplaySize(3440, 1440, "saved"),
            "Losing the ultrawide executable changed the saved window dimensions");

        var malformed = DisplaySizes.ForSavedSize(-1, 1080, ultrawideAvailable: false);
        Require(malformed.Choices[malformed.SelectedIndex] == new DisplaySize(1920, 1080),
            "Invalid dimensions should show the default preset");
        Require(DisplaySizes.BestFit(1919, 1080) == new DisplaySize(1600, 900),
            "The Best Settings recommendation changed");

        var offered = DisplaySizes.ForSavedSize(1920, 1200, ultrawideAvailable: true, sixteenByTenOffered: true);
        Require(offered.Choices.Length == 8 && offered.SelectedIndex == 7 && offered.Choices[7] == DisplaySizes.SixteenByTen,
            "1920 x 1200 should be the last built-in choice when a display offers it");
        var notOffered = DisplaySizes.ForSavedSize(1920, 1200, ultrawideAvailable: false);
        Require(notOffered.Choices[notOffered.SelectedIndex] == new DisplaySize(1920, 1200, "saved"),
            "A saved 1920 x 1200 was lost on a display without it");
        Require(DisplaySizes.BestFit(1920, 1200) == new DisplaySize(1920, 1080),
            "Best Settings should stay at the game's own 16:9");
        CheckConnectedDisplays();
    }

    private static void CheckConnectedDisplays()
    {
        var drm = Directory.CreateTempSubdirectory("astrohybrid-drm-test-").FullName;
        try
        {
            void Connector(string name, string status, string modes)
            {
                var folder = Directory.CreateDirectory(Path.Combine(drm, name)).FullName;
                File.WriteAllText(Path.Combine(folder, "status"), status + "\n");
                File.WriteAllText(Path.Combine(folder, "modes"), modes);
            }
            bool Offers() => DisplaySizes.ConnectedDisplayOffers(DisplaySizes.SixteenByTen, drm);

            Connector("card0-eDP-1", "connected", "2560x1440\n1920x1080\n");
            Connector("card0-HDMI-A-1", "disconnected", "1920x1200\n");
            Require(!Offers(), "A disconnected display's 1920 x 1200 was offered");
            Connector("card1-DP-1", "connected", "2560x1600\n1920x1200\n1920x1080\n");
            Require(Offers(), "A connected display's 1920 x 1200 was not offered");
            Require(!DisplaySizes.ConnectedDisplayOffers(DisplaySizes.SixteenByTen, Path.Combine(drm, "missing")),
                "A system without DRM offered a size");
        }
        finally
        {
            Directory.Delete(drm, true);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
