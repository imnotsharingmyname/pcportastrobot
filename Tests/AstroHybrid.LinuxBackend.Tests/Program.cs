using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AstroHybrid.App.Avalonia.Services;
using AstroHybrid.Tests;

if (args.Length >= 2 && args[0] == "--audit-install")
{
    return FsrProviderTests.AuditInstall(args[1]);
}

if (new AppSettings().PresentFilter != "bilinear" ||
    AstroHybrid.App.Models.PresentationOptions.Filter("area") != "area" ||
    AstroHybrid.App.Models.PresentationOptions.Filter("box") != "box" ||
    AstroHybrid.App.Models.PresentationOptions.Filter("invalid") != "bilinear")
    throw new Exception("Presentation filter did not preserve safe defaults and supported options");

foreach (bool fullscreen in new[] { false, true })
{
    var display = Backend.DisplayArguments(new AppSettings { Width = 3440, Height = 1440, Fullscreen = fullscreen });
    if (!display.SequenceEqual(new[]
        {
            "--env", "KYTY_GPU_WIDTH", "3440",
            "--env", "KYTY_GPU_HEIGHT", "1440",
            "--env", "KYTY_GPU_FULLSCREEN", fullscreen ? "1" : "0",
        }))
        throw new Exception("Incorrect display arguments");
}
foreach (var (index, value) in new[] { (0, "auto"), (1, "black"), (-1, "auto") })
{
    var settings = new AppSettings
    {
        Width = 5120, Height = 1440, Ultrawide = true, UltrawideSideFill = index,
    };
    var display = Backend.DisplayArguments(settings, nativeUltrawide: true);
    if (!display.Skip(9).SequenceEqual(new[]
        {
            "--env", "ASTROHYBRID_NATIVE_ULTRAWIDE", "1",
            "--env", "ASTROHYBRID_UW_16X9_SIDES", value,
        }))
        throw new Exception("Incorrect native ultrawide side fill arguments");
    if (Backend.DisplayArguments(settings).Length != 9)
        throw new Exception("Legacy ultrawide must keep its existing display arguments");
}
foreach (var (percent, boost, expectedScale, expectedFloor) in new[]
{
    (0, true, "0", "0"),
    (10, false, "10", "0"),
    (70, true, "70", "67"),
    (100, false, "100", "0"),
    (150, true, "150", "144"),
    (250, true, "200", "192"),
})
{
    var rumble = Backend.RumbleArguments(new AppSettings { RumblePercent = percent, RumbleSwitchBoost = boost });
    if (!rumble.SequenceEqual(new[]
        {
            "--env", "ASTROHYBRID_RUMBLE_SCALE", expectedScale,
            "--env", "ASTROHYBRID_RUMBLE_SWITCH_FLOOR", expectedFloor,
        }))
        throw new Exception($"Incorrect rumble arguments for {percent}% boost={boost}");
}
foreach (var (toggle, strength, invX, invY, expectedStrength) in new[]
{
    (false, 100, false, false, "100"),
    (true, 50, true, false, "50"),
    (false, 200, false, true, "200"),
    (false, 10, true, true, "25"),
    (true, 999, false, false, "200"),
})
{
    var tilt = Backend.TiltArguments(new AppSettings
    {
        TiltToggle = toggle,
        TiltStrength = strength,
        TiltInvertX = invX,
        TiltInvertY = invY,
    });
    if (!tilt.SequenceEqual(new[]
        {
            "--env", "ASTROHYBRID_TILT_TOGGLE", toggle ? "1" : "0",
            "--env", "ASTROHYBRID_TILT_STRENGTH", expectedStrength,
            "--env", "ASTROHYBRID_TILT_INVERT_X", invX ? "1" : "0",
            "--env", "ASTROHYBRID_TILT_INVERT_Y", invY ? "1" : "0",
        }))
        throw new Exception($"Incorrect tilt arguments for strength={strength}");
}
// The Linux list shows the same render profiles, in the same order, as the Windows launcher.
if (!AstroHybrid.App.Services.RenderProfiles.Labels.SequenceEqual(new[] { "Dynamic (game)", "Fixed 1920 × 1080", "Fixed 2432 × 1368", "Fixed 4K temporal output" }) ||
    AstroHybrid.App.Services.RenderProfiles.Index(fixed1080p: true, fixed1368p: true, fixed4K: false) != AstroHybrid.App.Services.RenderProfiles.Fixed1368p ||
    AstroHybrid.App.Services.RenderProfiles.Index(fixed1080p: false, fixed1368p: true, fixed4K: true) != AstroHybrid.App.Services.RenderProfiles.Fixed4K)
    throw new Exception("Render profile list or launch order changed");
// 1920 x 1200 (#625) is the window; the picture the renderer keeps in shape is 16:9.
var sixteenByTen = Backend.DisplayArguments(new AppSettings { Width = 1920, Height = 1200 });
if (sixteenByTen[2] != "1920" || sixteenByTen[5] != "1080") throw new Exception("16:10 would stretch the picture");
DisplaySizeTests.Check();
// The intro options reach astrohybrid.py as the variables Run-AstroHybrid.bat reads on Windows.
if (Backend.IntroArguments(new AppSettings()).Length != 0 ||
    !Backend.IntroArguments(new AppSettings { SkipIntro = true }).SequenceEqual(new[] { "--env", "ASTROHYBRID_SKIP_INTRO", "1" }) ||
    !Backend.IntroArguments(new AppSettings { SkipToTitle = true }).SequenceEqual(new[] { "--env", "ASTROHYBRID_SKIP_TO_TITLE", "1" }) ||
    !Backend.IntroArguments(new AppSettings { SkipIntro = true, SkipToTitle = true }).SequenceEqual(new[] { "--env", "ASTROHYBRID_SKIP_INTRO", "1" }))
    throw new Exception("Incorrect intro arguments");
FsrProviderTests.Run();
if (!OperatingSystem.IsLinux())
{
    Console.WriteLine("Display argument and FSR provider checks passed. Process lifecycle checks require Linux.");
    return 0;
}
var root = Directory.CreateTempSubdirectory("astrohybrid-backend-test-").FullName;
try
{
    var scripts = Path.Combine(root, "Tools", "linux");
    Directory.CreateDirectory(scripts);
    var backend = new Backend(root);
    if (!backend.TryBeginBuildChange() || backend.TryBeginBuildChange()) throw new Exception("Build change gate is not exclusive");
    backend.StartGame(new AppSettings { GamePath = root });
    if (backend.GameRunning || !backend.StatusMessage.Contains("build installation")) throw new Exception("Game launch was not blocked during build replacement");
    backend.EndBuildChange();
    if (backend.BuildChangeInProgress) throw new Exception("Build change gate was not released");
    Directory.CreateDirectory(Path.Combine(backend.HybridDirectory, "libs"));
    foreach (var name in new[] { "AstroBot", "libs/kyty_gpu.so", "libs/libAstroHybridHost.prx" })
        File.WriteAllText(Path.Combine(backend.HybridDirectory, name), "");
    // "TriggerState" was a checkbox until 1.2.41: a saved "off" must not take L2/R2 away from the game (#534).
    var settings = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"TriggerState\":false}")!;
    settings.GamePath = root; settings.DirectAudio = false; settings.DsSpeakerVolume = 35; settings.Fixed1080p = true; settings.WindowSize = 3; settings.ControlCentreButton = "touchpad"; settings.PresentFilter = "area"; settings.SkipToTitle = true;
    backend.StartGame(settings);
    if (backend.GameRunning || !backend.StatusMessage.Contains("does not support Fixed 1080p"))
        throw new Exception("An unsupported game executable should report the fixed resolution mismatch");

    // An executable whose render tier selection is laid out differently keeps the earlier variant and the source.
    var originalFile = Path.Combine(backend.HybridDirectory, "AstroBot");
    var earlierVariant = Path.Combine(backend.HybridDirectory, "AstroBot-Fixed1080p");
    var (incompatible, _) = RenderResolutionFixture.CreateTierLocked(
        selection: "80B8D58A30000074108B80B093300039C80F846FFDFFFFEB0E8B83F423000039C8");
    File.WriteAllBytes(originalFile, incompatible);
    File.WriteAllText(earlierVariant, "earlier variant");
    backend.StartGame(settings);
    if (backend.GameRunning || !backend.StatusMessage.Contains("render tier selection") ||
        File.ReadAllText(earlierVariant) != "earlier variant" || !File.ReadAllBytes(originalFile).SequenceEqual(incompatible))
        throw new Exception("An incompatible tier selection should keep the source and the earlier variant");

    // Fixed 1080p locks the game's tier 0 and keeps every tier table (#620).
    var (original, patched) = RenderResolutionFixture.CreateTierLocked(tier: 0);
    File.WriteAllBytes(originalFile, original);
    var originalMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    File.SetUnixFileMode(originalFile, originalMode);
    File.WriteAllText(backend.Script, """
import sys
import threading

def emit(stream, prefix):
    for n in range(2000):
        print(f"{prefix}{n}", file=stream, flush=True)

if sys.argv[1] == "run":
    assert sys.argv[sys.argv.index("ASTROHYBRID_PRESENT_FILTER") + 1] == "area"
    assert sys.argv[sys.argv.index("KYTY_GPU_FULLSCREEN") + 1] == "0"
    assert sys.argv[sys.argv.index("--exe") + 1] == "AstroBot-Fixed1080p"
    i = sys.argv.index("ASTROHYBRID_DS_SPEAKER_VOLUME")
    assert sys.argv[i+1] == "35"
    assert sys.argv[sys.argv.index("KYTY_GPU_WIDTH")+1] == "1920"
    assert sys.argv[sys.argv.index("KYTY_GPU_WINDOW_WIDTH")+1] == "1280"
    assert sys.argv[sys.argv.index("KYTY_GPU_WINDOW_HEIGHT")+1] == "720"
    assert sys.argv[sys.argv.index("APS5_PAD_TRIGGER_STATE")+1] == "1"
    assert sys.argv[sys.argv.index("ASTROHYBRID_PAD_MOTION")+1] == "1"
    assert sys.argv[sys.argv.index("ASTROHYBRID_CONTROL_CENTRE_BUTTON")+1] == "touchpad"
    assert sys.argv[sys.argv.index("ASTROHYBRID_SKIP_TO_TITLE")+1] == "1"
    assert "ASTROHYBRID_SKIP_INTRO" not in sys.argv
    print("final stdout", flush=True)
    print("final stderr", file=sys.stderr, flush=True)
    sys.exit(17)
a = threading.Thread(target=emit, args=(sys.stdout, "out-"))
b = threading.Thread(target=emit, args=(sys.stderr, "err-"))
a.start()
b.start()
a.join()
b.join()
""");

    var output = new ConcurrentQueue<string>();
    var states = new ConcurrentQueue<bool>();
    backend.GameOutput += output.Enqueue;
    var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    backend.GameRunningChanged += running =>
    {
        states.Enqueue(running);
        if (!running) exited.TrySetResult(true);
    };
    backend.StartGame(settings);
    await exited.Task.WaitAsync(TimeSpan.FromSeconds(10));
    if (backend.GameRunning || backend.StatusMessage != "Game exited (code 17)")
        throw new Exception("Incorrect game exit state: " + backend.StatusMessage);
    if (!states.SequenceEqual(new[] { true, false }))
        throw new Exception("Invalid game state transition");
    if (!output.Contains("final stdout") || !output.Contains("final stderr"))
        throw new Exception("Final process output was lost");
    string destination = Path.Combine(backend.HybridDirectory, "AstroBot-Fixed1080p");
    if (!File.ReadAllBytes(destination).SequenceEqual(patched) || File.GetUnixFileMode(destination) != originalMode ||
        !File.ReadAllBytes(originalFile).SequenceEqual(original))
        throw new Exception("The generated executable or its file permissions are incorrect");

    var result = await backend.CheckAsync(root).WaitAsync(TimeSpan.FromSeconds(10));
    var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    if (!result.Success || lines.Length != 4000 || lines.Distinct().Count() != 4000)
        throw new Exception("Concurrent setup output was lost or corrupted");

    // Fixed 2432 x 1368 locks tier 1 the same way and launches its own variant.
    File.WriteAllText(backend.Script, """
import sys
if sys.argv[1] == "run":
    assert sys.argv[sys.argv.index("--exe") + 1] == "AstroBot-Fixed1368p"
    sys.exit(18)
""");
    var (_, patchedTier1) = RenderResolutionFixture.CreateTierLocked(tier: 1);
    var tier1Exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    backend.GameRunningChanged += running => { if (!running) tier1Exited.TrySetResult(true); };
    settings.Fixed1080p = false;
    settings.Fixed1368p = true;
    backend.StartGame(settings);
    await tier1Exited.Task.WaitAsync(TimeSpan.FromSeconds(10));
    string tier1Destination = Path.Combine(backend.HybridDirectory, "AstroBot-Fixed1368p");
    if (backend.StatusMessage != "Game exited (code 18)" || !File.ReadAllBytes(tier1Destination).SequenceEqual(patchedTier1) ||
        File.GetUnixFileMode(tier1Destination) != originalMode || !File.ReadAllBytes(originalFile).SequenceEqual(original))
        throw new Exception("Fixed 1368p did not launch the tier 1 variant: " + backend.StatusMessage);
    await FsrProviderTests.RunLinuxLaunchSeparationChecksAsync();
    Console.WriteLine("Linux backend regression checks passed.");
    return 0;
}
finally { Directory.Delete(root, true); }
