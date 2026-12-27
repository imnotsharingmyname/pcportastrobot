using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using AstroHybrid.App.Models;
using AstroHybrid.App.Views;

namespace AstroHybrid.App.Services
{
    public class LauncherService
    {
        private readonly string _rootDirectory;
        private readonly SettingsManager _settingsManager;

        // Run-AstroHybrid.bat returns this when the run logs were in use and no game was started.
        internal const int LogsInUseExitCode = 32;

        // How long a game that was told to end may take before the player is told. Closing normally takes a few
        // seconds at most: Windows only has to release the game's memory.
        internal TimeSpan CloseTimeout { get; set; } = TimeSpan.FromSeconds(20);
        internal TimeSpan LogsTimeout { get; set; } = TimeSpan.FromSeconds(3);

        // When the last run script was started: only logs written since then belong to that run.
        internal DateTime? LastLaunchStartedUtc { get; private set; }

        private string RunHybridPath => Path.Combine(_rootDirectory, "Build", "RunHybrid");

        public LauncherService(string rootDirectory)
        {
            _rootDirectory = rootDirectory;
            _settingsManager = new SettingsManager(rootDirectory);
        }

        public string RootDirectory => _rootDirectory;
        // The game's display as DXGI describes it (tests replace it).
        internal Func<HdrDisplayInfo?> HdrDisplayProbe { get; set; } = HdrDisplay.Primary;

        private void AppendDebugLog(string message)
        {
            try
            {
                var logPath = Path.Combine(_rootDirectory, "Logs", "astrohybrid-debug.log");
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}\n");
            }
            catch { }
        }

        public async Task<int> LaunchGameAsync(AppSettings settings, HardwareInfo? hardware = null)
        {
            var batPath = Path.Combine(_rootDirectory, "Run-AstroHybrid.bat");
            if (!File.Exists(batPath))
            {
                throw new FileNotFoundException("Run-AstroHybrid.bat not found", batPath);
            }

            var runHybridPath = Path.Combine(_rootDirectory, "Build", "RunHybrid");
            if (!File.Exists(Path.Combine(runHybridPath, "AstroBot.exe")))
            {
                throw new FileNotFoundException("AstroBot.exe not found in RunHybrid", runHybridPath);
            }

            // An installation moved into a deeper folder after its setup: the game would stop at the first of its
            // files whose path Windows refuses (GameSetup.MaxGameFilePath), so say where to move the folder instead.
            var tooLongPath = GameSetup.DescribeTooLongGameFilePath(_rootDirectory);
            if (tooLongPath != null)
                throw new InvalidOperationException(tooLongPath + ".");

            // Before anything below touches the game's executables or logs.
            await Task.Run(() => EnsureNoGameLeft());

            // Auto-heal any 01.007.000 AstroBot-NonRT*.exe created by v1.2.15-1.2.22 with the shifted .ahpat header.
            Patch0107.RepairCorruptedHeaderIfNeeded(runHybridPath);
            // #526: back up the saves and keep a slot played with -skipIntro from reading as "NEW GAME" on the title.
            SaveGuard.Protect(runHybridPath, AppendDebugLog);

            // Save settings before launch
            settings.LastLaunched = DateTime.Now;
            _settingsManager.Save(settings);

            // Build environment variables from settings
            var launchSettings = new SettingsManager(_rootDirectory).Load();
            var selectedGpuName = hardware?.SelectedGpu?.Name;
            var envVars = await Task.Run(() => BuildEnvironmentVariables(launchSettings, selectedGpuName, hardware?.SelectedGpu?.Vendor));

            // Shader preparation (Advanced page, "Shader preparation"): Play runs what the chosen mode still lacks.
            var prepMode = ShaderPrep.EffectiveMode(ShaderPrep.ModeFromSetting(launchSettings.ShaderPrepMode), envVars);
            if (ShaderPrep.CanPrepare(runHybridPath, envVars))
            {
                var launchEnvironment = await Task.Run(() => ReadLaunchEnvironment(envVars));
                if (await Task.Run(() => ShaderPrep.Needed(runHybridPath, envVars, launchEnvironment, prepMode)))
                {
                    var app = Application.Current;
                    if (app?.Dispatcher != null &&
                        !app.Dispatcher.Invoke(() => ShaderPrepWindow.PrepareBeforePlay(this, envVars, prepMode))) return 0;
                    // The preparation runs the game's executable too, and "Play now" ends it.
                    await Task.Run(() => EnsureNoGameLeft());
                }
            }
            if (ShaderPrep.SetPipelineSkipDefault(envVars))
                AppendDebugLog("Gameplay waits for missing pipelines (KYTY_PIPELINE_SKIP=0).");

            return await RunGameAsync(envVars);
        }

        // Runs Run-AstroHybrid.bat and returns the game's exit code once Windows has really closed the game.
        internal async Task<int> RunGameAsync(IReadOnlyDictionary<string, string> envVars)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{Path.Combine(_rootDirectory, "Run-AstroHybrid.bat")}\"",
                WorkingDirectory = _rootDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            foreach (var kvp in envVars)
            {
                psi.EnvironmentVariables[kvp.Key] = kvp.Value;
            }

            using var process = new Process { StartInfo = psi };

            process.OutputDataReceived += (sender, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data))
                {
                    System.Diagnostics.Debug.WriteLine($"[OUT] {e.Data}");
                }
            };

            process.ErrorDataReceived += (sender, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data))
                {
                    System.Diagnostics.Debug.WriteLine($"[ERR] {e.Data}");
                }
            };

            LastLaunchStartedUtc = DateTime.UtcNow;
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            LogLaunch($"run script started (cmd process {process.Id})");

            return await Task.Run(() => WaitForGame(process));
        }

        // One line per event of the current start in astrohybrid-debug.log, all with the same start time.
        private void LogLaunch(string message) =>
            AppendDebugLog($"Launch {LastLaunchStartedUtc:yyyyMMdd'T'HHmmss.fff'Z'}: {message}.");

        // Follows the game itself, not only the cmd.exe that waits for it. That cmd.exe never returns while Windows
        // cannot finish closing the game, and the launcher then stayed at "Launching" with Play disabled; and a
        // cmd.exe that is ended leaves the game running without it.
        private int WaitForGame(Process script)
        {
            GameInstance? game = null;
            bool scriptEndedFirst = false;
            var sinceStart = Stopwatch.StartNew();
            Stopwatch? closing = null;
            try
            {
                while (true)
                {
                    bool scriptEnded = script.WaitForExit(0);
                    if (game == null)
                    {
                        foreach (var candidate in GameInstance.Find(RunHybridPath))
                        {
                            if (game == null && candidate.ParentId == script.Id) game = candidate;
                            else candidate.Dispose();
                        }
                        if (game != null) LogLaunch($"game started: {game}");
                    }
                    if (game == null)
                    {
                        if (scriptEnded)
                        {
                            int code = script.ExitCode;
                            LogLaunch($"run script ended with code {code}; no game process was seen");
                            if (code == LogsInUseExitCode) throw GameInstanceException.LogsInUse(LogUsers());
                            return code;
                        }
                    }
                    else
                    {
                        var state = game.State;
                        if (state == GameInstanceState.Exited)
                        {
                            int code = !scriptEndedFirst && script.WaitForExit(2000) ? script.ExitCode : game.ExitCode;
                            LogLaunch($"game process {game.Id} exited with code {code} after {sinceStart.Elapsed.TotalSeconds:0} s");
                            return code;
                        }
                        if (scriptEnded && !scriptEndedFirst)
                        {
                            scriptEndedFirst = true;
                            LogLaunch($"run script ended with code {script.ExitCode} but game process {game.Id} is still there; waiting for the game");
                        }
                        if (state == GameInstanceState.Closing)
                        {
                            closing ??= Stopwatch.StartNew();
                            if (closing.Elapsed >= CloseTimeout)
                            {
                                LogLaunch($"game process {game.Id} was told to end (code {game.ExitCode}) but Windows has not finished closing it after {closing.Elapsed.TotalSeconds:0} s");
                                // The script would wait for as long as the game takes, holding the run logs.
                                try { if (!script.HasExited) script.Kill(); }
                                catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception) { }
                                throw GameInstanceException.NotClosed(game, closing.Elapsed);
                            }
                        }
                    }
                    // Often at first, to catch a game that ends at once; rarely if none ever shows up.
                    double seconds = sinceStart.Elapsed.TotalSeconds;
                    Thread.Sleep(game != null ? 250 : seconds < 5 ? 50 : seconds < 30 ? 250 : 5000);
                }
            }
            finally { game?.Dispose(); }
        }

        // A game left by an earlier start (a closed launcher, RecompLauncher, a frozen game ended in Task Manager)
        // must be gone before the next one: it still has its memory, its saves and the run logs. One that is
        // closing gets CloseTimeout to finish; one that is running is never touched here.
        internal void EnsureNoGameLeft()
        {
            var games = GameInstance.Find(RunHybridPath);
            try
            {
                foreach (var game in games)
                {
                    if (game.State == GameInstanceState.Running)
                    {
                        AppendDebugLog($"Start blocked: the game is already running ({game}).");
                        throw GameInstanceException.Running(game);
                    }
                    WaitUntilClosed(game);
                }
            }
            finally { games.ForEach(game => game.Dispose()); }

            var clock = Stopwatch.StartNew();
            while (RunLogs().Any(IsInUse))
            {
                if (clock.Elapsed >= LogsTimeout)
                {
                    var users = LogUsers();
                    AppendDebugLog($"Start blocked: the run logs are in use by {(users.Length == 0 ? "an unknown program" : users)}.");
                    throw GameInstanceException.LogsInUse(users);
                }
                Thread.Sleep(100);
            }
        }

        // A game of this installation that Windows still has, running or closing ("Prepare now" does not start over it).
        public bool IsGameRunning()
        {
            var games = GameInstance.Find(RunHybridPath);
            games.ForEach(game => game.Dispose());
            return games.Count > 0;
        }

        // Ends the games of this installation, for a player who asked for it, and waits until Windows confirms.
        internal void EndRunningGames()
        {
            var games = GameInstance.Find(RunHybridPath);
            try
            {
                foreach (var game in games)
                {
                    AppendDebugLog($"Ending the game at the player's request ({game}).");
                    var refused = game.RequestExit();
                    if (refused != null)
                    {
                        AppendDebugLog($"Windows refused to end game process {game.Id}: {refused}");
                        throw GameInstanceException.EndRefused(game, refused);
                    }
                }
                games.ForEach(WaitUntilClosed);
            }
            finally { games.ForEach(game => game.Dispose()); }
        }

        private void WaitUntilClosed(GameInstance game)
        {
            var clock = Stopwatch.StartNew();
            if (!game.WaitForExit(CloseTimeout))
            {
                AppendDebugLog($"Windows has not finished closing an earlier game after {clock.Elapsed.TotalSeconds:0} s ({game}).");
                throw GameInstanceException.NotClosed(game, clock.Elapsed);
            }
            AppendDebugLog($"An earlier game finished closing after {clock.Elapsed.TotalSeconds:0.0} s ({game}).");
        }

        private string[] RunLogs() => new[] { "hybrid-run.out.log", "hybrid-run.err.log" }
            .Select(name => Path.Combine(_rootDirectory, "Logs", name)).ToArray();

        // Opens the log the way cmd's redirection does, without changing it.
        private static bool IsInUse(string path)
        {
            try
            {
                using var log = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);
                return false;
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException || ex is UnauthorizedAccessException) { return false; }
            catch (IOException) { return true; }
        }

        private string LogUsers()
        {
            var log = RunLogs().FirstOrDefault(IsInUse);
            return log == null ? "" : GameInstance.DescribeFileUsers(log);
        }

        // AstroHybrid.exe --prepare-shaders: the preparation Play would start, without a window. Null when the caches are
        // already prepared for these settings (unless forced).
        // mode: null for the saved choice (ASTROHYBRID_SHADER_PREP_MODE overrides it). force prepares every list of the
        // mode again; retryFailed runs an advanced list that failed before.
        public async Task<ShaderPrep.Result?> PrepareShadersIfNeededAsync(AppSettings settings, HardwareInfo? hardware, bool force,
            ShaderPrepProgress? tracker, Func<TimeSpan>? clock, IProgress<string>? status, CancellationToken ct,
            ShaderPrep.Mode? mode = null, bool retryFailed = false)
        {
            var runHybridPath = Path.Combine(_rootDirectory, "Build", "RunHybrid");
            var envVars = await Task.Run(() => BuildEnvironmentVariables(settings, hardware?.SelectedGpu?.Name, hardware?.SelectedGpu?.Vendor));
            var prepMode = mode ?? ShaderPrep.EffectiveMode(ShaderPrep.ModeFromSetting(settings.ShaderPrepMode), envVars);
            if (!force && !await Task.Run(() => ShaderPrep.Needed(runHybridPath, envVars, ReadLaunchEnvironment(envVars), prepMode, retryFailed)))
                return null;
            return await PrepareShadersAsync(envVars, status, ct, tracker, clock, prepMode, force || retryFailed, force);
        }

        // The environment Play would use, for the Advanced page (state line) and its Prepare now button.
        public Task<Dictionary<string, string>> PreparationVariablesAsync(AppSettings settings, HardwareInfo? hardware) =>
            Task.Run(() => BuildEnvironmentVariables(settings, hardware?.SelectedGpu?.Name, hardware?.SelectedGpu?.Vendor));

        // The Advanced page's line about the shader preparation in the chosen mode (reads files and the batch file's
        // environment, about a second).
        public async Task<string> DescribeShaderPreparationAsync(AppSettings settings, HardwareInfo? hardware)
        {
            var runHybridPath = Path.Combine(_rootDirectory, "Build", "RunHybrid");
            var envVars = await PreparationVariablesAsync(settings, hardware);
            var mode = ShaderPrep.EffectiveMode(ShaderPrep.ModeFromSetting(settings.ShaderPrepMode), envVars);
            return await Task.Run(() => ShaderPrep.Describe(runHybridPath, envVars, ReadLaunchEnvironment(envVars), mode));
        }

        public async Task<IReadOnlyList<string>> PendingShaderPassesAsync(Dictionary<string, string> variables, ShaderPrep.Mode mode, bool retryFailed)
        {
            var runHybridPath = Path.Combine(_rootDirectory, "Build", "RunHybrid");
            return await Task.Run(() => ShaderPrep.PendingPasses(runHybridPath, variables, ReadLaunchEnvironment(variables), mode, retryFailed));
        }

        public async Task<ShaderPrep.Result> PrepareShadersAsync(Dictionary<string, string> variables, IProgress<string>? status, CancellationToken ct,
            ShaderPrepProgress? tracker = null, Func<TimeSpan>? clock = null, ShaderPrep.Mode mode = ShaderPrep.Mode.Normal,
            bool retryFailed = false, bool everyList = false)
        {
            var runHybridPath = Path.Combine(_rootDirectory, "Build", "RunHybrid");
            if (ShaderPrep.ExecutablePath(runHybridPath, variables) == null || ShaderPrep.ListSettings(runHybridPath).Count == 0)
                return ShaderPrep.Result.NoList;
            try
            {
                using var preparation = await ShaderPrep.AcquirePreparationAsync(runHybridPath, ct);
                return await PrepareShadersUnderLockAsync(runHybridPath, variables, status, ct, tracker, clock, mode, retryFailed, everyList);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return ShaderPrep.Result.Cancelled;
            }
        }

        private async Task<ShaderPrep.Result> PrepareShadersUnderLockAsync(string runHybridPath, Dictionary<string, string> variables,
            IProgress<string>? status, CancellationToken ct, ShaderPrepProgress? tracker, Func<TimeSpan>? clock,
            ShaderPrep.Mode mode, bool retryFailed, bool everyList)
        {
            var exePath = ShaderPrep.ExecutablePath(runHybridPath, variables);
            var launchEnvironment = await Task.Run(() => ReadLaunchEnvironment(variables));
            if (exePath == null || ShaderPrep.ListSettings(runHybridPath, ShaderPrep.Mode.Normal).Count == 0)
                return ShaderPrep.Result.NoList;
            // What this mode still lacks for these settings (ShaderPrep.PendingPasses): every list after a change of
            // renderer, lists, executable, GPU, driver or codegen switches; only the advanced list when the normal ones
            // are prepared (from Normal to Advanced). everyList (--prepare-shaders --force) runs them all.
            var lists = everyList ? ShaderPrep.ListSettings(runHybridPath, mode)
                                  : await Task.Run(() => ShaderPrep.PendingPasses(runHybridPath, variables, launchEnvironment, mode, retryFailed));
            if (lists.Count == 0) return ShaderPrep.Result.Done;
            var inputKey = await Task.Run(() => ShaderPrep.Key(runHybridPath, variables, launchEnvironment));

            // The helper's output, for support: Logs\shader-prep.log (one preparation, all its passes).
            var logPath = Path.Combine(_rootDirectory, "Logs", ShaderPrep.LogFile);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                File.WriteAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] shader preparation ({ShaderPrep.ModeName(mode)}): " +
                    $"{lists.Count} pass(es): {string.Join(", ", lists)}; {Path.GetFileName(exePath)}\n");
            }
            catch { }
            var started = Stopwatch.StartNew();
            clock ??= () => started.Elapsed;

            // One helper run per list (the shipped list, then a hybrid-recorded one, then the advanced list); the
            // program and driver caches build up across the runs. The marker is written once every normal list is
            // prepared, and each pass is recorded in the coverage file (ShaderPrep.RecordPass). A failed run (the
            // helper can end before it saves its caches) does not skip the next normal list: each run saves its own
            // caches. Without the marker the next start prepares again, and resumes: the helper saves its caches
            // every 30 s while it builds and skips what a saved cache already holds. The advanced list runs only
            // after the normal ones succeeded; its failure is recorded and leaves the normal preparation in use.
            var normalPasses = lists.Count(list => list != ShaderPrep.AdvancedListSetting);
            if (normalPasses > 0) ShaderPrep.InvalidateCompletedPreparation(runHybridPath);
            var prepared = 0;
            var failed = false;
            var advancedFailed = false;
            for (var pass = 0; pass < lists.Count; pass++)
            {
                var list = lists[pass];
                var advanced = string.Equals(list, ShaderPrep.AdvancedListSetting, StringComparison.OrdinalIgnoreCase);
                if (advanced && prepared != normalPasses) break;
                var listStamp = ShaderPrep.ListStamp(runHybridPath, list);
                if (tracker != null) lock (tracker) tracker.StartPass(pass, clock());
                var passStatus = lists.Count == 1 || status == null || tracker != null ? status : new PassProgress(status, pass + 1, lists.Count);
                var summary = new ShaderPrep.PassSummary();
                var result = await RunShaderPrepPassAsync(runHybridPath, exePath, list, variables, launchEnvironment, passStatus, ct,
                    tracker, clock, logPath, summary);
                if (result == ShaderPrep.Result.Cancelled)
                {
                    AppendDebugLog($"Shader preparation stopped during {list} after {started.Elapsed.TotalSeconds:0} s; what was saved is kept.");
                    return result;
                }
                if (result == ShaderPrep.Result.Done)
                {
                    if (listStamp != ShaderPrep.ListStamp(runHybridPath, list) ||
                        inputKey != await Task.Run(() => ShaderPrep.Key(runHybridPath, variables, launchEnvironment)))
                    {
                        AppendDebugLog($"Shader preparation inputs changed during {list}; coverage is pending.");
                        return ShaderPrep.Result.Failed;
                    }
                    // Advanced writes the same driver blob. Its new size becomes the floor for the Normal
                    // certificate too, since Kyty rejects a truncated blob as a whole.
                    if (!advanced) prepared++;
                    if ((prepared == normalPasses && !ShaderPrep.MarkDone(runHybridPath, variables, launchEnvironment)) ||
                        !ShaderPrep.RecordPass(runHybridPath, variables, launchEnvironment, list, ShaderPrep.CoverageStatus.Done, summary,
                            summary.ExitCode is int code && code != 0 ? $"helper exit {code} after its done line" : ""))
                    {
                        AppendDebugLog($"Could not write shader coverage for {list}.");
                        return ShaderPrep.Result.Failed;
                    }
                    continue;
                }
                var detail = result == ShaderPrep.Result.NoList ? "not a usable pipeline list for this game"
                           : summary.CompletionIssue ?? $"helper exit {summary.ExitCode?.ToString() ?? "unknown"} without verified cache coverage";
                ShaderPrep.RecordPass(runHybridPath, variables, launchEnvironment, list, ShaderPrep.CoverageStatus.Failed, summary, detail);
                AppendDebugLog($"Shader preparation: {list}: {detail}.");
                if (advanced) advancedFailed = true;
                else if (result == ShaderPrep.Result.Failed) failed = true;
            }
            AppendDebugLog($"Shader preparation ({ShaderPrep.ModeName(mode)}): {lists.Count} pass(es) in {started.Elapsed.TotalSeconds:0} s" +
                $"{(failed ? ", a normal list failed" : "")}{(advancedFailed ? ", the advanced list failed" : "")}.");
            if (failed || (prepared > 0 && prepared < normalPasses)) return ShaderPrep.Result.Failed;
            if (normalPasses > 0 && prepared == 0) return ShaderPrep.Result.NoList;
            return advancedFailed ? ShaderPrep.Result.AdvancedFailed : ShaderPrep.Result.Done;
        }

        // "(2 of 2)" after each step of a preparation pass, reported synchronously.
        private sealed class PassProgress : IProgress<string>
        {
            private readonly IProgress<string> _inner;
            private readonly int _pass;
            private readonly int _passes;
            public PassProgress(IProgress<string> inner, int pass, int passes) { _inner = inner; _pass = pass; _passes = passes; }
            public void Report(string value) => _inner.Report($"{value} ({_pass} of {_passes})");
        }

        // One run of the preparation helper for the list KYTY_PIPELINE_LIST names.
        private async Task<ShaderPrep.Result> RunShaderPrepPassAsync(string runHybridPath, string exePath, string listSetting,
            Dictionary<string, string> variables, Dictionary<string, string>? launchEnvironment, IProgress<string>? status, CancellationToken ct,
            ShaderPrepProgress? tracker, Func<TimeSpan>? clock, string logPath, ShaderPrep.PassSummary summary)
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = runHybridPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            // Prepare with the environment the game starts with, so precompiled shaders and pipelines
            // match the gameplay SPIR-V codegen (issue #254): Kyty keys its program cache on every KYTY_*
            // codegen switch, including defaults that only Run-AstroHybrid.bat sets.
            if (launchEnvironment != null)
            {
                foreach (var kvp in launchEnvironment)
                {
                    psi.EnvironmentVariables[kvp.Key] = kvp.Value;
                }
            }
            else
            {
                AppendDebugLog("Shader preparation: could not read the environment of Run-AstroHybrid.bat; using u59-preset.json and the launcher settings.");
                ApplyPresetEnvironment(psi, runHybridPath, variables);
            }
            var package = GameSetup.ReadApp0Image(runHybridPath);
            if (!psi.EnvironmentVariables.ContainsKey("APS5_APP0_IMAGE") && package != null)
                psi.EnvironmentVariables["APS5_APP0_IMAGE"] = package;
            var aliasesPath = Path.Combine(runHybridPath, "app0-aliases.txt");
            if (!psi.EnvironmentVariables.ContainsKey("APS5_PATH_ALIASES") && File.Exists(aliasesPath))
                psi.EnvironmentVariables["APS5_PATH_ALIASES"] = aliasesPath;
            psi.EnvironmentVariables["APS5_GPU_ENGINE"] = "kyty";
            psi.EnvironmentVariables["KYTY_GPU_HOST_MODULE"] = "astrohybrid_host.dll";
            psi.EnvironmentVariables["KYTY_HANG_WATCHDOG"] = "0";
            psi.EnvironmentVariables["KYTY_PIPELINE_LIST"] = listSetting;
            psi.EnvironmentVariables["KYTY_PIPELINE_LIST_CROSS"] = "1";
            psi.EnvironmentVariables["KYTY_PIPELINE_LIST_PREPARE"] = "1";
            psi.EnvironmentVariables["ASTROHYBRID_CACHE_TITLE_ID"] = "PPSA21567";
            // Disable OBS's implicit Vulkan capture layer and Steam's Fossilize shader-cache layer
            // during headless shader preparation so they cannot abort or slow down pipeline builds (#456).
            psi.EnvironmentVariables["DISABLE_VULKAN_OBS_CAPTURE"] = "1";
            psi.EnvironmentVariables["DISABLE_VK_LAYER_VALVE_steam_fossilize_1"] = "1";

            using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            summary ??= new ShaderPrep.PassSummary();
            var sawNoList = false;
            var logLock = new object();
            process.OutputDataReceived += (s, e) =>
            {
                if (string.IsNullOrEmpty(e.Data)) return;
                lock (summary) summary.Update(e.Data);
                if (logPath != null && ShaderPrep.IsLogged(e.Data))
                {
                    lock (logLock)
                    {
                        try { File.AppendAllText(logPath, e.Data + "\n"); } catch { }
                    }
                }
                if (tracker != null)
                {
                    string? text = null;
                    lock (tracker)
                    {
                        if (tracker.Update(e.Data, clock?.Invoke() ?? TimeSpan.Zero)) text = tracker.Status;
                    }
                    if (text != null) status?.Report(text);
                }
                else
                {
                    var step = ShaderPrep.Step(e.Data);
                    if (step != null) status?.Report(step);
                }
                if (ShaderPrep.IsNoList(e.Data)) sawNoList = true;
            };
            process.ErrorDataReceived += (s, e) => { };

            if (!process.Start()) return ShaderPrep.Result.Failed;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using (ct.Register(() => { try { if (!process.HasExited) process.Kill(); } catch { } }))
            {
                // A cancelled helper that Windows cannot close must not keep "Play now" waiting; the check
                // before the game starts reports it.
                await Task.Run(() =>
                {
                    Stopwatch? cancelled = null;
                    while (!process.WaitForExit(250))
                    {
                        if (!ct.IsCancellationRequested) continue;
                        cancelled ??= Stopwatch.StartNew();
                        if (cancelled.Elapsed >= CloseTimeout) return;
                    }
                    if (!ct.IsCancellationRequested) process.WaitForExit(); // the rest of its output
                });
            }
            if (ct.IsCancellationRequested) return ShaderPrep.Result.Cancelled;
            summary.ExitCode = process.ExitCode;
            if (sawNoList) return ShaderPrep.Result.NoList;
            if (summary.Completed)
            {
                var environment = launchEnvironment ?? variables;
                summary.CompletionIssue = summary.IncompleteReason(ShaderPrep.DriverCachePath(runHybridPath, environment), listSetting,
                    ShaderPrep.ProgramCachePath(runHybridPath, environment));
                if (summary.CompletionIssue != null)
                {
                    AppendDebugLog($"Shader preparation of {listSetting} is pending: {summary.CompletionIssue}.");
                    return ShaderPrep.Result.Failed;
                }
                // A checked cache is kept when only the subsequent process teardown fails (seen: 0xC0000409).
                if (process.ExitCode != 0)
                    AppendDebugLog($"Shader preparation finished but the helper exited with {process.ExitCode} while closing; cache kept.");
                return ShaderPrep.Result.Done;
            }
            AppendDebugLog($"Shader preparation of {listSetting} did not verify the saved cache (exit {process.ExitCode}, verified={summary.CacheVerified}).");
            return ShaderPrep.Result.Failed;
        }

        // The environment Run-AstroHybrid.bat starts the game with: its defaults and u59-preset.cmd applied
        // over these variables (ShaderPrep.PrintEnvironmentVariable). Null when the batch file is missing,
        // fails or takes longer than 15 s. cmd /u writes "set" as UTF-16, so paths keep every character.
        internal Dictionary<string, string>? ReadLaunchEnvironment(IReadOnlyDictionary<string, string> variables)
        {
            var batPath = Path.Combine(_rootDirectory, "Run-AstroHybrid.bat");
            try
            {
                // A batch file without the print switch (older or edited) would start the game instead.
                if (!File.Exists(batPath) || !File.ReadAllText(batPath).Contains(ShaderPrep.PrintEnvironmentVariable))
                    return null;
                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/u /c \"{batPath}\"",
                    WorkingDirectory = _rootDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = System.Text.Encoding.Unicode
                };
                foreach (var kvp in variables)
                {
                    psi.EnvironmentVariables[kvp.Key] = kvp.Value;
                }
                psi.EnvironmentVariables[ShaderPrep.PrintEnvironmentVariable] = "1";
                using var process = new Process { StartInfo = psi };
                if (!process.Start()) return null;
                process.ErrorDataReceived += (s, e) => { };
                process.BeginErrorReadLine();
                var output = process.StandardOutput.ReadToEndAsync();
                if (!output.Wait(TimeSpan.FromSeconds(15)) || !process.WaitForExit(15000))
                {
                    try { process.Kill(); } catch { }
                    return null;
                }
                if (process.ExitCode != 0) return null;
                var environment = ShaderPrep.ParseEnvironment(output.Result.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None));
                // The batch file sets KYTY_GPU_HOST_MODULE before it prints: without it the print ran too early.
                return environment.ContainsKey("KYTY_GPU_HOST_MODULE") ? environment : null;
            }
            catch
            {
                return null;
            }
        }

        // Fallback when the batch file's environment cannot be read: the runtime preset (u59-preset.json,
        // the source of u59-preset.cmd), the path aliases and the launcher's variables.
        private static void ApplyPresetEnvironment(ProcessStartInfo psi, string runHybridPath, IReadOnlyDictionary<string, string> variables)
        {
            var presetPath = Path.Combine(runHybridPath, "u59-preset.json");
            if (File.Exists(presetPath))
            {
                try
                {
                    var preset = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(presetPath));
                    if (preset != null)
                    {
                        foreach (var kvp in preset)
                        {
                            if (!psi.EnvironmentVariables.ContainsKey(kvp.Key))
                                psi.EnvironmentVariables[kvp.Key] = kvp.Value;
                        }
                    }
                }
                catch { }
            }
            var aliasesPath = Path.Combine(runHybridPath, "app0-aliases.txt");
            if (!psi.EnvironmentVariables.ContainsKey("APS5_PATH_ALIASES") && File.Exists(aliasesPath))
            {
                try
                {
                    var aliases = File.ReadAllText(aliasesPath).Trim();
                    if (!string.IsNullOrEmpty(aliases)) psi.EnvironmentVariables["APS5_PATH_ALIASES"] = aliases;
                }
                catch { }
            }
            foreach (var kvp in variables)
            {
                psi.EnvironmentVariables[kvp.Key] = kvp.Value;
            }
        }

        public async Task<int> LaunchGameWithDlssAsync(AppSettings settings, HardwareInfo? hardware = null)
        {
            var batPath = Path.Combine(_rootDirectory, "Run-AstroHybrid-DLSS.bat");
            if (!File.Exists(batPath))
            {
                throw new FileNotFoundException("Run-AstroHybrid-DLSS.bat not found", batPath);
            }

            var runHybridPath = Path.Combine(_rootDirectory, "Build", "RunHybrid");
            if (!File.Exists(Path.Combine(runHybridPath, "AstroBot.exe")))
            {
                throw new FileNotFoundException("AstroBot.exe not found in RunHybrid", runHybridPath);
            }

            // Auto-heal any 01.007.000 AstroBot-NonRT*.exe created by v1.2.15-1.2.22 with the shifted .ahpat header.
            Patch0107.RepairCorruptedHeaderIfNeeded(runHybridPath);
            // #526: back up the saves and keep a slot played with -skipIntro from reading as "NEW GAME" on the title.
            SaveGuard.Protect(runHybridPath, AppendDebugLog);

            settings.LastLaunched = DateTime.Now;
            _settingsManager.Save(settings);

            var launchSettings = new SettingsManager(_rootDirectory).Load();
            var selectedGpuName = hardware?.SelectedGpu?.Name;
            var envVars = await Task.Run(() => BuildEnvironmentVariables(launchSettings, selectedGpuName, hardware?.SelectedGpu?.Vendor));
            // DLSS-specific overrides
            envVars["ASTROHYBRID_DLSS"] = "1";
            envVars["ASTROHYBRID_CUDA_HOLE"] = "1";

            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{batPath}\"",
                WorkingDirectory = _rootDirectory,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            foreach (var kvp in envVars)
            {
                psi.EnvironmentVariables[kvp.Key] = kvp.Value;
            }

            using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };

            var tcs = new TaskCompletionSource<int>();

            process.Exited += (sender, e) =>
            {
                tcs.SetResult(process.ExitCode);
            };

            process.Start();

            return await tcs.Task;
        }

        public async Task<int> LaunchGameWithFrameGenAsync(AppSettings settings, HardwareInfo? hardware = null)
        {
            var batPath = Path.Combine(_rootDirectory, "Run-AstroHybrid-FG.bat");
            if (!File.Exists(batPath))
            {
                throw new FileNotFoundException("Run-AstroHybrid-FG.bat not found", batPath);
            }

            var runHybridPath = Path.Combine(_rootDirectory, "Build", "RunHybrid");
            if (!File.Exists(Path.Combine(runHybridPath, "AstroBot.exe")))
            {
                throw new FileNotFoundException("AstroBot.exe not found in RunHybrid", runHybridPath);
            }

            // Auto-heal any 01.007.000 AstroBot-NonRT*.exe created by v1.2.15-1.2.22 with the shifted .ahpat header.
            Patch0107.RepairCorruptedHeaderIfNeeded(runHybridPath);
            // #526: back up the saves and keep a slot played with -skipIntro from reading as "NEW GAME" on the title.
            SaveGuard.Protect(runHybridPath, AppendDebugLog);

            settings.LastLaunched = DateTime.Now;
            _settingsManager.Save(settings);

            var launchSettings = new SettingsManager(_rootDirectory).Load();
            var selectedGpuName = hardware?.SelectedGpu?.Name;
            var envVars = await Task.Run(() => BuildEnvironmentVariables(launchSettings, selectedGpuName, hardware?.SelectedGpu?.Vendor));
            // Frame Gen specific overrides
            envVars["ASTROHYBRID_DLSSG"] = DlssFrameGenRuntimeAvailable(_rootDirectory) ? "1" : "0";
            envVars["ASTROHYBRID_CUDA_HOLE"] = "1";
            envVars["ASTROHYBRID_DLSS"] = "1";

            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{batPath}\"",
                WorkingDirectory = _rootDirectory,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            foreach (var kvp in envVars)
            {
                psi.EnvironmentVariables[kvp.Key] = kvp.Value;
            }

            using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };

            var tcs = new TaskCompletionSource<int>();

            process.Exited += (sender, e) =>
            {
                tcs.SetResult(process.ExitCode);
            };

            process.Start();

            return await tcs.Task;
        }

        // Output resolution, Window size and Fullscreen. The window variables are always written, so a value
        // inherited from the environment never overrides the launcher's choice.
        /// <summary>The rates at which the game keeps real-time speed. Without the physics fixes in the executable that
        /// starts (Services/ForkPatches.cs) the range is 30..120: below it bridges and scarecrows disappear, and above it
        /// more jumps fail to leave the ground (#508). With them it is 30..240. The floor stays at 30: with 7 the physics
        /// of the game crashed in Shuriken with sparse images, which cards under 16 GB use.</summary>
        internal static void AddGameStepRange(Dictionary<string, string> env, bool physicsFixes)
        {
            env["ASTROHYBRID_MIN_GAME_STEP_HZ"] = "30";
            env["ASTROHYBRID_MAX_GAME_STEP_HZ"] = physicsFixes ? "240" : "120";
        }

        internal static void AddDisplayEnvironment(Dictionary<string, string> env, AppSettings settings)
        {
            // Indices 0..3,9,10 = 16:9 (9 = 4K), 4,5,8 = 21:9, 6,7 = 32:9 (#58, #98), 11 = 16:10 (#625). The renderer
            // gets the picture's size; bars come from the difference with the window or the desktop.
            if (settings.Size >= 0 && settings.Size < AppSettings.ResolutionPresets.Length)
            {
                settings.ResolutionSize(out int outputWidth, out int outputHeight);
                WindowSizeOptions.PictureSize(outputWidth, outputHeight, out int width, out int height);
                env["KYTY_GPU_WIDTH"] = width.ToString();
                env["KYTY_GPU_HEIGHT"] = height.ToString();
            }

            settings.WindowSizeRequest(out int windowWidth, out int windowHeight);
            env[WindowSizeOptions.WidthVariable] = windowWidth.ToString();
            env[WindowSizeOptions.HeightVariable] = windowHeight.ToString();

            env["KYTY_GPU_FULLSCREEN"] = settings.Fullscreen ? "1" : "0";
        }

        internal Dictionary<string, string> BuildEnvironmentVariables(AppSettings settings, string? selectedGpuName, string? selectedGpuVendor)
        {
            var runHybrid = Path.Combine(_rootDirectory, "Build", "RunHybrid");
            // Resolving the environment can replace a patched game executable. A preparation helper must
            // finish opening and using that executable before another launcher can replace it.
            using var executableLease = Directory.Exists(runHybrid)
                ? ShaderPrep.AcquirePreparationAsync(runHybrid, CancellationToken.None).GetAwaiter().GetResult()
                : null;
            ApplyControllerPrompts(settings);

            var env = new Dictionary<string, string>();

            // Graphics card (issue #24): an explicit choice names the card, for kyty_gpu.dll (Kyty patch
            // 0047) and the AnyPS5 renderer. A name, not an index: this list comes from Windows, whose
            // order need not be Vulkan's. An automatic choice passes the selected GPU (discrete preferred)
            // to ensure the renderer picks the right card on dual-GPU laptops (issue #206).
            if (selectedGpuName != null)
            {
                env["ANYPS5_GPU"] = GpuMatchToken(selectedGpuName);
            }

            // Lighting/renderer selection
            // What this game build supports (GameSetup); no file = the original 01.019.000 install.
            var features = GameFeatures.Load(runHybrid);
            // Prefer the soft-assert variant so a command-buffer overflow follows the
            // engine's failure path instead of crashing in command_buffer_writer (issue #25).
            bool useUltrawide = settings.Ultrawide || settings.IsUltrawideSize;
            bool useSuperUltrawide = settings.IsSuperUltrawideSize;
            var candidates = useUltrawide && useSuperUltrawide
                ? (settings.Lighting == 0
                    ? new[] { "AstroBot-NonRT-SuperUltrawide-SoftAssert.exe", "AstroBot-NonRT-SuperUltrawide.exe", "AstroBot-SuperUltrawide.exe" }
                    : new[] { "AstroBot-SuperUltrawide.exe" })
                : useUltrawide
                ? (settings.Lighting == 0
                    ? new[] { "AstroBot-NonRT-Ultrawide-SoftAssert.exe", "AstroBot-NonRT-Ultrawide.exe", "AstroBot-Ultrawide.exe" }
                    : new[] { "AstroBot-Ultrawide.exe" })
                : (settings.Lighting == 0
                    ? new[] { "AstroBot-NonRT-SoftAssert.exe", "AstroBot-NonRT.exe", "AstroBot.exe" }
                    : new[] { "AstroBot.exe" });

            bool needsWideUpgrade = useUltrawide &&
                (features == null || features.UltrawidePatchVersion < NativeUltrawidePatcher.CurrentPatchVersion);
            if (needsWideUpgrade || !File.Exists(Path.Combine(runHybrid, candidates[0])))
                new GameSetup(_rootDirectory).EnsureVariantExecutables();

            if (useUltrawide || (settings.Lighting >= 0 && settings.Lighting <= 1))
            {
                var chosen = candidates.FirstOrDefault(candidate => File.Exists(Path.Combine(runHybrid, candidate)));
                if (useUltrawide && chosen == null)
                {
                    var aspect = useSuperUltrawide ? "32:9" : "21:9";
                    throw new FileNotFoundException(
                        $"The {aspect} game executable is missing. Run Setup again or select a 16:9 resolution.",
                        Path.Combine(runHybrid, candidates[0]));
                }
                env["ASTROHYBRID_EXE"] = chosen ?? "AstroBot.exe";
            }

            // Bigger worker command buffers (#159): an install set up by 1.1.0 - 1.2.5 has 8 MiB, which
            // ran out in booster_construction. Raised to 16 MiB once per executable; a failure here only
            // keeps the old size, it never stops the game from starting.
            try
            {
                var setup = new GameSetup(_rootDirectory);
                foreach (var candidate in candidates.Concat(new[] { "AstroBot.exe" }).Distinct())
                {
                    // The ship's shots exploded at the muzzle at most frame rates other than 30 and 60 FPS (#522, #527).
                    setup.UpgradeShipBullets(candidate);
                    setup.UpgradeCommandBufferTable(candidate);
                    setup.UpgradeHavokContactShapeGuard(candidate);
                    setup.UpgradeBonePaletteTrim(candidate, AppendDebugLog);
                    // The final level could freeze on a reload (#561) or never bring the boss out (#644), and Going Loco
                    // closed on the last jump below 60 FPS (#646).
                    setup.UpgradeProgressGuards(candidate);
                    // Physics that keeps its 60 FPS behaviour at 30 FPS (Docs/PHYSICS_FIXES.md); off puts the game back.
                    setup.SetPhysicsFixes(candidate, settings.PhysicsFixes, AppendDebugLog);
                    // Undo the old controller patch in run-time copies created by earlier releases.
                    setup.SetFixed1080pCap(candidate, false);
                    // Faster lighting up to 1.2.41 could burn out the picture (#620) and turned indirect lighting off.
                    setup.UpgradeLightingExposure(candidate, AppendDebugLog);
                }
            }
            catch (Exception ex)
            {
                AppendDebugLog($"command buffer upgrade skipped: {ex.Message}");
            }

            int effectiveAspectRatio = useSuperUltrawide ? 32 : useUltrawide ? 21 : 16;
            if (settings.Fixed4K || settings.Fixed1368p || settings.Fixed1080p)
            {
                var source = env.TryGetValue("ASTROHYBRID_EXE", out string chosen) ? chosen : "AstroBot.exe";
                string path = Path.Combine(runHybrid, source);
                env["ASTROHYBRID_EXE"] = settings.Fixed4K
                    ? RenderResolutionPatcher.CreateScaled4KVariant(path, settings.RenderScalePercent, effectiveAspectRatio)
                    : settings.Fixed1368p
                        ? RenderResolutionPatcher.CreateFixed1368pVariant(path, effectiveAspectRatio)
                        : RenderResolutionPatcher.CreateFixed1080pVariant(path, effectiveAspectRatio);
            }
            else if (useUltrawide)
            {
                var source = env.TryGetValue("ASTROHYBRID_EXE", out string chosen) ? chosen : "AstroBot.exe";
                string path = Path.Combine(runHybrid, source);
                int defaultScale = RenderResolutionPatcher.DefaultUltrawideRenderScalePercent(settings.Upscale, settings.DlssQuality);
                var nativeVariant = RenderResolutionPatcher.TryCreateUltrawideNativeVariant(path, defaultScale, effectiveAspectRatio);
                if (nativeVariant != null)
                {
                    env["ASTROHYBRID_EXE"] = nativeVariant;
                }
            }
            // FPS limit
            var fpsValues = new[] { "30", "35", "45", "50", "55", "60", "unlimited" };
            if (settings.Fps >= 0 && settings.Fps < fpsValues.Length)
            {
                env["ASTROHYBRID_FPS_LIMIT"] = fpsValues[settings.Fps];
            }

            AddDisplayEnvironment(env, settings);
            bool nativeUltrawide = useUltrawide &&
                NativeUltrawidePatcher.HasNativeVideoOut(Path.Combine(runHybrid, env["ASTROHYBRID_EXE"]), effectiveAspectRatio);
            if (nativeUltrawide)
            {
                env["ASTROHYBRID_NATIVE_ULTRAWIDE"] = "1";
                env[PresentationOptions.SideFillVariable] = PresentationOptions.SideFill(settings.UltrawideSideFill);
            }

            // Game speed
            // Real-time game speed when enabled and supported by this game version.
            env["ASTROHYBRID_GAME_SPEED"] = (settings.RealSpeed && (features == null || features.RealTimeSpeed)) ? "1" : "0";
            if (features != null && features.GameStepAddress != 0)
                env["ASTROHYBRID_GAME_STEP_ADDR"] = "0x" + features.GameStepAddress.ToString("x");
            bool physicsFixes = ForkPatches.FileHasFixes(Path.Combine(runHybrid,
                env.TryGetValue("ASTROHYBRID_EXE", out string started) ? started : "AstroBot.exe"));
            AddGameStepRange(env, physicsFixes);
            try { new GameSetup(_rootDirectory).RecordPhysicsFixes(physicsFixes); }
            catch (Exception ex) { AppendDebugLog($"physics fixes not recorded: {ex.Message}"); }
            var speedValues = new[] { "100", "95", "90", "85", "80", "75" };
            if (settings.Speed >= 0 && settings.Speed < speedValues.Length)
            {
                env["ASTROHYBRID_GAME_SPEED_PERCENT"] = speedValues[settings.Speed];
            }

            // Performance overlay
            var overlayValues = new[] { "", "fps", "compact", "full" };
            if (settings.Overlay >= 0 && settings.Overlay < overlayValues.Length)
            {
                env["ASTROHYBRID_OVERLAY"] = overlayValues[settings.Overlay];
            }

            // Gameplay cheats: saved values are the session defaults; F10 only changes this session.
            if (!string.IsNullOrWhiteSpace(settings.GameTitleId))
                env["ASTROHYBRID_GAME_TITLE_ID"] = settings.GameTitleId!;
            if (!string.IsNullOrWhiteSpace(settings.GameVersion))
                env["ASTROHYBRID_GAME_VERSION"] = settings.GameVersion!;
            foreach (var info in CheatCatalog.All)
            {
                env[info.EnvironmentVariable] =
                    CheatCatalog.SavedText(info.Id, CheatCatalog.Sanitize(info.Id, settings.GetCheat(info.Id)));
            }

            // NVIDIA options, as AstroBotLauncher.cs: DLSS and frame generation need the CUDA address
            // window and the NVIDIA runtime files next to the game.
            bool dlssFrameGen = settings.FrameGenMode != 0 && DlssFrameGenRuntimeAvailable(_rootDirectory);
            // The launcher's choice is authoritative even when a parent launcher configured a
            // different session. Missing "off" values otherwise leave inherited upscalers/FG active.
            env["ASTROHYBRID_DLSSG"] = dlssFrameGen ? "1" : "0";
            env["ASTROHYBRID_DLSS"] = settings.Upscale == 1 ? "1" : "0";
            env["ASTROHYBRID_FSR"] = settings.Upscale == 2 ? "1" : "0";
            env["ASTROHYBRID_XESS"] = "0";
            env["ASTROHYBRID_PRESENT_FILTER"] = settings.PresentFilterMode;
            env["ASTROHYBRID_DLSS_PRESET"] = PresentationOptions.DlssPresets[PresentationOptions.PresetIndex(settings.DlssPreset)];
            env["ASTROHYBRID_UPSCALER_VIEW_CACHE"] = settings.UpscalerViewCache ? "1" : "0";
            env["ASTROHYBRID_DLSSG_DISPLAY_FIT"] = dlssFrameGen && settings.DlssgDisplayFit ? "1" : "0";
            env["ASTROHYBRID_DLSSG_DISPLAY_CAP"] = dlssFrameGen && settings.DlssgDisplayCap ? "1" : "0";
            if (settings.FrameGenMode != 0)
            {
                env["ASTROHYBRID_DLSSG"] = dlssFrameGen ? "1" : "0";
                if (!dlssFrameGen)
                    AppendDebugLog("DLSS Frame Generation runtime incomplete. Using the configured game FPS limit.");
            }
            if (settings.Upscale == 1 || dlssFrameGen)
            {
                env["ASTROHYBRID_CUDA_HOLE"] = "1";
                env["ASTROHYBRID_DLSS_PATH"] = Path.Combine(_rootDirectory, "Build", "RunHybrid");
            }
            // AMD FSR (AMD FSR SDK 2.4 runtime next to the game): the renderer picks FSR 4 where the card
            // supports it, else FSR 3.1, else FSR 2.
            if (settings.Upscale == 2)
            {
                env["ASTROHYBRID_FSR"] = "1";
                env["ASTROHYBRID_FSR_PATH"] = Path.Combine(_rootDirectory, "Build", "RunHybrid");
            }
            // Intel XeSS Super Resolution (XeSS SDK libxess.dll next to the game): any GPU with DP4a, on
            // Intel Arc through its XMX engines; no CUDA window. The renderer keeps the game's own
            // upscaling while XeSS builds its shaders and whenever it cannot start.
            if (settings.Upscale == 3)
            {
                var xessFolder = XessFolder(_rootDirectory);
                env["ASTROHYBRID_XESS"] = xessFolder != null ? "1" : "0";
                if (xessFolder != null)
                    env["ASTROHYBRID_XESS_PATH"] = xessFolder;
            }
            if (settings.Upscale == 1)
            {
                env["ASTROHYBRID_DLSS"] = "1";
                var dlssQuality = new[] { "quality", "balanced", "performance", "dlaa" };
                if (settings.DlssQuality > 0 && settings.DlssQuality < dlssQuality.Length)
                    env["ASTROHYBRID_DLSS_QUALITY"] = dlssQuality[settings.DlssQuality];
            }
            if (nativeUltrawide && settings.Fixed4K && (settings.Upscale == 1 || settings.Upscale == 2 || settings.Upscale == 3))
            {
                double ratio = Math.Min(100, Math.Max(50, settings.RenderScalePercent)) / 100.0;
                double lodBias = ratio >= 0.999 ? 0.0 : Math.Log(ratio, 2.0);
                env["ASTROHYBRID_UPSCALER_LOD_BIAS"] = lodBias.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
            }

            // AMD FSR frame generation (2x, any graphics card; the same AMD FSR SDK 2.4 loader plus
            // amd_fidelityfx_framegeneration_vk.dll next to the game). It works with any upscaler and is the
            // other frame generator: off while NVIDIA frame generation is on. The game's own FPS limit stays
            // as set; the screen shows twice that. Always written, so a value inherited from the environment
            // never overrides the launcher's choice.
            bool fsrFrameGen = settings.FsrFrameGen && settings.FrameGenMode == 0 && FsrFrameGenRuntimeAvailable(_rootDirectory);
            env["ASTROHYBRID_FSRFG"] = fsrFrameGen ? "1" : "0";
            if (fsrFrameGen)
                env["ASTROHYBRID_FSR_PATH"] = Path.Combine(_rootDirectory, "Build", "RunHybrid");

            // Frame generation plan (AstroBotLauncher.FrameGenPlan): the game is never capped below 30.
            // Auto with a target starts at 2x with the game capped at half the target and lets the game
            // raise the multiplier; fixed modes cap the game at target / multiplier; no lock = uncapped.
            if (dlssFrameGen)
            {
                var targetValues = new[] { 0, 50, 60, 90, 120, 144, 165 };
                int goal = settings.FrameGenTarget >= 0 && settings.FrameGenTarget < targetValues.Length
                    ? targetValues[settings.FrameGenTarget] : 60;
                int mult = settings.FrameGenMode == 1 ? 2 : Math.Min(Math.Max(settings.FrameGenMode, 2), 4);
                int limit = goal == 0 ? 0 : Math.Max(30, goal / mult);
                env["ASTROHYBRID_DLSSG_FRAMES"] = (mult - 1).ToString();
                if (settings.FrameGenMode == 1 && goal != 0)
                {
                    env["ASTROHYBRID_DLSSG_TARGET"] = goal.ToString();
                    env["ASTROHYBRID_DLSSG_MAX_FRAMES"] = "3";
                }
                env["ASTROHYBRID_FPS_LIMIT"] = limit == 0 ? "unlimited" : limit.ToString();
            }

            // NVIDIA Reflex
            env["ASTROHYBRID_LOW_LATENCY"] = settings.LowLatency ? "1" : "0";
            if (settings.LowLatency)
            {
                env["ASTROHYBRID_LOW_LATENCY"] = "1";
            }

            // Controller settings
            var padValues = new[] { "auto", "ps", "xbox", "switch", "generic" };
            if (settings.Controller >= 0 && settings.Controller < padValues.Length)
            {
                env["ASTROHYBRID_PAD_PREFER"] = padValues[settings.Controller];
            }
            // Keyboard & Mouse: the keyboard is player 1 and pads are ignored; the mouse turns the camera.
            if (settings.Controller == KeyBindings.KeyboardControllerIndex)
            {
                env["KYTY_HOST_INPUT_ONLY"] = "1";
                env["ASTROHYBRID_MOUSE_CAMERA"] = "1";
            }
            // Key bindings in every mode (the keyboard also works next to a pad). Relative: the game runs in
            // Build\RunHybrid (Run-AstroHybrid.bat), and Kyty opens the name with the narrow C runtime.
            try
            {
                KeyBindings.WriteFile(Path.Combine(_rootDirectory, "Build", "RunHybrid"), settings);
                env["ASTROHYBRID_KEYMAP"] = KeyBindings.FileName;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Without the file Kyty keeps its built-in keyboard layout.
            }
            // Button prompts with the bound keys: Kyty swaps them in when the keyboard or mouse was used
            // last (always in Keyboard & Mouse mode) and gives the game's back after pad input.
            ZArchiveReader? archive = null;
            Dictionary<string, byte[]>? packageEntries = null;
            bool packageLoaded = false;
            try
            {
                // The player's own textures: from the setup's app0 folder, else app0.zar, else app0-image.txt (.pkg).
                byte[]? ReadGameFile(string guestPath)
                {
                    var loose = Path.Combine(runHybrid, "app0", guestPath.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(loose)) return File.ReadAllBytes(loose);
                    var archivePath = Path.Combine(runHybrid, "app0.zar");
                    if (File.Exists(archivePath))
                    {
                        archive ??= ZArchiveReader.Open(archivePath);
                        return archive.Entries.TryGetValue(guestPath, out var entry) ? archive.ReadEntry(entry, CancellationToken.None) : null;
                    }
                    if (!packageLoaded)
                    {
                        packageLoaded = true;
                        var packagePath = ResolvePackageImagePath(runHybrid, settings);
                        var tool = PackageReader.ToolPath(_rootDirectory);
                        if (packagePath != null && File.Exists(tool))
                            packageEntries = PackageReader.ReadEntries(packagePath, KeyboardPrompts.RequiredGuestPaths(), tool);
                    }
                    return packageEntries != null && packageEntries.TryGetValue(guestPath, out var bytes) ? bytes : null;
                }
                if (KeyboardPrompts.WriteTable(runHybrid, ReadGameFile, KeyBindings.Effective(settings), AppendDebugLog) > 0)
                {
                    env["ASTROHYBRID_PROMPTS"] = KeyboardPrompts.FileName;
                    env["ASTROHYBRID_PROMPTS_MODE"] = settings.Controller == KeyBindings.KeyboardControllerIndex ? "keyboard" : "auto";
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)
            {
                AppendDebugLog($"button prompts skipped: {ex.Message}");
            }
            finally
            {
                archive?.Dispose();
            }

            // Vibration strength in percent (0-200); the Switch boost follows it instead of being a flat
            // 96 of 255, which made low strengths louder than the setting itself (#36).
            int rumblePercent = settings.EffectiveRumblePercent;
            env["ASTROHYBRID_RUMBLE_SCALE"] = rumblePercent.ToString();
            env["ASTROHYBRID_RUMBLE_SWITCH_FLOOR"] = RumbleSetting.SwitchFloor(rumblePercent, settings.SwitchBoost).ToString();

            // Steam's Fossilize Vulkan layer double-serializes every Kyty pipeline on top of _PipelineCache
            // when launched through Steam, causing 10x slower startup and heavy shader stutter.
            env["DISABLE_VK_LAYER_VALVE_steam_fossilize_1"] = "1";

            // Window title
            env["ASTROHYBRID_WINDOW_TITLE"] = "Astro Bot";

            // Game language (AnyPS5 console language number); Auto maps the Windows display language.
            int language = settings.Language >= 0 && settings.Language <= 30 ? settings.Language : WindowsLanguage();
            env["ANYPS5_LANGUAGE"] = language.ToString();
            var fontWarning = CheckSystemFontsDirectory(_rootDirectory);
            if (fontWarning != null) AppendDebugLog(fontWarning);

            // VSync: Vulkan MAILBOX presentation (the default is immediate presentation): no tearing, and the
            // newest frame replaces a queued one instead of the game waiting on the display. FIFO made the game
            // wait for refreshes of high-refresh monitors (60/40 fps swings at 144 Hz, CPU and GPU idle); the
            // renderer falls back to FIFO when a driver offers no mailbox mode. DLSS Frame Generation keeps the mode of
            // the swapchain but does not follow it on Vulkan: its frames can tear with either choice (#628).
            env["KYTY_GPU_PRESENT_MODE"] = settings.VSync ? (settings.StrictVSync ? "Fifo" : "Mailbox") : "Immediate";
            // Kyty 0280: show a Mailbox frame as soon as it is ready instead of at the next tick of a fixed 60 Hz
            // clock, which held a 17 ms frame until 33 ms and kept VSync at 60 FPS on faster displays. Not with
            // frame generation, whose own pacing was tuned on that clock.
            bool mailboxFreeFlips = settings.VSync && !settings.StrictVSync && !dlssFrameGen && !fsrFrameGen;
            env["KYTY_MAILBOX_FREE_FLIPS"] = mailboxFreeFlips ? "1" : "0";
            env["ASTROHYBRID_CONTROL_CENTRE_KEY"] = string.IsNullOrWhiteSpace(settings.ControlCentreKey) ? "F9" : settings.ControlCentreKey.Trim();
            var centreButtons = new[] { "guide", "touchpad", "back", "start" };
            var centreButton = (settings.ControlCentreButton ?? "guide").Trim().ToLowerInvariant();
            env["ASTROHYBRID_CONTROL_CENTRE_BUTTON"] = Array.IndexOf(centreButtons, centreButton) >= 0 ? centreButton : "guide";

            // Advanced page: the variables Run-AstroHybrid.bat reads (it keeps its defaults when unset).
            if (settings.HangWatchdog) env["ASTROHYBRID_HANG_WATCHDOG"] = "1";
            if (!settings.ShaderCache) env["ASTROHYBRID_SHADER_CACHE"] = "0";
            if (!settings.DrawPrepTuning) env["ASTROHYBRID_DRAW_PREP_TUNING"] = "0";
            if (settings.Priority == "normal" || settings.Priority == "abovenormal" || settings.Priority == "high")
                env["ASTROHYBRID_PRIORITY"] = settings.Priority;
            if (settings.CpPriority == 1 || settings.CpPriority == 2) env["KYTY_CP_PRIORITY"] = settings.CpPriority.ToString();
            env["ASTROHYBRID_PAD_MOTION"] = settings.MotionControls ? "1" : "0";
            // Right-stick tilt on Xbox/generic pads: toggle instead of hold, strength, and axis inversion (#146, #590).
            env["ASTROHYBRID_TILT_TOGGLE"] = settings.TiltToggle ? "1" : "0";
            env["ASTROHYBRID_TILT_STRENGTH"] = Math.Max(25, Math.Min(200, settings.TiltStrength)).ToString();
            env["ASTROHYBRID_TILT_INVERT_X"] = settings.TiltInvertX ? "1" : "0";
            env["ASTROHYBRID_TILT_INVERT_Y"] = settings.TiltInvertY ? "1" : "0";
            // DualSense adaptive triggers: resistance and vibration in percent, 0 = off (#160).
            env["ASTROHYBRID_TRIGGER_STRENGTH"] = Math.Max(0, Math.Min(100, settings.TriggerStrength)).ToString();
            // DualSense speaker off: the controller speaker's sounds are dropped, wired or Bluetooth (#143).
            env["ASTROHYBRID_DS_SPEAKER_VOLUME"] = Math.Max(0, Math.Min(100, settings.DualSenseSpeakerVolume)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!settings.DualSenseSpeaker)
            {
                env["ASTROHYBRID_DS_SPEAKER"] = "0";
                env["ASTROHYBRID_DS_WIRELESS_SPEAKER"] = "0";
            }
            // The game reads L2/R2 through the trigger effect state on every pad and on the keyboard. Without it the ship does
            // not shoot (#522), a full sponge, the Gatcha lever (#534) and the ship exit after a boss (#463) do nothing. It was a
            // checkbox until 1.2.41; a saved "triggerState": false is ignored. The force on a DualSense is TriggerStrength.
            env["APS5_PAD_TRIGGER_STATE"] = "1";
            // Run-AstroHybrid.bat turns these into -skipIntro or -title.
            if (settings.SkipIntro) env["ASTROHYBRID_SKIP_INTRO"] = "1";
            else if (settings.SkipToTitle) env["ASTROHYBRID_SKIP_TO_TITLE"] = "1";
            foreach (var pair in Trophies.TrophyNotificationOptions.Environment(settings.TrophyNotifications, settings.TrophyNotificationPosition,
                         settings.TrophyNotificationDuration, settings.TrophyNotificationSize, settings.TrophyNotificationSound, settings.TrophyNotificationVolume))
                env[pair.Key] = pair.Value;
            env["KYTY_SUBMIT_WAIT_BEFORE_SIGNAL"] = settings.EffectiveAsyncVulkanStaging(selectedGpuVendor) ? "1" : "0";

            // Cloth/blanket/bubble stability (#30, #35): the commit epoch fast path only for read-only
            // bindings (writable ones stay on the full check), plus the buffer range fixes.
            env["ASTROHYBRID_COMMIT_EPOCH_FASTPATH"] = "read";
            env["KYTY_BUFFER_RANGE_FIXES"] = "1";
            env["APS5_SAVEDATA_TRANSFER_FALLBACK"] = "1";
            var mimalloc = Environment.GetEnvironmentVariable("ASTROHYBRID_MIMALLOC");
            if (string.Equals(mimalloc, "1", StringComparison.Ordinal))
                env["APS5_MIMALLOC"] = "1";
            else if (string.Equals(mimalloc, "0", StringComparison.Ordinal))
                env["APS5_MIMALLOC"] = string.Empty;

            // Native HDR: only when it is on, or automatic with Windows HDR on for the game's display. Otherwise
            // none of the renderer's HDR variables is written and the game runs in SDR exactly as before.
            var hdrDisplay = settings.HdrMode == HdrOptions.Off ? null : HdrDisplayProbe();
            HdrOptions.ApplyEnvironment(env, settings.HdrMode, settings.HdrPeak, settings.HdrFullFrame, settings.HdrPaperWhite,
                settings.HdrBlack, hdrDisplay);
            AppendDebugLog(settings.HdrMode == HdrOptions.Off ? "HDR: off (setting)"
                : "HDR: " + (env.ContainsKey("KYTY_GPU_HDR") ? "on (" + env["KYTY_GPU_HDR"] + ")" : "off") + ", " + HdrOptions.DisplaySummary(hdrDisplay));

            return env;
        }

        // Vulkan Frame Generation loads Streamline, DLSS-G, Reflex and PC Latency from the game directory.
        private static bool DlssFrameGenRuntimeAvailable(string rootDirectory)
        {
            var folder = Path.Combine(rootDirectory, "Build", "RunHybrid");
            return File.Exists(Path.Combine(folder, "sl.interposer.dll")) &&
                   File.Exists(Path.Combine(folder, "sl.common.dll")) &&
                   File.Exists(Path.Combine(folder, "sl.dlss_g.dll")) &&
                   File.Exists(Path.Combine(folder, "sl.reflex.dll")) &&
                   File.Exists(Path.Combine(folder, "sl.pcl.dll")) &&
                   File.Exists(Path.Combine(folder, "nvngx_dlssg.dll"));
        }

        private static string? ResolvePackageImagePath(string runHybrid, AppSettings settings)
        {
            var recorded = GameSetup.ReadApp0Image(runHybrid);
            if (!string.IsNullOrWhiteSpace(recorded) && File.Exists(recorded)) return recorded;
            if (!string.IsNullOrWhiteSpace(settings.GameDumpPath) &&
                GameSource.IsImage(settings.GameDumpPath) &&
                GameSource.IsArchiveFile(settings.GameDumpPath))
                return settings.GameDumpPath!.Trim().Trim('"').Trim();
            return null;
        }

        // Xbox prompts: patch the game's own icons and text into mods/; the dump and user mods are never modified.
        private void ApplyControllerPrompts(AppSettings settings)
        {
            var runHybrid = Path.Combine(_rootDirectory, "Build", "RunHybrid");
            // Ensure existing .pkg installs have sce_sys metadata (trophies, artwork, icon0.png) before launch (#555).
            GameSource.EnsurePackageMetadata(_rootDirectory, PackageReader.ToolPath(_rootDirectory));

            var archivePath = Path.Combine(runHybrid, "app0.zar");
            ZArchiveReader? archive = null;
            Dictionary<string, byte[]>? packageEntries = null;
            bool packageLoaded = false;
            try
            {
                Func<string, byte[]?>? reader = null;
                if (File.Exists(archivePath))
                {
                    reader = guest =>
                    {
                        archive ??= ZArchiveReader.Open(archivePath);
                        return archive.Entries.TryGetValue(guest, out var entry)
                            ? archive.ReadEntry(entry, CancellationToken.None)
                            : null;
                    };
                }
                else
                {
                    var packagePath = ResolvePackageImagePath(runHybrid, settings);
                    var tool = PackageReader.ToolPath(_rootDirectory);
                    if (packagePath != null && File.Exists(tool))
                    {
                        reader = guest =>
                        {
                            if (!packageLoaded)
                            {
                                packageLoaded = true;
                                packageEntries = PackageReader.ReadEntries(packagePath, ControllerPrompts.RequiredGuestPaths(), tool);
                            }
                            return packageEntries != null && packageEntries.TryGetValue(guest, out var bytes) ? bytes : null;
                        };
                    }
                }
                ControllerPrompts.Sync(_rootDirectory, settings.ControllerPrompts, reader,
                    new[] { settings.GameDumpPath }, AppendDebugLog);
            }
            catch (Exception ex)
            {
                AppendDebugLog($"controller prompts skipped: {ex.Message}");
            }
            finally
            {
                archive?.Dispose();
            }
        }

        // AMD's FSR frame generation runtime next to the game (the loader the FSR upscaler uses as well, and
        // the frame generation DLL): the FSR frame generation option is offered only with both.
        public static bool FsrFrameGenRuntimeAvailable(string rootDirectory)
        {
            var folder = Path.Combine(rootDirectory, "Build", "RunHybrid");
            return File.Exists(Path.Combine(folder, "amd_fidelityfx_loader_vk.dll")) &&
                   File.Exists(Path.Combine(folder, "amd_fidelityfx_framegeneration_vk.dll"));
        }

        // Where libxess.dll is: next to the game (Build\RunHybrid, where the release puts it), else the
        // install folder next to AstroHybrid.exe (where a player drops the XeSS SDK's DLL by hand).
        public static string? XessFolder(string rootDirectory)
        {
            var runHybrid = Path.Combine(rootDirectory, "Build", "RunHybrid");
            if (File.Exists(Path.Combine(runHybrid, "libxess.dll"))) return runHybrid;
            if (File.Exists(Path.Combine(rootDirectory, "libxess.dll"))) return rootDirectory;
            return null;
        }

        // The renderer selects a card by name (ANYPS5_GPU, a case-insensitive substring of the Vulkan
        // device name). The model token is used instead of the full Windows name so it still matches
        // the shorter name Vulkan reports ("NVIDIA GeForce RTX 4050 Laptop GPU" -> "RTX 4050").
        public static string GpuMatchToken(string name)
        {
            var match = Regex.Match(name, @"(?:RTX|GTX)\s*\d{3,4}(?:\s*(?:Ti|SUPER))?", RegexOptions.IgnoreCase);
            if (match.Success) return match.Value;
            // "Intel(R) Arc(TM) B390 GPU" -> "Arc(TM) B390", "Intel(R) Arc(TM) A770 Graphics" -> "Arc(TM) A770".
            match = Regex.Match(name, @"Arc(?:\(TM\))?\s*(?:Pro\s*)?[AB]?\d{2,3}[MVT]?\b", RegexOptions.IgnoreCase);
            if (match.Success) return match.Value;
            match = Regex.Match(name, @"(?:UHD|Iris(?:\s*Xe)?|HD)\s*Graphics(?:\s*\d{3})?", RegexOptions.IgnoreCase);
            if (match.Success) return match.Value;
            match = Regex.Match(name, @"RX\s*\d{4}(?:\s*XT)?", RegexOptions.IgnoreCase);
            if (match.Success) return match.Value;
            return name;
        }

        // System fonts check (#507): Astro Bot renders prompts, notifications and options via PS5 system
        // fonts (Build\RunHybrid\anyps5-fonts). Log a clear diagnostic when that folder is missing or incomplete.
        internal static string? CheckSystemFontsDirectory(string rootDirectory)
        {
            if (string.IsNullOrWhiteSpace(rootDirectory)) return null;
            var fontsDir = Path.Combine(rootDirectory, "Build", "RunHybrid", "anyps5-fonts");
            if (!Directory.Exists(fontsDir))
                return $"system fonts missing: '{fontsDir}' was not found; menus and prompts may fall back or render blank (#507).";
            int count = 0;
            foreach (var file in Directory.EnumerateFiles(fontsDir))
            {
                var ext = Path.GetExtension(file);
                if (ext.Equals(".ttf", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".ttc", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".otf", StringComparison.OrdinalIgnoreCase))
                {
                    count++;
                }
            }
            if (count < 20)
                return $"system fonts incomplete: found {count} font file(s) in '{fontsDir}' (expected 20 Noto substitutes).";
            return null;
        }

        // The console language number for the Windows display language; English (United States) when unknown.
        public static int WindowsLanguage()
        {
            var culture = System.Globalization.CultureInfo.CurrentUICulture;
            string name = culture.Name, two = culture.TwoLetterISOLanguageName;
            switch (name)
            {
                case "pt-BR": return 17;
                case "en-GB": return 18;
                case "fr-CA": return 22;
                case "zh-TW": case "zh-HK": case "zh-MO": return 10;
            }
            if (two == "es") return name == "es-ES" ? 3 : 20;
            if (two == "zh") return 11;
            switch (two)
            {
                case "ja": return 0;
                case "en": return 1;
                case "fr": return 2;
                case "de": return 4;
                case "it": return 5;
                case "nl": return 6;
                case "pt": return 7;
                case "ru": return 8;
                case "ko": return 9;
                case "fi": return 12;
                case "sv": return 13;
                case "da": return 14;
                case "nb": case "nn": case "no": return 15;
                case "pl": return 16;
                case "tr": return 19;
                case "ar": return 21;
                case "cs": return 23;
                case "hu": return 24;
                case "el": return 25;
                case "ro": return 26;
                case "th": return 27;
                case "vi": return 28;
                case "id": return 29;
                case "uk": return 30;
                default: return 1;
            }
        }

        // The game of this installation that is running or that Windows is still closing, or null.
        internal string? DescribeGame(out bool closing)
        {
            var games = GameInstance.Find(RunHybridPath);
            try
            {
                closing = games.Count > 0 && games.All(game => game.State != GameInstanceState.Running);
                return games.FirstOrDefault()?.ToString();
            }
            finally { games.ForEach(game => game.Dispose()); }
        }
    }
}
