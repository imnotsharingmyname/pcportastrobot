using System;
using System.Collections.Generic;
using System.Globalization;

namespace AstroHybrid.App.Services
{
    // The display the game opens on (the primary monitor), as Windows describes it (DXGI_OUTPUT_DESC1).
    public sealed class HdrDisplayInfo
    {
        public string DeviceName { get; set; } = "";
        public bool IsPrimary { get; set; }
        // Windows HDR ("Use HDR") is on: the output's colour space is ST 2084 / BT.2020.
        public bool HdrOn { get; set; }
        public double MaxLuminance { get; set; }
        public double MinLuminance { get; set; }
        public double MaxFullFrameLuminance { get; set; }
        public int Left { get; set; }
        public int Top { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
    }

    // Native HDR output (Kyty KYTY_GPU_HDR*, graphics/presentation/window/hdrPolicy.h): the game renders its own
    // HDR10 picture once the renderer reports an HDR display and its luminance. Off, or Automatic on a display
    // without Windows HDR, writes none of these variables, so the game runs exactly as before.
    public static class HdrOptions
    {
        public const int Automatic = 0;
        public const int On = 1;
        public const int Off = 2;

        public static readonly string[] ModeLabels =
        {
            "Automatic (when Windows HDR is on)",
            "On",
            "Off",
        };

        public const int DefaultPaperWhite = 200;
        // The game's own HDR shows SDR white at 300 nits (Kyty HdrPolicy::GameReferenceWhite): a paper white below
        // it scales the game's shadows and mid-tones down to it, keeping black and the peak.
        public const int GameReferenceWhite = 300;
        public const int MinPaperWhite = 80;
        public const int MaxPaperWhite = 500;
        public const int MinPeak = 400;
        public const int MaxPeak = 4000;
        public const int MinFullFrame = 100;
        // A display whose reported black is at or below this is true black (OLED): black 0 nits.
        public const double TrueBlack = 0.01;
        // The peak the renderer assumes for an HDR display that reports none.
        public const double UndescribedPeak = 1000.0;

        public static int ClampMode(int mode) => mode == On || mode == Off ? mode : Automatic;

        // Whether the renderer is told to output HDR: On always (it still needs the HDR10 surface Windows offers
        // with HDR on), Automatic when Windows HDR is on for the game's display.
        public static bool Requested(int mode, HdrDisplayInfo? display)
        {
            switch (ClampMode(mode))
            {
                case On: return true;
                case Off: return false;
                default: return display != null && display.HdrOn;
            }
        }

        // Peak brightness the game tone maps to: the user's (0 = the display's), else what Windows reports.
        public static double EffectivePeak(int userPeak, HdrDisplayInfo? display)
        {
            if (userPeak > 0) return Math.Max(MinPeak, Math.Min(MaxPeak, userPeak));
            return display != null && display.MaxLuminance >= 80 ? display.MaxLuminance : UndescribedPeak;
        }

        public static double EffectiveFullFrame(int userFullFrame, int userPeak, HdrDisplayInfo? display)
        {
            var peak = EffectivePeak(userPeak, display);
            double value = userFullFrame > 0 ? userFullFrame
                : display != null && display.MaxFullFrameLuminance >= 1 ? display.MaxFullFrameLuminance : peak;
            return Math.Max(1, Math.Min(peak, value));
        }

        // Black level in nits: the user's (negative = the display's), 0 on a true-black display.
        public static double EffectiveBlack(double userBlack, HdrDisplayInfo? display)
        {
            if (userBlack >= 0) return Math.Min(5.0, userBlack);
            return display != null && display.MinLuminance > TrueBlack ? Math.Min(5.0, display.MinLuminance) : 0.0;
        }

        public static int EffectivePaperWhite(int paperWhite) =>
            paperWhite <= 0 ? DefaultPaperWhite : Math.Max(MinPaperWhite, Math.Min(MaxPaperWhite, paperWhite));

        // The renderer's variables. Nothing at all when HDR is not requested.
        public static void ApplyEnvironment(IDictionary<string, string> env, int mode, int peak, int fullFrame,
            int paperWhite, double black, HdrDisplayInfo? display)
        {
            if (!Requested(mode, display)) return;
            env["KYTY_GPU_HDR"] = ClampMode(mode) == On ? "on" : "auto";
            if (peak > 0) env["KYTY_GPU_HDR_PEAK"] = Math.Max(MinPeak, Math.Min(MaxPeak, peak)).ToString(CultureInfo.InvariantCulture);
            if (fullFrame > 0) env["KYTY_GPU_HDR_FULL_FRAME"] = Math.Max(1, Math.Min(MaxPeak, fullFrame)).ToString(CultureInfo.InvariantCulture);
            env["KYTY_GPU_HDR_PAPER_WHITE"] = EffectivePaperWhite(paperWhite).ToString(CultureInfo.InvariantCulture);
            if (black >= 0) env["KYTY_GPU_HDR_BLACK"] = Math.Min(5.0, black).ToString("0.####", CultureInfo.InvariantCulture);
        }

        // One line about the display, for the Graphics page.
        public static string DisplaySummary(HdrDisplayInfo? display)
        {
            if (display == null) return "The game's display could not be read (DXGI). HDR needs Windows 10 or later.";
            var name = string.IsNullOrEmpty(display.DeviceName) ? "Main display" : display.DeviceName;
            var state = display.HdrOn ? "Windows HDR is on" : "Windows HDR is off";
            return string.Format(CultureInfo.InvariantCulture,
                "{0} ({1}x{2}): {3}. Reported peak {4:0} nits, full screen {5:0} nits, black {6:0.####} nits.",
                name, display.Width, display.Height, state, display.MaxLuminance, display.MaxFullFrameLuminance,
                display.MinLuminance);
        }

        // Warnings shown under the HDR choice.
        public static IReadOnlyList<string> Warnings(int mode, HdrDisplayInfo? display, bool autoHdrForGame, bool nvidia)
        {
            var warnings = new List<string>();
            var clamped = ClampMode(mode);
            if (clamped == Off) return warnings;
            if (display != null && !display.HdrOn)
            {
                warnings.Add(clamped == On
                    ? "Windows HDR is off on the game's display: turn on Settings > System > Display > Use HDR, or the game stays in SDR."
                    : "Windows HDR is off on the game's display, so Automatic keeps SDR. Turn on Settings > System > Display > Use HDR for native HDR.");
            }
            if (!Requested(mode, display)) return warnings;
            if (autoHdrForGame)
                warnings.Add("Windows Auto HDR is on for this game. The game now outputs HDR itself: turn Auto HDR off for AstroBot to avoid double HDR.");
            if (nvidia)
                warnings.Add("If RTX HDR (NVIDIA App) is on for AstroBot, turn it off: with native HDR the game already outputs HDR10, and RTX HDR on top of it gives double HDR.");
            return warnings;
        }

        // SMPTE ST 2084 (PQ), normalized to 10,000 nits.
        public static double PqFromNits(double nits)
        {
            const double m1 = 2610.0 / 16384.0, m2 = 2523.0 / 32.0, c1 = 3424.0 / 4096.0, c2 = 2413.0 / 128.0, c3 = 2392.0 / 128.0;
            var y = Math.Max(0.0, Math.Min(1.0, nits / 10000.0));
            var p = Math.Pow(y, m1);
            return Math.Pow((c1 + c2 * p) / (1.0 + c3 * p), m2);
        }

        public static double NitsFromPq(double code)
        {
            const double m1 = 2610.0 / 16384.0, m2 = 2523.0 / 32.0, c1 = 3424.0 / 4096.0, c2 = 2413.0 / 128.0, c3 = 2392.0 / 128.0;
            var e = Math.Pow(Math.Max(0.0, Math.Min(1.0, code)), 1.0 / m2);
            return 10000.0 * Math.Pow(Math.Max(e - c1, 0.0) / (c2 - c3 * e), 1.0 / m1);
        }

        // A grey of `nits` as one DXGI_FORMAT_R10G10B10A2_UNORM texel (PQ code in R, G and B, opaque).
        public static uint PackPqGrey(double nits)
        {
            var code = (uint)Math.Round(PqFromNits(nits) * 1023.0);
            return code | (code << 10) | (code << 20) | (3u << 30);
        }
    }
}
