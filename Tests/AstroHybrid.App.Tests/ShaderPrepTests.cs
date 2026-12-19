using System;
using System.Collections.Generic;
using System.IO;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class ShaderPrepTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "astrohybrid-shader-test-" + Guid.NewGuid().ToString("N"));

        public ShaderPrepTests()
        {
            Directory.CreateDirectory(Path.Combine(_root, "PipelineLists"));
            File.WriteAllText(ShaderPrep.ListPath(_root), "list");
            File.WriteAllText(Path.Combine(_root, "AstroBot.exe"), "standard");
            File.WriteAllText(Path.Combine(_root, "AstroBot-NonRT-SoftAssert.exe"), "nonrt");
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
            presentation["KYTY_GPU_FULLSCREEN"] = "1";
            presentation["KYTY_CP_PRIORITY"] = "1";
            presentation["KYTY_SUBMIT_WAIT_BEFORE_SIGNAL"] = "1";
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
        public void UnpreparedRunsSkipDrawsUnlessThePlayerChose()
        {
            var variables = new Dictionary<string, string> { ["KYTY_UNIFORM_BUFFERS"] = "1" };
            var digest = ShaderPrep.SwitchDigest(variables);
            Assert.True(ShaderPrep.SkipDrawsWhileUnprepared(variables));
            Assert.Equal("1", variables[ShaderPrep.SkipSwitch]);
            Assert.Equal(digest, ShaderPrep.SwitchDigest(variables));   // runtime only: the marker stays valid
            var chosen = new Dictionary<string, string> { [ShaderPrep.SkipSwitch] = "0" };
            Assert.False(ShaderPrep.SkipDrawsWhileUnprepared(chosen));
            Assert.Equal("0", chosen[ShaderPrep.SkipSwitch]);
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
        public void DamagedMarkerPreparesAgainAndOldMarkerStaysValid()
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
            Assert.False(ShaderPrep.Needed(_root, settings));
            Assert.False(File.Exists(marker + ".tmp"));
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
            Assert.False(ShaderPrep.IsLogged("[Kyty] audio: 48000 Hz"));
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
