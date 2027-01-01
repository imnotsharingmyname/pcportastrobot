using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace AstroHybrid.App.Avalonia.Services;

/// <summary>
/// Enumerates the Vulkan physical devices so the adapter picker can offer the
/// same indices Kyty's renderer enumerates, and probes device extensions needed
/// by optional upscalers (FSR 3.1 / FSR 4.1.2). Uses the loader directly, so it
/// does not depend on vulkaninfo being installed.
/// </summary>
public static class VulkanDevices
{
    private const uint VulkanStructureTypeApplicationInfo = 0;
    private const uint VulkanStructureTypeInstanceCreateInfo = 1;
    private const uint VulkanApiVersion10 = 1u << 22;
    private const uint VulkanQueueComputeBit = 0x00000002;
    private const int ExtensionPropertiesSize = 260; // char[256] + uint32 specVersion
    private const int QueueFamilyPropertiesSize = 24;

    [StructLayout(LayoutKind.Explicit)]
    private struct VkApplicationInfo
    {
        [FieldOffset(0)] public uint SType;
        [FieldOffset(8)] public IntPtr PNext;
        [FieldOffset(16)] public IntPtr PApplicationName;
        [FieldOffset(24)] public uint ApplicationVersion;
        [FieldOffset(32)] public IntPtr PEngineName;
        [FieldOffset(40)] public uint EngineVersion;
        [FieldOffset(44)] public uint ApiVersion;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct VkInstanceCreateInfo
    {
        [FieldOffset(0)] public uint SType;
        [FieldOffset(8)] public IntPtr PNext;
        [FieldOffset(16)] public uint Flags;
        [FieldOffset(24)] public IntPtr PApplicationInfo;
        [FieldOffset(32)] public uint EnabledLayerCount;
        [FieldOffset(40)] public IntPtr PpEnabledLayerNames;
        [FieldOffset(48)] public uint EnabledExtensionCount;
        [FieldOffset(56)] public IntPtr PpEnabledExtensionNames;
    }

    [DllImport("libvulkan.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int vkCreateInstance(ref VkInstanceCreateInfo createInfo, IntPtr allocator, out IntPtr instance);

    [DllImport("libvulkan.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern void vkDestroyInstance(IntPtr instance, IntPtr allocator);

    [DllImport("libvulkan.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int vkEnumeratePhysicalDevices(IntPtr instance, ref uint count, IntPtr[]? devices);

    [DllImport("libvulkan.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern void vkGetPhysicalDeviceProperties(IntPtr device, IntPtr properties);

    [DllImport("libvulkan.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern void vkGetPhysicalDeviceQueueFamilyProperties(IntPtr device, ref uint count, IntPtr properties);

    [DllImport("libvulkan.so.1", CallingConvention = CallingConvention.Cdecl)]
    private static extern int vkEnumerateDeviceExtensionProperties(IntPtr device, IntPtr layerName, ref uint count, IntPtr properties);

    public sealed record Device(int Index, string Name, bool IsDiscrete);

    public sealed record DeviceCapabilities(
        bool Available,
        int Index,
        string Name,
        bool IsDiscrete,
        string ApiVersion,
        uint DriverVersion,
        bool HasComputeQueue,
        bool HasComputeShaderDerivatives,
        bool HasCooperativeMatrix,
        bool HasShaderFloat8,
        string? Error = null)
    {
        public bool SupportsFsr3 => Available && HasComputeQueue;
        public bool SupportsFsr4 => SupportsFsr3 && HasCooperativeMatrix && HasShaderFloat8;

        public static DeviceCapabilities Unavailable(string reason) =>
            new(false, -1, "", false, "", 0, false, false, false, false, reason);
    }

    /// <summary>
    /// Devices in the loader's enumeration order, which is the order Kyty uses
    /// for KYTY_GPU_INDEX. Returns an empty list when Vulkan cannot be reached.
    /// </summary>
    public static IReadOnlyList<Device> Enumerate()
    {
        var result = new List<Device>();
        WithInstance((instance, handles) =>
        {
            var buffer = Marshal.AllocHGlobal(1024);
            try
            {
                for (var index = 0; index < handles.Length; index++)
                {
                    Marshal.Copy(new byte[1024], 0, buffer, 1024);
                    vkGetPhysicalDeviceProperties(handles[index], buffer);

                    // VkPhysicalDeviceProperties: deviceType at 16, deviceName at 20 (256 bytes).
                    var type = Marshal.ReadInt32(buffer, 16);
                    var name = Marshal.PtrToStringAnsi(IntPtr.Add(buffer, 20)) ?? $"Device {index}";
                    result.Add(new Device(index, name.Trim(), type == 2));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        });

        return result;
    }

    /// <summary>
    /// Probes the selected Vulkan physical device (or the preferred discrete/first
    /// device when gpuIndex is negative) for FSR 3.1 and FSR 4.1.2 capabilities.
    /// </summary>
    public static DeviceCapabilities ProbeCapabilities(int gpuIndex = -1)
    {
        if (!OperatingSystem.IsLinux())
        {
            return DeviceCapabilities.Unavailable("Vulkan device probe is Linux-only.");
        }

        DeviceCapabilities? capabilities = null;
        string? error = null;

        WithInstance((_, handles) =>
        {
            if (handles.Length == 0)
            {
                error = "No Vulkan physical devices were reported by libvulkan.so.1.";
                return;
            }

            var buffer = Marshal.AllocHGlobal(1024);
            try
            {
                int chosen = -1;
                if (gpuIndex >= 0 && gpuIndex < handles.Length)
                {
                    chosen = gpuIndex;
                }
                else
                {
                    for (var i = 0; i < handles.Length; i++)
                    {
                        Marshal.Copy(new byte[1024], 0, buffer, 1024);
                        vkGetPhysicalDeviceProperties(handles[i], buffer);
                        if (Marshal.ReadInt32(buffer, 16) == 2) // VK_PHYSICAL_DEVICE_TYPE_DISCRETE_GPU
                        {
                            chosen = i;
                            break;
                        }
                    }
                    if (chosen < 0)
                    {
                        chosen = 0;
                    }
                }

                var device = handles[chosen];
                Marshal.Copy(new byte[1024], 0, buffer, 1024);
                vkGetPhysicalDeviceProperties(device, buffer);

                var apiRaw = (uint)Marshal.ReadInt32(buffer, 0);
                var driverRaw = (uint)Marshal.ReadInt32(buffer, 4);
                var type = Marshal.ReadInt32(buffer, 16);
                var name = (Marshal.PtrToStringAnsi(IntPtr.Add(buffer, 20)) ?? $"Device {chosen}").Trim();
                var apiVersion = $"{(apiRaw >> 22) & 0x7fu}.{(apiRaw >> 12) & 0x3ffu}.{apiRaw & 0xfffu}";

                var hasCompute = HasComputeQueueFamily(device);
                var extensions = EnumerateDeviceExtensions(device);
                capabilities = new DeviceCapabilities(
                    Available: true,
                    Index: chosen,
                    Name: name,
                    IsDiscrete: type == 2,
                    ApiVersion: apiVersion,
                    DriverVersion: driverRaw,
                    HasComputeQueue: hasCompute,
                    HasComputeShaderDerivatives: extensions.Contains("VK_KHR_compute_shader_derivatives"),
                    HasCooperativeMatrix: extensions.Contains("VK_KHR_cooperative_matrix"),
                    HasShaderFloat8: extensions.Contains("VK_EXT_shader_float8"));
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }, reason => error = reason);

        return capabilities ?? DeviceCapabilities.Unavailable(error ?? "No Vulkan device available.");
    }

    private static bool HasComputeQueueFamily(IntPtr physicalDevice)
    {
        uint count = 0;
        vkGetPhysicalDeviceQueueFamilyProperties(physicalDevice, ref count, IntPtr.Zero);
        if (count == 0)
        {
            return false;
        }

        var size = checked((int)count * QueueFamilyPropertiesSize);
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            vkGetPhysicalDeviceQueueFamilyProperties(physicalDevice, ref count, buffer);
            for (var i = 0; i < count; i++)
            {
                var flags = (uint)Marshal.ReadInt32(buffer, i * QueueFamilyPropertiesSize);
                if ((flags & VulkanQueueComputeBit) != 0)
                {
                    return true;
                }
            }
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static HashSet<string> EnumerateDeviceExtensions(IntPtr physicalDevice)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        uint count = 0;
        if (vkEnumerateDeviceExtensionProperties(physicalDevice, IntPtr.Zero, ref count, IntPtr.Zero) != 0 || count == 0)
        {
            return result;
        }

        var size = checked((int)count * ExtensionPropertiesSize);
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (vkEnumerateDeviceExtensionProperties(physicalDevice, IntPtr.Zero, ref count, buffer) != 0)
            {
                return result;
            }

            for (var i = 0; i < count; i++)
            {
                var name = Marshal.PtrToStringAnsi(IntPtr.Add(buffer, i * ExtensionPropertiesSize));
                if (!string.IsNullOrEmpty(name))
                {
                    result.Add(name);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return result;
    }

    private static void WithInstance(Action<IntPtr, IntPtr[]> callback, Action<string>? onError = null)
    {
        IntPtr instance = IntPtr.Zero;
        IntPtr namePtr = IntPtr.Zero;
        IntPtr enginePtr = IntPtr.Zero;

        try
        {
            namePtr = Marshal.StringToHGlobalAnsi("AstroHybrid");
            enginePtr = Marshal.StringToHGlobalAnsi("AstroHybrid");

            var application = new VkApplicationInfo
            {
                SType = VulkanStructureTypeApplicationInfo,
                PApplicationName = namePtr,
                ApplicationVersion = 1,
                PEngineName = enginePtr,
                EngineVersion = 1,
                ApiVersion = VulkanApiVersion10,
            };

            var createInfo = new VkInstanceCreateInfo
            {
                SType = VulkanStructureTypeInstanceCreateInfo,
            };

            var appHandle = Marshal.AllocHGlobal(Marshal.SizeOf<VkApplicationInfo>());
            try
            {
                Marshal.StructureToPtr(application, appHandle, false);
                createInfo.PApplicationInfo = appHandle;
                var status = vkCreateInstance(ref createInfo, IntPtr.Zero, out instance);
                if (status != 0 || instance == IntPtr.Zero)
                {
                    onError?.Invoke($"vkCreateInstance failed (code {status}).");
                    return;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(appHandle);
            }

            uint count = 0;
            if (vkEnumeratePhysicalDevices(instance, ref count, null) != 0 || count == 0)
            {
                onError?.Invoke("No Vulkan physical devices found.");
                return;
            }

            var handles = new IntPtr[count];
            if (vkEnumeratePhysicalDevices(instance, ref count, handles) != 0)
            {
                onError?.Invoke("vkEnumeratePhysicalDevices failed.");
                return;
            }

            callback(instance, handles);
        }
        catch (Exception ex)
        {
            onError?.Invoke($"Vulkan loader unavailable ({ex.GetType().Name}: {ex.Message}).");
        }
        finally
        {
            if (instance != IntPtr.Zero)
            {
                vkDestroyInstance(instance, IntPtr.Zero);
            }

            if (namePtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(namePtr);
            }

            if (enginePtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(enginePtr);
            }
        }
    }
}
