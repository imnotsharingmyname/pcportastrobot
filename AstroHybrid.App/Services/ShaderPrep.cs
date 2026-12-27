using System;
using System.Collections.Generic;
using System.Globalization;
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
        // AdvancedFailed: the normal lists are prepared (Play uses them) and the advanced list failed or is not usable.
        public enum Result { Done, NoList, Failed, Cancelled, AdvancedFailed }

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
            "KYTY_MAILBOX_FREE_FLIPS", "KYTY_CP_PRIORITY", "KYTY_SUBMIT_WAIT_BEFORE_SIGNAL", "KYTY_HANG_WATCHDOG",
            "KYTY_PIPELINE_LIST", "KYTY_PIPELINE_LIST_CROSS", "KYTY_PIPELINE_LIST_PREPARE",
            // Which thread looks up the buffers a draw reads (Kyty 0300).
            "KYTY_DRAW_PREP_VIEWS",
            // Whether the game waits for the GPU to read bytes the GPU did not write (Kyty 0302).
            "KYTY_READ_FAULT_CPU_BYTES",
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
        public static IReadOnlyList<string> ListSettings(string runHybrid) => ListSettings(runHybrid, Mode.Normal);

        // Normal (the default, quick): the shipped and hybrid lists. Advanced (optional, longer before the first Play):
        // those, then the advanced list, recorded with this port's build in stretches the normal lists do not reach
        // (bosses, later zones, cutscenes, effects that first appear deep into a level). Its pipelines already in the
        // caches (shared with the normal lists) are found as known and cost little, so switching from Normal to
        // Advanced only builds what is new.
        public enum Mode { Normal = 0, Advanced = 1 }

        public static IReadOnlyList<string> ListSettings(string runHybrid, Mode mode)
        {
            var settings = new List<string>();
            if (File.Exists(ListPath(runHybrid))) settings.Add("1");
            if (File.Exists(HybridListPath(runHybrid))) settings.Add(Path.Combine("PipelineLists", HybridListFile));
            if (mode == Mode.Advanced && File.Exists(AdvancedListPath(runHybrid))) settings.Add(AdvancedListSetting);
            return settings;
        }

        public const string AdvancedListFile = "PPSA21567.advanced.kyplst";

        // What the advanced list holds, one line per recorded stretch (level, what was played, entries), shipped next to it.
        public const string AdvancedDescriptionFile = "PPSA21567.advanced.txt";

        public static string AdvancedListPath(string runHybrid) => Path.Combine(runHybrid, "PipelineLists", AdvancedListFile);

        public static string AdvancedListSetting => Path.Combine("PipelineLists", AdvancedListFile);

        // ASTROHYBRID_SHADER_PREP_MODE=normal|advanced: the mode for a launch from the batch file, the --prepare-shaders
        // command or a test, over the launcher's saved choice.
        public const string ModeVariable = "ASTROHYBRID_SHADER_PREP_MODE";

        public static Mode ModeFromSetting(int setting) => setting == (int)Mode.Advanced ? Mode.Advanced : Mode.Normal;

        public static Mode EffectiveMode(Mode chosen, IReadOnlyDictionary<string, string> variables)
        {
            var value = EffectiveValue(variables, ModeVariable)?.Trim();
            if (string.Equals(value, "advanced", StringComparison.OrdinalIgnoreCase)) return Mode.Advanced;
            if (string.Equals(value, "normal", StringComparison.OrdinalIgnoreCase)) return Mode.Normal;
            return chosen;
        }

        public static string ModeName(Mode mode) => mode == Mode.Advanced ? "Advanced" : "Normal";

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

        // Whether Play has to prepare first in this mode: the normal lists unless they are prepared for these settings,
        // and in Advanced the advanced list unless its pass completed (or failed, until Prepare now retries it) for
        // the same settings and the same list file.
        public static bool Needed(string runHybrid, IReadOnlyDictionary<string, string> variables,
            IReadOnlyDictionary<string, string>? launchEnvironment, Mode mode, bool retryFailed = false) =>
            PendingPasses(runHybrid, variables, launchEnvironment, mode, retryFailed).Count > 0;

        // The KYTY_PIPELINE_LIST values a preparation in this mode still has to run, in order. The normal lists are one
        // unit (the marker): all of them run again when it is not valid, and Kyty's own checkpoints (0173) make the
        // pipelines a previous run saved cost a driver-cache hit. The advanced pass runs on its own once they are done.
        public static IReadOnlyList<string> PendingPasses(string runHybrid, IReadOnlyDictionary<string, string> variables,
            IReadOnlyDictionary<string, string>? launchEnvironment, Mode mode, bool retryFailed = false)
        {
            var pending = new List<string>();
            try
            {
                if (Disabled(variables) || ExecutablePath(runHybrid, variables) == null) return pending;
                var normal = ListSettings(runHybrid, Mode.Normal);
                var normalNeeded = normal.Count > 0 && Needed(runHybrid, variables, launchEnvironment);
                if (normalNeeded) pending.AddRange(normal);
                if (mode == Mode.Advanced && File.Exists(AdvancedListPath(runHybrid)))
                {
                    var record = normalNeeded ? null : AdvancedRecord(runHybrid, variables, launchEnvironment);
                    if (record == null || (record.Status != CoverageStatus.Done && (retryFailed || record.Status != CoverageStatus.Failed)))
                        pending.Add(AdvancedListSetting);
                }
            }
            catch
            {
                pending.Clear();
            }
            return pending;
        }

        private static bool Disabled(IReadOnlyDictionary<string, string> variables) =>
            EffectiveValue(variables, "ASTROHYBRID_SHADER_PREP") == "0" ||
            EffectiveValue(variables, "ASTROHYBRID_SHADER_LIST") == "0" ||
            EffectiveValue(variables, "ASTROHYBRID_SHADER_CACHE") == "0";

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
        public const string DriverCacheOverflowFile = DriverCacheFile + ".overflow";
        private const string CacheSizePrefix = "driver cache bytes ";
        // Kyty 0303 numbers the prepared files after the first (.overflow2, .overflow3, ...) and stops at eight.
        public const int MaxDriverCacheOverflowFiles = 8;

        private static string OverflowSuffix(int index) => index == 1 ? "" : index.ToString(CultureInfo.InvariantCulture);
        public static string DriverCacheOverflow(int index) => DriverCacheOverflowFile + OverflowSuffix(index);
        private static string OverflowSizePrefix(int index) => "driver cache overflow" + OverflowSuffix(index) + " bytes ";

        private static FileInfo DriverCache(string runHybrid, string file) =>
            new FileInfo(Path.Combine(runHybrid, "_PipelineCache", file));

        private static bool CacheLost(string runHybrid, string[] markerLines)
        {
            return CacheFileLost(runHybrid, markerLines, DriverCacheFile, CacheSizePrefix) ||
                   Enumerable.Range(1, MaxDriverCacheOverflowFiles).Any(index =>
                       CacheFileLost(runHybrid, markerLines, DriverCacheOverflow(index), OverflowSizePrefix(index)));
        }

        private static bool CacheFileLost(string runHybrid, string[] markerLines, string file, string prefix)
        {
            var line = markerLines.Skip(1).FirstOrDefault(value => value.StartsWith(prefix, StringComparison.Ordinal));
            if (line == null) return false;
            if (!long.TryParse(line.Substring(prefix.Length).Trim(), out var prepared) || prepared <= 0) return true;
            var cache = DriverCache(runHybrid, file);
            return !cache.Exists || cache.Length < prepared / 2;
        }

        public static void MarkDone(string runHybrid, IReadOnlyDictionary<string, string> variables,
            IReadOnlyDictionary<string, string>? launchEnvironment = null)
        {
            try
            {
                Directory.CreateDirectory(Path.Combine(runHybrid, "_PipelineCache"));
                var text = Key(runHybrid, variables, launchEnvironment);
                var cache = DriverCache(runHybrid, DriverCacheFile);
                if (cache.Exists && cache.Length > 0) text += "\n" + CacheSizePrefix + cache.Length;
                for (var index = 1; index <= MaxDriverCacheOverflowFiles; ++index)
                {
                    var overflow = DriverCache(runHybrid, DriverCacheOverflow(index));
                    if (overflow.Exists && overflow.Length > 0) text += "\n" + OverflowSizePrefix(index) + overflow.Length;
                }
                // Write the marker whole or not at all: a half-written one would read as another key (one more preparation).
                var marker = MarkerPath(runHybrid);
                var temp = marker + ".tmp";
                File.WriteAllText(temp, text);
                if (File.Exists(marker)) File.Replace(temp, marker, null);
                else File.Move(temp, marker);
            }
            catch { }
        }

        // Coverage record, _PipelineCache\astrohybrid-shader-coverage.txt: what each preparation pass completed and for
        // which inputs. The first line holds the marker key (renderer, lists, preset, executable, GPU, effective KYTY_*
        // codegen switches, drivers); a later key starts the file over. Then one tab-separated line per list, the latest
        // run of each: list, list file stamp, done/failed, UTC time, seconds, shaders, pipelines, built, known, failed
        // entries, detail. The advanced pass counts as done only with this key and its list's current stamp.
        public const string CoverageFile = "astrohybrid-shader-coverage.txt";

        public enum CoverageStatus { Done, Failed }

        public sealed class CoverageRecord
        {
            public string List { get; set; } = "";
            public string Stamp { get; set; } = "";
            public CoverageStatus Status { get; set; }
            public DateTime TimeUtc { get; set; }
            public double Seconds { get; set; }
            public long Shaders { get; set; }
            public long Pipelines { get; set; }
            public long Built { get; set; }
            public long Known { get; set; }
            public long FailedEntries { get; set; }
            public string Detail { get; set; } = "";

            internal string Format() => string.Join("\t", "pass", List, Stamp, Status == CoverageStatus.Done ? "done" : "failed",
                TimeUtc.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
                Seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture), Shaders, Pipelines, Built, Known, FailedEntries,
                Detail.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' '));

            internal static CoverageRecord? Parse(string line)
            {
                var f = line.Split('\t');
                if (f.Length < 11 || f[0] != "pass") return null;
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                long L(string s) => long.TryParse(s, System.Globalization.NumberStyles.Integer, inv, out var v) ? v : 0;
                return new CoverageRecord
                {
                    List = f[1],
                    Stamp = f[2],
                    Status = f[3] == "done" ? CoverageStatus.Done : CoverageStatus.Failed,
                    TimeUtc = DateTime.TryParse(f[4], inv, System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? t : DateTime.MinValue,
                    Seconds = double.TryParse(f[5], System.Globalization.NumberStyles.Float, inv, out var s) ? s : 0,
                    Shaders = L(f[6]), Pipelines = L(f[7]), Built = L(f[8]), Known = L(f[9]), FailedEntries = L(f[10]),
                    Detail = f.Length > 11 ? f[11] : ""
                };
            }
        }

        private static string CoveragePath(string runHybrid) => Path.Combine(runHybrid, "_PipelineCache", CoverageFile);

        private static string ListFilePath(string runHybrid, string listSetting) =>
            listSetting == "1" ? ListPath(runHybrid) : Path.Combine(runHybrid, listSetting);

        private static string FileStamp(string path)
        {
            var f = new FileInfo(path);
            return f.Exists ? $"{f.Length}:{f.LastWriteTimeUtc.Ticks}" : "none";
        }

        // The records written under the current key (empty when the settings, lists or drivers changed since).
        public static IReadOnlyList<CoverageRecord> ReadCoverage(string runHybrid, IReadOnlyDictionary<string, string> variables,
            IReadOnlyDictionary<string, string>? launchEnvironment)
        {
            var records = new List<CoverageRecord>();
            try
            {
                var path = CoveragePath(runHybrid);
                if (!File.Exists(path)) return records;
                var lines = File.ReadAllLines(path);
                if (lines.Length == 0 || lines[0] != "key " + Key(runHybrid, variables, launchEnvironment)) return records;
                foreach (var line in lines.Skip(1))
                {
                    var record = CoverageRecord.Parse(line);
                    if (record != null) records.Add(record);
                }
            }
            catch { }
            return records;
        }

        private static CoverageRecord? AdvancedRecord(string runHybrid, IReadOnlyDictionary<string, string> variables,
            IReadOnlyDictionary<string, string>? launchEnvironment)
        {
            var stamp = FileStamp(AdvancedListPath(runHybrid));
            return ReadCoverage(runHybrid, variables, launchEnvironment)
                .LastOrDefault(r => string.Equals(r.List, AdvancedListSetting, StringComparison.OrdinalIgnoreCase) && r.Stamp == stamp);
        }

        // Records one pass (replacing an earlier record of the same list), written whole through a temporary file.
        public static void RecordPass(string runHybrid, IReadOnlyDictionary<string, string> variables,
            IReadOnlyDictionary<string, string>? launchEnvironment, string listSetting, CoverageStatus status, PassSummary? summary,
            string detail = "")
        {
            try
            {
                Directory.CreateDirectory(Path.Combine(runHybrid, "_PipelineCache"));
                var keyLine = "key " + Key(runHybrid, variables, launchEnvironment);
                var path = CoveragePath(runHybrid);
                var kept = new List<string> { keyLine };
                if (File.Exists(path))
                {
                    var lines = File.ReadAllLines(path);
                    if (lines.Length > 0 && lines[0] == keyLine)
                        kept.AddRange(lines.Skip(1).Where(l => !string.Equals(CoverageRecord.Parse(l)?.List, listSetting, StringComparison.OrdinalIgnoreCase)));
                }
                var record = new CoverageRecord
                {
                    List = listSetting,
                    Stamp = FileStamp(ListFilePath(runHybrid, listSetting)),
                    Status = status,
                    TimeUtc = DateTime.UtcNow,
                    Seconds = summary?.Seconds ?? 0,
                    Shaders = summary?.Shaders ?? 0,
                    Pipelines = summary?.Pipelines ?? 0,
                    Built = summary?.Built ?? 0,
                    Known = summary?.Known ?? 0,
                    FailedEntries = summary?.Failed ?? 0,
                    Detail = detail
                };
                kept.Add(record.Format());
                var temp = path + ".tmp";
                File.WriteAllText(temp, string.Join("\n", kept) + "\n");
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch { }
        }

        // What a preparation pass reported, from the helper's lines (for the coverage record and the log):
        //   "Shader precompile: done, 772/772: 772 compiled, 0 present, 0 skipped, 0 failed, 9.5 s"
        //   "Pipeline replay: 1510/1510 (100%): 379 built, 1131 known, 0 not published, 0 failed, 20.0 s"
        //   "Prepare shaders: done in 19.1 s (...)"
        public sealed class PassSummary
        {
            private const string VerifiedSave = "Prepare shaders: saved driver cache verified";
            private static readonly System.Text.RegularExpressions.Regex ShaderDone = new System.Text.RegularExpressions.Regex(
                @"^Shader precompile: done, (\d+)/(\d+)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            private static readonly System.Text.RegularExpressions.Regex Replay = new System.Text.RegularExpressions.Regex(
                @"^Pipeline replay: (\d+)/(\d+) \([^)]*\): (\d+) built, (\d+) known(?:.*?, (\d+) failed)?", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            private static readonly System.Text.RegularExpressions.Regex Done = new System.Text.RegularExpressions.Regex(
                @"^Prepare shaders: done in ([0-9.]+) s", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

            public long Shaders { get; private set; }
            public long Pipelines { get; private set; }
            public long Built { get; private set; }
            public long Known { get; private set; }
            public long Failed { get; private set; }
            public int? ExitCode { get; set; }
            public double Seconds { get; private set; }
            public bool CacheVerified { get; private set; }
            public bool Completed { get; private set; }

            public void Update(string line)
            {
                if (string.IsNullOrEmpty(line)) return;
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                System.Text.RegularExpressions.Match m;
                if ((m = ShaderDone.Match(line)).Success) Shaders = long.Parse(m.Groups[2].Value, inv);
                else if ((m = Replay.Match(line)).Success)
                {
                    Pipelines = long.Parse(m.Groups[2].Value, inv);
                    Built = long.Parse(m.Groups[3].Value, inv);
                    Known = long.Parse(m.Groups[4].Value, inv);
                    if (m.Groups[5].Success) Failed = long.Parse(m.Groups[5].Value, inv);
                }
                else if (string.Equals(line, VerifiedSave, StringComparison.Ordinal)) CacheVerified = true;
                else if ((m = Done.Match(line)).Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, inv, out var s))
                {
                    Seconds = s;
                    Completed = CacheVerified;
                }
            }
        }

        // One line for the Advanced page: what is prepared for the current settings in the chosen mode and what Play
        // will still do. Reads files only (the caller supplies the batch file's environment).
        public static string Describe(string runHybrid, IReadOnlyDictionary<string, string> variables,
            IReadOnlyDictionary<string, string>? launchEnvironment, Mode mode)
        {
            try
            {
                if (Disabled(variables)) return "Shader preparation is off (Persistent Shader Cache is unchecked).";
                if (ListSettings(runHybrid, Mode.Normal).Count == 0)
                    return "This installation has no pipeline list: shaders compile while playing.";
                if (ExecutablePath(runHybrid, variables) == null) return "The selected game executable is missing: nothing to prepare.";
                var advancedExists = File.Exists(AdvancedListPath(runHybrid));
                if (Needed(runHybrid, variables, launchEnvironment))
                {
                    var passes = PendingPasses(runHybrid, variables, launchEnvironment, mode).Count;
                    return $"Not prepared for the current settings. Play (or Prepare now) runs the {ModeName(mode)} preparation first: " +
                           $"{passes} list(s). What is compiled is kept if you stop.";
                }
                var marker = new FileInfo(MarkerPath(runHybrid));
                var normalText = $"Normal preparation complete ({marker.LastWriteTime:yyyy-MM-dd HH:mm}).";
                if (mode == Mode.Normal)
                    return advancedExists ? normalText + " Advanced can prepare one more list (bosses, later zones, cutscenes)." : normalText;
                if (!advancedExists)
                    return $"Advanced list not found ({Path.Combine("Build", "RunHybrid", AdvancedListSetting)}): the Normal preparation is in use. {normalText}";
                var record = AdvancedRecord(runHybrid, variables, launchEnvironment);
                if (record == null)
                    return normalText + " Advanced list pending: Play or Prepare now builds it (it takes longer; progress is kept if you stop).";
                if (record.Status == CoverageStatus.Failed)
                    return $"Advanced list failed ({record.Detail}, {record.TimeUtc.ToLocalTime():yyyy-MM-dd HH:mm}). The Normal preparation is " +
                           "complete and in use; Prepare now tries the advanced list again.";
                return $"Advanced preparation complete ({record.TimeUtc.ToLocalTime():yyyy-MM-dd HH:mm}): {record.Built} pipelines " +
                       $"beyond Normal, {record.Known} already prepared, in {record.Seconds:0} s.";
            }
            catch (Exception ex)
            {
                return "Could not read the shader preparation state: " + ex.Message;
            }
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
        // only change the picture at the first build of 50 ms or more. A game started without a finished normal
        // preparation ("Play now", a closed or failed preparation, no window to show it) builds most new pipelines from
        // nothing, 0.2-1.3 s each on an RTX 5070 Ti. Kyty 0215 turns =1 off while fast-first (the preset) builds new
        // pipelines at once, because =1 then only drops geometry; so that run asks for =auto explicitly: one stall at
        // the first slow build, then the draws of slow builds are skipped. A value the player set is kept. True when
        // the switch was set.
        public const string SkipWhileUnpreparedValue = "auto";

        public static bool SkipDrawsWhileUnprepared(IDictionary<string, string> variables)
        {
            if (variables.ContainsKey(SkipSwitch) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(SkipSwitch)))
                return false;
            variables[SkipSwitch] = SkipWhileUnpreparedValue;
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
