using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace AstroHybrid.App.Services
{
    public enum ExternalStutterCategory
    {
        AnimatedWallpaper,
        OverlayOrCapture,
        PowerPlan,
    }

    public sealed class ExternalStutterAdvisory
    {
        public ExternalStutterAdvisory(
            string id,
            ExternalStutterCategory category,
            string title,
            IReadOnlyList<string> detectedSources,
            string recommendation)
        {
            Id = id;
            Category = category;
            Title = title;
            DetectedSources = detectedSources;
            Recommendation = recommendation;
        }

        public string Id { get; }
        public ExternalStutterCategory Category { get; }
        public string Title { get; }
        public IReadOnlyList<string> DetectedSources { get; }
        public string Recommendation { get; }
    }

    /// <summary>
    /// Detects external background apps or Windows power settings known to cause periodic
    /// frame-time stutters and produces concrete recommendations without closing or pausing anything.
    /// </summary>
    public static class ExternalStutterAdvisor
    {
        public static readonly Guid PowerSaverSchemeGuid = new Guid("a1841308-3541-4fab-bc81-f71556f20b4a");

        private static readonly HashSet<string> AnimatedWallpaperProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "wallpaper64",
            "wallpaper32",
            "webwallpaper64",
            "webwallpaper32",
            "lively",
            "livelywpf",
            "deskscapes",
        };

        private static readonly HashSet<string> OverlayProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "nvidia overlay",
            "nvidia share",
            "nvsphelper64",
            "gameoverlayui",
            "gameoverlayui64",
            "discord",
            "rtss",
            "obs64",
            "obs32",
            "overwolf",
            "medalencoder",
        };

        public static IReadOnlyList<ExternalStutterAdvisory> DetectCurrent()
        {
            var names = new List<string>();
            try
            {
                foreach (var proc in Process.GetProcesses())
                {
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(proc.ProcessName))
                            names.Add(proc.ProcessName);
                    }
                    catch
                    {
                        // Ignore processes whose metadata cannot be queried.
                    }
                    finally
                    {
                        proc.Dispose();
                    }
                }
            }
            catch
            {
                // Non-fatal: return whatever could be collected.
            }

            return Evaluate(names, TryGetActivePowerSchemeGuid());
        }

        public static IReadOnlyList<ExternalStutterAdvisory> Evaluate(
            IEnumerable<string> processNames,
            Guid? activePowerSchemeGuid)
        {
            var advisories = new List<ExternalStutterAdvisory>();
            var normalized = (processNames ?? Array.Empty<string>())
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(NormalizeProcessName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var wallpapers = normalized.Where(AnimatedWallpaperProcesses.Contains).ToList();
            if (wallpapers.Count > 0)
            {
                advisories.Add(new ExternalStutterAdvisory(
                    id: "animated-wallpaper",
                    category: ExternalStutterCategory.AnimatedWallpaper,
                    title: $"Animated desktop wallpaper running ({string.Join(", ", wallpapers)})",
                    detectedSources: wallpapers,
                    recommendation: "Configure your wallpaper app (e.g. Wallpaper Engine / Lively) to pause when a fullscreen or maximized app runs; active animated wallpapers can consume ~25% GPU and cause periodic hitches."));
            }

            var overlays = normalized.Where(OverlayProcesses.Contains).ToList();
            if (overlays.Count > 0)
            {
                advisories.Add(new ExternalStutterAdvisory(
                    id: "overlay-capture",
                    category: ExternalStutterCategory.OverlayOrCapture,
                    title: $"Overlay or capture app running ({string.Join(", ", overlays)})",
                    detectedSources: overlays,
                    recommendation: "If you see periodic micro-stutters, disable the in-game overlay or Instant Replay / background capture for Astro Bot."));
            }

            if (activePowerSchemeGuid.HasValue && activePowerSchemeGuid.Value == PowerSaverSchemeGuid)
            {
                advisories.Add(new ExternalStutterAdvisory(
                    id: "power-saver",
                    category: ExternalStutterCategory.PowerPlan,
                    title: "Windows Power Saver plan is active",
                    detectedSources: new[] { "Power Saver" },
                    recommendation: "Switch Windows Power Options to Balanced or High Performance so CPU core clocks and timers do not throttle during gameplay."));
            }

            return advisories;
        }

        public static string FormatSummary(IReadOnlyList<ExternalStutterAdvisory> advisories)
        {
            if (advisories == null || advisories.Count == 0)
                return string.Empty;

            return string.Join(
                Environment.NewLine + Environment.NewLine,
                advisories.Select(a => $"{a.Title}\n{a.Recommendation}"));
        }

        private static string NormalizeProcessName(string raw)
        {
            var trimmed = raw.Trim();
            return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? trimmed.Substring(0, trimmed.Length - 4)
                : trimmed;
        }

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr hMem);

        private static Guid? TryGetActivePowerSchemeGuid()
        {
            IntPtr ptr = IntPtr.Zero;
            try
            {
                if (PowerGetActiveScheme(IntPtr.Zero, out ptr) == 0 && ptr != IntPtr.Zero)
                    return Marshal.PtrToStructure<Guid>(ptr);
            }
            catch
            {
                // Non-Windows or restricted environment.
            }
            finally
            {
                if (ptr != IntPtr.Zero)
                    LocalFree(ptr);
            }
            return null;
        }
    }
}
