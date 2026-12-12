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
        public static int FilterIndex(int value) => value >= 0 && value < FilterValues.Length ? value : 0;
        public static int PresetIndex(int value) => value >= 0 && value < DlssPresets.Length ? value : 0;
        public static string Filter(string? value) => value == "area" || value == "box" ? value : "bilinear";
    }
}
