using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace AstroHybrid.App.Services
{
    // What a game build supports, written by GameSetup next to the game (Build\RunHybrid\astrohybrid-game.json)
    // and read by the launchers. A missing file means the original 01.019.000 install, where everything works.
    public class GameFeatures
    {
        public string TitleId { get; set; } = "";
        public string Version { get; set; } = "";
        // Faster lighting: AstroBot-NonRT.exe exists (non-tiled lighting patch found exactly once).
        public bool FasterLighting { get; set; }
        // Real-time game speed writes one global at a fixed address, known for 01.019.000 only.
        public bool RealTimeSpeed { get; set; }
        // The game code was converted for CPUs without AMD-only instructions (relinker --to-intel).
        public bool IntelConversion { get; set; }
        // 21:9 render-space patch (the original game constant is 16:9).
        public bool Ultrawide { get; set; }
        // 32:9 render-space patch, used by the 5120x1440 preset.
        public bool SuperUltrawide { get; set; }
        // Version of the ultrawide binary patch written to the variant executables (2 = native VideoOut/tiers/UI).
        public int UltrawidePatchVersion { get; set; }
        // The delta-time physics fixes (Services/ForkPatches.cs) are in the executables; the game step may then run up
        // to 240 FPS instead of 120 (ASTROHYBRID_MAX_GAME_STEP_HZ).
        public bool PhysicsFixes { get; set; }
        // Guest address of the game's frame-rate block (f64 60.0, f32 1/60, u64 16666 microseconds), found by
        // those values in AstroBot.exe; 0 = not found. Passed to the engine as ASTROHYBRID_GAME_STEP_ADDR.
        public ulong GameStepAddress { get; set; }
        // The dump's file with the longest path below Build\RunHybrid\app0, relative to app0 (null for setups
        // before this was recorded): Play checks it again when the installation was moved after setup.
        public string? LongestGameFile { get; set; }
        public DateTime SetupAt { get; set; }

        public const string FileName = "astrohybrid-game.json";
        public const string TestedVersion = "01.019.000";

        public static GameFeatures? Load(string runHybrid)
        {
            try
            {
                var path = Path.Combine(runHybrid, FileName);
                return File.Exists(path) ? JsonSerializer.Deserialize<GameFeatures>(File.ReadAllText(path)) : null;
            }
            catch
            {
                return null;
            }
        }
    }

    // Builds Build\RunHybrid's game files from the user's own decrypted dump with the shipped runtime:
    //  1. app0: a folder of junctions to the dump's folders plus copies of its few top-level files, and a
    //     real sce_module folder (copies of the original modules), so nothing is ever written into the dump;
    //  2. eboot.bin and sce_module\*.prx unwrapped from their SELF containers (SelfUnwrapper, no keys);
    //  3. AnyPS5's relinker (tools\relinker.exe) turns the game code into AstroBot.exe (it also writes the
    //     *.guest.prx modules into app0\sce_module);
    //  4. the faster-lighting and soft-assert byte patches, found by their bytes with RIP-relative displacements
    //     left open (each must occur exactly once, else the patch is skipped), make AstroBot-NonRT.exe and
    //     AstroBot-NonRT-SoftAssert.exe.
    // On 01.019.000 this reproduces the development build byte for byte (OVERNIGHT.md 2026-11-13).
    public class GameSetup
    {
        private readonly string _root;
        private readonly string _runHybrid;
        private readonly string _relinker;
        private static readonly ConcurrentDictionary<string, Fixed1080pState> Fixed1080pStates =
            new ConcurrentDictionary<string, Fixed1080pState>(StringComparer.OrdinalIgnoreCase);

        private sealed class Fixed1080pState
        {
            internal readonly long Length;
            internal readonly long LastWriteTimeUtcTicks;
            internal readonly bool Enabled;

            internal Fixed1080pState(FileInfo file, bool enabled)
            {
                Length = file.Length;
                LastWriteTimeUtcTicks = file.LastWriteTimeUtc.Ticks;
                Enabled = enabled;
            }
        }

        public GameSetup(string rootDirectory)
        {
            _root = rootDirectory;
            _runHybrid = Path.Combine(rootDirectory, "Build", "RunHybrid");
            _relinker = Path.Combine(rootDirectory, "tools", "relinker.exe");
        }

        public bool IsReleaseLayout => File.Exists(_relinker) && File.Exists(Path.Combine(_runHybrid, "kyty_gpu.dll"));

        // "??" marks a RIP-relative displacement: it differs between game versions, matches any byte and is kept
        // as the game has it. 01.018.000 has the same code as 01.019.000 with other displacements (non-tiled
        // lighting at va 0x73b3bcf, the offset of the community 01.018.000 mod in non_tiled_lighting.toml).
        private static readonly (string Name, string Original, string Patched)[] FasterLightingPatches =
        {
            ("non-tiled lighting", "4584F60F84F10800004531F64C8D3D????????41B430", "4584F6E9F2080000904531F64C8D3D????????41B430"),
        };

        // Automatic exposure measures an illuminance texture that only the tile-based lighting writes. With non-tiled
        // lighting nothing writes it, so the game adapted to whatever was in that memory and could burn out a whole
        // level (#620, seen from the start of Djinny Of The Lamp). This takes the game's own other branch (va 0x73ac06d,
        // je -> jmp), which measures the finished picture. Same shader, so nothing has to be prepared again.
        private static readonly (string Name, string Original, string Patched)[] LightingExposurePatches =
        {
            ("exposure from the picture", "41807E2C007408C5FA1005????????C5FA1145A8C5FA1145A4", "41807E2C00EB08C5FA1005????????C5FA1145A8C5FA1145A4"),
        };

        private static readonly (string Name, string Original, string Patched)[] SoftAssertPatches =
        {
            ("soft command-buffer assert",
             "554889e5488d3d????????488d0d????????4c8d05????????be1f000000ba0100000031c0e8660eb6ff85c07402cd42488d3d????????31c0e88235fbffcd4131c05dc3",
             "554889e5eb2a3d????????488d0d????????4c8d05????????be1f000000ba0100000031c0e8660eb6ff85c07402cd42488d3d????????31c0e88235fbff909031c05dc3"),
        };

        // Astro Bot's internal render aspect constant: 16:9 -> 2.3888889 (21:9).
        // Separate executable variants keep 16:9 and 32:9 users on their correct aspect ratio.
        private static readonly (string Name, string Original, string Patched)[] UltrawidePatches =
        {
            ("ultrawide render aspect", "398EE33F", "8EE31840"),
        };

        // 16:9 (1.7777778) -> 32:9 (3.5555556), IEEE-754 little-endian bytes.
        private static readonly (string Name, string Original, string Patched)[] SuperUltrawidePatches =
        {
            ("super-ultrawide render aspect", "398EE33F", "398E6340"),
        };

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLink(string fileName, string existingFileName, IntPtr securityAttributes);

        public async Task<GameFeatures> RunAsync(string dump, IProgress<(int Percent, string Message)>? progress = null)
        {
            return await Task.Run(() => Run(dump, progress));
        }

        private GameFeatures Run(string dump, IProgress<(int Percent, string Message)>? progress)
        {
            void Report(int percent, string message) => progress?.Report((percent, message));
            if (!IsReleaseLayout)
                throw new InvalidOperationException("The runtime files are missing (tools\\relinker.exe or Build\\RunHybrid\\kyty_gpu.dll). Extract the whole download again.");

            var selectedSource = dump;
            string? archiveSource = null;
            if (GameSource.IsArchiveFile(selectedSource))
            {
                Report(2, GameSource.IsImage(selectedSource)
                    ? "Checking the package or image and extracting the required setup files..."
                    : "Checking and extracting the required ZArchive setup files...");
                var extractionProgress = progress == null ? null : new InlineProgress<ArchiveProgress>(p =>
                    Report(Math.Min(4, 1 + p.Percent * 4 / 100), p.Message));
                dump = GameSource.MaterializeForSetup(selectedSource, Path.Combine(_root, "Build", "ZarSource"), extractionProgress,
                    packageTool: PackageReader.ToolPath(_root));
                archiveSource = selectedSource;
            }

            var (titleId, version) = ReadParam(dump);
            var features = new GameFeatures { TitleId = titleId, Version = version, SetupAt = DateTime.Now };
            var logPath = Path.Combine(_root, "Logs", "setup.log");
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            void Log(string line) => File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {line}\r\n");
            Log($"setup from {selectedSource}: {titleId} {version}");

            Report(5, "Linking the game folder (nothing is copied into or changed in your source)...");
            var app0 = Path.Combine(_runHybrid, "app0");
            BuildApp0(dump, app0, Log, archiveSource);
            Report(10, "Checking that the game can open its files from this folder...");
            features.LongestGameFile = CheckGameFilePathLengths(dump, app0, Log);

            var work = Path.Combine(_root, "Build", "work");
            DeleteTree(work);
            Directory.CreateDirectory(Path.Combine(work, "sce_module"));
            try
            {
                Report(15, "Unwrapping the game code (eboot.bin)...");
                SelfUnwrapper.Unwrap(Path.Combine(dump, "eboot.bin"), Path.Combine(work, "eboot.elf"));
                // The relinker exits with code 2 and only "Neither DT_OS_ nor DT_ variant present for DT_STRTAB"
                // when the game code's dynamic table is unreadable; say what that means before a minute is spent.
                var dynamicProblem = SelfUnwrapper.DescribeUnreadableDynamicTable(Path.Combine(work, "eboot.elf"));
                if (dynamicProblem != null)
                {
                    Log("eboot.bin: " + dynamicProblem);
                    throw new InvalidOperationException(
                        "The game code in this dump (eboot.bin) cannot be read: " + dynamicProblem + ". " +
                        "The dump is incomplete, not fully decrypted, or its eboot.bin was replaced by a patched or " +
                        "backported one. Dump the game again (base game plus update 01.019.000) and select the new folder.");
                }
                foreach (var module in OriginalModules(dump))
                {
                    Report(25, $"Unwrapping {Path.GetFileName(module)}...");
                    SelfUnwrapper.Unwrap(module, Path.Combine(work, "sce_module", Path.GetFileName(module)));
                }

                Report(35, "Converting the game code to a Windows program (about a minute)...");
                var exe = Path.Combine(_runHybrid, "AstroBot.exe");
                foreach (var old in Directory.GetFiles(_runHybrid, "AstroBot*.exe").Concat(Directory.GetFiles(_runHybrid, "AstroBot*.json")))
                    File.Delete(old);
                // The game uses AMD-only instructions (SSE4a EXTRQ, and VRSQRTPS / VRCPPS whose results differ on
                // other CPUs: the game hangs after the title screen there). --to-intel replaces them with
                // equivalent code; an AMD CPU keeps the original code.
                features.IntelConversion = NeedsIntelConversion();
                Log($"CPU: {CpuVendor()}, Intel conversion: {features.IntelConversion}");
                var options = features.IntelConversion ? "--windows --registry --to-intel" : "--windows --registry";
                var (code, output) = RunProcess(_relinker, $"{options} \"{Path.Combine(work, "eboot.elf")}\" \"{exe}\"", _runHybrid);
                File.WriteAllText(Path.Combine(_root, "Logs", "setup-relinker.log"), output);
                if (code != 0 || !File.Exists(exe))
                {
                    var reason = (output ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("FAIL:", StringComparison.Ordinal));
                    throw new InvalidOperationException($"The relinker failed (exit {code})" +
                        (reason != null ? ": " + reason.Substring(5).Trim() : "") + "; see Logs\\setup-relinker.log.");
                }
                Log($"relinker: exit {code}, {new FileInfo(exe).Length} bytes");
            }
            finally
            {
                DeleteTree(work);
            }

            Report(80, "Applying the faster-lighting patch...");
            var basePath = Path.Combine(_runHybrid, "AstroBot.exe");
            var baseBytes = File.ReadAllBytes(basePath);
            if (ApplyShipBulletPatch(baseBytes, Log)) File.WriteAllBytes(basePath, baseBytes);
            bool clothPatched = ApplyClothPhysicsPatches(baseBytes, Log);
            bool havokPatched = ApplyHavokContactShapeNullGuard(baseBytes, Log);
            bool cmdbufPatched = ApplyCommandBufferPatches(baseBytes, Log);
            bool garlicPatched = ApplyGarlicPoolPatch(baseBytes, Log);
            bool palettePatched = ApplyBonePaletteTrim(baseBytes, Log);
            bool progressPatched = ApplyProgressGuards(baseBytes, Log);
            // Physics fixes: found by pattern in this game version, before the variants are made, so every executable
            // gets them.
            Report(82, "Applying the physics fixes...");
            features.PhysicsFixes = ApplyPhysicsFixes(ref baseBytes, version, Log);
            if (clothPatched || havokPatched || cmdbufPatched || garlicPatched || palettePatched || progressPatched || features.PhysicsFixes)
                File.WriteAllBytes(basePath, baseBytes);
            ApplyVariantPatches(baseBytes, features, overwriteExisting: true, overwriteUltrawide: true, Log);
            if (features.Ultrawide || features.SuperUltrawide)
                features.UltrawidePatchVersion = NativeUltrawidePatcher.CurrentPatchVersion;
            // Real-time speed needs the frame-rate block; it is found by its initial values in any version (the
            // engine checks the block again before every use and turns the feature off if it is not one).
            features.GameStepAddress = FindGameStepBlock(baseBytes, Log);
            features.RealTimeSpeed = features.GameStepAddress != 0;
            Log($"faster lighting: {features.FasterLighting}, real-time speed: {features.RealTimeSpeed}");

            File.WriteAllText(Path.Combine(_runHybrid, GameFeatures.FileName),
                JsonSerializer.Serialize(features, new JsonSerializerOptions { WriteIndented = true }));
            InstallationManager.SaveManifest(_root,
                InstallationManager.CreateManifest(_root, selectedSource, version, titleId, features.SetupAt));
            Report(100, "Done.");
            return features;
        }

        // Creates any missing executable variants (21:9, 32:9, NonRT, SoftAssert) directly from the existing
        // AstroBot.exe so users who updated from an older launcher get ultrawide EXEs without re-dumping.
        public void EnsureVariantExecutables(Action<string>? log = null)
        {
            var basePath = Path.Combine(_runHybrid, "AstroBot.exe");
            if (!File.Exists(basePath))
                return;

            var logFn = log ?? (_ => { });
            var baseBytes = File.ReadAllBytes(basePath);
            var features = GameFeatures.Load(_runHybrid) ?? new GameFeatures { SetupAt = DateTime.UtcNow };
            bool upgradeUltrawide = features.UltrawidePatchVersion < NativeUltrawidePatcher.CurrentPatchVersion;
            ApplyVariantPatches(baseBytes, features, overwriteExisting: false, overwriteUltrawide: upgradeUltrawide, logFn);
            if (features.Ultrawide || features.SuperUltrawide)
                features.UltrawidePatchVersion = NativeUltrawidePatcher.CurrentPatchVersion;
            if (features.GameStepAddress == 0)
            {
                features.GameStepAddress = FindGameStepBlock(baseBytes, logFn);
                features.RealTimeSpeed = features.GameStepAddress != 0;
            }
            try
            {
                File.WriteAllText(Path.Combine(_runHybrid, GameFeatures.FileName),
                    JsonSerializer.Serialize(features, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch
            {
                // Non-fatal if metadata write fails right before launch.
            }
        }

        private static bool ApplyPhysicsFixes(ref byte[] exe, string version, Action<string> log)
        {
            var state = ForkPatches.Resolve(exe, version, log);
            var withFixes = state == null ? null : ForkPatches.ApplyFixes(exe, state, log);
            if (withFixes == null) return false;
            exe = withFixes;
            return true;
        }

        private const string PhysicsMarker = "astrohybrid-upgrades-physics.txt";

        // Puts the physics fixes in one executable, or takes them out again byte for byte. Each executable is changed by
        // itself, never made again from AstroBot.exe: the upgrades below are recorded per executable and would be lost.
        // The marker lists the executables the patterns do not fit, so a launch does not search them again. Returns
        // whether the executable has the fixes now.
        public bool SetPhysicsFixes(string exeName, bool enable, Action<string>? log = null)
        {
            log ??= _ => { };
            var path = Path.Combine(_runHybrid, exeName);
            if (!File.Exists(path)) return false;
            bool has = ForkPatches.FileHasFixes(path);
            if (has == enable) return has;
            var marker = Path.Combine(_runHybrid, PhysicsMarker);
            if (enable && File.Exists(marker) && File.ReadAllLines(marker).Contains(exeName, StringComparer.OrdinalIgnoreCase))
                return false;
            var bytes = File.ReadAllBytes(path);
            if (enable)
            {
                if (!ApplyPhysicsFixes(ref bytes, GameFeatures.Load(_runHybrid)?.Version ?? "", log))
                {
                    File.AppendAllLines(marker, new[] { exeName });
                    return false;
                }
            }
            else
            {
                var without = ForkPatches.RemoveFixes(bytes, log);
                if (without == null) return true;
                bytes = without;
            }
            // A new file, then a swap: a launch that is cut short never leaves half an executable.
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, bytes);
                File.Replace(temporary, path, null);
            }
            finally
            {
                File.Delete(temporary);
            }
            return enable;
        }

        // What Run-AstroHybrid-Linux.sh reads, since it starts the game without the launcher.
        public void RecordPhysicsFixes(bool present)
        {
            var features = GameFeatures.Load(_runHybrid);
            if (features == null || features.PhysicsFixes == present) return;
            features.PhysicsFixes = present;
            File.WriteAllText(Path.Combine(_runHybrid, GameFeatures.FileName),
                JsonSerializer.Serialize(features, new JsonSerializerOptions { WriteIndented = true }));
        }

        private void ApplyVariantPatches(byte[] baseBytes, GameFeatures features, bool overwriteExisting, bool overwriteUltrawide, Action<string> log)
        {
            bool ShouldWrite(string name) => overwriteExisting || !File.Exists(Path.Combine(_runHybrid, name + ".exe"));
            bool ShouldWriteWide(string name) => overwriteExisting || overwriteUltrawide || !File.Exists(Path.Combine(_runHybrid, name + ".exe"));

            // Preserve known feature flags when an existing variant is merely being skipped during repair.
            if (!features.Ultrawide || ShouldWriteWide("AstroBot-Ultrawide"))
            {
                var ultrawide = (byte[])baseBytes.Clone();
                features.Ultrawide = NativeUltrawidePatcher.Apply(ultrawide, superUltrawide: false, log);
                if (features.Ultrawide && ShouldWriteWide("AstroBot-Ultrawide"))
                    WriteVariant(ultrawide, "AstroBot-Ultrawide");
            }

            if (!features.SuperUltrawide || ShouldWriteWide("AstroBot-SuperUltrawide"))
            {
                var superUltrawide = (byte[])baseBytes.Clone();
                features.SuperUltrawide = NativeUltrawidePatcher.Apply(superUltrawide, superUltrawide: true, log);
                if (features.SuperUltrawide && ShouldWriteWide("AstroBot-SuperUltrawide"))
                    WriteVariant(superUltrawide, "AstroBot-SuperUltrawide");
            }

            var nonRtStandardNames = new[] { "AstroBot-NonRT", "AstroBot-NonRT-SoftAssert" };
            var nonRtWideNames = new[]
            {
                "AstroBot-NonRT-Ultrawide", "AstroBot-NonRT-SuperUltrawide",
                "AstroBot-NonRT-Ultrawide-SoftAssert", "AstroBot-NonRT-SuperUltrawide-SoftAssert"
            };
            if (!features.FasterLighting || nonRtStandardNames.Any(ShouldWrite) || nonRtWideNames.Any(ShouldWriteWide))
            {
                var nonRt = (byte[])baseBytes.Clone();
                features.FasterLighting = ApplyAll(nonRt, FasterLightingPatches, log);
                if (!features.FasterLighting)
                {
                    var patched0107 = Patch0107.Apply(baseBytes, log);
                    if (patched0107 != null)
                    {
                        nonRt = patched0107;
                        features.FasterLighting = true;
                    }
                }
                if (features.FasterLighting)
                {
                    // Optional: a game version without this exact code keeps faster lighting as it was.
                    ApplyAll(nonRt, LightingExposurePatches, log);

                    if (ShouldWrite("AstroBot-NonRT"))
                        WriteVariant(nonRt, "AstroBot-NonRT");

                    if (features.Ultrawide &&
                        (ShouldWriteWide("AstroBot-NonRT-Ultrawide") || ShouldWriteWide("AstroBot-NonRT-Ultrawide-SoftAssert")))
                    {
                        var nonRtUltrawide = (byte[])nonRt.Clone();
                        bool hasNonRtUltrawide = NativeUltrawidePatcher.Apply(nonRtUltrawide, superUltrawide: false, log);
                        if (hasNonRtUltrawide && ShouldWriteWide("AstroBot-NonRT-Ultrawide"))
                            WriteVariant(nonRtUltrawide, "AstroBot-NonRT-Ultrawide");
                        if (hasNonRtUltrawide && ShouldWriteWide("AstroBot-NonRT-Ultrawide-SoftAssert"))
                        {
                            var softUltrawide = (byte[])nonRtUltrawide.Clone();
                            if (ApplyAll(softUltrawide, SoftAssertPatches, log))
                                WriteVariant(softUltrawide, "AstroBot-NonRT-Ultrawide-SoftAssert");
                        }
                    }

                    if (features.SuperUltrawide &&
                        (ShouldWriteWide("AstroBot-NonRT-SuperUltrawide") || ShouldWriteWide("AstroBot-NonRT-SuperUltrawide-SoftAssert")))
                    {
                        var nonRtSuperUltrawide = (byte[])nonRt.Clone();
                        bool hasNonRtSuperUltrawide = NativeUltrawidePatcher.Apply(nonRtSuperUltrawide, superUltrawide: true, log);
                        if (hasNonRtSuperUltrawide && ShouldWriteWide("AstroBot-NonRT-SuperUltrawide"))
                            WriteVariant(nonRtSuperUltrawide, "AstroBot-NonRT-SuperUltrawide");
                        if (hasNonRtSuperUltrawide && ShouldWriteWide("AstroBot-NonRT-SuperUltrawide-SoftAssert"))
                        {
                            var softSuperUltrawide = (byte[])nonRtSuperUltrawide.Clone();
                            if (ApplyAll(softSuperUltrawide, SoftAssertPatches, log))
                                WriteVariant(softSuperUltrawide, "AstroBot-NonRT-SuperUltrawide-SoftAssert");
                        }
                    }

                    if (ShouldWrite("AstroBot-NonRT-SoftAssert"))
                    {
                        var soft = (byte[])nonRt.Clone();
                        if (ApplyAll(soft, SoftAssertPatches, log))
                            WriteVariant(soft, "AstroBot-NonRT-SoftAssert");
                    }
                }
            }
        }

        private static ulong FindGameStepBlock(byte[] exe, Action<string> log)
        {
            var prefix = new byte[12];
            Array.Copy(BitConverter.GetBytes(60.0), 0, prefix, 0, 8);
            Array.Copy(BitConverter.GetBytes(1.0f / 60.0f), 0, prefix, 8, 4);
            int found = -1, count = 0;
            for (int i = 0; i + 24 <= exe.Length; i++)
            {
                if (exe[i] != prefix[0] || exe[i + 6] != prefix[6] || exe[i + 7] != prefix[7]) continue;
                int j = 1;
                while (j < 12 && exe[i + j] == prefix[j]) j++;
                if (j < 12) continue;
                ulong us = BitConverter.ToUInt64(exe, i + 16);
                if (us != 16666 && us != 16667) continue;
                count++;
                found = i;
            }
            if (count != 1)
            {
                log($"frame-rate block: found {count} times, real-time speed off");
                return 0;
            }
            // File offset -> guest address through the PE section table (image base + rva).
            int pe = BitConverter.ToInt32(exe, 0x3C);
            int sections = BitConverter.ToUInt16(exe, pe + 6);
            int optional = BitConverter.ToUInt16(exe, pe + 20);
            ulong imageBase = BitConverter.ToUInt64(exe, pe + 24 + 24);
            for (int s = 0; s < sections; s++)
            {
                int o = pe + 24 + optional + s * 40;
                uint va = BitConverter.ToUInt32(exe, o + 12), rawSize = BitConverter.ToUInt32(exe, o + 16), rawPtr = BitConverter.ToUInt32(exe, o + 20);
                if (found >= rawPtr && found < rawPtr + rawSize)
                {
                    ulong address = imageBase + va + (ulong)(found - rawPtr);
                    log($"frame-rate block at 0x{address:x}");
                    return address;
                }
            }
            log("frame-rate block: outside every section, real-time speed off");
            return 0;
        }

        public static string CpuVendor()
        {
            try
            {
                return Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "VendorIdentifier", null) as string ?? "";
            }
            catch
            {
                return "";
            }
        }

        // ASTROHYBRID_SETUP_TO_INTEL=1 / 0 forces the choice; otherwise every CPU that is not an AMD one.
        public static bool NeedsIntelConversion()
        {
            var forced = Environment.GetEnvironmentVariable("ASTROHYBRID_SETUP_TO_INTEL");
            if (forced == "1") return true;
            if (forced == "0") return false;
            return CpuVendor().IndexOf("AMD", StringComparison.OrdinalIgnoreCase) < 0;
        }

        // Astro Bot in any region: the concept ID (one per game, shared by its regional releases; 10002684 for
        // PPSA21567) or the title name in param.json.
        public const string AstroBotConceptId = "10002684";

        public static bool IsAstroBot(string dump)
        {
            try
            {
                var path = Path.Combine(dump, "sce_sys", "param.json");
                return File.Exists(path) && IsAstroBotMetadata(File.ReadAllText(path));
            }
            catch { return false; }
        }

        public static bool IsAstroBotMetadata(string json)
        {
            try
            {
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                if (root.TryGetProperty("conceptId", out var concept) &&
                    (concept.ValueKind == JsonValueKind.Number ? concept.GetRawText() : concept.ValueKind == JsonValueKind.String ? concept.GetString() : "") == AstroBotConceptId)
                    return true;
                if (root.TryGetProperty("localizedParameters", out var localized) && localized.ValueKind == JsonValueKind.Object)
                    foreach (var language in localized.EnumerateObject())
                        if (language.Value.ValueKind == JsonValueKind.Object && language.Value.TryGetProperty("titleName", out var name) &&
                            name.ValueKind == JsonValueKind.String && (name.GetString() ?? "").Replace(" ", "").ToUpperInvariant().Contains("ASTROBOT"))
                            return true;
            }
            catch { }
            return false;
        }

        public static (string TitleId, string Version) ReadParam(string dump)
        {
            var path = Path.Combine(dump, "sce_sys", "param.json");
            return File.Exists(path) ? ReadParamText(File.ReadAllText(path)) : ("", "");
        }

        public static (string TitleId, string Version) ReadParamText(string json)
        {
            using var document = JsonDocument.Parse(json);
            string Get(string name) => document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
            return (Get("titleId"), Get("contentVersion"));
        }

        private static IEnumerable<string> OriginalModules(string dump)
        {
            var folder = Path.Combine(dump, "sce_module");
            return Directory.Exists(folder)
                ? Directory.GetFiles(folder, "*.prx").Where(f => !f.EndsWith(".guest.prx", StringComparison.OrdinalIgnoreCase))
                : Enumerable.Empty<string>();
        }

        // Folders of the dump the game reads through APS5_PATH_ALIASES instead of a link in app0 (#135), one
        // "/app0/<name>=<folder>" per line; Run-AstroHybrid.bat passes them to the game.
        public const string App0AliasesFile = "app0-aliases.txt";

        // The PS5 package or image (.pkg, .ffpfsc, .ffpfs, .ffpkg, .exfat) the game streams its files from,
        // when setup was run on one: a line with its full path. It stays where it is (it is never copied); the
        // launcher passes the path to the game in APS5_APP0_IMAGE.
        public const string App0ImageFile = "app0-image.txt";

        public static string? ReadApp0Image(string runHybrid)
        {
            var path = Path.Combine(runHybrid, App0ImageFile);
            if (!File.Exists(path)) return null;
            var package = File.ReadAllText(path).Trim();
            return package.Length == 0 ? null : package;
        }

        public static Dictionary<string, string> ReadApp0Aliases(string runHybrid)
        {
            var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var path = Path.Combine(runHybrid, App0AliasesFile);
            if (!File.Exists(path)) return aliases;
            foreach (var item in File.ReadAllText(path).Split(new[] { ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int separator = item.IndexOf('=');
                if (separator <= 0) continue;
                var name = item.Substring(0, separator).Trim().Trim('/', '\\');
                if (name.StartsWith("app0/", StringComparison.OrdinalIgnoreCase)) name = name.Substring(5);
                aliases[name] = item.Substring(separator + 1).Trim();
            }
            return aliases;
        }

        private void BuildApp0(string dump, string app0, Action<string> log, string? archiveSource = null)
        {
            if (archiveSource != null && IsUnderDirectory(archiveSource, app0))
                throw new InvalidOperationException("The selected archive cannot be inside the generated app0 directory; move it elsewhere before setup.");
            DeleteTree(app0);
            Directory.CreateDirectory(app0);
            var archive = Path.Combine(_runHybrid, "app0.zar");
            if (File.Exists(archive) && !SamePath(archiveSource, archive))
                File.Delete(archive);
            var aliasesFile = Path.Combine(_runHybrid, App0AliasesFile);
            if (File.Exists(aliasesFile))
                File.Delete(aliasesFile);
            var packageFile = Path.Combine(_runHybrid, App0ImageFile);
            if (File.Exists(packageFile))
                File.Delete(packageFile);
            var aliases = new List<string>();
            foreach (var dir in Directory.GetDirectories(dump))
            {
                var name = Path.GetFileName(dir);
                if (name.Equals("sce_module", StringComparison.OrdinalIgnoreCase)) continue;
                var (code, output) = RunProcess("cmd.exe", $"/c mklink /J \"{Path.Combine(app0, name)}\" \"{dir}\"", app0);
                if (code != 0)
                {
                    // Folder junctions cannot point to a network drive; a directory symbolic link can, when Windows
                    // allows this user to make one (Developer Mode, or AstroHybrid run as administrator).
                    var (linkCode, linkOutput) = RunProcess("cmd.exe", $"/c mklink /D \"{Path.Combine(app0, name)}\" \"{dir}\"", app0);
                    if (linkCode != 0)
                    {
                        // Neither link is possible: junctions need a local NTFS drive, and a symbolic link needs
                        // Developer Mode or administrator rights. An exFAT or FAT32 external drive (#135) or a network
                        // drive gets here. The game then reads the folder from the dump through AnyPS5's path aliases.
                        aliases.Add($"/app0/{name}={dir}");
                        log($"app0\\{name}: read from the dump through APS5_PATH_ALIASES (junction refused: {output.Trim()}; " +
                            $"symbolic link refused: {linkOutput.Trim()})");
                        continue;
                    }
                    log($"app0\\{name}: symbolic link (junction refused: {output.Trim()})");
                }
            }
            if (aliases.Count > 0)
                File.WriteAllText(aliasesFile, string.Join(";", aliases));
            foreach (var file in Directory.GetFiles(dump))
            {
                // app0.zar belongs beside the app0 directory so the runtime can mount it as the
                // streamed replacement for app0\data. It must not be copied inside app0 itself.
                if (Path.GetFileName(file).Equals("app0.zar", StringComparison.OrdinalIgnoreCase))
                {
                    LinkOrCopy(file, archive);
                    log("app0.zar: linked beside app0 for streamed data");
                    continue;
                }
                LinkOrCopy(file, Path.Combine(app0, Path.GetFileName(file)));
            }
            if (archiveSource != null && GameSource.IsImage(archiveSource))
            {
                File.WriteAllText(packageFile, Path.GetFullPath(archiveSource));
                log($"{App0ImageFile}: the game streams its files from {Path.GetFullPath(archiveSource)} (not copied)");
            }
            else if (archiveSource != null)
            {
                LinkOrCopy(archiveSource, archive);
                log("app0.zar: linked the selected standalone archive beside app0");
            }
            // args.txt carries the game's start arguments; some dumps leave it out, and without "-mode product" the
            // game starts as a development build that reads its data from the developer's host and stops at its
            // error screen. The standard arguments go into app0 (never into the dump).
            var args = Path.Combine(app0, "args.txt");
            if (!File.Exists(args))
            {
                File.WriteAllText(args, "-package -sequence product -mode product -odxBinary -perfDisplay false -debugDisplay false -debugInput false\r\n");
                log("app0\\args.txt: missing in the dump, standard product arguments written");
            }
            var modules = Path.Combine(app0, "sce_module");
            Directory.CreateDirectory(modules);
            foreach (var module in OriginalModules(dump))
                File.Copy(module, Path.Combine(modules, Path.GetFileName(module)), true);
            log($"app0: {Directory.GetDirectories(app0).Length} folders, {Directory.GetFiles(app0).Length} files");
        }

        // Build\RunHybrid\app0 holds junctions into the player's dump. When the dump is moved, renamed or on a
        // drive that is not connected, those links dangle and the game stops at start with
        // "param.json or param.sfo not found" (#44). Returns a description of the first broken link, or null
        // when the game folder is usable.
        public static string? DescribeBrokenGameLink(string runHybrid)
        {
            var app0 = Path.Combine(runHybrid, "app0");
            if (!Directory.Exists(app0))
                return "the game folder (Build\\RunHybrid\\app0) is missing";
            foreach (var dir in Directory.GetDirectories(app0))
            {
                if ((new DirectoryInfo(dir).Attributes & FileAttributes.ReparsePoint) == 0)
                    continue;
                try
                {
                    // Listing a junction whose target is gone throws; Directory.Exists does not notice it.
                    using (var entries = Directory.EnumerateFileSystemEntries(dir).GetEnumerator())
                        entries.MoveNext();
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    return $"the link app0\\{Path.GetFileName(dir)} points to a folder that can't be opened ({ex.Message.Trim()})";
                }
            }
            var package = ReadApp0Image(runHybrid);
            if (package != null && !File.Exists(package))
                return $"the game package or image {package} can't be found; is its drive connected?";
            // Folders read through APS5_PATH_ALIASES (#135) must still be where setup found them.
            var aliases = ReadApp0Aliases(runHybrid);
            foreach (var alias in aliases)
            {
                if (!Directory.Exists(alias.Value))
                    return $"the dump folder {alias.Value} (app0\\{alias.Key}) can't be found; is its drive connected?";
            }
            var sceSys = aliases.TryGetValue("sce_sys", out var aliasedSceSys) ? aliasedSceSys : Path.Combine(app0, "sce_sys");
            if (!File.Exists(Path.Combine(sceSys, "param.json")) && !File.Exists(Path.Combine(sceSys, "param.sfo")))
                return "the game's sce_sys\\param.json can't be found through app0";
            return null;
        }

        // Windows opens a path of at most 259 characters (MAX_PATH, 260 with the terminating NUL) unless a program
        // opts into long paths, and the game's file reads (AnyPS5's APR) do not. A game file whose path through
        // Build\RunHybrid\app0 is longer stops the game with "APR: cannot open <path>" (exit 0xC0000409) the first
        // time it is loaded, which can be well into play. Astro Bot 01.019.000's longest file is 138 characters
        // below app0 (a cinematic's .anim in data\prein\levels), so the AstroHybrid folder's own path can have at
        // most 99 characters.
        public const int MaxGameFilePath = 259;

        // The dump's longest file, for each way the game reads it: below app0 (relative to app0, the folders linked
        // into it) and through APS5_PATH_ALIASES (the full path in the dump). Null when there is none of that kind.
        internal static (string? InApp0, string? Aliased) LongestGameFiles(string dump, IReadOnlyDictionary<string, string> aliases)
        {
            // With its separator, so that a dump at a drive's root (D:\) is not read as D:'s current folder.
            var root = Path.GetFullPath(dump);
            if (!root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                root += Path.DirectorySeparatorChar;
            string? inApp0 = null, aliased = null;
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                var relative = file.Substring(root.Length);
                int separator = relative.IndexOf(Path.DirectorySeparatorChar);
                // BuildApp0 deliberately excludes guest libraries; the host supplies them instead.
                // A path that is never opened through app0 must not reject a valid installation.
                if (separator > 0 && relative.Substring(0, separator).Equals("sce_module", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (separator > 0 && aliases.TryGetValue(relative.Substring(0, separator), out var folder))
                {
                    var path = Path.Combine(folder, relative.Substring(separator + 1));
                    if (aliased == null || path.Length > aliased.Length) aliased = path;
                }
                else if (inApp0 == null || relative.Length > inApp0.Length)
                {
                    inApp0 = relative;
                }
            }
            return (inApp0, aliased);
        }

        // Says why the game could not open its longest file from this installation (a sentence without its final
        // period, for the caller to finish), or null when it can.
        internal static string? DescribeTooLongGameFilePath(string rootDirectory, string? inApp0, string? aliased)
        {
            if (inApp0 != null && inApp0.Length > 0)
            {
                var root = Path.GetFullPath(rootDirectory);
                if (root.Length > Path.GetPathRoot(root)!.Length)
                    root = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var path = Path.Combine(root, "Build", "RunHybrid", "app0", inApp0);
                if (path.Length > MaxGameFilePath)
                    return $"The AstroHybrid folder is too deep for the game: the path of the game file app0\\{inApp0} is " +
                           $"{path.Length} characters long, and Windows lets the game open at most {MaxGameFilePath}. Move the " +
                           $"AstroHybrid folder to a shorter path, at most {MaxGameFilePath - (path.Length - root.Length)} characters " +
                           $"long such as C:\\Games\\AstroHybrid (it is {root.Length} now: {root})";
            }
            if (aliased != null && aliased.Length > MaxGameFilePath)
                return $"The game dump is too deep for the game: the path of its file {aliased} is {aliased.Length} " +
                       $"characters long, and Windows lets the game open at most {MaxGameFilePath}. Move the dump to a folder " +
                       $"whose path is at least {aliased.Length - MaxGameFilePath} characters shorter, such as C:\\Games\\PPSA21567, " +
                       "and select it";
            return null;
        }

        // The same check when Play is pressed, for an installation moved into a deeper folder after its setup.
        // Setups that did not record their longest game file are not checked.
        public static string? DescribeTooLongGameFilePath(string rootDirectory)
        {
            var inApp0 = GameFeatures.Load(Path.Combine(rootDirectory, "Build", "RunHybrid"))?.LongestGameFile;
            return DescribeTooLongGameFilePath(rootDirectory, inApp0, null);
        }

        // Fails setup when the game could not open one of the dump's files from here, after taking the links into
        // the dump out of app0 again: the folder can then be moved or deleted without reaching into the dump.
        // Returns the longest file below app0 for GameFeatures.LongestGameFile.
        private string? CheckGameFilePathLengths(string dump, string app0, Action<string> log)
        {
            (string? InApp0, string? Aliased) longest;
            try
            {
                longest = LongestGameFiles(dump, ReadApp0Aliases(_runHybrid));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                log($"game file path lengths not checked: {ex.Message}");
                return null;
            }
            log($"longest game file: app0\\{longest.InApp0}" + (longest.Aliased != null ? $", through an alias {longest.Aliased}" : ""));
            var problem = DescribeTooLongGameFilePath(_root, longest.InApp0, longest.Aliased);
            if (problem == null)
                return longest.InApp0;
            log(problem);
            DeleteTree(app0);
            File.Delete(Path.Combine(_runHybrid, App0AliasesFile));
            throw new InvalidOperationException(problem + ", then install again.");
        }

        private static bool SamePath(string? left, string right)
        {
            return GameSource.SamePath(left, right);
        }

        private static bool IsUnderDirectory(string path, string directory)
        {
            var fullDirectory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(fullDirectory, StringComparison.OrdinalIgnoreCase);
        }

        private static void LinkOrCopy(string source, string target)
        {
            if (SamePath(source, target)) return;
            if (!CreateHardLink(target, source, IntPtr.Zero))
                File.Copy(source, target, true);
        }

        // Deletes a folder this setup made. Junctions are removed as links, never followed into the dump.
        public static void DeleteTree(string path)
        {
            if (!Directory.Exists(path)) return;
            var info = new DirectoryInfo(path);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                if ((info.Attributes & FileAttributes.ReadOnly) != 0)
                {
                    try { info.Attributes &= ~FileAttributes.ReadOnly; } catch { }
                }
                Directory.Delete(path, false);
                return;
            }
            foreach (var dir in info.GetDirectories()) DeleteTree(dir.FullName);
            foreach (var file in info.GetFiles())
            {
                try { file.Attributes = FileAttributes.Normal; } catch { }
                file.Delete();
            }
            if ((info.Attributes & FileAttributes.ReadOnly) != 0)
            {
                try { info.Attributes = FileAttributes.Normal; } catch { }
            }
            Directory.Delete(path, false);
        }

        internal static void DeleteFileSafe(string path)
        {
            if (!File.Exists(path)) return;
            try { File.SetAttributes(path, FileAttributes.Normal); } catch { }
            File.Delete(path);
        }

        // Keep ClothSimulation and ApCloth stepped at <= 1/60s when real-time game speed runs below 60 FPS (#30, #35).
        // Leaves the main game loop untouched so gameplay stays 100% real-time while cloth/blankets stay stable.
        private static bool ApplyClothPhysicsPatches(byte[] data, Action<string> log)
        {
            int cave1Match = FindUnique(data, Hex("FE08C3" + new string('C', 26) + "488B05"), out int cave1Count);
            int cave2Match = FindUnique(data, Hex("FE08C3" + new string('C', 30) + "C5FA1005"), out int cave2Count);
            int apClothMatch = FindUnique(data, Hex("488B8380000000488B8B88000000C5F8298540F8FFFF4839C8742C"), out int apClothCount);
            if (cave1Match < 0 || cave2Match < 0 || apClothMatch < 0)
            {
                log($"cloth physics patch skipped (matches: cave1={cave1Count}, cave2={cave2Count}, apCloth={apClothCount})");
                return false;
            }
            int cave1Off = cave1Match + 3;
            int getDtUsOff = cave1Match + 16;
            int cave2Off = cave2Match + 3;
            int apClothStoreOff = apClothMatch + 14;
            int cloth1CallOff = FindUniqueCallTo(data, Hex("C578294580"), Hex("C4E1F96EC0"), getDtUsOff, 0, data.Length, out int cloth1Count);
            int cloth2Count = 0;
            int cloth2CallOff = cloth1CallOff < 0 ? -1 : FindUniqueCallTo(data, Hex("C5F82945C0"), Hex("C4E1F96EC0"), getDtUsOff, cloth1CallOff, Math.Min(data.Length, cloth1CallOff + 0x10000), out cloth2Count);
            if (cloth1CallOff < 0 || cloth2CallOff < 0 || !InSameSection(data, cave1Off, cave2Off, apClothStoreOff, cloth1CallOff, cloth2CallOff))
            {
                log($"cloth physics patch skipped (cloth1={cloth1Count}, cloth2={cloth2Count})");
                return false;
            }

            // Pin ClothSimulation::get_dt_us calls to 16666 us (1/60s).
            byte[] fixedUs = Hex("B81A410000");
            Array.Copy(fixedUs, 0, data, cloth1CallOff, fixedUs.Length);
            Array.Copy(fixedUs, 0, data, cloth2CallOff, fixedUs.Length);

            // Clamp ApCloth step dt in xmm0 to min(dt, 1.0f/60.0f) via two INT3 code caves.
            byte[] cave1Code = Hex("C5FA5DC1C5F8298540F8FFFFC3");
            Array.Copy(cave1Code, 0, data, cave1Off, cave1Code.Length);

            byte[] cave2Prefix = Hex("BA8988883CC4E1F96ECA");
            Array.Copy(cave2Prefix, 0, data, cave2Off, cave2Prefix.Length);
            data[cave2Off + 10] = 0xE9;
            Array.Copy(BitConverter.GetBytes(cave1Off - (cave2Off + 15)), 0, data, cave2Off + 11, 4);

            data[apClothStoreOff] = 0xE8;
            Array.Copy(BitConverter.GetBytes(cave2Off - (apClothStoreOff + 5)), 0, data, apClothStoreOff + 1, 4);
            data[apClothStoreOff + 5] = 0x0F;
            data[apClothStoreOff + 6] = 0x1F;
            data[apClothStoreOff + 7] = 0x00;

            log($"cloth physics 60Hz clamp applied (cloth1=0x{cloth1CallOff:x}, cloth2=0x{cloth2CallOff:x}, apCloth=0x{apClothStoreOff:x})");
            return true;
        }

        private const string CommandBufferTable8 = "0800000008000000080000000800000008000000100020003000400008000000";
        private const string CommandBufferTable16 = "1000000010000000100000001000000010000000100020003000400008000000";
        // The game's fixed graphics (Garlic) memory pool: mov eax, 0x87C00000 (2172 MiB). The 16 MiB command
        // buffers (#159) come out of it, and Trunk of Funk then missed it by 256 KB ("Out of graphics memory
        // [Garlic]", a freeze at the end of the loading animation: #166, #173, #178, #179). Raised by 256 MiB to
        // 0x97C00000 (2428 MiB), below the 2564 MiB the same routine picks on its other path.
        private const string GarlicPool = "B80000C08748C785";
        private const string GarlicPoolRaised = "B80000C09748C785";
        // An animated level object restarts its animation when Astro respawns and reads the current entry of its
        // animation list ([r13+0xC18] + index * 0xA0) without checking the list. A section that is being unloaded
        // has already emptied it: the read at address 0x57 kills the game's RoomLoad thread and the reload screen
        // spins forever. Seen in the final level, on dying in the ship section while the boss loads (#561).
        //   movsxd rax, [r13+0xC30]; mov rcx, [r13+0xC18]; lea rax, [rax+rax*4]; shl rax, 5; cmp byte [rcx+rax+0x57], 0; ...
        //   mov rcx, [r13+0xC18]; jrcxz +0x2F; imul eax, [r13+0xC30], 0xA0; nop; cmp byte [rcx+rax+0x57], 0; ...
        // The jump goes to the instruction the game itself jumps to when the object has no animation player.
        private const string RespawnAnimation = "496385300C0000498B8D180C0000488D048048C1E005807C015700488B840190000000";
        private const string RespawnAnimationGuarded = "498B8D180C0000E32F416985300C0000A00000006690807C015700488B840190000000";
        // The final boss section loads while Astro flies its last stretch. The stage manager waits for the boss objects
        // before it listens to the trigger that brings the boss out, and that trigger lasts about 1.5 s: when the ship
        // got there first, the boss never came out and Astro was left floating in space (#644).
        //   "waiting for the boss" step: boss objects missing -> return
        //   boss objects missing and FinalBossResumeTrigger fired -> raise the resume flag, as the next step does
        // The section's own locator then does the game's "Blocking load" (the game holds until the section is ready),
        // and the manager goes on with the boss. The code after the ret is the function's padding.
        private const string BossResumeWait = "488B7F08488B87100600004885C0740E4883780800740766837802007401C3488B87401C0000483B87381C000074EF488B87701B0000483B87681B000074DF4881C7D0060000BE02000000E91020FFFF31C0C3CCCCCCCCCCCCCCCCCCCCCCCCCC";
        private const string BossResumeWaitLoads = "488B7F08488B87100600004885C07442488B4808E33C66837802007535488D97D01B0000488B4270483B42687419488B42A0483B4298740F4881C7D00600006A025EE91920FFFF83B9A019000000750331C0C34881C7C0130000E9812F8403CC";
        // The rolling ball of Going Loco is a soft body: particles tied by springs, moved with explicit steps. The game
        // splits every frame into a fixed number of sub-steps ([rbx+0x24]) chosen for 60 FPS. With frames of 1/30 s the
        // springs are past their stability limit: on the long jump to the goal the ball's speed swings, grows to
        // millions of m/s and takes the camera with it ("!cam.m_View.IsNan()"), and the game closes (#646).
        //   sub-steps = [rbx+0x24]; for (i = 0; i < sub-steps; i++) step(dt / sub-steps)
        //   sub-steps = [rbx+0x24] * ((int)(dt * 58) + 1); the loop counts down
        // The factor is 1 up to 1/58 s, so nothing changes at 60 FPS and above, and 2 at 30 FPS.
        private const string SoftBodySteps = "8B432485C00F8E35090000C5F8288D80FDFFFFC4413057C9C5B22AC0C462791835B9BE2307C46279183D04BD23074531F6C5F25EC0C4E279180DC4C42307C57829B590FDFFFFC57829BDA0FDFFFFC5F8298DE0FDFFFFC5F8298560FDFFFFC4E27918C0C5F82985F0FDFFFFEB0E9041FFC6443B73240F8DC5080000";
        private const string SoftBodyStepsByTime = "C5F8288D80FDFFFFC5F25905A2B92307C5FA2CC8FFC10FAF4B244189CEC5FA2AC1C462791835B4BE2307C46279183DFFBC2307C5F25EC0C4E279180DC2C42307C57829B590FDFFFFC57829BDA0FDFFFFC5F8298DE0FDFFFFC5F8298560FDFFFFC4E27918C0C5F82985F0FDFFFF9041FFCE0F88C90800000F1F4000";
        private const string ProgressMarker = "astrohybrid-upgrades-progress.txt";
        // Upgrades of installs made by older versions, one marker file each: an executable listed there was
        // already checked for that upgrade.
        private const string UpgradeMarker = "astrohybrid-upgrades-1.2.7.txt";

        // Installs set up by 1.1.0 - 1.2.6 lack these patches in their AstroBot*.exe files: the 16 MiB
        // command buffers (#159; 1.1.0 - 1.2.5 have 8 MiB) and the larger Garlic pool. Applies whichever is
        // missing in the executable about to start, once: the names already checked are kept in a marker
        // file next to them, so the large file is read only the first time. Patterns that are not there (a
        // new setup, another game version) leave the file as it is. Returns true when it changed the file.
        private const string HavokUpgradeMarker = "astrohybrid-upgrades-havok-contact.txt";

        // Guard Physics_ATQT missing contact shape NULL deref (r15 == NULL -> vsubps 0x20(%r9) at +0x890472,
        // e.g. end of Trunk of Funk). Redirects `vucomiss xmm6, xmm7; jb +0x13a` through two 15-byte INT3
        // function-padding caves in the same PE section to skip contact resolution when r15 is NULL.
        private static bool ApplyHavokContactShapeNullGuard(byte[] data, Action<string> log)
        {
            byte[] sitePattern = Hex("C5F82EF70F823A010000");
            int siteOff = FindUnique(data, sitePattern, out int siteCount);
            if (siteOff < 0)
            {
                log($"havok contact shape guard skipped (site matches={siteCount})");
                return false;
            }
            int skipOff = siteOff + 10;
            int contactOff = skipOff + 0x13a;

            // Find two distinct 15-byte 0xCC padding caves after `ret` (0xC3) at 16-byte-aligned function boundaries.
            int caveA = -1, caveB = -1;
            int searchStart = Math.Max(0x1000, siteOff - 0x80000);
            int searchEnd = Math.Min(data.Length - 17, siteOff + 0x80000);
            for (int p = (searchStart + 15) & ~15; p <= searchEnd; p += 16)
            {
                int c = p + 1;
                if (data[p] != 0xC3) continue;
                bool allCc = true;
                for (int k = 0; k < 15; k++)
                {
                    if (data[c + k] != 0xCC) { allCc = false; break; }
                }
                if (!allCc || !InSameSection(data, siteOff, c)) continue;
                if (caveA < 0) { caveA = c; }
                else { caveB = c; break; }
            }
            if (caveA < 0 || caveB < 0)
            {
                log($"havok contact shape guard skipped (caves not found near 0x{siteOff:x})");
                return false;
            }

            // Cave A (15 bytes): vucomiss xmm6, xmm7; jae skipOff; jmp caveB
            data[caveA + 0] = 0xC5; data[caveA + 1] = 0xF8; data[caveA + 2] = 0x2E; data[caveA + 3] = 0xF7;
            data[caveA + 4] = 0x0F; data[caveA + 5] = 0x83;
            Array.Copy(BitConverter.GetBytes(skipOff - (caveA + 10)), 0, data, caveA + 6, 4);
            data[caveA + 10] = 0xE9;
            Array.Copy(BitConverter.GetBytes(caveB - (caveA + 15)), 0, data, caveA + 11, 4);

            // Cave B (14 bytes): test r15, r15; jz skipOff; jmp contactOff
            data[caveB + 0] = 0x4D; data[caveB + 1] = 0x85; data[caveB + 2] = 0xFF;
            data[caveB + 3] = 0x0F; data[caveB + 4] = 0x84;
            Array.Copy(BitConverter.GetBytes(skipOff - (caveB + 9)), 0, data, caveB + 5, 4);
            data[caveB + 9] = 0xE9;
            Array.Copy(BitConverter.GetBytes(contactOff - (caveB + 14)), 0, data, caveB + 10, 4);

            // Site (10 bytes): jmp caveA; 5-byte nop
            data[siteOff + 0] = 0xE9;
            Array.Copy(BitConverter.GetBytes(caveA - (siteOff + 5)), 0, data, siteOff + 1, 4);
            data[siteOff + 5] = 0x0F; data[siteOff + 6] = 0x1F; data[siteOff + 7] = 0x44;
            data[siteOff + 8] = 0x00; data[siteOff + 9] = 0x00;

            log($"havok contact shape NULL guard applied (site=0x{siteOff:x}, caveA=0x{caveA:x}, caveB=0x{caveB:x})");
            return true;
        }

        public bool UpgradeHavokContactShapeGuard(string exeName, Action<string>? log = null)
        {
            log ??= _ => { };
            var marker = Path.Combine(_runHybrid, HavokUpgradeMarker);
            var done = File.Exists(marker)
                ? new HashSet<string>(File.ReadAllLines(marker), StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (done.Contains(exeName)) return false;
            var path = Path.Combine(_runHybrid, exeName);
            if (!File.Exists(path)) return false;
            var bytes = File.ReadAllBytes(path);
            bool patched = ApplyHavokContactShapeNullGuard(bytes, log);
            if (patched) File.WriteAllBytes(path, bytes);
            File.AppendAllLines(marker, new[] { exeName });
            return patched;
        }

        // The bullets of Astro's ship in Play Squadron Go! (#522, #527). The levels carry an invisible sphere of 1 m around the
        // player that only pushes loose objects away ("followed_collision_for_objects": invisible_collision with HitObject and
        // no HitAll). The gun is in its centre and a bullet starts inside it, which the collision test does not report; but a
        // step that leaves the bullet across the sphere's edge, 0.94 to 1.34 m from the gun, is a hit, and the shot explodes at
        // the muzzle. At 50 m/s the steps of 60 and 30 FPS jump over that band; those of 37-53, 75-106 and 112-160 FPS do not.
        // A bullet already ignores itself, the ship and the pilot: the first question it asks about an object it touched is
        // "call [vtable+0x160]", true to ignore it. The call goes through two int3 gaps that also answer true for that sphere:
        //   gap A: cmp eax, <vtable of invisible_collision>; je B; own: jmp [rax+0x160]
        //   gap B: cmp byte [rdi+0x8CF], 0 (HitAll); jne own; mov al, 1; ret
        // The last entry is only looked at: the constructor that proves where that vtable is.
        private static readonly (string Name, string Original, string Patched)[] ShipBullet =
        {
            ("gaps", "E9AFE993FECCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC5FA100560809E058BB7AC0600004881C7B0060000B90100000031D2E97FE993FECCCCCCCCCCCCCCCCCCCCCCCCCCCCCC",
                     "E9AFE993FE3D182607097429FFA060010000CCCCC5FA100560809E058BB7AC0600004881C7B0060000B90100000031D2E97FE993FE80BFCF0800000075CEB001C3CCCCCC"),
            ("call", "488B8530FEFFFF488B7808488B07FF906001000084C00F8529FFFFFF", "488B8530FEFFFF488B7808488B07E82FF9FFFF9084C00F8529FFFFFF"),
            ("vtable", "554889E55350488D05DB0394024889FB4889074881C700070000E811C6C0FA48",
                       "554889E55350488D05DB0394024889FB4889074881C700070000E811C6C0FA48"),
        };
        private const string ShipBulletMarker = "astrohybrid-upgrades-ship-bullet.txt";

        // All of it or nothing: the call must never lead to an empty gap.
        private static bool ApplyShipBulletPatch(byte[] data, Action<string> log)
        {
            var offsets = new int[ShipBullet.Length];
            for (int i = 0; i < offsets.Length; i++)
            {
                offsets[i] = FindUnique(data, Hex(ShipBullet[i].Original), out int count);
                if (offsets[i] >= 0) continue;
                log($"ship bullet patch skipped ({ShipBullet[i].Name}: matches={count})");
                return false;
            }
            for (int i = 0; i < offsets.Length; i++)
            {
                byte[] patched = Hex(ShipBullet[i].Patched);
                Array.Copy(patched, 0, data, offsets[i], patched.Length);
            }
            log($"ship bullet patch applied (gaps=0x{offsets[0]:x}, call=0x{offsets[1]:x})");
            return true;
        }

        // The same for an install set up by an older version, once per executable, as UpgradeCommandBufferTable.
        public bool UpgradeShipBullets(string exeName, Action<string>? log = null)
        {
            log ??= _ => { };
            var marker = Path.Combine(_runHybrid, ShipBulletMarker);
            var done = File.Exists(marker)
                ? new HashSet<string>(File.ReadAllLines(marker), StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (done.Contains(exeName)) return false;
            var path = Path.Combine(_runHybrid, exeName);
            if (!File.Exists(path)) return false;
            var bytes = File.ReadAllBytes(path);
            bool patched = ApplyShipBulletPatch(bytes, log);
            if (patched) File.WriteAllBytes(path, bytes);
            File.AppendAllLines(marker, new[] { exeName });
            return patched;
        }

        // Reversible fixed_1080p patch (Source/game-patches/fixed_1080p.toml, #114):
        // Locks Astro Bot's dynamic-resolution controller to level 0 (1920x1080) across all
        // Standard, Ultrawide, and SuperUltrawide executables so 8-12 GB GPUs stay under VRAM budget.
        public bool SetFixed1080pCap(string exeName, bool enable, Action<string>? log = null)
        {
            log ??= _ => { };
            string path = Path.Combine(_root, "Build", "RunHybrid", exeName);
            var file = new FileInfo(path);
            if (!file.Exists) return false;
            string cacheKey = file.FullName;
            if (Fixed1080pStates.TryGetValue(cacheKey, out var cached) &&
                cached.Enabled == enable && cached.Length == file.Length &&
                cached.LastWriteTimeUtcTicks == file.LastWriteTimeUtc.Ticks)
            {
                return false;
            }

            void RememberState() => Fixed1080pStates[cacheKey] = new Fixed1080pState(new FileInfo(path), enable);
            byte[] orig    = Hex("440373084489730C"); // add r14d, [rbx+0x8]; mov [rbx+0xc], r14d
            byte[] patched = Hex("4531F6904489730C"); // xor r14d, r14d; nop; mov [rbx+0xc], r14d
            byte[] find    = enable ? orig : patched;
            byte[] replace = enable ? patched : orig;

            // The relinked executable can be large. Scan with a bounded buffer and
            // write only the four changed bytes, rather than loading and rewriting it.
            long off;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            {
                off = FindUniqueInStream(stream, find);
                if (off >= 0)
                {
                    stream.Position = off;
                    stream.Write(replace, 0, 4);
                    stream.Flush();
                }
            }
            RememberState(); // File metadata is stable after the write handle closes.
            if (off < 0) return false; // Already in requested state or non-matching game version
            log($"fixed_1080p {(enable ? "enabled" : "disabled")} on {exeName} at 0x{off:x}");
            return true;
        }

        private const string LightingExposureMarker = "astrohybrid-upgrades-lighting-exposure.txt";
        // Old "lighting shaders off" (gi_probes_off, va 0x70ce313) turned indirect lighting off and made shaded dust
        // dark brown and shaded sand purplish. Existing installs set up by 1.2.41 or earlier have it undone on launch.
        private const string GiProbesOffPattern = "B80000000090908887E4050000";
        private const string GiProbesOnPattern = "0FB682A00700008887E4050000";

        // Repairs a faster-lighting executable that 1.2.41 or earlier set up: applies LightingExposurePatches (#620)
        // and undoes the old gi_probes_off patch so indirect lighting returns. Both checks run independently, and the
        // file keeps its size and time so prepared shaders stay valid (ShaderPrep.Key). The marker holds the name,
        // length and time of each checked file: one that an older version writes again is checked again. Returns true
        // when it changed the file.
        public bool UpgradeLightingExposure(string exeName, Action<string>? log = null)
        {
            log ??= _ => { };
            if (!exeName.StartsWith("AstroBot-NonRT", StringComparison.OrdinalIgnoreCase)) return false;
            var path = Path.Combine(_runHybrid, exeName);
            if (!File.Exists(path)) return false;
            var file = new FileInfo(path);
            var time = file.LastWriteTimeUtc;
            var stamp = $"{exeName}|{file.Length}|{time.Ticks}";
            var marker = Path.Combine(_runHybrid, LightingExposureMarker);
            if (File.Exists(marker) && File.ReadAllLines(marker).Contains(stamp, StringComparer.OrdinalIgnoreCase)) return false;

            var (pattern, anyByte) = HexPattern(LightingExposurePatches[0].Original);
            var (patched, _) = HexPattern(LightingExposurePatches[0].Patched);
            int changed = Enumerable.Range(0, pattern.Length).Single(i => pattern[i] != patched[i]);
            var giOff = Hex(GiProbesOffPattern);
            var giOn = Hex(GiProbesOnPattern);
            long exposureAt;
            long giAt;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            {
                exposureAt = FindUniqueInStream(stream, pattern, anyByte);
                stream.Position = 0;
                giAt = FindUniqueInStream(stream, giOff);
                if (exposureAt >= 0)
                {
                    stream.Position = exposureAt + changed;
                    stream.WriteByte(patched[changed]);
                }
                if (giAt >= 0)
                {
                    stream.Position = giAt;
                    stream.Write(giOn, 0, giOn.Length);
                }
                if (exposureAt >= 0 || giAt >= 0) stream.Flush();
            }
            if (exposureAt >= 0 || giAt >= 0) File.SetLastWriteTimeUtc(path, time);
            File.AppendAllLines(marker, new[] { stamp });
            if (exposureAt >= 0) log($"exposure from the picture in {exeName} at 0x{exposureAt:x}");
            if (giAt >= 0) log($"indirect lighting restored in {exeName} at 0x{giAt:x}");
            return exposureAt >= 0 || giAt >= 0;
        }

        // Match the existing FindUnique semantics, including overlapping matches
        // and refusing to patch a non-unique signature. Retain enough bytes to
        // catch a pattern spanning two reads. anyByte marks positions that match
        // any byte (never the first one).
        private static long FindUniqueInStream(Stream stream, byte[] pattern, bool[]? anyByte = null)
        {
            var buffer = new byte[64 * 1024 + pattern.Length - 1];
            long found = -1;
            int carry = 0;
            int read;
            while ((read = stream.Read(buffer, carry, buffer.Length - carry)) > 0)
            {
                int available = carry + read;
                long start = stream.Position - available;
                int limit = available - pattern.Length;
                for (int i = 0; i <= limit; i++)
                {
                    i = Array.IndexOf(buffer, pattern[0], i, limit - i + 1);
                    if (i < 0) break;
                    int j = 1;
                    while (j < pattern.Length && (buffer[i + j] == pattern[j] || (anyByte != null && anyByte[j]))) j++;
                    if (j != pattern.Length) continue;
                    if (found >= 0) return -1;
                    found = start + i;
                }
                carry = Math.Min(pattern.Length - 1, available);
                Buffer.BlockCopy(buffer, available - carry, buffer, 0, carry);
            }
            return found;
        }

        public bool UpgradeCommandBufferTable(string exeName, Action<string>? log = null)
        {
            log ??= _ => { };
            var marker = Path.Combine(_runHybrid, UpgradeMarker);
            var done = File.Exists(marker)
                ? new HashSet<string>(File.ReadAllLines(marker), StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (done.Contains(exeName)) return false;
            var path = Path.Combine(_runHybrid, exeName);
            if (!File.Exists(path)) return false;
            var bytes = File.ReadAllBytes(path);
            bool table = ApplyAll(bytes, new[] { ("cmdbuf_worker_mib_table_16", CommandBufferTable8, CommandBufferTable16) }, log);
            bool garlic = ApplyAll(bytes, new[] { ("garlic_pool_plus_256mib", GarlicPool, GarlicPoolRaised) }, log);
            if (table || garlic) File.WriteAllBytes(path, bytes);
            File.AppendAllLines(marker, new[] { exeName });
            return table || garlic;
        }

        // New setups: the larger Garlic pool, with the 16 MiB command buffers (see GarlicPool).
        private static bool ApplyGarlicPoolPatch(byte[] data, Action<string> log) =>
            ApplyAll(data, new[] { ("garlic_pool_plus_256mib", GarlicPool, GarlicPoolRaised) }, log);

        // The game bugs that block progress (see RespawnAnimation, BossResumeWait and SoftBodySteps).
        private static bool ApplyProgressGuards(byte[] data, Action<string> log) =>
            ApplyAll(data, new[]
            {
                ("respawn_animation_empty_list_guard", RespawnAnimation, RespawnAnimationGuarded),
                ("final_boss_resume_while_loading", BossResumeWait, BossResumeWaitLoads),
                ("soft_body_steps_follow_frame_time", SoftBodySteps, SoftBodyStepsByTime),
            }, log);

        // The same for an install set up by an older version, once per executable, as UpgradeCommandBufferTable.
        public bool UpgradeProgressGuards(string exeName, Action<string>? log = null)
        {
            log ??= _ => { };
            var marker = Path.Combine(_runHybrid, ProgressMarker);
            var done = File.Exists(marker)
                ? new HashSet<string>(File.ReadAllLines(marker), StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (done.Contains(exeName)) return false;
            var path = Path.Combine(_runHybrid, exeName);
            if (!File.Exists(path)) return false;
            var bytes = File.ReadAllBytes(path);
            bool patched = ApplyProgressGuards(bytes, log);
            if (patched) File.WriteAllBytes(path, bytes);
            File.AppendAllLines(marker, new[] { exeName });
            return patched;
        }

        // Prevent worker command buffer exhaustion and NULL memcpy crashes in heavy scenes (#47, #50, #6, #159).
        // Raises the 5-worker command buffer MiB table (7,7,4,4,6 -> 16 each) and skips memcpy when dst is NULL.
        // 8 MiB each (1.1.0 - 1.2.5) still ran out in booster_construction (#159); with 1 MiB each the
        // crash reproduces in Sky Garden, with 16 MiB it does not happen there or in booster_construction.
        // Note: Do NOT patch 0x471644 (guard0); its eb 37 jump is shared by non-null allocations and skipping it drops command buffer copies.
        private static bool ApplyCommandBufferPatches(byte[] data, Action<string> log)
        {
            return ApplyAll(data, new[]
            {
                ("cmdbuf_worker_mib_table",
                    "0700000007000000040000000400000006000000100020003000400008000000",
                    CommandBufferTable16),
                ("cmdbuf_null_memcpy_guard1",
                    "4531FFEB0F49C1E4024D29E74983E7FC4D897E18488B7318",
                    "4531FFEB2649C1E4024D29E74983E7FC4D897E18488B7318"),
                ("cmdbuf_null_memcpy_guard2",
                    "4531FFEB0F49C1E4024D29E74983E7FC4D897E18488B7328",
                    "4531FFEB5849C1E4024D29E74983E7FC4D897E18488B7328"),
                ("cmdbuf_null_memcpy_guard3",
                    "4531FFEB134A8D04A5000000004929C74983E7FC4D897E18488B7320",
                    "4531FFEB634A8D04A5000000004929C74983E7FC4D897E18488B7320"),
            }, log);
        }

        private const string BonePaletteUpgradeMarker = "astrohybrid-upgrades-bone-palette.txt";

        // A skinned mesh normally draws from vertices skinned beforehand. In the frame after a hitch the game can
        // draw all of them the other way instead: every draw binds its own bone matrices as constants. The shader
        // declares room for 512 (24 KiB). The game copies in the ones the mesh has, about 117, but uploads all 512
        // into the command buffer; the rest is whatever was in that memory. A thousand such draws need over 24 MiB
        // per stream, the 16 MiB run out and the game crashes (#619, #622). Now the copy notes how far it wrote, in
        // two unused bytes of the constant slot (+0x16), and the seven copies of the upload code send only that much.
        private static bool ApplyBonePaletteTrim(byte[] data, Action<string> log)
        {
            // sub r12d, r13d; cmp r12d, r15d; mov rsi, r12; cmovb r15d, r12d; mov r12, rdx; mov rdx, rcx;
            // mov rcx, r15; call memcpy_s   (r12: the slots, r13: offset in the slot, rcx: bytes to copy)
            byte[] copy = Hex("4529EC4539FC4C89E6450F42FC4989D44889CA4C89F9E8");
            int copyAt = FindUnique(data, copy, out int copies);
            // cmp byte [r14+0x14], 0; jne; mov ecx, [r14+0x10]; test rcx, rcx; je; mov r13, [rbx+0x18]
            var (site, any) = HexPattern("41807E14000F85????????418B4E104885C90F84????????4C8B6B18");
            var sites = new List<int>();
            for (int at = 0; at <= data.Length - site.Length; at++)
            {
                at = Array.IndexOf(data, site[0], at, data.Length - site.Length + 1 - at);
                if (at < 0) break;
                int j = 1;
                while (j < site.Length && (any[j] || data[at + j] == site[j])) j++;
                if (j == site.Length) sites.Add(at + 11);
            }
            // mov rax, [rbp-0x48]; lea r8d, [r13+rcx]; mov [r12+rax*8+0x16], r8w; jmp memcpy_s
            byte[] note = Hex("488B45B8458D440D0066458944C416E900000000");
            // mov ecx, [r14+0x10]; cmp ecx, 0x6000; jne T; movzx edx, word [r14+0x16]; lea eax, [rdx-1];
            // cmp eax, ecx; cmovb ecx, edx; T: test ecx, ecx; ret
            // (rax, rdx and the flags are free at the seven places: the code there sets them again)
            byte[] size = Hex("418B4E1081F900600000750D410FB756168D42FF39C80F42CA85C9C3");
            int noteAt = copyAt >= 0 && sites.Count == 7 ? FindFreeCodeSpace(data, copyAt, note.Length + size.Length) : -1;
            if (noteAt < 0 || !InSameSection(data, sites.Append(copyAt).Append(noteAt).ToArray()))
            {
                log($"bone palette trim skipped (copy matches={copies}, upload matches={sites.Count}, free space=0x{noteAt:x})");
                return false;
            }
            int sizeAt = noteAt + note.Length, call = copyAt + copy.Length - 1;
            int memcpy = call + 5 + BitConverter.ToInt32(data, call + 1);
            Array.Copy(note, 0, data, noteAt, note.Length);
            Array.Copy(size, 0, data, sizeAt, size.Length);
            Array.Copy(BitConverter.GetBytes(memcpy - sizeAt), 0, data, sizeAt - 4, 4);
            Array.Copy(BitConverter.GetBytes(noteAt - (call + 5)), 0, data, call + 1, 4);
            foreach (int at in sites)
            {
                data[at] = 0xE8;
                Array.Copy(BitConverter.GetBytes(sizeAt - (at + 5)), 0, data, at + 1, 4);
                data[at + 5] = 0x66; data[at + 6] = 0x90;
            }
            log($"bone palette trim applied (copy=0x{call:x}, stubs=0x{noteAt:x})");
            return true;
        }

        // `size` unused zero bytes (with 4 more before them) in the last 256 of the section holding `inside`, as
        // near to its end as possible: another patch may have put its code there.
        private static int FindFreeCodeSpace(byte[] exe, int inside, int size)
        {
            int pe = BitConverter.ToInt32(exe, 0x3C);
            int sections = BitConverter.ToUInt16(exe, pe + 6), optional = BitConverter.ToUInt16(exe, pe + 20);
            for (int s = 0; s < sections; s++)
            {
                int header = pe + 24 + optional + s * 40;
                int start = BitConverter.ToInt32(exe, header + 20), end = start + BitConverter.ToInt32(exe, header + 16);
                if (inside < start || inside >= end) continue;
                for (int at = end - 1, free = 0; at >= end - 256 - 4 && at > inside; at--)
                {
                    free = exe[at] == 0 ? free + 1 : 0;
                    if (free == size + 4) return at + 4;
                }
                return -1;
            }
            return -1;
        }

        public bool UpgradeBonePaletteTrim(string exeName, Action<string>? log = null)
        {
            log ??= _ => { };
            var marker = Path.Combine(_runHybrid, BonePaletteUpgradeMarker);
            if (File.Exists(marker) && File.ReadAllLines(marker).Contains(exeName, StringComparer.OrdinalIgnoreCase)) return false;
            var path = Path.Combine(_runHybrid, exeName);
            if (!File.Exists(path)) return false;
            var bytes = File.ReadAllBytes(path);
            bool patched = ApplyBonePaletteTrim(bytes, log);
            if (patched) File.WriteAllBytes(path, bytes);
            File.AppendAllLines(marker, new[] { exeName });
            return patched;
        }

        private static int FindUniqueCallTo(byte[] data, byte[] prefix, byte[] suffix, int targetOffset, int startOff, int endOff, out int count)
        {
            count = 0;
            int found = -1;
            int total = prefix.Length + 5 + suffix.Length;
            int limit = Math.Min(endOff, data.Length) - total;
            for (int i = Math.Max(0, startOff); i <= limit; i++)
            {
                if (data[i] != prefix[0] || data[i + prefix.Length] != 0xE8) continue;
                bool ok = true;
                for (int j = 1; j < prefix.Length; j++)
                    if (data[i + j] != prefix[j]) { ok = false; break; }
                if (!ok) continue;
                int callOff = i + prefix.Length;
                if (callOff + 5 + BitConverter.ToInt32(data, callOff + 1) != targetOffset) continue;
                for (int j = 0; j < suffix.Length; j++)
                    if (data[callOff + 5 + j] != suffix[j]) { ok = false; break; }
                if (!ok) continue;
                count++;
                found = callOff;
                if (count > 1) return -1;
            }
            return count == 1 ? found : -1;
        }

        private static bool InSameSection(byte[] exe, params int[] offsets)
        {
            int pe = BitConverter.ToInt32(exe, 0x3C);
            int sections = BitConverter.ToUInt16(exe, pe + 6);
            int optional = BitConverter.ToUInt16(exe, pe + 20);
            for (int s = 0; s < sections; s++)
            {
                int o = pe + 24 + optional + s * 40;
                uint rawSize = BitConverter.ToUInt32(exe, o + 16), rawPtr = BitConverter.ToUInt32(exe, o + 20);
                if (offsets.All(off => off >= rawPtr && off < rawPtr + rawSize))
                    return true;
            }
            return false;
        }

        // anyByte[j] = true lets position j match any byte (pattern[0] must be a real byte).
        private static int FindUnique(byte[] data, byte[] pattern, out int count, bool[]? anyByte = null)
        {
            count = 0;
            int found = -1;
            for (int i = 0; i <= data.Length - pattern.Length; i++)
            {
                if (data[i] != pattern[0]) continue;
                int j = 1;
                while (j < pattern.Length && ((anyByte != null && anyByte[j]) || data[i + j] == pattern[j])) j++;
                if (j == pattern.Length)
                {
                    count++;
                    found = i;
                    if (count > 1) return -1;
                }
            }
            return count == 1 ? found : -1;
        }

        private static byte[] Hex(string hex) => Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();

        // Hex with "??" for any byte: returns the bytes (0 where "??") and which positions were "??".
        private static (byte[] Bytes, bool[] AnyByte) HexPattern(string hex)
        {
            var bytes = new byte[hex.Length / 2];
            var anyByte = new bool[bytes.Length];
            for (int i = 0; i < bytes.Length; i++)
            {
                var pair = hex.Substring(i * 2, 2);
                if (pair == "??") anyByte[i] = true;
                else bytes[i] = Convert.ToByte(pair, 16);
            }
            return (bytes, anyByte);
        }

        private static bool ApplyAll(byte[] data, (string Name, string Original, string Patched)[] patches, Action<string> log)
        {
            var offsets = new List<int>();
            foreach (var (name, original, _) in patches)
            {
                var (pattern, anyByte) = HexPattern(original);
                int at = FindUnique(data, pattern, out int count, anyByte);
                if (at < 0)
                {
                    log($"patch '{name}': found {count} times, skipped (this game version differs)");
                    return false;
                }
                offsets.Add(at);
            }
            for (int i = 0; i < patches.Length; i++)
            {
                var (bytes, keep) = HexPattern(patches[i].Patched);
                for (int j = 0; j < bytes.Length; j++)
                    if (!keep[j]) data[offsets[i] + j] = bytes[j];
                log($"patch '{patches[i].Name}' at 0x{offsets[i]:x}");
            }
            return true;
        }

        // Some game constants are intentionally duplicated in the executable. The ultrawide aspect
        // constant is one of those: every copy must change or the game can still use 16:9 in one path.
        private static bool ApplyAllOccurrences(byte[] data, (string Name, string Original, string Patched)[] patches, Action<string> log)
        {
            foreach (var (name, original, patched) in patches)
            {
                // "??" works as in ApplyAll: matches any byte and keeps the game's byte when writing.
                var (source, anyByte) = HexPattern(original);
                var (replacement, keep) = HexPattern(patched);
                int count = 0;
                for (int i = 0; i <= data.Length - source.Length; i++)
                {
                    bool match = true;
                    for (int j = 0; j < source.Length; j++)
                    {
                        if (!anyByte[j] && data[i + j] != source[j]) { match = false; break; }
                    }
                    if (!match) continue;
                    for (int j = 0; j < replacement.Length; j++)
                        if (!keep[j]) data[i + j] = replacement[j];
                    count++;
                    log($"patch '{name}' at 0x{i:x}");
                    i += source.Length - 1;
                }
                if (count == 0)
                {
                    log($"patch '{name}': found 0 times, skipped (this game version differs)");
                    return false;
                }
            }
            return true;
        }

        private void WriteVariant(byte[] data, string name)
        {
            File.WriteAllBytes(Path.Combine(_runHybrid, name + ".exe"), data);
            foreach (var json in Directory.GetFiles(_runHybrid, "AstroBot.*json"))
            {
                var suffix = Path.GetFileName(json).Substring("AstroBot".Length);
                File.Copy(json, Path.Combine(_runHybrid, name + suffix), true);
            }
        }

        private static (int Code, string Output) RunProcess(string file, string arguments, string workingDirectory)
        {
            var psi = new ProcessStartInfo(file, arguments)
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var process = Process.Start(psi)!;
            var output = new StringBuilder();
            process.OutputDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            process.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.WaitForExit();
            return (process.ExitCode, output.ToString());
        }
    }
}
