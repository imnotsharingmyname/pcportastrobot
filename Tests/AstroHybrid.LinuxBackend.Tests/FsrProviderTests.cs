using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AstroHybrid.App.Avalonia.Services;

internal static class FsrProviderTests
{
    private static readonly VulkanDevices.DeviceCapabilities Rdna2Device = new(
        Available: true,
        Index: 0,
        Name: "AMD Radeon 680M (RADV REMBRANDT)",
        IsDiscrete: false,
        ApiVersion: "1.3.296",
        DriverVersion: 0x06000000,
        HasComputeQueue: true,
        HasComputeShaderDerivatives: true,
        HasCooperativeMatrix: false,
        HasShaderFloat8: false);

    private static readonly VulkanDevices.DeviceCapabilities Rdna4Device = new(
        Available: true,
        Index: 0,
        Name: "AMD Radeon RX 9070 XT (RADV GFX1201)",
        IsDiscrete: true,
        ApiVersion: "1.4.304",
        DriverVersion: 0x06400000,
        HasComputeQueue: true,
        HasComputeShaderDerivatives: true,
        HasCooperativeMatrix: true,
        HasShaderFloat8: true);

    private static byte[] FakeElf64SharedObject()
    {
        var bytes = new byte[64];
        bytes[0] = 0x7F; bytes[1] = (byte)'E'; bytes[2] = (byte)'L'; bytes[3] = (byte)'F';
        bytes[4] = 2;    // ELFCLASS64
        bytes[5] = 1;    // ELFDATA2LSB
        bytes[6] = 1;    // EV_CURRENT
        bytes[16] = 3;   // ET_DYN
        bytes[18] = 62;  // EM_X86_64
        return bytes;
    }

    private static void WriteRuntime(Backend backend, bool withLinuxFsrMarker)
    {
        var libs = Path.Combine(backend.HybridDirectory, "libs");
        Directory.CreateDirectory(libs);
        var payload = withLinuxFsrMarker
            ? "kyty_gpu_stub ASTROHYBRID_LINUX_FSR_UPSCALER_V1"
            : "kyty_gpu_stub FSR FG: not built in (KYTY_FFX_SDK_DIR)";
        File.WriteAllText(Path.Combine(libs, "kyty_gpu.so"), payload, Encoding.ASCII);
    }

    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("astrohybrid-fsr-test-");
        try
        {
            var backend = new Backend(root.FullName)
            {
                FsrDeviceOverride = Rdna4Device,
                FsrLoaderProbeOverride = _ => (true, null),
            };

            // 1. Public 1.2.41 kyty_gpu.so (without Linux FSR marker) must disable FSR even if .so files exist.
            WriteRuntime(backend, withLinuxFsrMarker: false);
            var buildFsr3 = Directory.CreateDirectory(Path.Combine(root.FullName, "Build", "fsr3"));
            File.WriteAllBytes(Path.Combine(buildFsr3.FullName, "libamd_fidelityfx_fsr3_vk.so"), FakeElf64SharedObject());
            var publicInspection = backend.InspectFsr();
            Assert(!publicInspection.RuntimeSupported, "1.2.41 runtime without Linux FSR marker must report RuntimeSupported=false");
            Assert(publicInspection.Fsr3.State == FsrProviderState.RuntimeUnsupported, "FSR 3.1 must report RuntimeUnsupported on 1.2.41 kyty_gpu.so");
            Assert(backend.InstalledFsr("fsr3") is null, "InstalledFsr must return null when runtime lacks Linux FSR support");
            Assert(publicInspection.BuildUpscaleNote("fsr3").Contains("kyty_gpu.so"), "User message must mention kyty_gpu.so when runtime lacks FSR");

            // 2. Candidate kyty_gpu.so discovers bundled Build/fsr3 even before setup creates Build/RunHybrid/fsr3.
            WriteRuntime(backend, withLinuxFsrMarker: true);
            var bundledInspection = backend.InspectFsr();
            Assert(bundledInspection.RuntimeSupported, "Candidate kyty_gpu.so with marker must report RuntimeSupported=true");
            Assert(bundledInspection.Fsr3.Ready, "Bundled Build/fsr3/libamd_fidelityfx_fsr3_vk.so must be ready");
            Assert(bundledInspection.Fsr3.DirectoryPath == buildFsr3.FullName, "Build/fsr3 must be discovered when Build/RunHybrid/fsr3 does not exist");
            Assert(backend.InstalledFsr("fsr3") == "fsr3", "InstalledFsr(fsr3) should succeed");
            Assert(!bundledInspection.Fsr4.Ready && bundledInspection.Fsr4.State == FsrProviderState.Missing, "Absent FSR 4 should be Missing");
            Assert(bundledInspection.FrameGenerationNote.Contains("separate", StringComparison.OrdinalIgnoreCase),
                "Frame Generation note must clearly separate FG from upscaling");

            // 3. Corrupt / empty / non-ELF provider library must be rejected with clear diagnostic.
            File.WriteAllText(Path.Combine(buildFsr3.FullName, "libamd_fidelityfx_fsr3_vk.so"), "");
            var emptyInspection = backend.InspectFsr();
            Assert(emptyInspection.Fsr3.State == FsrProviderState.InvalidLibrary, "0-byte provider must be rejected as InvalidLibrary");
            Assert(emptyInspection.BuildUpscaleNote("fsr3").Contains("Falling back"), "Invalid library note must explain fallback");

            File.WriteAllBytes(Path.Combine(buildFsr3.FullName, "libamd_fidelityfx_fsr3_vk.so"), Encoding.ASCII.GetBytes("MZ\x90\x00WindowsDLLNotELF123456"));
            var peInspection = backend.InspectFsr();
            Assert(peInspection.Fsr3.State == FsrProviderState.InvalidLibrary, "Windows PE DLL must be rejected as InvalidLibrary");

            // 4. Valid ELF that fails dlopen/dlsym probe must be rejected cleanly.
            File.WriteAllBytes(Path.Combine(buildFsr3.FullName, "libamd_fidelityfx_fsr3_vk.so"), FakeElf64SharedObject());
            backend.FsrLoaderProbeOverride = _ => (false, "missing FFX exports: ffxDispatch");
            var symInspection = backend.InspectFsr();
            Assert(symInspection.Fsr3.State == FsrProviderState.InvalidLibrary && symInspection.Fsr3.Message.Contains("ffxDispatch"),
                "Loader probe failure must surface exact diagnostic");
            backend.FsrLoaderProbeOverride = _ => (true, null);

            // 5. Build/RunHybrid/fsr3 takes precedence over Build/fsr3.
            var hybridFsr3 = Directory.CreateDirectory(Path.Combine(backend.HybridDirectory, "fsr3"));
            File.WriteAllBytes(Path.Combine(hybridFsr3.FullName, "libamd_fidelityfx_fsr3_vk.so"), FakeElf64SharedObject());
            var precInspection = backend.InspectFsr();
            Assert(precInspection.Fsr3.Ready && precInspection.Fsr3.DirectoryPath == hybridFsr3.FullName,
                "Build/RunHybrid/fsr3 must take precedence over Build/fsr3");

            // 6. Partial / misnamed FSR 4 (#393 user reports) must give actionable diagnostics.
            var hybridFsr4 = Directory.CreateDirectory(Path.Combine(backend.HybridDirectory, "fsr4"));
            var misnamed = Path.Combine(hybridFsr4.FullName, "amd_fidelityfx_upscaler_vk.so");
            File.WriteAllBytes(misnamed, FakeElf64SharedObject());
            var misnamedInspection = backend.InspectFsr();
            Assert(misnamedInspection.Fsr4.State == FsrProviderState.Incomplete, "Misnamed FSR 4 upscaler must be Incomplete");
            Assert(misnamedInspection.Fsr4.Message.Contains("amd_fidelityfx_upscaler_vk.so") &&
                   misnamedInspection.Fsr4.Message.Contains("libamd_fidelityfx_loader_vk.so") &&
                   misnamedInspection.Fsr4.Message.Contains("assets/"),
                "Misnamed FSR 4 message must identify prefix, loader, and assets/");

            File.Delete(misnamed);
            File.WriteAllBytes(Path.Combine(hybridFsr4.FullName, "libamd_fidelityfx_loader_vk.so"), FakeElf64SharedObject());
            File.WriteAllBytes(Path.Combine(hybridFsr4.FullName, "libamd_fidelityfx_upscaler_vk.so"), FakeElf64SharedObject());
            var noAssetsInspection = backend.InspectFsr();
            Assert(noAssetsInspection.Fsr4.State == FsrProviderState.Incomplete && noAssetsInspection.Fsr4.Message.Contains("assets/"),
                "FSR 4 without assets/ must be Incomplete");

            var assetsDir = Directory.CreateDirectory(Path.Combine(hybridFsr4.FullName, "assets"));
            File.WriteAllText(Path.Combine(assetsDir.FullName, "model.bin"), "weights");
            var fullRdna4 = backend.InspectFsr();
            Assert(fullRdna4.Fsr3.Ready && fullRdna4.Fsr4.Ready, "Both FSR 3.1 and FSR 4.1.2 should be ready on RDNA4");

            // 7. Device capability matrix: RDNA2 (e.g. Radeon 680M from #393) supports FSR 3.1, rejects FSR 4 with message.
            backend.FsrDeviceOverride = Rdna2Device;
            var rdna2Inspection = backend.InspectFsr();
            Assert(rdna2Inspection.Fsr3.Ready, "FSR 3.1 must remain ready on RDNA2 / 680M");
            Assert(rdna2Inspection.Fsr4.State == FsrProviderState.DeviceIncompatible, "FSR 4 must report DeviceIncompatible on RDNA2");
            Assert(rdna2Inspection.Fsr4.Message.Contains("VK_KHR_cooperative_matrix") &&
                   rdna2Inspection.Fsr4.Message.Contains("VK_EXT_shader_float8"),
                "Incompatible GPU message must name missing Vulkan extensions");
            Assert(backend.InstalledFsr("fsr3") == "fsr3" && backend.InstalledFsr("fsr4") is null,
                "InstalledFsr must allow fsr3 and block fsr4 on RDNA2");

            // 8. No Vulkan device: both FSR 3.1 and FSR 4.1.2 report DeviceIncompatible and fall back safely.
            backend.FsrDeviceOverride = VulkanDevices.DeviceCapabilities.Unavailable("No Vulkan ICD");
            var noVulkan = backend.InspectFsr();
            Assert(!noVulkan.Fsr3.Ready && noVulkan.Fsr3.State == FsrProviderState.DeviceIncompatible,
                "FSR 3.1 must report DeviceIncompatible when no Vulkan device exists");
            Assert(!noVulkan.Fsr4.Ready && noVulkan.Fsr4.State == FsrProviderState.DeviceIncompatible,
                "FSR 4 must report DeviceIncompatible when no Vulkan device exists");
            Assert(backend.InstalledFsr(null) is null && backend.InstalledFsr("") is null && backend.InstalledFsr("invalid") is null,
                "Unspecified or invalid FSR values must defer to game's own upscaler");
        }
        finally
        {
            root.Delete(recursive: true);
        }

        Console.WriteLine("FSR provider layout, runtime marker, device capability, and fallback checks passed.");
    }

    internal static async Task RunLinuxLaunchSeparationChecksAsync()
    {
        var root = Directory.CreateTempSubdirectory("astrohybrid-fsr-launch-");
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "Tools", "linux"));
            var backend = new Backend(root.FullName)
            {
                FsrDeviceOverride = Rdna2Device,
                FsrLoaderProbeOverride = _ => (true, null),
            };
            WriteRuntime(backend, withLinuxFsrMarker: true);
            File.WriteAllText(Path.Combine(backend.HybridDirectory, "AstroBot"), "");
            File.WriteAllText(Path.Combine(backend.HybridDirectory, "libs", "libAstroHybridHost.prx"), "");
            var buildFsr3 = Directory.CreateDirectory(Path.Combine(root.FullName, "Build", "fsr3"));
            File.WriteAllBytes(Path.Combine(buildFsr3.FullName, "libamd_fidelityfx_fsr3_vk.so"), FakeElf64SharedObject());

            File.WriteAllText(backend.Script, """
import sys
def get_env(name):
    for i in range(len(sys.argv) - 2):
        if sys.argv[i] == "--env" and sys.argv[i + 1] == name:
            return sys.argv[i + 2]
    return None
print(f"ENV:FSR={get_env('ASTROHYBRID_FSR')}|FSR3_PATH={get_env('ASTROHYBRID_FSR3_PATH')}|FSRFG={get_env('ASTROHYBRID_FSRFG')}|FSR_FG={get_env('ASTROHYBRID_FSR_FG')}", flush=True)
""");

            // Case A: FSR 3.1 enabled -> ASTROHYBRID_FSR=fsr3, path resolved to Build/fsr3, FG explicitly 0.
            var outA = await RunLaunchCaptureAsync(backend, new AppSettings { GamePath = root.FullName, DirectAudio = false, Fsr = "fsr3" });
            Assert(outA.Any(l => l.Contains($"ENV:FSR=fsr3|FSR3_PATH={buildFsr3.FullName}|FSRFG=0|FSR_FG=0")),
                "Launch with FSR 3.1 must pass ASTROHYBRID_FSR=fsr3, resolved path, and FG=0. Got: " + string.Join("; ", outA));

            // Case B: FSR 4 requested on RDNA2 / absent -> falls back to ASTROHYBRID_FSR=0, FG=0, and emits user message.
            var outB = await RunLaunchCaptureAsync(backend, new AppSettings { GamePath = root.FullName, DirectAudio = false, Fsr = "fsr4" });
            Assert(outB.Any(l => l.Contains("ENV:FSR=0|FSR3_PATH=None|FSRFG=0|FSR_FG=0")),
                "Unavailable FSR 4 must fall back to ASTROHYBRID_FSR=0 and FG=0. Got: " + string.Join("; ", outB));
            Assert(outB.Any(l => l.Contains("FSR (fsr4) unavailable") && l.Contains("Falling back")),
                "Unavailable FSR 4 launch must emit fallback message to user output. Got: " + string.Join("; ", outB));
        }
        finally
        {
            root.Delete(recursive: true);
        }

        Console.WriteLine("FSR Linux launch env separation and fallback checks passed.");
    }

    private static async Task<string[]> RunLaunchCaptureAsync(Backend backend, AppSettings settings)
    {
        var lines = new ConcurrentQueue<string>();
        var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnOutput(string line) => lines.Enqueue(line);
        void OnRunning(bool running) { if (!running) exited.TrySetResult(true); }
        backend.GameOutput += OnOutput;
        backend.GameRunningChanged += OnRunning;
        try
        {
            backend.StartGame(settings);
            await exited.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return lines.ToArray();
        }
        finally
        {
            backend.GameOutput -= OnOutput;
            backend.GameRunningChanged -= OnRunning;
        }
    }

    /// <summary>
    /// Live audit mode invoked by CI / smoke scripts on an extracted Linux package directory:
    /// prints real Vulkan GPU/driver probe, kyty_gpu.so capability, provider dlopen/dlsym state,
    /// effective Avalonia dropdown options, and fallback user messages.
    /// </summary>
    internal static int AuditInstall(string installRoot)
    {
        var root = Path.GetFullPath(installRoot);
        var backend = new Backend(root);
        var inspection = backend.InspectFsr();

        Console.WriteLine($"=== FSR LINUX AUDIT: {root} ===");
        Console.WriteLine($"RuntimeSupported: {inspection.RuntimeSupported}");
        Console.WriteLine($"RuntimeMessage:   {inspection.RuntimeMessage}");
        Console.WriteLine($"VulkanAvailable:  {inspection.Device.Available}");
        if (inspection.Device.Available)
        {
            Console.WriteLine($"VulkanDevice:     {inspection.Device.Name}");
            Console.WriteLine($"VulkanApiVersion: {inspection.Device.ApiVersion}");
            Console.WriteLine($"VulkanDriverRaw:  0x{inspection.Device.DriverVersion:x}");
            Console.WriteLine($"VulkanCompute:    {inspection.Device.HasComputeQueue}");
            Console.WriteLine($"VulkanExts:       derivatives={inspection.Device.HasComputeShaderDerivatives} coop_matrix={inspection.Device.HasCooperativeMatrix} float8={inspection.Device.HasShaderFloat8}");
            Console.WriteLine($"DeviceSupports:   fsr3={inspection.Device.SupportsFsr3} fsr4={inspection.Device.SupportsFsr4}");
        }
        else
        {
            Console.WriteLine($"VulkanError:      {inspection.Device.Error}");
        }
        Console.WriteLine($"FSR3:             state={inspection.Fsr3.State} ready={inspection.Fsr3.Ready} lib={inspection.Fsr3.LibraryPath ?? "(none)"} msg={inspection.Fsr3.Message}");
        Console.WriteLine($"FSR4:             state={inspection.Fsr4.State} ready={inspection.Fsr4.Ready} lib={inspection.Fsr4.LibraryPath ?? "(none)"} msg={inspection.Fsr4.Message}");
        Console.WriteLine($"DropdownEnabled:  {inspection.AnyUpscalerReady}");
        Console.WriteLine($"UpscaleNote(def): {inspection.BuildUpscaleNote("")}");
        Console.WriteLine($"UpscaleNote(f3):  {inspection.BuildUpscaleNote("fsr3")}");
        Console.WriteLine($"UpscaleNote(f4):  {inspection.BuildUpscaleNote("fsr4")}");
        Console.WriteLine($"FrameGenNote:     {inspection.FrameGenerationNote}");
        return 0;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
