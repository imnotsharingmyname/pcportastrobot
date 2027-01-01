using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AstroHybrid.App.Services;
using AstroHybrid.App.ViewModels;
using Microsoft.CSharp;
using Xunit;

namespace AstroHybrid.App.Tests
{
    // #567, #629: a game that was ended but is still there, or left behind, and the next start. The real
    // Run-AstroHybrid.bat runs a small program in place of the game; it is never named AstroBot*, so a real game
    // on the same PC is neither found nor disturbed.
    public sealed class GameInstanceTests : IDisposable, IClassFixture<GameInstanceTests.TestProgram>
    {
        private const string Game = "Probe629Game.exe";
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
        private readonly TestProgram _program;
        private readonly string _root;
        private readonly List<string> _roots = new List<string>();

        public GameInstanceTests(TestProgram program)
        {
            _program = program;
            _root = NewInstallation();
        }

        [Theory]
        [InlineData(0)]
        [InlineData(321)]
        public async Task ANormalExitReturnsTheGamesCodeAndRecordsWhichProcessItWas(int code)
        {
            var launcher = Launcher(_root);
            var before = DateTime.UtcNow;
            var run = launcher.RunGameAsync(Variables("exit-when-told:" + code));
            using (var game = await Started(_root))
            {
                Assert.Equal(GameInstanceState.Running, game.State);
                for (var clock = Stopwatch.StartNew(); !DebugLog(_root).Contains("game started") && clock.Elapsed < Patience;) await Task.Delay(50);
                File.WriteAllText(Path.Combine(_root, "exit"), "");
                Assert.Equal(code, await Within(run));

                Assert.InRange(launcher.LastLaunchStartedUtc!.Value, before, DateTime.UtcNow);
                var log = DebugLog(_root);
                Assert.Contains($"game started: {Game}, process {game.Id}", log);
                Assert.Contains($"game process {game.Id} exited with code {code}", log);
            }
            Assert.Empty(GameInstance.Find(RunHybrid(_root)));
            launcher.EnsureNoGameLeft();
        }

        [Fact]
        public async Task AForcedCloseEndsTheSessionAndTheGameOpensAgain()
        {
            var launcher = Launcher(_root);
            var run = launcher.RunGameAsync(Variables("hold"));
            using (var game = await Started(_root)) Kill(game.Id);
            Assert.NotEqual(0, await Within(run));

            launcher.EnsureNoGameLeft();
            Assert.Equal(0, await Within(launcher.RunGameAsync(Variables("exit:0"))));
        }

        [Fact]
        public async Task AGameWindowsCannotCloseIsReportedInLimitedTimeAndBlocksTheNextStart()
        {
            var launcher = Launcher(_root);
            var run = launcher.RunGameAsync(Variables("hold"));
            using var game = await Started(_root);
            using (var stuck = new StuckExit(game.Id))
            {
                Kill(game.Id);
                var ended = await Assert.ThrowsAsync<GameInstanceException>(() => Within(run));
                Assert.Contains($"process {game.Id}", ended.Message);
                Assert.Contains("restart Windows", ended.Message);
                Assert.False(ended.CanEnd);
                Assert.Equal(GameInstanceState.Closing, game.State);
                Assert.Contains("has not finished closing it", DebugLog(_root));

                var clock = Stopwatch.StartNew();
                var blocked = Assert.Throws<GameInstanceException>(() => launcher.EnsureNoGameLeft());
                Assert.Contains($"process {game.Id}", blocked.Message);
                Assert.InRange(clock.Elapsed, launcher.CloseTimeout, Patience);
                Assert.Throws<GameInstanceException>(() => launcher.EndRunningGames());
                Assert.NotNull(launcher.DescribeGame(out bool closing));
                Assert.True(closing);
            }

            Assert.True(game.WaitForExit(Patience));
            launcher.EnsureNoGameLeft();
            Assert.Equal(0, await Within(launcher.RunGameAsync(Variables("exit:0"))));
        }

        [Fact]
        public async Task AGameThatFinishesClosingWhileTheNextStartWaitsDoesNotBlockIt()
        {
            var launcher = Launcher(_root);
            launcher.CloseTimeout = Patience;
            var run = launcher.RunGameAsync(Variables("hold"));
            using var game = await Started(_root);
            using var stuck = new StuckExit(game.Id);
            Kill(game.Id);
            var next = Task.Run(() => launcher.EnsureNoGameLeft());
            await Task.Delay(500);
            Assert.False(next.IsCompleted);
            stuck.Dispose();
            await Within(next);
            await Within(run);
        }

        [Fact]
        public async Task ARunningGameWhoseScriptWasEndedIsFollowedAndNeverEndedByAStart()
        {
            var launcher = Launcher(_root);
            var run = launcher.RunGameAsync(Variables("hold"));
            using var game = await Started(_root);
            Kill(game.ParentId);

            var blocked = Assert.Throws<GameInstanceException>(() => Launcher(_root).EnsureNoGameLeft());
            Assert.True(blocked.CanEnd);
            Assert.Contains("already running", blocked.Message);
            await Task.Delay(600);
            Assert.False(run.IsCompleted);
            Assert.Equal(GameInstanceState.Running, game.State);

            Launcher(_root).EndRunningGames();
            Assert.Equal(GameInstanceState.Exited, game.State);
            Assert.Equal(1, await Within(run));
            Assert.Contains($"but game process {game.Id} is still there", DebugLog(_root));
        }

        [Fact]
        public async Task TheGameOfAnotherInstallationIsNotOurs()
        {
            var other = NewInstallation();
            var otherRun = Launcher(other).RunGameAsync(Variables("hold"));
            using var foreign = await Started(other);

            var launcher = Launcher(_root);
            Assert.Null(launcher.DescribeGame(out _));
            launcher.EnsureNoGameLeft();
            launcher.EndRunningGames();
            Assert.Equal(0, await Within(launcher.RunGameAsync(Variables("exit:0"))));
            Assert.Equal(GameInstanceState.Running, foreign.State);

            Assert.Null(foreign.RequestExit());
            await Within(otherRun);
        }

        [Fact]
        public async Task LogsHeldByAnotherProgramAreNotReportedAsAGameThatRan()
        {
            var launcher = Launcher(_root);
            var log = Path.Combine(_root, "Logs", "hybrid-run.out.log");
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            using (File.Open(log, FileMode.Create, FileAccess.Write, FileShare.Read))
            {
                var blocked = Assert.Throws<GameInstanceException>(() => launcher.EnsureNoGameLeft());
                Assert.Contains($"(process {Process.GetCurrentProcess().Id})", blocked.Message);
                Assert.False(blocked.CanEnd);
                // The script alone returned 0 here and the launcher said "Game exited normally".
                await Assert.ThrowsAsync<GameInstanceException>(() => Within(launcher.RunGameAsync(Variables("exit:0"))));
            }
            launcher.EnsureNoGameLeft();
            Assert.Equal(0, await Within(launcher.RunGameAsync(Variables("exit:0"))));
        }

        [Fact]
        public async Task ReplacingTheExecutableOfARunningGameDoesNotHideIt()
        {
            var run = Launcher(_root).RunGameAsync(Variables("hold"));
            using (var game = await Started(_root))
            {
                var path = Path.Combine(RunHybrid(_root), Game);
                File.Copy(path, path + ".new");
                File.Replace(path + ".new", path, null); // what the Fixed 1080p and 4K variants do at each start
                using var found = Assert.Single(GameInstance.Find(RunHybrid(_root)));
                Assert.Equal(game.Id, found.Id);
                Assert.Equal(Game, found.Executable);
                Assert.Null(game.RequestExit());
            }
            await Within(run);
        }

        [Fact]
        public async Task AGameStartedThroughAJunctionIsStillFound()
        {
            var link = _root + "-link";
            using (var cmd = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{_root}\"") { UseShellExecute = false, CreateNoWindow = true }))
            {
                cmd!.WaitForExit();
                Assert.Equal(0, cmd.ExitCode);
            }
            try
            {
                var run = Launcher(link).RunGameAsync(Variables("hold"));
                using var game = await Started(_root, run);
                using var found = Assert.Single(GameInstance.Find(RunHybrid(link)));
                Assert.Equal(game.Id, found.Id);
                Assert.Null(game.RequestExit());
                await Within(run);
            }
            finally { Directory.Delete(link); }
        }

        // Does nothing on a drive without short names.
        [Fact]
        public async Task AGameStartedThroughAShortPathIsStillFound()
        {
            var buffer = new System.Text.StringBuilder(1024);
            var length = GetShortPathNameW(_root, buffer, (uint)buffer.Capacity);
            var shortRoot = buffer.ToString();
            if (length == 0 || shortRoot.IndexOf('~') < 0) return;
            var run = Launcher(shortRoot).RunGameAsync(Variables("hold"));
            using var game = await Started(_root, run);
            using var found = Assert.Single(GameInstance.Find(RunHybrid(shortRoot)));
            Assert.Equal(game.Id, found.Id);
            Assert.Null(game.RequestExit());
            await Within(run);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint GetShortPathNameW(string path, System.Text.StringBuilder buffer, uint length);

        [Fact]
        public void SupportLogsIncludeALogThatIsStillBeingWritten()
        {
            var log = Path.Combine(_root, "hybrid-run.out.log");
            using var writer = new StreamWriter(File.Open(log, FileMode.Create, FileAccess.Write, FileShare.Read));
            writer.Write("frozen here");
            writer.Flush();
            using var archive = new ZipArchive(new MemoryStream(), ZipArchiveMode.Update);
            MainWindowViewModel.AddToArchive(archive, log);
            using var reader = new StreamReader(Assert.Single(archive.Entries).Open());
            Assert.Equal("frozen here", reader.ReadToEnd());
        }

        private static LauncherService Launcher(string root) => new LauncherService(root)
        {
            CloseTimeout = TimeSpan.FromSeconds(1.5),
            LogsTimeout = TimeSpan.FromSeconds(0.5)
        };

        private static Dictionary<string, string> Variables(string mode) => new Dictionary<string, string>
        {
            ["ASTROHYBRID_EXE"] = Game,
            ["PROBE629_MODE"] = mode
        };

        private static string RunHybrid(string root) => Path.Combine(root, "Build", "RunHybrid");
        private static string DebugLog(string root)
        {
            using var reader = new StreamReader(new FileStream(Path.Combine(root, "Logs", "astrohybrid-debug.log"),
                FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite));
            return reader.ReadToEnd();
        }

        private static async Task<GameInstance> Started(string root, Task? run = null)
        {
            for (var clock = Stopwatch.StartNew(); clock.Elapsed < Patience; await Task.Delay(50))
            {
                // Past the runtime's start-up: the program writes this file when it is ready.
                var game = GameInstance.Find(RunHybrid(root)).SingleOrDefault();
                if (game != null && File.Exists(Path.Combine(root, "ready-" + game.Id))) return game;
                game?.Dispose();
                if (run?.IsFaulted == true) await run; // why it did not start
            }
            throw new TimeoutException("the test program did not start");
        }

        private static async Task<T> Within<T>(Task<T> task)
        {
            await Within((Task)task);
            return await task;
        }

        private static async Task Within(Task task)
        {
            if (await Task.WhenAny(task, Task.Delay(Patience)) != task) throw new TimeoutException();
            await task;
        }

        private static void Kill(int id)
        {
            using var process = Process.GetProcessById(id);
            process.Kill();
        }

        public sealed class TestProgram : IDisposable
        {
            public string ExecutablePath { get; } = Path.Combine(Path.GetTempPath(), "probe629-" + Guid.NewGuid().ToString("N") + ".exe");

            public TestProgram()
            {
                using var compiler = new CSharpCodeProvider();
                var result = compiler.CompileAssemblyFromSource(new CompilerParameters(new[] { "System.dll" }, ExecutablePath) { GenerateExecutable = true }, @"
using System; using System.Diagnostics; using System.IO; using System.Threading;
static class P { static int Main() {
    string root = Path.GetFullPath(""..\\..""); string[] mode = Environment.GetEnvironmentVariable(""PROBE629_MODE"").Split(':');
    if (mode[0] == ""exit"") return int.Parse(mode[1]);
    Console.WriteLine(""running""); File.WriteAllText(Path.Combine(root, ""ready-"" + Process.GetCurrentProcess().Id), """");
    for (int i = 0; i < 1200; i++) { if (mode[0] == ""exit-when-told"" && File.Exists(Path.Combine(root, ""exit""))) return int.Parse(mode[1]); Thread.Sleep(50); }
    return 99; } }");
                Assert.False(result.Errors.HasErrors, string.Join("\n", result.Errors.Cast<CompilerError>()));
            }

            public void Dispose() => File.Delete(ExecutablePath);
        }

        private string NewInstallation()
        {
            var root = Path.Combine(Path.GetTempPath(), "astrohybrid-629-" + Guid.NewGuid().ToString("N"));
            _roots.Add(root);
            Directory.CreateDirectory(RunHybrid(root));
            var source = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (!File.Exists(Path.Combine(source.FullName, "Run-AstroHybrid.bat"))) source = source.Parent!;
            File.Copy(Path.Combine(source.FullName, "Run-AstroHybrid.bat"), Path.Combine(root, "Run-AstroHybrid.bat"));
            File.WriteAllText(Path.Combine(RunHybrid(root), "AstroBot.exe"), "");
            File.Copy(_program.ExecutablePath, Path.Combine(RunHybrid(root), Game));
            return root;
        }

        public void Dispose()
        {
            foreach (var root in _roots)
            {
                foreach (var game in GameInstance.Find(RunHybrid(root)))
                {
                    game.RequestExit();
                    game.WaitForExit(Patience);
                    game.Dispose();
                }
                for (int i = 0; ; i++)
                {
                    try { Directory.Delete(root, true); break; }
                    catch (Exception ex) when (i < 20 && (ex is IOException || ex is UnauthorizedAccessException)) { Thread.Sleep(100); }
                }
            }
        }

        // Keeps a process in the state a stuck driver call leaves it in: a debugger that stops answering holds
        // the exiting thread inside the kernel, so the process is told to end and does not, until Dispose.
        private sealed class StuckExit : IDisposable
        {
            private readonly ManualResetEventSlim _attached = new ManualResetEventSlim();
            private readonly ManualResetEventSlim _release = new ManualResetEventSlim();
            private readonly Thread _thread;
            private int _error;

            public StuckExit(int id)
            {
                _thread = new Thread(() => Hold(id)) { IsBackground = true };
                _thread.Start();
                Assert.True(_attached.Wait(Patience));
                Assert.Equal(0, _error);
            }

            private void Hold(int id)
            {
                var debugEvent = new byte[256];
                bool Next(uint wait)
                {
                    if (!WaitForDebugEvent(debugEvent, wait)) return false;
                    ContinueDebugEvent(BitConverter.ToInt32(debugEvent, 4), BitConverter.ToInt32(debugEvent, 8), 0x00010002);
                    return true;
                }
                if (!DebugActiveProcess(id)) _error = Marshal.GetLastWin32Error();
                else DebugSetProcessKillOnExit(false);
                while (_error == 0 && Next(500)) { }
                _attached.Set();
                if (_error != 0) return;
                _release.Wait();
                while (Next(1000) && BitConverter.ToInt32(debugEvent, 0) != 5) { } // EXIT_PROCESS_DEBUG_EVENT
                DebugActiveProcessStop(id);
            }

            public void Dispose()
            {
                _release.Set();
                _thread.Join(Patience);
            }

            [DllImport("kernel32.dll", SetLastError = true)] private static extern bool DebugActiveProcess(int id);
            [DllImport("kernel32.dll")] private static extern bool DebugActiveProcessStop(int id);
            [DllImport("kernel32.dll")] private static extern bool DebugSetProcessKillOnExit(bool kill);
            [DllImport("kernel32.dll")] private static extern bool WaitForDebugEvent([Out] byte[] debugEvent, uint milliseconds);
            [DllImport("kernel32.dll")] private static extern bool ContinueDebugEvent(int process, int thread, uint status);
        }
    }
}
