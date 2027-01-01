using System.Globalization;

namespace AstroHybrid.App.Models
{
    // Shared launcher-to-renderer values. Missing/invalid saved choices preserve the existing paths.
    public static class PresentationOptions
    {
        public static readonly string[] FilterValues = { "bilinear", "area", "box" };
        public static readonly string[] FilterLabels = {
            "Bilinear (default)", "Area averaging", "Box averaging"
        };
        public static readonly string[] DlssPresets = { "default", "E", "F", "J", "K", "L", "M" };
        public static readonly string[] DlssPresetLabels = {
            "NGX default", "Preset E", "Preset F", "Preset J", "Preset K", "Preset L", "Preset M"
        };
        public static readonly string[] FsrVersions = { "auto", "4", "3", "2" };
        public static readonly string[] FsrVersionLabels = {
            "Auto (newest supported)", "FSR 4 (ML / INT8)", "FSR 3.1 (analytical)", "FSR 2.3"
        };
        public static int FilterIndex(int value) => value >= 0 && value < FilterValues.Length ? value : 0;
        public static int PresetIndex(int value) => value >= 0 && value < DlssPresets.Length ? value : 0;
        public static int FsrVersionIndex(int value) => value >= 0 && value < FsrVersions.Length ? value : 0;
        public static int ClampFsrSharpnessPercent(int value) => value < 0 ? 0 : value > 100 ? 100 : value;
        public static string FormatFsrSharpness(int percent) =>
            (ClampFsrSharpnessPercent(percent) / 100.0).ToString("0.00", CultureInfo.InvariantCulture);
        public static string Filter(string? value) => value == "area" || value == "box" ? value : "bilinear";
    }
}
