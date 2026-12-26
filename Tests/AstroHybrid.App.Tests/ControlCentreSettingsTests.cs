using System;
using System.IO;
using AstroHybrid.App.Models;
using AstroHybrid.App.Services;
using AstroHybrid.App.ViewModels;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public class ControlCentreSettingsTests
    {
        [Theory]
        [InlineData("F9", "F9")]
        [InlineData("Home", "Home")]
        [InlineData("", "F9")]
        [InlineData(null, "F9")]
        public void ConfiguredShortcutReachesNativeRuntime(string? key, string expected)
        {
            var root = Path.Combine(Path.GetTempPath(), "astro-shortcut-"+Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                var env = new LauncherService(root).BuildEnvironmentVariables(new AppSettings { ControlCentreKey=key! }, null, "NVIDIA");
                Assert.Equal(expected,env["ASTROHYBRID_CONTROL_CENTRE_KEY"]);
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root,true); }
        }
        [Theory]
        [InlineData(true, false, "Mailbox", "1")]
        [InlineData(true, true, "Fifo", "0")]
        [InlineData(false, true, "Immediate", "0")]
        public void StrictVsyncIsOptInAndOffRemainsImmediate(bool enabled, bool strict, string? expected, string freeFlips)
        {
            var root = Path.Combine(Path.GetTempPath(), "astro-vsync-"+Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                var env = new LauncherService(root).BuildEnvironmentVariables(new AppSettings { VSync=enabled, StrictVSync=strict }, null, "NVIDIA");
                env.TryGetValue("KYTY_GPU_PRESENT_MODE",out var actual);
                Assert.Equal(expected,actual);
                // Only the default VSync presents between ticks of Kyty's 60 Hz clock (0280).
                Assert.Equal(freeFlips,env["KYTY_MAILBOX_FREE_FLIPS"]);
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root,true); }
        }
        [Theory]
        [InlineData("touchpad", "touchpad")]
        [InlineData("BACK", "back")]
        [InlineData("invalid", "guide")]
        [InlineData(null, "guide")]
        public void AdditionalPadShortcutIsValidated(string? button,string expected)
        {
            var root=Path.Combine(Path.GetTempPath(),"astro-pad-shortcut-"+Guid.NewGuid().ToString("N"));
            try {
                Directory.CreateDirectory(root);
                var env=new LauncherService(root).BuildEnvironmentVariables(new AppSettings{ControlCentreButton=button!},null,"NVIDIA");
                Assert.Equal(expected,env["ASTROHYBRID_CONTROL_CENTRE_BUTTON"]);
            } finally {if(Directory.Exists(root))Directory.Delete(root,true);}
        }
        [Fact]
        public void DisabledGraphicsModesOverrideParentLauncherValues()
        {
            var root=Path.Combine(Path.GetTempPath(),"astro-graphics-off-"+Guid.NewGuid().ToString("N"));
            try {
                Directory.CreateDirectory(root);
                var env=new LauncherService(root).BuildEnvironmentVariables(new AppSettings{Upscale=0,FrameGenMode=0,FsrFrameGen=false,LowLatency=false,VSync=false},null,"NVIDIA");
                foreach(var key in new[]{"ASTROHYBRID_DLSSG","ASTROHYBRID_FSRFG","ASTROHYBRID_DLSS","ASTROHYBRID_FSR","ASTROHYBRID_XESS","ASTROHYBRID_LOW_LATENCY"})Assert.Equal("0",env[key]);
                Assert.Equal("Immediate",env["KYTY_GPU_PRESENT_MODE"]);
            } finally {if(Directory.Exists(root))Directory.Delete(root,true);}
        }

        [Fact]
        public void SelectingAdditionalPadButtonAndShortcutDoesNotRecurseOnPropertyRefresh()
        {
            var root = Path.Combine(Path.GetTempPath(), "astro-centre-combo-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var main = new MainWindowViewModel(root);
                var vm = new ControllerSettingsViewModel(main);

                // Option arrays must stay reference-stable across PropertyChanged(string.Empty)
                // so WPF ComboBox does not rebuild ItemsSource and re-apply SelectedIndex (#584).
                Assert.Same(vm.CentreButtonOptions, vm.CentreButtonOptions);
                Assert.Same(vm.CentreShortcutOptions, vm.CentreShortcutOptions);
                Assert.Same(vm.ControllerLabels, vm.ControllerLabels);
                Assert.Same(vm.PromptLabels, vm.PromptLabels);
                Assert.Same(vm.RumbleLabels, vm.RumbleLabels);
                Assert.Same(vm.TiltModeLabels, vm.TiltModeLabels);
                Assert.Same(vm.TiltStrengthLabels, vm.TiltStrengthLabels);
                Assert.Same(vm.TriggerStrengthLabels, vm.TriggerStrengthLabels);

                int notifications = 0;
                int depth = 0;
                vm.PropertyChanged += (_, e) =>
                {
                    notifications++;
                    if (string.IsNullOrEmpty(e.PropertyName))
                    {
                        depth++;
                        Assert.True(depth <= 2, "Re-entrant PropertyChanged loop detected on dropdown selection");
                        // Simulate WPF ComboBox refreshing its binding and re-writing SelectedIndex.
                        vm.CentreButtonIndex = vm.CentreButtonIndex;
                        vm.CentreShortcutIndex = vm.CentreShortcutIndex;
                        depth--;
                    }
                };

                string[] expectedButtons = { "touchpad", "back", "start", "guide" };
                int[] buttonIndices = { 1, 2, 3, 0 };
                for (int i = 0; i < buttonIndices.Length; i++)
                {
                    vm.CentreButtonIndex = buttonIndices[i];
                    Assert.Equal(expectedButtons[i], main.Settings.ControlCentreButton);
                    Assert.Equal(buttonIndices[i], vm.CentreButtonIndex);
                }

                string[] expectedShortcuts = { "Home", "F12", "Insert", "F9" };
                int[] shortcutIndices = { 1, 2, 3, 0 };
                for (int i = 0; i < shortcutIndices.Length; i++)
                {
                    vm.CentreShortcutIndex = shortcutIndices[i];
                    Assert.Equal(expectedShortcuts[i], main.Settings.ControlCentreKey);
                    Assert.Equal(shortcutIndices[i], vm.CentreShortcutIndex);
                }

                Assert.True(notifications > 0 && notifications < 100, $"Unexpected notification count: {notifications}");
            }
            finally
            {
                if (Directory.Exists(root)) try { Directory.Delete(root, true); } catch { }
            }
        }
    }
}
