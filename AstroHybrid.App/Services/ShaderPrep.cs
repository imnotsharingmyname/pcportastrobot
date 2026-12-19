using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AstroHybrid.App.Services
{
    // Shader preparation before the first Play: the runtime ships a pipeline list
    // (Build\RunHybrid\PipelineLists\PPSA21567.kyplst, offsets and hashes only, no game code); Kyty builds every
    // shader and pipeline of it (KYTY_PIPELINE_LIST_PREPARE=1), saves its caches and exits. Without it a new
    // player meets hundreds of skipped draws and stutters while the game builds them on the fly.
    // Runs again when kyty_gpu.dll, the list, the graphics driver or the game's KYTY_* switches change.
    public static class ShaderPrep
    {
        public enum Result { Done, NoList, Failed, Cancelled }

        private const string MarkerFile = "astrohybrid-prepared.txt";

        // Run-AstroHybrid.bat with this variable set to 1 prints the environment the game would start with
        // (its defaults and u59-preset.cmd applied over the launcher's variables) and does not start it.
        public const string PrintEnvironmentVariable = "ASTROHYBRID_PRINT_ENV";

        // KYTY_* switches that only change the window, presentation, thread scheduling or submission, and
        // the preparation run's own switches. Every other KYTY_* value is part of the marker key: Kyty's
        // program cache records the raw value of each codegen switch (CodegenFingerprint) and drops a file
        // written under other values, and pipelines built from other SPIR-V never match. A switch missing
        // here costs one more preparation; a codegen switch wrongly listed here would cost a first session
        // of late shader compiles, so the list stays limited to what the launcher sets for presentation.
        private static readonly HashSet<string> RuntimeOnlySwitches = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "KYTY_GPU_WIDTH", "KYTY_GPU_HEIGHT", "KYTY_GPU_FULLSCREEN", "KYTY_GPU_PRESENT_MODE", "KYTY_GPU_HOST_MODULE",
            "KYTY_CP_PRIORITY", "KYTY_SUBMIT_WAIT_BEFORE_SIGNAL", "KYTY_HANG_WATCHDOG",
            "KYTY_PIPELINE_LIST", "KYTY_PIPELINE_LIST_CROSS", "KYTY_PIPELINE_LIST_PREPARE",
            // Whether a draw waits for its new pipeline or is skipped meanwhile: nothing it builds changes.
            SkipSwitch
        };

        public static string ListPath(string runHybrid) => Path.Combine(runHybrid, "PipelineLists", "PPSA21567.kyplst");

        // A pipeline list recorded with this port's own Kyty build (Tools\hybrid\record_pipeline_list.ps1). The shipped
        // list was recorded by players on upstream Kyty int22: its shaders and compute pipelines are rebuilt here, but its
        // graphics pipelines never match the ones this build creates (another revision describes their state
        // differently), so on their own they leave every level's graphics pipelines to compile during play.
        public const string HybridListFile = "PPSA21567.hybrid.kyplst";

        public static string HybridListPath(string runHybrid) => Path.Combine(runHybrid, "PipelineLists", HybridListFile);

        // The KYTY_PIPELINE_LIST value of each preparation pass, in order: the shipped list ("1" names
        // PipelineLists\PPSA21567.kyplst), then the hybrid-recorded list. Kyty prepares one list per run, and its list
        // tool cannot merge lists stamped for different game versions.
        public static IReadOnlyList<string> ListSettings(string runHybrid)
        {
            var settings = new List<string>();
            if (File.Exists(ListPath(runHybrid))) settings.Add("1");
            if (File.Exists(HybridListPath(runHybrid))) settings.Add(Path.Combine("PipelineLists", HybridListFile));
            return settings;
        }

        private static string MarkerPath(string runHybrid) => Path.Combine(runHybrid, "_PipelineCache", MarkerFile);

        // Use the launcher's chosen executable, with the same fallback order as the batch file.
        public static string? ExecutablePath(string runHybrid, IReadOnlyDictionary<string, string> variables)
        {
            var chosen = EffectiveValue(variables, "ASTROHYBRID_EXE");
            if (!string.IsNullOrEmpty(chosen))
            {
                var path = Path.Combine(runHybrid, chosen);
                return File.Exists(path) ? path : null;
            }
            return new[] { "AstroBot-NonRT-SoftAssert.exe", "AstroBot-NonRT.exe", "AstroBot.exe" }
                .Select(name => Path.Combine(runHybrid, name))
                .FirstOrDefault(File.Exists);
        }

        private static string? EffectiveValue(IReadOnlyDictionary<string, string> variables, string name) =>
            variables.TryGetValue(name, out var value) ? value : Environment.GetEnvironmentVariable(name);

        // launchEnvironment: what Run-AstroHybrid.bat starts the game with (LauncherService.ReadLaunchEnvironment),
        // or null when it could not be read; the launcher's variables and this process's environment stand in.
        public static bool Needed(string runHybrid, IReadOnlyDictionary<string, string> variables,
            IReadOnlyDictionary<string, string>? launchEnvironment = null)
        {
            try
            {
                if (EffectiveValue(variables, "ASTROHYBRID_SHADER_PREP") == "0" ||
                    EffectiveValue(variables, "ASTROHYBRID_SHADER_LIST") == "0" ||
                    EffectiveValue(variables, "ASTROHYBRID_SHADER_CACHE") == "0")
                    return false;
                if (ListSettings(runHybrid).Count == 0 || ExecutablePath(runHybrid, variables) == null) return false;
                var marker = MarkerPath(runHybrid);
                if (!File.Exists(marker)) return true;
                var lines = File.ReadAllLines(marker);
                if (lines.Length == 0 || lines[0].Trim() != Key(runHybrid, variables, launchEnvironment)) return true;
                return CacheLost(runHybrid, lines);
            }
            catch
            {
                return false;
            }
        }

        // The driver cache the preparation wrote (Kyty's _PipelineCache\<title>.bin) and the size it had then, on the
        // marker's second line. Kyty only adds to that file, except when it rejects it (damaged, or written by another
        // driver or GPU) or starts over beyond its 512 MB cap: then it holds far less than the preparation built, and the
        // next Play prepares again instead of compiling everything during the session.
        public const string DriverCacheFile = "PPSA21567.bin";
        private const string CacheSizePrefix = "driver cache bytes ";

        private static string DriverCachePath(string runHybrid) => Path.Combine(runHybrid, "_PipelineCache", DriverCacheFile);

        private static bool CacheLost(string runHybrid, string[] markerLines)
        {
            if (markerLines.Length < 2 || !markerLines[1].StartsWith(CacheSizePrefix, StringComparison.Ordinal)) return false;
            if (!long.TryParse(markerLines[1].Substring(CacheSizePrefix.Length).Trim(), out var prepared) || prepared <= 0) return false;
            var cache = new FileInfo(DriverCachePath(runHybrid));
            return !cache.Exists || cache.Length < prepared / 2;
        }

        public static void MarkDone(string runHybrid, IReadOnlyDictionary<string, string> variables,
            IReadOnlyDictionary<string, string>? launchEnvironment = null)
        {
            try
            {
                Directory.CreateDirectory(Path.Combine(runHybrid, "_PipelineCache"));
                var text = Key(runHybrid, variables, launchEnvironment);
                var cache = new FileInfo(DriverCachePath(runHybrid));
                if (cache.Exists) text += "\n" + CacheSizePrefix + cache.Length;
                // Write the marker whole or not at all: a half-written one would read as another key (one more preparation).
                var marker = MarkerPath(runHybrid);
                var temp = marker + ".tmp";
                File.WriteAllText(temp, text);
                if (File.Exists(marker)) File.Replace(temp, marker, null);
                else File.Move(temp, marker);
            }
            catch { }
        }

        private static string Key(string runHybrid, IReadOnlyDictionary<string, string> variables,
            IReadOnlyDictionary<string, string>? launchEnvironment)
        {
            var dll = new FileInfo(Path.Combine(runHybrid, "kyty_gpu.dll"));
            var list = new FileInfo(ListPath(runHybrid));
            var preset = new FileInfo(Path.Combine(runHybrid, "u59-preset.json"));
            string Stamp(FileInfo f) => f.Exists ? $"{f.Length}:{f.LastWriteTimeUtc.Ticks}" : "none";
            var executable = ExecutablePath(runHybrid, variables);
            var variant = executable == null ? "none" : $"{Path.GetFileName(executable)} {Stamp(new FileInfo(executable))}";
            var gpu = EffectiveValue(variables, "ANYPS5_GPU") ?? "auto";
            var hybrid = new FileInfo(HybridListPath(runHybrid));
            var hybridPart = hybrid.Exists ? $" | hybrid list {Stamp(hybrid)}" : "";
            var switches = SwitchDigest(launchEnvironment ?? FallbackEnvironment(variables));
            return $"renderer {Stamp(dll)} | list {Stamp(list)}{hybridPart} | preset {Stamp(preset)} | variant {variant} | gpu {gpu} | switches {switches} | drivers {Drivers()}";
        }

        // This process's environment with the launcher's variables on top: what the game sees, minus the
        // batch file's own defaults.
        private static Dictionary<string, string> FallbackEnvironment(IReadOnlyDictionary<string, string> variables)
        {
            var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            {
                if (entry.Key is string name && entry.Value is string value) environment[name] = value;
            }
            foreach (var kvp in variables) environment[kvp.Key] = kvp.Value;
            return environment;
        }

        // SHA-256 (first 16 hex digits) over the sorted NAME=VALUE pairs of every KYTY_* variable except the
        // runtime-only ones. Names compare case-insensitively, as Windows environment names do.
        public static string SwitchDigest(IReadOnlyDictionary<string, string> environment)
        {
            var text = new StringBuilder();
            foreach (var kvp in environment
                .Where(e => e.Key.StartsWith("KYTY_", StringComparison.OrdinalIgnoreCase) && !RuntimeOnlySwitches.Contains(e.Key))
                .OrderBy(e => e.Key.ToUpperInvariant(), StringComparer.Ordinal))
            {
                text.Append(kvp.Key.ToUpperInvariant()).Append('=').Append(kvp.Value).Append('\n');
            }
            using var sha = SHA256.Create();
            var digest = sha.ComputeHash(Encoding.UTF8.GetBytes(text.ToString()));
            return string.Concat(digest.Take(8).Select(b => b.ToString("x2")));
        }

        // Parses the NAME=VALUE lines of cmd's "set" (Run-AstroHybrid.bat with ASTROHYBRID_PRINT_ENV=1).
        // Skips lines without a name, such as cmd's per-drive "=C:" entries, and drops the print switch itself.
        public static Dictionary<string, string> ParseEnvironment(IEnumerable<string> lines)
        {
            var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines)
            {
                var separator = line.IndexOf('=');
                if (separator <= 0) continue;
                environment[line.Substring(0, separator)] = line.Substring(separator + 1);
            }
            environment.Remove(PrintEnvironmentVariable);
            return environment;
        }

        private static string Drivers()
        {
            try
            {
                var found = new List<string>();
                using var searcher = new ManagementObjectSearcher("SELECT Name, DriverVersion, PNPDeviceID FROM Win32_VideoController");
                foreach (ManagementObject card in searcher.Get())
                {
                    var pnp = card["PNPDeviceID"]?.ToString() ?? "";
                    if (!pnp.StartsWith("PCI", StringComparison.OrdinalIgnoreCase)) continue;
                    found.Add($"{card["Name"]} {card["DriverVersion"]}");
                }
                found.Sort(StringComparer.Ordinal);
                return found.Count == 0 ? "unknown" : string.Join(", ", found);
            }
            catch
            {
                return "unknown";
            }
        }

        public static string? Step(string line)
        {
            if (line.StartsWith("Pipeline list:", StringComparison.Ordinal) && line.Contains("shaders match"))
                return "Loading shader list...";
            if (line.StartsWith("Prepare shaders: building", StringComparison.Ordinal))
                return "Compiling shaders and pipelines...";
            if (line.StartsWith("Pipeline journal: replay done", StringComparison.Ordinal))
                return "Saving shader cache...";
            return null;
        }

        public static bool IsDone(string line) => line.StartsWith("Prepare shaders: done", StringComparison.Ordinal);

        public static bool IsNoList(string line) => line.StartsWith("Prepare shaders: no usable pipeline list", StringComparison.Ordinal);

        // Logs\shader-prep.log: the helper's preparation lines (list, shader, pipeline, cache and summary lines).
        public const string LogFile = "shader-prep.log";

        public const string SkipSwitch = "KYTY_PIPELINE_SKIP";

        // Kyty's preset (KYTY_PIPELINE_SKIP=auto, Kyty patch 0174) keeps every draw while new pipelines build quickly,
        // as they do once prepared (a driver-cache hit or a 1-2 ms unoptimized build), and starts skipping draws that
        // only change the picture at the first build of 50 ms or more. A game started without a finished preparation
        // ("Play now", a closed or failed preparation, no window to show it) builds most new pipelines from nothing,
        // 0.2-1.3 s each on an RTX 5070 Ti, so that run skips from the start (=1, as in 1.2.41) instead of after a
        // first stall. A value the player set is kept. True when the switch was set.
        public static bool SkipDrawsWhileUnprepared(IDictionary<string, string> variables)
        {
            if (variables.ContainsKey(SkipSwitch) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(SkipSwitch)))
                return false;
            variables[SkipSwitch] = "1";
            return true;
        }

        private static readonly string[] LoggedPrefixes =
        {
            "Pipeline list:", "Prepare shaders:", "Shader precompile:", "Pipeline replay:", "Pipeline journal:",
            "Compute prewarm:", "Software RT pipelines:", "Vulkan pipeline cache:", "Program cache:", "Pipelines 10s:"
        };

        public static bool IsLogged(string line)
        {
            foreach (var prefix in LoggedPrefixes)
            {
                if (line.StartsWith(prefix, StringComparison.Ordinal)) return true;
            }
            return false;
        }
    }
}
