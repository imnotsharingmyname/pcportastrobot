using System;
using System.Reflection;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class ControllerDetectorTests
    {
        [Fact]
        public void LegacyProbeFailureDoesNotTerminateTheLauncher()
        {
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                "/d /c exit -1073741819");
            Assert.Empty(ControllerDetector.ReadLegacyProbe(start, 3000));
        }

        [Fact]
        public void LegacyProbeTimeoutIsBounded()
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 10 127.0.0.1");
            var timer = Stopwatch.StartNew();
            Assert.Empty(ControllerDetector.ReadLegacyProbe(start, 100));
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(3));
        }

        [Fact]
        public void LegacyProbeAcceptsControllerMetadataAndRejectsBrokenOutput()
        {
            var cmd = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            var valid = new ProcessStartInfo(cmd,
                "/d /c echo [{\"Name\":\"Legacy joystick\",\"Type\":\"Generic\",\"IsConnected\":true}]");
            var controllers = ControllerDetector.ReadLegacyProbe(valid, 3000);
            Assert.Single(controllers);
            Assert.Equal("Legacy joystick", controllers[0].Name);
            Assert.Equal("Generic", controllers[0].Type);
            Assert.Empty(ControllerDetector.ReadLegacyProbe(new ProcessStartInfo(cmd, "/d /c echo invalid-json"), 3000));
        }

        [Fact]
        public void WinMmCapabilitiesUseNativeLayoutAndPointerSizedId()
        {
            var detector = typeof(ControllerDetector);
            var caps = detector.GetNestedType("JOYCAPSW", BindingFlags.NonPublic)!;
            Assert.Equal(728, Marshal.SizeOf(caps));
            Assert.Equal(4, Marshal.OffsetOf(caps, "szPname").ToInt32());
            Assert.Equal(144, Marshal.OffsetOf(caps, "szRegKey").ToInt32());
            Assert.Equal(208, Marshal.OffsetOf(caps, "szOEMVxD").ToInt32());
            var method = detector.GetMethod("joyGetDevCapsW", BindingFlags.NonPublic | BindingFlags.Static)!;
            Assert.Equal(typeof(UIntPtr), method.GetParameters()[0].ParameterType);
            Assert.Equal(typeof(IntPtr), method.GetParameters()[1].ParameterType);
        }
    }
}
