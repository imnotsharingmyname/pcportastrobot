using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class ShaderPrepTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "astrohybrid-shader-test-" + Guid.NewGuid().ToString("N"));
        private string CachePath => Path.Combine(_root, "_PipelineCache", ShaderPrep.DriverCacheFile);

        public ShaderPrepTests()
        {
            Directory.CreateDirectory(Path.Combine(_root, "PipelineLists"));
            File.WriteAllText(ShaderPrep.ListPath(_root), "list");
            File.WriteAllText(Path.Combine(_root, "AstroBot.exe"), "standard");
            File.WriteAllText(Path.Combine(_root, "AstroBot-NonRT-SoftAssert.exe"), "nonrt");
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            File.WriteAllBytes(CachePath, new byte[4000]);
        }

        private static Dictionary<string, string> Variables(string gpu = "GPU-A", string exe = "AstroBot.exe") =>
            new Dictionary<string, string>
            {
                ["ANYPS5_GPU"] = gpu,
                ["ASTROHYBRID_EXE"] = exe,
                ["ASTROHYBRID_SHADER_PREP"] = "1",
                ["ASTROHYBRID_SHADER_LIST"] = "1",
                ["ASTROHYBRID_SHADER_CACHE"] = "1"
            };

        [Fact]
        public void SelectedExecutableAndGpuInvalidateMarker()
        {
            var settings = Variables();
            Assert.Equal(Path.Combine(_root, "AstroBot.exe"), ShaderPrep.ExecutablePath(_root, settings));
            Assert.True(ShaderPrep.Needed(_root, settings));
            ShaderPrep.MarkDone(_root, settings);
            Assert.False(ShaderPrep.Needed(_root, settings));
            Assert.True(ShaderPrep.Needed(_root, Variables("GPU-B")));
            Assert.True(ShaderPrep.Needed(_root, Variables(exe: "AstroBot-NonRT-SoftAssert.exe")));
            File.AppendAllText(Path.Combine(_root, "AstroBot.exe"), "changed");
            Assert.True(ShaderPrep.Needed(_root, settings));
        }

        [Fact]
        public void DisabledCacheAndMissingSelectedExecutableSkipPreparation()
        {
            var settings = Variables();
            settings["ASTROHYBRID_SHADER_CACHE"] = "0";
            Assert.False(ShaderPrep.Needed(_root, settings));
            settings["ASTROHYBRID_SHADER_CACHE"] = "1";
            settings["ASTROHYBRID_EXE"] = "missing.exe";
            Assert.Null(ShaderPrep.ExecutablePath(_root, settings));
            Assert.False(ShaderPrep.Needed(_root, settings));
        }

        private static Dictionary<string, string> LaunchEnvironment() =>
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["KYTY_UNIFORM_BUFFERS"] = "1",
                ["KYTY_SUBMIT_MIN_INTERVAL_US"] = "500",
                ["KYTY_GPU_WIDTH"] = "1920",
                ["KYTY_GPU_HEIGHT"] = "1080",
                ["KYTY_GPU_PRESENT_MODE"] = "Immediate",
                ["KYTY_CP_PRIORITY"] = "2",
                ["ASTROHYBRID_FPS_LIMIT"] = "60",
                ["Path"] = @"C:\Windows"
            };

        [Fact]
        public void CodegenSwitchesInvalidateMarkerButPresentationSettingsDoNot()
        {
            var settings = Variables();
            var prepared = LaunchEnvironment();
            ShaderPrep.MarkDone(_root, settings, prepared);
            Assert.False(ShaderPrep.Needed(_root, settings, LaunchEnvironment()));

            // Window, presentation, priority and launcher-only settings keep the prepared caches.
            var presentation = LaunchEnvironment();
            presentation["KYTY_GPU_WIDTH"] = "3440";
            presentation["KYTY_GPU_HEIGHT"] = "1440";
            presentation["KYTY_GPU_PRESENT_MODE"] = "Mailbox";
            presentation["KYTY_MAILBOX_FREE_FLIPS"] = "1";
            presentation["KYTY_GPU_FULLSCREEN"] = "1";
            presentation["KYTY_CP_PRIORITY"] = "1";
            presentation["KYTY_SUBMIT_WAIT_BEFORE_SIGNAL"] = "1";
            presentation["KYTY_DRAW_PREP_VIEWS"] = "1";
            presentation["KYTY_READ_FAULT_CPU_BYTES"] = "1";
            presentation["ASTROHYBRID_FPS_LIMIT"] = "120";
            presentation["Path"] = @"C:\Other";
            Assert.False(ShaderPrep.Needed(_root, settings, presentation));

            // A codegen switch the game would start with, new or changed, needs another preparation.
            var added = LaunchEnvironment();
            added["KYTY_BRANCHLESS_LOADS"] = "1";
            Assert.True(ShaderPrep.Needed(_root, settings, added));
            var changed = LaunchEnvironment();
            changed["KYTY_UNIFORM_BUFFERS"] = "0";
            Assert.True(ShaderPrep.Needed(_root, settings, changed));
            var removed = LaunchEnvironment();
            removed.Remove("KYTY_UNIFORM_BUFFERS");
            Assert.True(ShaderPrep.Needed(_root, settings, removed));
        }

        [Fact]
        public void SwitchDigestIgnoresNameCaseAndOrder()
        {
            var upper = new Dictionary<string, string> { ["KYTY_UNIFORM_BUFFERS"] = "1", ["KYTY_NATIVE_FMINMAX"] = "1" };
            var lower = new Dictionary<string, string> { ["kyty_native_fminmax"] = "1", ["kyty_uniform_buffers"] = "1" };
            Assert.Equal(ShaderPrep.SwitchDigest(upper), ShaderPrep.SwitchDigest(lower));
            Assert.NotEqual(ShaderPrep.SwitchDigest(upper), ShaderPrep.SwitchDigest(new Dictionary<string, string> { ["KYTY_UNIFORM_BUFFERS"] = "1" }));
        }

        [Fact]
        public void LauncherWaitsForMissingPipelinesUnlessThePlayerChoseToSkip()
        {
            var variables = new Dictionary<string, string> { ["KYTY_UNIFORM_BUFFERS"] = "1" };
            var digest = ShaderPrep.SwitchDigest(variables);
            Assert.True(ShaderPrep.SetPipelineSkipDefault(variables));
            Assert.Equal("0", variables[ShaderPrep.SkipSwitch]);
            Assert.Equal(digest, ShaderPrep.SwitchDigest(variables));   // runtime only: the marker stays valid
            var chosen = new Dictionary<string, string> { [ShaderPrep.SkipSwitch] = "auto" };
            Assert.False(ShaderPrep.SetPipelineSkipDefault(chosen));
            Assert.Equal("auto", chosen[ShaderPrep.SkipSwitch]);
        }

        [Fact]
        public void ParseEnvironmentReadsSetOutput()
        {
            var environment = ShaderPrep.ParseEnvironment(new[]
            {
                @"=C:=C:\Games", "Path=C:\\Windows", "KYTY_LOOP_GUARD_SHADERS=a=b", "", "not a variable",
                ShaderPrep.PrintEnvironmentVariable + "=1", "kyty_gpu_width=2560"
            });
            Assert.Equal(@"C:\Windows", environment["PATH"]);
            Assert.Equal("a=b", environment["KYTY_LOOP_GUARD_SHADERS"]);
            Assert.Equal("2560", environment["KYTY_GPU_WIDTH"]);
            Assert.False(environment.ContainsKey(ShaderPrep.PrintEnvironmentVariable));
            Assert.Equal(3, environment.Count);
        }

        // The shipped Run-AstroHybrid.bat, run in print mode from an install folder with a non-ASCII name:
        // its defaults and u59-preset.cmd apply under the launcher's variables, and the game does not start.
        [Fact]
        public void LaunchEnvironmentComesFromTheBatchFileWithoutStartingTheGame()
        {
            var install = Path.Combine(_root, "Instalación Ñ 游戏");
            var runHybrid = Path.Combine(install, "Build", "RunHybrid");
            Directory.CreateDirectory(runHybrid);
            File.Copy(Path.Combine(RepositoryRoot(), "Run-AstroHybrid.bat"), Path.Combine(install, "Run-AstroHybrid.bat"));
            File.WriteAllText(Path.Combine(runHybrid, "AstroBot.exe"), "not a program");
            File.WriteAllText(Path.Combine(runHybrid, "u59-preset.cmd"),
                "@rem test preset\r\nif not defined KYTY_UNIFORM_BUFFERS set \"KYTY_UNIFORM_BUFFERS=1\"\r\n" +
                "if not defined KYTY_GPU_WIDTH set \"KYTY_GPU_WIDTH=640\"\r\n");
            File.WriteAllText(Path.Combine(runHybrid, "app0-aliases.txt"), "/app0/data=D:\\Dump\\data\r\n");

            var launcher = new LauncherService(install);
            var environment = launcher.ReadLaunchEnvironment(new Dictionary<string, string>
            {
                ["KYTY_GPU_WIDTH"] = "2560",
                ["ASTROHYBRID_FPS_LIMIT"] = "60"
            });

            Assert.NotNull(environment);
            Assert.Equal("2560", environment!["KYTY_GPU_WIDTH"]);           // launcher over preset and defaults
            Assert.Equal("1", environment["KYTY_UNIFORM_BUFFERS"]);         // u59-preset.cmd
            Assert.Equal("500", environment["KYTY_SUBMIT_MIN_INTERVAL_US"]); // batch file default
            Assert.Equal("PPSA21567", environment["ASTROHYBRID_CACHE_TITLE_ID"]);
            Assert.Equal("astrohybrid_host.dll", environment["KYTY_GPU_HOST_MODULE"]);
            Assert.Equal("AstroBot.exe", environment["ASTROHYBRID_EXE"]);
            Assert.Equal("/app0/data=D:\\Dump\\data", environment["APS5_PATH_ALIASES"]);
            Assert.Equal(install + Path.DirectorySeparatorChar, environment["ROOT"]);
            Assert.False(environment.ContainsKey(ShaderPrep.PrintEnvironmentVariable));
            Assert.False(Directory.Exists(Path.Combine(install, "Logs")));   // returned before the game start
        }

        [Fact]
        public void BatchFileWithoutPrintSwitchIsNotRun()
        {
            var install = Path.Combine(_root, "old");
            Directory.CreateDirectory(install);
            var started = Path.Combine(install, "started.txt");
            File.WriteAllText(Path.Combine(install, "Run-AstroHybrid.bat"), "@echo off\r\necho started> \"%~dp0started.txt\"\r\nset\r\n");
            Assert.Null(new LauncherService(install).ReadLaunchEnvironment(new Dictionary<string, string>()));
            Assert.False(File.Exists(started));
        }

        private static string RepositoryRoot()
        {
            for (var directory = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); directory != null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Run-AstroHybrid.bat")) &&
                    Directory.Exists(Path.Combine(directory.FullName, "AstroHybrid.App")))
                    return directory.FullName;
            }
            throw new DirectoryNotFoundException("Repository root with Run-AstroHybrid.bat not found");
        }

        [Fact]
        public void HybridListIsPreparedAfterTheShippedList()
        {
            Assert.Equal(new[] { "1" }, ShaderPrep.ListSettings(_root));
            File.WriteAllText(ShaderPrep.HybridListPath(_root), "hybrid");
            Assert.Equal(new[] { "1", Path.Combine("PipelineLists", ShaderPrep.HybridListFile) }, ShaderPrep.ListSettings(_root));
            File.Delete(ShaderPrep.ListPath(_root));
            Assert.Equal(new[] { Path.Combine("PipelineLists", ShaderPrep.HybridListFile) }, ShaderPrep.ListSettings(_root));
            Assert.True(ShaderPrep.Needed(_root, Variables()));
            File.Delete(ShaderPrep.HybridListPath(_root));
            Assert.Empty(ShaderPrep.ListSettings(_root));
            Assert.False(ShaderPrep.Needed(_root, Variables()));
        }

        [Fact]
        public void HybridListInvalidatesMarkerOnlyWhenPresentOrChanged()
        {
            var settings = Variables();
            ShaderPrep.MarkDone(_root, settings);
            Assert.False(ShaderPrep.Needed(_root, settings));       // no hybrid list: the existing key is unchanged
            File.WriteAllText(ShaderPrep.HybridListPath(_root), "hybrid");
            Assert.True(ShaderPrep.Needed(_root, settings));        // a new hybrid list prepares again
            ShaderPrep.MarkDone(_root, settings);
            Assert.False(ShaderPrep.Needed(_root, settings));
            File.AppendAllText(ShaderPrep.HybridListPath(_root), " updated");
            Assert.True(ShaderPrep.Needed(_root, settings));        // and so does an updated one
        }

        [Fact]
        public void RendererListAndPresetChangesInvalidateMarker()
        {
            var settings = Variables();
            File.WriteAllText(Path.Combine(_root, "kyty_gpu.dll"), "renderer");
            File.WriteAllText(Path.Combine(_root, "u59-preset.json"), "{}");
            ShaderPrep.MarkDone(_root, settings);
            Assert.False(ShaderPrep.Needed(_root, settings));
            File.AppendAllText(Path.Combine(_root, "kyty_gpu.dll"), " new build");
            Assert.True(ShaderPrep.Needed(_root, settings));         // another Kyty version
            ShaderPrep.MarkDone(_root, settings);
            File.AppendAllText(ShaderPrep.ListPath(_root), " more pipelines");
            Assert.True(ShaderPrep.Needed(_root, settings));         // another list
            ShaderPrep.MarkDone(_root, settings);
            File.WriteAllText(Path.Combine(_root, "u59-preset.json"), "{\"KYTY_X\": \"1\"}");
            Assert.True(ShaderPrep.Needed(_root, settings));         // other default switches
            ShaderPrep.MarkDone(_root, settings);
            Assert.False(ShaderPrep.Needed(_root, settings));
            // Files that are not inputs of the preparation never invalidate it.
            File.WriteAllText(Path.Combine(_root, "_PipelineCache", "PPSA21567.programs.bin"), "programs");
            File.WriteAllText(Path.Combine(_root, "unrelated.txt"), "x");
            Assert.False(ShaderPrep.Needed(_root, settings));
        }

        [Fact]
        public void LostOrDiscardedDriverCachePreparesAgain()
        {
            var settings = Variables();
            var cache = Path.Combine(_root, "_PipelineCache", ShaderPrep.DriverCacheFile);
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            File.WriteAllBytes(cache, new byte[4000]);
            ShaderPrep.MarkDone(_root, settings);
            Assert.False(ShaderPrep.Needed(_root, settings));
            File.WriteAllBytes(cache, new byte[6000]);               // the game added pipelines: still prepared
            Assert.False(ShaderPrep.Needed(_root, settings));
            File.WriteAllBytes(cache, new byte[300]);                // Kyty rejected the file and started over
            Assert.True(ShaderPrep.Needed(_root, settings));
            ShaderPrep.MarkDone(_root, settings);
            Assert.False(ShaderPrep.Needed(_root, settings));
            File.Delete(cache);                                      // deleted by hand or by a cleanup tool
            Assert.True(ShaderPrep.Needed(_root, settings));
        }

        [Fact]
        public void AShortOrLegacyMarkerCannotCertifyCacheCoverage()
        {
            var settings = Variables();
            ShaderPrep.MarkDone(_root, settings);
            var marker = Path.Combine(_root, "_PipelineCache", "astrohybrid-prepared.txt");
            var key = File.ReadAllLines(marker)[0];
            File.WriteAllText(marker, key.Substring(0, key.Length / 2)); // cut short
            Assert.True(ShaderPrep.Needed(_root, settings));
            File.WriteAllText(marker, "");
            Assert.True(ShaderPrep.Needed(_root, settings));
            File.WriteAllText(marker, key);                          // a marker of 1.2.41 (no cache size line)
            Assert.True(ShaderPrep.Needed(_root, settings));
            Assert.False(File.Exists(marker + ".tmp"));
        }

        [Fact]
        public void DriverAndPhysicalGpuChangesInvalidateTheSameCacheFixture()
        {
            var settings = Variables(gpu: "auto");
            var key = ShaderPrep.Key(_root, settings, null, "GPU-A driver 1 PCI-A");
            File.WriteAllText(Path.Combine(_root, "_PipelineCache", "astrohybrid-prepared.txt"), key + "\ndriver cache bytes 4000");
            Assert.False(ShaderPrep.MarkerNeedsPreparation(_root, key, CachePath));
            Assert.True(ShaderPrep.MarkerNeedsPreparation(_root, ShaderPrep.Key(_root, settings, null, "GPU-A driver 2 PCI-A"), CachePath));
            Assert.True(ShaderPrep.MarkerNeedsPreparation(_root, ShaderPrep.Key(_root, settings, null, "GPU-A driver 1 PCI-B"), CachePath));
        }

        [Fact]
        public void PreparationChecksTheCacheFileTheRendererWasConfiguredToUse()
        {
            var settings = Variables();
            var environment = LaunchEnvironment();
            environment["KYTY_PIPELINE_CACHE_PATH"] = "driver-test.bin";
            var custom = Path.Combine(_root, "driver-test.bin");
            Assert.False(ShaderPrep.MarkDone(_root, settings, environment));
            File.Move(CachePath, custom);
            Assert.True(ShaderPrep.MarkDone(_root, settings, environment));
            Assert.False(ShaderPrep.Needed(_root, settings, environment));
            File.Move(custom, CachePath);
            Assert.True(ShaderPrep.Needed(_root, settings, environment));
        }

        [Fact]
        public void TranslatingProgramsAgainIsPendingIfTheProgramCacheWasTruncated()
        {
            var settings = Variables();
            var programs = ShaderPrep.ProgramCachePath(_root, settings);
            File.WriteAllBytes(programs, new byte[5000]);
            Assert.True(ShaderPrep.MarkDone(_root, settings));
            Assert.False(ShaderPrep.Needed(_root, settings));
            File.WriteAllBytes(programs, new byte[4999]);
            Assert.True(ShaderPrep.Needed(_root, settings));
        }

        [Fact]
        public async Task TwoLaunchersSerializePreparationAndCanCancelWhileWaiting()
        {
            using var owner = await ShaderPrep.AcquirePreparationAsync(_root, CancellationToken.None);
            using var cancellation = new CancellationTokenSource();
            var cancelled = ShaderPrep.AcquirePreparationAsync(_root, cancellation.Token);
            var next = ShaderPrep.AcquirePreparationAsync(_root, CancellationToken.None);
            Assert.False(cancelled.IsCompleted);
            Assert.False(next.IsCompleted);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { using var lease = await cancelled; });
            owner.Dispose();
            using var acquired = await next;
        }

        [Fact]
        public async Task ResolvingTheLaunchExecutableWaitsForThePreparationHelper()
        {
            var run = Path.Combine(_root, "Build", "RunHybrid");
            Directory.CreateDirectory(run);
            File.WriteAllText(Path.Combine(run, "AstroBot.exe"), "fixture");
            using var owner = await ShaderPrep.AcquirePreparationAsync(run, CancellationToken.None);
            using var entered = new ManualResetEventSlim();
            var next = Task.Run(() =>
            {
                entered.Set();
                return new LauncherService(_root).BuildEnvironmentVariables(
                    new AstroHybrid.App.Models.AppSettings { Lighting = 1, Size = 1, Ultrawide = false, ApplyBestOnStart = false },
                    null, null);
            });
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            Assert.NotSame(next, await Task.WhenAny(next, Task.Delay(250)));
            owner.Dispose();
            Assert.Equal("AstroBot.exe", (await next)["ASTROHYBRID_EXE"]);
        }

        [Fact]
        public void ProgressFollowsShaderAndPipelineLinesAcrossPasses()
        {
            var progress = new ShaderPrepProgress(2);
            var t = TimeSpan.Zero;
            progress.StartPass(0, t);
            Assert.Equal(0.0, progress.Fraction);
            Assert.Null(progress.Remaining(TimeSpan.FromSeconds(1)));
            Assert.True(progress.Update("Shader precompile: replaying 200 permutations of 190 sources on 14 threads", t));
            Assert.Contains("0 of 200", progress.Status);
            Assert.True(progress.Update("Shader precompile: 100/200 (50%): 100 compiled, 0 present, 0 skipped, 0 failed, 1.0 s", t));
            Assert.InRange(progress.Fraction, 0.06, 0.08);           // half of the shaders: 1/12 of the first pass (weight 1 of 1.2)
            Assert.True(progress.Update("Pipeline list: 1000 pipelines queued for the replay (driver cache limit 448 MB)", t));
            Assert.True(progress.Update("Shader precompile: done, 200/200: 200 compiled, 0 present, 0 skipped, 0 failed, 2.0 s", t));
            Assert.True(progress.Update("Pipeline replay: 500/1000 (50%): 450 built, 50 known, 0 not published, 0 failed, 20.0 s",
                TimeSpan.FromSeconds(30)));
            Assert.Contains("500 of 1000", progress.Status);
            Assert.Contains("pass 1 of 2", progress.Status);
            Assert.InRange(progress.Fraction, 0.47, 0.50);           // (1/6 + 5/6 * 1/2) / 1.2
            var left = progress.Remaining(TimeSpan.FromSeconds(30));
            Assert.NotNull(left);
            // 7/12 of the pass took 30 s: about 21 s left in it, then a later pass of a fifth of ~51 s.
            Assert.InRange(left!.Value.TotalSeconds, 28, 36);
            Assert.False(progress.Update("Pipelines 10s: gfx 0 (hit 0, fast 0, full 0, other 0)", t));
            Assert.True(progress.Update("Pipeline journal: replay done after 40.0 s: 1000 built", TimeSpan.FromSeconds(45)));
            Assert.True(progress.Update("Prepare shaders: done in 50.0 s (shaders 2.0 s, pipelines and saving 48.0 s)", TimeSpan.FromSeconds(50)));
            Assert.Equal(1.0 / 1.2, progress.Fraction, 3);
            progress.StartPass(1, TimeSpan.FromSeconds(52));
            Assert.Equal(1.0 / 1.2, progress.Fraction, 3);
            var second = progress.Remaining(TimeSpan.FromSeconds(55));
            Assert.NotNull(second);                                  // a fifth of the first pass's 50 s, 3 s of it gone
            Assert.InRange(second!.Value.TotalSeconds, 5, 9);
            progress.Update("Prepare shaders: done in 30.0 s (...)", TimeSpan.FromSeconds(82));
            Assert.Equal(1.0, progress.Fraction, 3);
            Assert.Equal(TimeSpan.Zero, progress.Remaining(TimeSpan.FromSeconds(82)));
        }

        [Fact]
        public void RemainingTimeIsWordedForPeople()
        {
            Assert.Equal("estimating time left...", ShaderPrepProgress.FormatRemaining(null));
            Assert.Equal("less than a minute left", ShaderPrepProgress.FormatRemaining(TimeSpan.FromSeconds(42)));
            Assert.Equal("about 3:05 left", ShaderPrepProgress.FormatRemaining(TimeSpan.FromSeconds(185)));
            Assert.Equal("about 12 min left", ShaderPrepProgress.FormatRemaining(TimeSpan.FromMinutes(12.2)));
        }

        [Fact]
        public void PreparationLogKeepsOnlyPreparationLines()
        {
            Assert.True(ShaderPrep.IsLogged("Pipeline replay: 1/2 (50%): 1 built"));
            Assert.True(ShaderPrep.IsLogged("Prepare shaders: done in 1.0 s"));
            Assert.True(ShaderPrep.IsLogged("Vulkan pipeline cache: loaded 12.00 MB from _PipelineCache\\PPSA21567.bin"));
            Assert.True(ShaderPrep.IsLogged("Known pipelines: 280 keys loaded from _PipelineCache\\PPSA21567.pipelines.known"));
            Assert.False(ShaderPrep.IsLogged("[Kyty] audio: 48000 Hz"));
        }

        // Advanced shader preparation (ShaderPrep.Mode): the advanced list after the normal ones, reused coverage,
        // invalidation, a missing or failed advanced list, the saved choice and the progress weights.

        private void WithLists()
        {
            File.WriteAllText(ShaderPrep.HybridListPath(_root), "hybrid");
            File.WriteAllText(ShaderPrep.AdvancedListPath(_root), "advanced");
        }

        private static readonly string Advanced = Path.Combine("PipelineLists", ShaderPrep.AdvancedListFile);

        [Fact]
        public void AdvancedModeAddsTheAdvancedListAfterTheNormalOnes()
        {
            WithLists();
            var hybrid = Path.Combine("PipelineLists", ShaderPrep.HybridListFile);
            Assert.Equal(new[] { "1", hybrid }, ShaderPrep.ListSettings(_root));
            Assert.Equal(new[] { "1", hybrid }, ShaderPrep.ListSettings(_root, ShaderPrep.Mode.Normal));
            Assert.Equal(new[] { "1", hybrid, Advanced }, ShaderPrep.ListSettings(_root, ShaderPrep.Mode.Advanced));
            Assert.Equal(Advanced, ShaderPrep.AdvancedListSetting);
            // Nothing prepared: the normal lists first, then the advanced one.
            Assert.Equal(new[] { "1", hybrid }, ShaderPrep.PendingPasses(_root, Variables(), null, ShaderPrep.Mode.Normal));
            Assert.Equal(new[] { "1", hybrid, Advanced }, ShaderPrep.PendingPasses(_root, Variables(), null, ShaderPrep.Mode.Advanced));
        }

        [Fact]
        public void FromNormalToAdvancedOnlyTheAdvancedListRuns()
        {
            WithLists();
            var settings = Variables();
            ShaderPrep.MarkDone(_root, settings);                   // Normal finished
            Assert.False(ShaderPrep.Needed(_root, settings, null, ShaderPrep.Mode.Normal));
            Assert.Equal(new[] { Advanced }, ShaderPrep.PendingPasses(_root, settings, null, ShaderPrep.Mode.Advanced));
            var summary = new ShaderPrep.PassSummary();
            summary.Update("Shader precompile: done, 40/40: 12 compiled, 28 present, 0 skipped, 0 failed, 1.0 s");
            ReplayDone(summary, built: 350, known: 550);
            summary.Update("Prepare shaders: done in 41.5 s (shaders 1.0 s, pipelines and saving 40.5 s): 40 permutations replayed, 350 graphics pipelines built, 10 compute pipelines prewarmed; driver cache 3900 bytes");
            ShaderPrep.RecordPass(_root, settings, null, Advanced, ShaderPrep.CoverageStatus.Done, summary);
            Assert.False(ShaderPrep.Needed(_root, settings, null, ShaderPrep.Mode.Advanced));
            Assert.False(ShaderPrep.Needed(_root, settings, null, ShaderPrep.Mode.Normal));   // back to Normal: nothing to do
            var record = Assert.Single(ShaderPrep.ReadCoverage(_root, settings, null));
            Assert.Equal(Advanced, record.List);
            Assert.Equal(ShaderPrep.CoverageStatus.Done, record.Status);
            Assert.Equal(40, record.Shaders);
            Assert.Equal(900, record.Pipelines);
            Assert.Equal(350, record.Built);
            Assert.Equal(550, record.Known);
            Assert.Equal(41.5, record.Seconds, 1);
            Assert.Contains("Replay built 350 pipelines and reused 550 known pipelines", ShaderPrep.Describe(_root, settings, null, ShaderPrep.Mode.Advanced));
        }

        [Fact]
        public void AdvancedCoverageFollowsTheListTheRendererAndTheSettings()
        {
            WithLists();
            var settings = Variables();
            File.WriteAllText(Path.Combine(_root, "kyty_gpu.dll"), "renderer");
            ShaderPrep.MarkDone(_root, settings);
            ShaderPrep.RecordPass(_root, settings, null, Advanced, ShaderPrep.CoverageStatus.Done, null);
            Assert.False(ShaderPrep.Needed(_root, settings, null, ShaderPrep.Mode.Advanced));
            File.AppendAllText(ShaderPrep.AdvancedListPath(_root), " more stretches");
            Assert.Equal(new[] { Advanced }, ShaderPrep.PendingPasses(_root, settings, null, ShaderPrep.Mode.Advanced));
            Assert.False(ShaderPrep.Needed(_root, settings, null, ShaderPrep.Mode.Normal));  // a new advanced list leaves Normal alone
            ShaderPrep.RecordPass(_root, settings, null, Advanced, ShaderPrep.CoverageStatus.Done, null);
            Assert.False(ShaderPrep.Needed(_root, settings, null, ShaderPrep.Mode.Advanced));
            // Another renderer, GPU or executable: every list again, the advanced one included.
            File.AppendAllText(Path.Combine(_root, "kyty_gpu.dll"), " new build");
            Assert.Equal(3, ShaderPrep.PendingPasses(_root, settings, null, ShaderPrep.Mode.Advanced).Count);
            ShaderPrep.MarkDone(_root, settings);
            Assert.Equal(new[] { Advanced }, ShaderPrep.PendingPasses(_root, settings, null, ShaderPrep.Mode.Advanced));
            ShaderPrep.RecordPass(_root, settings, null, Advanced, ShaderPrep.CoverageStatus.Done, null);
            Assert.Equal(3, ShaderPrep.PendingPasses(_root, Variables("GPU-B"), null, ShaderPrep.Mode.Advanced).Count);
            Assert.Equal(3, ShaderPrep.PendingPasses(_root, Variables(exe: "AstroBot-NonRT-SoftAssert.exe"), null, ShaderPrep.Mode.Advanced).Count);
            // A codegen switch of the game's environment as well; a presentation setting does not.
            var environment = LaunchEnvironment();
            ShaderPrep.MarkDone(_root, settings, environment);
            ShaderPrep.RecordPass(_root, settings, environment, Advanced, ShaderPrep.CoverageStatus.Done, null);
            Assert.False(ShaderPrep.Needed(_root, settings, environment, ShaderPrep.Mode.Advanced));
            environment["KYTY_GPU_WIDTH"] = "3440";
            Assert.False(ShaderPrep.Needed(_root, settings, environment, ShaderPrep.Mode.Advanced));
            environment["KYTY_UNIFORM_BUFFERS"] = "0";
            Assert.True(ShaderPrep.Needed(_root, settings, environment, ShaderPrep.Mode.Advanced));
        }

        [Fact]
        public void LostDriverCachePreparesEveryListAgain()
        {
            WithLists();
            var settings = Variables();
            var cache = Path.Combine(_root, "_PipelineCache", ShaderPrep.DriverCacheFile);
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            File.WriteAllBytes(cache, new byte[4000]);
            ShaderPrep.MarkDone(_root, settings);
            ShaderPrep.RecordPass(_root, settings, null, Advanced, ShaderPrep.CoverageStatus.Done, null);
            Assert.False(ShaderPrep.Needed(_root, settings, null, ShaderPrep.Mode.Advanced));
            File.WriteAllBytes(cache, new byte[3999]);
            Assert.Equal(3, ShaderPrep.PendingPasses(_root, settings, null, ShaderPrep.Mode.Advanced).Count);
        }

        // The names Kyty 0303 gives the prepared files: .overflow, .overflow2, ... .overflow8.
        [Theory]
        [InlineData(1, "PPSA21567.bin.overflow")]
        [InlineData(2, "PPSA21567.bin.overflow2")]
        [InlineData(8, "PPSA21567.bin.overflow8")]
        public void LosingOnlyOneOverflowInvalidatesPreparation(int lost, string name)
        {
            WithLists();
            var settings = Variables();
            var directory = Path.Combine(_root, "_PipelineCache");
            Directory.CreateDirectory(directory);
            Assert.Equal(name, ShaderPrep.DriverCacheOverflow(lost));
            var overflow = Path.Combine(directory, name);
            File.WriteAllBytes(Path.Combine(directory, ShaderPrep.DriverCacheFile), new byte[10000]);
            for (var index = 1; index <= ShaderPrep.MaxDriverCacheOverflowFiles; ++index)
                File.WriteAllBytes(Path.Combine(directory, ShaderPrep.DriverCacheOverflow(index)), new byte[4000]);
            ShaderPrep.MarkDone(_root, settings);
            ShaderPrep.RecordPass(_root, settings, null, Advanced, ShaderPrep.CoverageStatus.Done, null);
            File.WriteAllBytes(overflow, new byte[5000]);
            Assert.False(ShaderPrep.Needed(_root, settings, null, ShaderPrep.Mode.Advanced));
            File.Delete(overflow);
            Assert.Equal(3, ShaderPrep.PendingPasses(_root, settings, null, ShaderPrep.Mode.Advanced).Count);
        }

        [Fact]
        public void DoneRequiresPriorVerificationOfTheSavedBlob()
        {
            const string done = "Prepare shaders: done in 2.1 s (shaders 0.8 s, pipelines and saving 1.3 s): 35 permutations replayed, 25 graphics pipelines built, 0 compute pipelines prewarmed; driver cache 3900 bytes";
            var summary = new ShaderPrep.PassSummary { ExitCode = 0 };
            summary.Update("Vulkan pipeline cache: saved 168000000 bytes");
            summary.Update(done);
            Assert.False(summary.Completed);
            summary.Update("Prepare shaders: saved driver cache verified");
            Assert.False(summary.Completed);
            summary.Update(done);
            Assert.True(summary.Completed);
        }

        [Fact]
        public void DroppedAdvancedCoverageCannotReappearAfterRebuildingNormal()
        {
            WithLists();
            var settings = Variables();
            ShaderPrep.MarkDone(_root, settings);
            File.WriteAllBytes(CachePath, new byte[6000]);
            ShaderPrep.RecordPass(_root, settings, null, Advanced, ShaderPrep.CoverageStatus.Done, null);
            ShaderPrep.MarkDone(_root, settings);
            Assert.False(ShaderPrep.Needed(_root, settings, null, ShaderPrep.Mode.Advanced));
            File.WriteAllBytes(CachePath, new byte[5000]);
            Assert.Equal(3, ShaderPrep.PendingPasses(_root, settings, null, ShaderPrep.Mode.Advanced).Count);
            ShaderPrep.InvalidateCompletedPreparation(_root);
            File.WriteAllBytes(CachePath, new byte[6100]);
            ShaderPrep.MarkDone(_root, settings);
            Assert.Equal(new[] { Advanced }, ShaderPrep.PendingPasses(_root, settings, null, ShaderPrep.Mode.Advanced));
        }

        [Fact]
        public void FailedAdvancedListLeavesNormalInUseUntilPrepareNow()
        {
            WithLists();
            var settings = Variables();
            ShaderPrep.MarkDone(_root, settings);
            ShaderPrep.RecordPass(_root, settings, null, Advanced, ShaderPrep.CoverageStatus.Failed, null, "helper exit -1073740791 before its done line");
            Assert.False(ShaderPrep.Needed(_root, settings, null, ShaderPrep.Mode.Advanced));            // Play is not held up again
            Assert.True(ShaderPrep.Needed(_root, settings, null, ShaderPrep.Mode.Advanced, retryFailed: true)); // Prepare now retries
            var state = ShaderPrep.Describe(_root, settings, null, ShaderPrep.Mode.Advanced);
            Assert.Contains("Advanced list failed", state);
            Assert.Contains("-1073740791", state);
            Assert.Contains("Normal preparation is complete and in use", state);
            File.AppendAllText(ShaderPrep.AdvancedListPath(_root), " fixed");
            Assert.True(ShaderPrep.Needed(_root, settings, null, ShaderPrep.Mode.Advanced));             // a new list is tried at Play
        }

        [Fact]
        public void ACorruptAdvancedStatusIsPendingInsteadOfSuppressingPlayPreparation()
        {
            WithLists();
            var settings = Variables();
            ShaderPrep.MarkDone(_root, settings);
            ShaderPrep.RecordPass(_root, settings, null, Advanced, ShaderPrep.CoverageStatus.Done, null);
            var coverage = Path.Combine(_root, "_PipelineCache", ShaderPrep.CoverageFile);
            File.WriteAllText(coverage, File.ReadAllText(coverage).Replace("\tdone\t", "\tdo\t"));
            Assert.Equal(new[] { Advanced }, ShaderPrep.PendingPasses(_root, settings, null, ShaderPrep.Mode.Advanced));
        }

        [Fact]
        public void MissingAdvancedListUsesTheNormalPreparation()
        {
            File.WriteAllText(ShaderPrep.HybridListPath(_root), "hybrid");
            var settings = Variables();
            Assert.Equal(ShaderPrep.ListSettings(_root, ShaderPrep.Mode.Normal), ShaderPrep.ListSettings(_root, ShaderPrep.Mode.Advanced));
            ShaderPrep.MarkDone(_root, settings);
            Assert.False(ShaderPrep.Needed(_root, settings, null, ShaderPrep.Mode.Advanced));
            var state = ShaderPrep.Describe(_root, settings, null, ShaderPrep.Mode.Advanced);
            Assert.Contains("Advanced list not found", state);
            Assert.Contains("Normal preparation is in use", state);
            Assert.DoesNotContain("not found", ShaderPrep.Describe(_root, settings, null, ShaderPrep.Mode.Normal));
        }

        [Fact]
        public void UnpreparedStateNamesTheModeAndDisabledCacheSaysSo()
        {
            WithLists();
            var settings = Variables();
            Assert.Contains("runs the Advanced preparation first: 3 list(s)", ShaderPrep.Describe(_root, settings, null, ShaderPrep.Mode.Advanced));
            Assert.Contains("runs the Normal preparation first: 2 list(s)", ShaderPrep.Describe(_root, settings, null, ShaderPrep.Mode.Normal));
            settings["ASTROHYBRID_SHADER_CACHE"] = "0";
            Assert.Empty(ShaderPrep.PendingPasses(_root, settings, null, ShaderPrep.Mode.Advanced));
            Assert.Contains("off", ShaderPrep.Describe(_root, settings, null, ShaderPrep.Mode.Advanced));
        }

        [Fact]
        public void CoverageRecordStartsOverWithOtherSettings()
        {
            WithLists();
            var settings = Variables();
            ShaderPrep.RecordPass(_root, settings, null, "1", ShaderPrep.CoverageStatus.Done, null);
            ShaderPrep.RecordPass(_root, settings, null, Advanced, ShaderPrep.CoverageStatus.Failed, null, "x");
            ShaderPrep.RecordPass(_root, settings, null, Advanced, ShaderPrep.CoverageStatus.Done, null);   // replaces the failed one
            var records = ShaderPrep.ReadCoverage(_root, settings, null);
            Assert.Equal(2, records.Count);
            Assert.Equal(ShaderPrep.CoverageStatus.Done, records[1].Status);
            Assert.Empty(ShaderPrep.ReadCoverage(_root, Variables("GPU-B"), null));
            ShaderPrep.RecordPass(_root, Variables("GPU-B"), null, "1", ShaderPrep.CoverageStatus.Done, null);
            Assert.Empty(ShaderPrep.ReadCoverage(_root, settings, null));
            Assert.Single(ShaderPrep.ReadCoverage(_root, Variables("GPU-B"), null));
            Assert.False(File.Exists(Path.Combine(_root, "_PipelineCache", ShaderPrep.CoverageFile + ".tmp")));
        }

        [Fact]
        public void ModeComesFromTheSavedChoiceOrTheVariable()
        {
            Assert.Equal(ShaderPrep.Mode.Normal, ShaderPrep.ModeFromSetting(0));
            Assert.Equal(ShaderPrep.Mode.Advanced, ShaderPrep.ModeFromSetting(1));
            Assert.Equal(ShaderPrep.Mode.Normal, ShaderPrep.ModeFromSetting(7));
            var variables = Variables();
            Assert.Equal(ShaderPrep.Mode.Advanced, ShaderPrep.EffectiveMode(ShaderPrep.Mode.Advanced, variables));
            variables[ShaderPrep.ModeVariable] = "normal";
            Assert.Equal(ShaderPrep.Mode.Normal, ShaderPrep.EffectiveMode(ShaderPrep.Mode.Advanced, variables));
            variables[ShaderPrep.ModeVariable] = "ADVANCED";
            Assert.Equal(ShaderPrep.Mode.Advanced, ShaderPrep.EffectiveMode(ShaderPrep.Mode.Normal, variables));
            variables[ShaderPrep.ModeVariable] = "other";
            Assert.Equal(ShaderPrep.Mode.Normal, ShaderPrep.EffectiveMode(ShaderPrep.Mode.Normal, variables));
        }

        [Fact]
        public void ChosenModeIsKeptWhenTheLauncherOpensAgain()
        {
            var settings = new SettingsManager(_root).Load();
            Assert.Equal(0, settings.ShaderPrepMode);                // Normal is the default
            settings.ShaderPrepMode = 1;
            new SettingsManager(_root).Save(settings);
            Assert.Equal(1, new SettingsManager(_root).Load().ShaderPrepMode);
            Assert.Contains("\"shaderPrepMode\": 1", File.ReadAllText(new SettingsManager(_root).GetSettingsPath()));
        }

        [Fact]
        public void PassSummaryReadsTheHelperLines()
        {
            var summary = new ShaderPrep.PassSummary();
            summary.Update("Shader precompile: replaying 772 permutations of 727 sources on 14 threads");
            summary.Update("Shader precompile: done, 772/772: 772 compiled, 0 present, 0 skipped, 0 failed, 9.5 s");
            summary.Update("Pipeline replay: 379/1510 (25%): 379 built, 0 known, 0 not published, 0 failed, 5.0 s");
            ReplayDone(summary, built: 1200, known: 300, failed: 10);
            summary.Update("Prepare shaders: done in 33.2 s (shaders 9.5 s, pipelines and saving 23.7 s): 772 permutations replayed, 1200 graphics pipelines built, 10 compute pipelines prewarmed; driver cache 3900 bytes");
            Assert.Equal(772, summary.Shaders);
            Assert.Equal(1510, summary.Pipelines);
            Assert.Equal(1200, summary.Built);
            Assert.Equal(300, summary.Known);
            Assert.Equal(10, summary.Failed);
            Assert.Equal(33.2, summary.Seconds, 1);
            Assert.Contains("10 entries failed", summary.IncompleteReason(CachePath, Advanced));
        }

        [Fact]
        public void FastReplayUsesTheFinalCountsAndToleratesOnlyTheShippedListsMissingModules()
        {
            var summary = new ShaderPrep.PassSummary();
            ReplayDone(summary, built: 25, known: 2, unpublished: 6);
            summary.Update("Prepare shaders: done in 1.9 s (shaders 0.6 s, pipelines and saving 1.3 s): 35 permutations replayed, 25 graphics pipelines built, 0 compute pipelines prewarmed; driver cache 3900 bytes");
            Assert.Equal(33, summary.Pipelines);
            Assert.Null(summary.IncompleteReason(CachePath, "1"));
            Assert.Contains("6 pipelines", summary.IncompleteReason(CachePath, Advanced));
            File.Delete(CachePath);
            Assert.Contains("no complete driver cache", summary.IncompleteReason(CachePath, "1"));
        }

        // A later list goes to its own file (Kyty 0303), and Kyty then reports the size of that one.
        [Fact]
        public void ReportedSizeCanBelongToAnOverflowFileLargerThanTheFirst()
        {
            var summary = new ShaderPrep.PassSummary();
            ReplayDone(summary, built: 25, known: 2);
            summary.Update("Prepare shaders: saved driver cache verified");
            summary.Update("Prepare shaders: done in 1.9 s (shaders 0.6 s, pipelines and saving 1.3 s): 35 permutations replayed, 25 graphics pipelines built, 0 compute pipelines prewarmed; driver cache 9000 bytes");
            Assert.True(summary.Completed);
            Assert.Contains("no complete driver cache", summary.IncompleteReason(CachePath, Advanced));
            File.WriteAllBytes(CachePath + ".overflow", new byte[9000]);
            Assert.Null(summary.IncompleteReason(CachePath, Advanced));
        }

        [Fact]
        public void MarkerCoversOverflowAndProgramsTogether()
        {
            var settings = Variables();
            var programs = ShaderPrep.ProgramCachePath(_root, settings);
            File.WriteAllBytes(CachePath + ".overflow2", new byte[700]);
            File.WriteAllBytes(programs, new byte[5000]);
            Assert.True(ShaderPrep.MarkDone(_root, settings));
            Assert.False(ShaderPrep.Needed(_root, settings));
            File.WriteAllBytes(CachePath + ".overflow2", new byte[699]);
            Assert.True(ShaderPrep.Needed(_root, settings));
            File.WriteAllBytes(CachePath + ".overflow2", new byte[700]);
            Assert.False(ShaderPrep.Needed(_root, settings));
            File.WriteAllBytes(programs, new byte[4999]);
            Assert.True(ShaderPrep.Needed(_root, settings));
        }

        private static void ReplayDone(ShaderPrep.PassSummary summary, int built, int known, int unpublished = 0, int failed = 0) =>
            summary.Update($"Pipeline journal: replay done after 1.8 s: {built} built (9654.1 ms; 0 with another translator's modules, {built} from the pipeline list), {known} skipped as known, {unpublished} with modules not published, {failed} failed, 0 beyond the driver cache limit (0 of the boot level '' first); driver cache 3900 bytes");

        [Fact]
        public void AdvancedPassWeighsMoreThanALaterNormalList()
        {
            var normal = ShaderPrepProgress.WeightsFor(new[] { "1", Path.Combine("PipelineLists", ShaderPrep.HybridListFile) });
            Assert.Equal(new[] { 1.0, 0.2 }, normal);
            var all = ShaderPrepProgress.WeightsFor(new[] { "1", Path.Combine("PipelineLists", ShaderPrep.HybridListFile), Advanced });
            Assert.Equal(new[] { 1.0, 0.2, ShaderPrepProgress.AdvancedPassShare }, all);
            Assert.Equal(new[] { 1.0 }, ShaderPrepProgress.WeightsFor(new[] { Advanced }));  // alone after Normal: the whole bar
            var progress = new ShaderPrepProgress(all);
            progress.StartPass(0, TimeSpan.Zero);
            progress.Update("Prepare shaders: done in 60.0 s (...)", TimeSpan.FromSeconds(60));
            Assert.Equal(1.0 / (1.2 + ShaderPrepProgress.AdvancedPassShare), progress.Fraction, 3);
            progress.StartPass(1, TimeSpan.FromSeconds(60));
            progress.Update("Prepare shaders: done in 12.0 s (...)", TimeSpan.FromSeconds(72));
            progress.StartPass(2, TimeSpan.FromSeconds(72));
            Assert.Contains("pass 3 of 3", progress.Status);
            var left = progress.Remaining(TimeSpan.FromSeconds(73));
            Assert.NotNull(left);                                    // 72 s for weight 1.2: about 30 s for the advanced half
            Assert.InRange(left!.Value.TotalSeconds, 25, 35);
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
