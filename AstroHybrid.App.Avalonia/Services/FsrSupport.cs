using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace AstroHybrid.App.Avalonia.Services;

public enum FsrProviderState
{
    Ready,
    Missing,
    Incomplete,
    InvalidLibrary,
    RuntimeUnsupported,
    DeviceIncompatible,
}

public sealed record FsrProviderStatus(
    string Mode,
    string Label,
    FsrProviderState State,
    string? DirectoryPath,
    string? LibraryPath,
    string Message)
{
    public bool Ready => State == FsrProviderState.Ready;
}

public sealed record FsrInspection(
    bool RuntimeSupported,
    string RuntimeMessage,
    VulkanDevices.DeviceCapabilities Device,
    FsrProviderStatus Fsr3,
    FsrProviderStatus Fsr4,
    string FrameGenerationNote)
{
    public bool AnyUpscalerReady => Fsr3.Ready || Fsr4.Ready;

    public FsrProviderStatus? StatusFor(string? mode) => mode switch
    {
        "fsr3" => Fsr3,
        "fsr4" => Fsr4,
        _ => null,
    };

    public string BuildUpscaleNote(string? selectedMode)
    {
        if (!RuntimeSupported)
        {
            return RuntimeMessage;
        }

        if (selectedMode == "fsr3" && Fsr3.Ready)
        {
            return $"FSR 3.1 active ({DeviceSummary()}). Uses the game's dynamic render resolution; Frame Generation stays separate and off.";
        }

        if (selectedMode == "fsr4" && Fsr4.Ready)
        {
            return $"FSR 4.1.2 active ({DeviceSummary()}). Uses the game's dynamic render resolution; Frame Generation stays separate and off.";
        }

        if (AnyUpscalerReady)
        {
            var notes = new List<string>();
            if (Fsr3.Ready) notes.Add("FSR 3.1 ready");
            if (Fsr4.Ready) notes.Add("FSR 4.1.2 ready");
            else if (Fsr4.State is FsrProviderState.Incomplete or FsrProviderState.InvalidLibrary or FsrProviderState.DeviceIncompatible)
                notes.Add(Fsr4.Message);
            if (!Fsr3.Ready && Fsr3.State != FsrProviderState.Missing)
                notes.Add(Fsr3.Message);
            return $"{string.Join(". ", notes)} ({DeviceSummary()}). Upscaling is independent of Frame Generation.";
        }

        // Neither provider is ready: show the most actionable reason first.
        var prioritized = new[] { Fsr3, Fsr4 }
            .OrderBy(p => p.State switch
            {
                FsrProviderState.DeviceIncompatible => 0,
                FsrProviderState.InvalidLibrary => 1,
                FsrProviderState.Incomplete => 2,
                _ => 3,
            })
            .First();

        if (prioritized.State != FsrProviderState.Missing)
        {
            return $"{prioritized.Message} Falling back to the game's own temporal upscaler.";
        }

        return "No Linux FSR provider is installed (expected Build/fsr3/libamd_fidelityfx_fsr3_vk.so or Build/RunHybrid/fsr3/). Falling back to the game's own temporal upscaler; see Docs/LINUX.md.";
    }

    private string DeviceSummary() =>
        Device.Available ? $"{Device.Name}, Vulkan {Device.ApiVersion}" : "Vulkan device not probed";
}

/// <summary>
/// Audits Linux FSR upscaling availability across four independent layers:
/// 1) kyty_gpu.so runtime support, 2) Vulkan device capabilities,
/// 3) staged provider files under Build/RunHybrid/fsr* or Build/fsr*,
/// 4) ELF64 x86-64 shared object validation + dlopen/dlsym entry-point probe.
/// Frame Generation stays strictly decoupled and disabled on Linux.
/// </summary>
public static class FsrSupport
{
    public const string Fsr3Label = "FSR 3.1 - FidelityFX (Linux Vulkan)";
    public const string Fsr4Label = "FSR 4.1.2 - FidelityFX (experimental)";

    public const string FrameGenerationDisabledNote =
        "Frame Generation is separate from Upscaling and stays off on Linux: DLSS-G is Windows-only, and Linux FSR 3.1 FG is untested and can hang the GPU.";

    private const string Fsr3LibraryName = "libamd_fidelityfx_fsr3_vk.so";
    private const string Fsr4LoaderName = "libamd_fidelityfx_loader_vk.so";
    private const string Fsr4UpscalerName = "libamd_fidelityfx_upscaler_vk.so";
    private const string MisnamedFsr4UpscalerName = "amd_fidelityfx_upscaler_vk.so";

    private static readonly byte[] LinuxFsrMarkerV1 = Encoding.ASCII.GetBytes("ASTROHYBRID_LINUX_FSR_UPSCALER_V1");
    private static readonly byte[] LegacyFsr4Marker = Encoding.ASCII.GetBytes("ASTROHYBRID_FSR4");

    public delegate (bool Ok, string? Error) LibraryLoaderProbe(string libraryPath);

    public static FsrInspection Inspect(
        string rootDirectory,
        string hybridDirectory,
        int gpuIndex = -1,
        VulkanDevices.DeviceCapabilities? deviceOverride = null,
        LibraryLoaderProbe? loaderProbe = null)
    {
        var (runtimeSupported, runtimeMessage) = InspectRuntime(rootDirectory, hybridDirectory);
        var device = deviceOverride ?? VulkanDevices.ProbeCapabilities(gpuIndex);
        var probe = loaderProbe ?? DefaultLibraryProbe;

        var fsr3 = InspectFsr3(rootDirectory, hybridDirectory, runtimeSupported, runtimeMessage, device, probe);
        var fsr4 = InspectFsr4(rootDirectory, hybridDirectory, runtimeSupported, runtimeMessage, device, probe);

        return new FsrInspection(
            RuntimeSupported: runtimeSupported,
            RuntimeMessage: runtimeMessage,
            Device: device,
            Fsr3: fsr3,
            Fsr4: fsr4,
            FrameGenerationNote: FrameGenerationDisabledNote);
    }

    /// <summary>
    /// Checks whether kyty_gpu.so has Linux FSR upscaling compiled in.
    /// Public 1.2.41 Linux builds omitted optional/0004 and compiled fsr.inc with KYTY_FFX=0.
    /// </summary>
    public static (bool Supported, string Message) InspectRuntime(string rootDirectory, string hybridDirectory)
    {
        var candidates = new[]
        {
            Path.Combine(hybridDirectory, "libs", "kyty_gpu.so"),
            Path.Combine(rootDirectory, "Build", "kyty-gpu", "kyty_gpu.so"),
        };

        var existing = candidates.FirstOrDefault(File.Exists);
        if (existing is null)
        {
            return (false, "kyty_gpu.so was not found; run setup before enabling FSR upscaling.");
        }

        try
        {
            var info = new FileInfo(existing);
            if (info.Length == 0)
            {
                return (false, $"{Path.GetFileName(existing)} is empty; rebuild or reinstall the Linux runtime.");
            }

            if (ContainsMarker(existing, LinuxFsrMarkerV1) || ContainsMarker(existing, LegacyFsr4Marker))
            {
                return (true, "kyty_gpu.so supports Linux FSR upscaling.");
            }

            return (false, "This kyty_gpu.so build does not include Linux FSR upscaling support (built without Linux FSR patch). Update or rebuild kyty_gpu.so; falling back to the game's own temporal upscaler.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, $"Could not inspect kyty_gpu.so ({ex.Message}).");
        }
    }

    private static FsrProviderStatus InspectFsr3(
        string rootDirectory,
        string hybridDirectory,
        bool runtimeSupported,
        string runtimeMessage,
        VulkanDevices.DeviceCapabilities device,
        LibraryLoaderProbe loaderProbe)
    {
        var dirs = CandidateDirectories(rootDirectory, hybridDirectory, "fsr3");
        string? foundDir = null;
        string? foundLib = null;
        foreach (var dir in dirs)
        {
            var lib = Path.Combine(dir, Fsr3LibraryName);
            if (File.Exists(lib))
            {
                foundDir = dir;
                foundLib = lib;
                break;
            }
        }

        if (foundLib is null)
        {
            return new FsrProviderStatus("fsr3", Fsr3Label, FsrProviderState.Missing, null, null,
                $"FSR 3.1 provider ({Fsr3LibraryName}) is not installed under Build/RunHybrid/fsr3 or Build/fsr3.");
        }

        if (!runtimeSupported)
        {
            return new FsrProviderStatus("fsr3", Fsr3Label, FsrProviderState.RuntimeUnsupported, foundDir, foundLib,
                runtimeMessage);
        }

        var (elfOk, elfError) = ValidateElf64X64SharedObject(foundLib);
        if (!elfOk)
        {
            return new FsrProviderStatus("fsr3", Fsr3Label, FsrProviderState.InvalidLibrary, foundDir, foundLib,
                $"FSR 3.1 provider is invalid ({elfError}).");
        }

        var (loadOk, loadError) = loaderProbe(foundLib);
        if (!loadOk)
        {
            return new FsrProviderStatus("fsr3", Fsr3Label, FsrProviderState.InvalidLibrary, foundDir, foundLib,
                $"FSR 3.1 provider failed to load ({loadError}).");
        }

        if (!device.Available)
        {
            return new FsrProviderStatus("fsr3", Fsr3Label, FsrProviderState.DeviceIncompatible, foundDir, foundLib,
                $"No compatible Vulkan device detected for FSR 3.1 ({device.Error ?? "Vulkan unavailable"}).");
        }

        if (!device.SupportsFsr3)
        {
            return new FsrProviderStatus("fsr3", Fsr3Label, FsrProviderState.DeviceIncompatible, foundDir, foundLib,
                $"Selected Vulkan device ({device.Name}) lacks a compute queue required by FSR 3.1.");
        }

        return new FsrProviderStatus("fsr3", Fsr3Label, FsrProviderState.Ready, foundDir, foundLib,
            $"FSR 3.1 provider ready at {foundLib}.");
    }

    private static FsrProviderStatus InspectFsr4(
        string rootDirectory,
        string hybridDirectory,
        bool runtimeSupported,
        string runtimeMessage,
        VulkanDevices.DeviceCapabilities device,
        LibraryLoaderProbe loaderProbe)
    {
        var dirs = CandidateDirectories(rootDirectory, hybridDirectory, "fsr4");
        string? bestPartialDir = null;
        string? bestPartialReason = null;

        string? foundDir = null;
        string? foundLoader = null;
        string? foundUpscaler = null;

        foreach (var dir in dirs)
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            var loader = Path.Combine(dir, Fsr4LoaderName);
            var upscaler = Path.Combine(dir, Fsr4UpscalerName);
            var misnamed = Path.Combine(dir, MisnamedFsr4UpscalerName);
            var assets = Path.Combine(dir, "assets");

            bool hasLoader = File.Exists(loader);
            bool hasUpscaler = File.Exists(upscaler);
            bool hasMisnamed = File.Exists(misnamed);
            bool hasAssets = Directory.Exists(assets) && Directory.EnumerateFileSystemEntries(assets).Any();

            if (hasLoader && hasUpscaler && hasAssets)
            {
                foundDir = dir;
                foundLoader = loader;
                foundUpscaler = upscaler;
                break;
            }

            if (hasLoader || hasUpscaler || hasMisnamed || hasAssets)
            {
                bestPartialDir ??= dir;
                var missing = new List<string>();
                if (!hasLoader) missing.Add(Fsr4LoaderName);
                if (!hasUpscaler)
                {
                    missing.Add(hasMisnamed
                        ? $"{Fsr4UpscalerName} (found {MisnamedFsr4UpscalerName}; must keep the lib prefix)"
                        : Fsr4UpscalerName);
                }
                if (!hasAssets) missing.Add("assets/ directory");
                bestPartialReason ??= $"FSR 4.1.2 install in {dir} is incomplete: missing {string.Join(", ", missing)}.";
            }
        }

        if (foundLoader is null || foundUpscaler is null)
        {
            if (bestPartialReason is not null)
            {
                return new FsrProviderStatus("fsr4", Fsr4Label, FsrProviderState.Incomplete, bestPartialDir, null,
                    bestPartialReason);
            }

            return new FsrProviderStatus("fsr4", Fsr4Label, FsrProviderState.Missing, null, null,
                "Optional FSR 4.1.2 provider is not installed.");
        }

        if (!runtimeSupported)
        {
            return new FsrProviderStatus("fsr4", Fsr4Label, FsrProviderState.RuntimeUnsupported, foundDir, foundLoader,
                runtimeMessage);
        }

        var (loaderElfOk, loaderElfError) = ValidateElf64X64SharedObject(foundLoader);
        if (!loaderElfOk)
        {
            return new FsrProviderStatus("fsr4", Fsr4Label, FsrProviderState.InvalidLibrary, foundDir, foundLoader,
                $"FSR 4.1.2 loader is invalid ({loaderElfError}).");
        }

        var (upscalerElfOk, upscalerElfError) = ValidateElf64X64SharedObject(foundUpscaler);
        if (!upscalerElfOk)
        {
            return new FsrProviderStatus("fsr4", Fsr4Label, FsrProviderState.InvalidLibrary, foundDir, foundUpscaler,
                $"FSR 4.1.2 upscaler library is invalid ({upscalerElfError}).");
        }

        var (loadOk, loadError) = loaderProbe(foundLoader);
        if (!loadOk)
        {
            return new FsrProviderStatus("fsr4", Fsr4Label, FsrProviderState.InvalidLibrary, foundDir, foundLoader,
                $"FSR 4.1.2 loader failed to load ({loadError}).");
        }

        if (!device.Available)
        {
            return new FsrProviderStatus("fsr4", Fsr4Label, FsrProviderState.DeviceIncompatible, foundDir, foundLoader,
                $"No compatible Vulkan device detected for FSR 4.1.2 ({device.Error ?? "Vulkan unavailable"}).");
        }

        if (!device.SupportsFsr4)
        {
            var missingExts = new List<string>();
            if (!device.HasCooperativeMatrix) missingExts.Add("VK_KHR_cooperative_matrix");
            if (!device.HasShaderFloat8) missingExts.Add("VK_EXT_shader_float8");
            return new FsrProviderStatus("fsr4", Fsr4Label, FsrProviderState.DeviceIncompatible, foundDir, foundLoader,
                $"GPU ({device.Name}) lacks {string.Join(" and ", missingExts)} required by FSR 4.1.2; use FSR 3.1 instead.");
        }

        return new FsrProviderStatus("fsr4", Fsr4Label, FsrProviderState.Ready, foundDir, foundLoader,
            $"FSR 4.1.2 provider ready at {foundDir}.");
    }

    private static string[] CandidateDirectories(string rootDirectory, string hybridDirectory, string subdir) =>
    [
        Path.Combine(hybridDirectory, subdir),
        Path.Combine(rootDirectory, "Build", subdir),
    ];

    /// <summary>
    /// Validates the ELF64 x86-64 shared-object header (magic, 64-bit, little-endian, ET_DYN, EM_X86_64)
    /// so empty, truncated, Windows PE/DLL, or wrong-architecture files are rejected cleanly.
    /// </summary>
    public static (bool Ok, string? Error) ValidateElf64X64SharedObject(string path)
    {
        try
        {
            Span<byte> header = stackalloc byte[20];
            using var stream = File.OpenRead(path);
            if (stream.Read(header) < 20)
            {
                return (false, $"{Path.GetFileName(path)} is empty or truncated");
            }

            if (header[0] != 0x7F || header[1] != (byte)'E' || header[2] != (byte)'L' || header[3] != (byte)'F')
            {
                return (false, $"{Path.GetFileName(path)} is not an ELF shared library");
            }

            if (header[4] != 2 || header[5] != 1) // ELFCLASS64, ELFDATA2LSB
            {
                return (false, $"{Path.GetFileName(path)} is not a 64-bit little-endian ELF library");
            }

            ushort eType = (ushort)(header[16] | (header[17] << 8));
            ushort eMachine = (ushort)(header[18] | (header[19] << 8));
            if (eType != 3) // ET_DYN
            {
                return (false, $"{Path.GetFileName(path)} is not a shared object (ET_DYN)");
            }

            if (eMachine != 62) // EM_X86_64
            {
                return (false, $"{Path.GetFileName(path)} is not x86-64 (machine {eMachine})");
            }

            return (true, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, ex.Message);
        }
    }

    public static (bool Ok, string? Error) DefaultLibraryProbe(string libraryPath)
    {
        if (!OperatingSystem.IsLinux())
        {
            return (true, null);
        }

        if (!NativeLibrary.TryLoad(libraryPath, out var handle))
        {
            return (false, $"dlopen failed for {Path.GetFileName(libraryPath)} (missing dependency or incompatible ABI)");
        }

        try
        {
            var required = new[] { "ffxCreateContext", "ffxDestroyContext", "ffxDispatch" };
            var missing = required.Where(symbol => !NativeLibrary.TryGetExport(handle, symbol, out _)).ToArray();
            if (missing.Length > 0)
            {
                return (false, $"{Path.GetFileName(libraryPath)} is missing FFX exports: {string.Join(", ", missing)}");
            }
            return (true, null);
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    private static bool ContainsMarker(string path, byte[] marker)
    {
        const int chunkSize = 256 * 1024;
        var overlap = marker.Length - 1;
        var buffer = new byte[chunkSize + overlap];
        using var stream = File.OpenRead(path);
        int carry = 0;
        while (true)
        {
            int read = stream.Read(buffer, carry, chunkSize);
            if (read == 0)
            {
                return false;
            }

            var span = buffer.AsSpan(0, carry + read);
            if (span.IndexOf(marker) >= 0)
            {
                return true;
            }

            if (carry + read >= overlap)
            {
                buffer.AsSpan(carry + read - overlap, overlap).CopyTo(buffer);
                carry = overlap;
            }
            else
            {
                carry += read;
            }
        }
    }
}
