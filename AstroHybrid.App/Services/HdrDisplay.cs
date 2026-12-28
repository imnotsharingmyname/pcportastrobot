using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AstroHybrid.App.Services
{
    // Reads the displays' HDR state and luminance with DXGI (IDXGIOutput6::GetDesc1), the values Windows HDR
    // Calibration also updates. The game opens on the primary display, so that is the one HDR decisions use.
    public static class HdrDisplay
    {
        public static HdrDisplayInfo? Primary()
        {
            try
            {
                foreach (var display in Query())
                {
                    if (display.IsPrimary) return display;
                }
            }
            catch (Exception)
            {
                // No DXGI 1.6 (older Windows) or no output: HDR stays unavailable, SDR as before.
            }
            return null;
        }

        public static IReadOnlyList<HdrDisplayInfo> Query()
        {
            var result = new List<HdrDisplayInfo>();
            var iid = typeof(IDXGIFactory1).GUID;
            if (CreateDXGIFactory1(ref iid, out var factoryObject) != 0 || factoryObject == null) return result;
            var factory = (IDXGIFactory1)factoryObject;
            try
            {
                for (uint a = 0; factory.EnumAdapters1(a, out var adapter) == 0; a++)
                {
                    try
                    {
                        for (uint o = 0; adapter.EnumOutputs(o, out var output) == 0; o++)
                        {
                            try
                            {
                                if (output is IDXGIOutput6 output6 && output6.GetDesc1(out var desc) == 0 && desc.AttachedToDesktop != 0)
                                {
                                    result.Add(new HdrDisplayInfo
                                    {
                                        DeviceName = desc.DeviceName ?? "",
                                        IsPrimary = desc.Left == 0 && desc.Top == 0,
                                        HdrOn = desc.ColorSpace == DxgiColorSpaceRgbFullG2084NoneP2020,
                                        MaxLuminance = desc.MaxLuminance,
                                        MinLuminance = desc.MinLuminance,
                                        MaxFullFrameLuminance = desc.MaxFullFrameLuminance,
                                        Left = desc.Left,
                                        Top = desc.Top,
                                        Width = desc.Right - desc.Left,
                                        Height = desc.Bottom - desc.Top,
                                    });
                                }
                            }
                            finally
                            {
                                Marshal.ReleaseComObject(output);
                            }
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(adapter);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(factory);
            }
            return result;
        }

        // Windows Auto HDR for the game's executables: the global switch in DirectXUserGlobalSettings and a
        // per-application override under UserGpuPreferences ("AutoHDREnable=..." in both). Auto HDR only
        // converts DirectX 11/12 SDR swapchains, but the launcher warns before it could stack on native HDR.
        public static bool AutoHdrForGame(IEnumerable<string> executablePaths)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
                if (key == null) return false;
                foreach (var path in executablePaths)
                {
                    var own = AutoHdrValue(key.GetValue(path) as string);
                    if (own.HasValue) return own.Value;
                }
                return AutoHdrValue(key.GetValue("DirectXUserGlobalSettings") as string) ?? false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // "AutoHDREnable=<n>;" with any nonzero n (Windows has written 1 and larger flag values) means on.
        internal static bool? AutoHdrValue(string? settings)
        {
            if (string.IsNullOrEmpty(settings)) return null;
            foreach (var part in settings!.Split(';'))
            {
                var pair = part.Split('=');
                if (pair.Length == 2 && pair[0].Trim().Equals("AutoHDREnable", StringComparison.OrdinalIgnoreCase))
                    return long.TryParse(pair[1].Trim(), out var value) ? value != 0 : (bool?)null;
            }
            return null;
        }

        private const int DxgiColorSpaceRgbFullG2084NoneP2020 = 12;

        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object factory);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DxgiOutputDesc1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            public int Left, Top, Right, Bottom;
            public int AttachedToDesktop;
            public int Rotation;
            public IntPtr Monitor;
            public uint BitsPerColor;
            public int ColorSpace;
            public float RedX, RedY, GreenX, GreenY, BlueX, BlueY, WhiteX, WhiteY;
            public float MinLuminance;
            public float MaxLuminance;
            public float MaxFullFrameLuminance;
        }

        // Vtable order of dxgi.h; only the methods called have real signatures.
        [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIFactory1
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain();
            void CreateSoftwareAdapter();
            [PreserveSig] int EnumAdapters1(uint index, out IDXGIAdapter1 adapter);
        }

        [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIAdapter1
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            [PreserveSig] int EnumOutputs(uint index, [MarshalAs(UnmanagedType.IUnknown)] out object output);
        }

        [ComImport, Guid("068346e8-aaec-4b84-add7-137f513f77a1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIOutput6
        {
            // IDXGIObject
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            // IDXGIOutput
            void GetDesc(); void GetDisplayModeList(); void FindClosestMatchingMode(); void WaitForVBlank();
            void TakeOwnership(); void ReleaseOwnership(); void GetGammaControlCapabilities(); void SetGammaControl();
            void GetGammaControl(); void SetDisplaySurface(); void GetDisplaySurfaceData(); void GetFrameStatistics();
            // IDXGIOutput1
            void GetDisplayModeList1(); void FindClosestMatchingMode1(); void GetDisplaySurfaceData1(); void DuplicateOutput();
            // IDXGIOutput2, 3, 4, 5
            void SupportsOverlays(); void CheckOverlaySupport(); void CheckOverlayColorSpaceSupport(); void DuplicateOutput1();
            // IDXGIOutput6
            [PreserveSig] int GetDesc1(out DxgiOutputDesc1 desc);
        }
    }
}
