using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AstroHybrid.App.Models;
using AstroHybrid.App.Services;
using AstroHybrid.App.ViewModels;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class ControllerSettingsViewModelTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "astrohybrid-controller-vm-" + Guid.NewGuid().ToString("N"));

        private async Task<MainWindowViewModel> CreateReadyMainViewModelAsync(AppSettings initialSettings)
        {
            initialSettings.AutoCheckUpdates = false;
            var manager = new SettingsManager(_root);
            manager.Save(initialSettings);

            var main = new MainWindowViewModel(_root);
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (main.IsLoading && DateTime.UtcNow < deadline)
            {
                await Task.Delay(20);
            }
            Assert.False(main.IsLoading);
            return main;
        }

        [Fact]
        public async Task CustomRumbleFlowPreservesEditorAcrossPresetMatchAndResetsOnPreset()
        {
            var main = await CreateReadyMainViewModelAsync(new AppSettings
            {
                Rumble = 2,
                RumblePercent = 70
            });
            var vm = new ControllerSettingsViewModel(main);
            var customIndex = vm.RumbleLabels.Length - 1;
            var changed = new List<string?>();
            vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            // Start at Medium (70%).
            Assert.Equal(5, vm.RumbleIndex);
            Assert.False(vm.IsCustomRumble);
            Assert.Equal(70, vm.RumbleCustomPercent);

            // 70% -> Custom...: unlocks editor while keeping 70%.
            changed.Clear();
            vm.RumbleIndex = customIndex;
            Assert.Equal(customIndex, vm.RumbleIndex);
            Assert.True(vm.IsCustomRumble);
            Assert.Equal(70, vm.RumbleCustomPercent);
            Assert.Contains(nameof(ControllerSettingsViewModel.RumbleIndex), changed);
            Assert.Contains(nameof(ControllerSettingsViewModel.IsCustomRumble), changed);

            // Custom -> 42%: stays Custom and persists 42%.
            vm.RumbleCustomPercent = 42;
            Assert.Equal(customIndex, vm.RumbleIndex);
            Assert.True(vm.IsCustomRumble);
            Assert.Equal(42, vm.RumbleCustomPercent);
            Assert.Equal(42, main.Settings.RumblePercent);
            Assert.Equal(42, new SettingsManager(_root).Load().EffectiveRumblePercent);

            // 42% -> 40% (matches Light preset): stays Custom and keeps editor enabled.
            vm.RumbleCustomPercent = 40;
            Assert.Equal(customIndex, vm.RumbleIndex);
            Assert.True(vm.IsCustomRumble);
            Assert.Equal(40, vm.RumbleCustomPercent);
            Assert.Equal(40, main.Settings.RumblePercent);
            Assert.Equal(40, new SettingsManager(_root).Load().EffectiveRumblePercent);

            // 40% -> Off: applies preset, exits Custom, disables editor, and persists 0%.
            vm.RumbleIndex = 0;
            Assert.Equal(0, vm.RumbleIndex);
            Assert.False(vm.IsCustomRumble);
            Assert.Equal(0, vm.RumbleCustomPercent);
            Assert.Equal(0, main.Settings.RumblePercent);
            Assert.Equal(0, main.Settings.Rumble);
            Assert.Equal(0, new SettingsManager(_root).Load().EffectiveRumblePercent);
        }

        [Fact]
        public async Task SelectingSamePercentPresetExitsCustomModeAndRangeClampsZeroToTwoHundred()
        {
            var main = await CreateReadyMainViewModelAsync(new AppSettings
            {
                Rumble = 2,
                RumblePercent = 70
            });
            var vm = new ControllerSettingsViewModel(main);
            var customIndex = vm.RumbleLabels.Length - 1;
            var changed = new List<string?>();
            vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            // Enter Custom from 70%, then pick Medium (70%) again -> exits Custom even though percent did not change.
            vm.RumbleIndex = customIndex;
            Assert.True(vm.IsCustomRumble);

            changed.Clear();
            vm.RumbleIndex = 5;
            Assert.Equal(5, vm.RumbleIndex);
            Assert.False(vm.IsCustomRumble);
            Assert.Equal(70, vm.RumbleCustomPercent);
            Assert.Contains(nameof(ControllerSettingsViewModel.RumbleIndex), changed);
            Assert.Contains(nameof(ControllerSettingsViewModel.IsCustomRumble), changed);

            // Range clamping 0..200 while staying in Custom mode.
            vm.RumbleIndex = customIndex;
            vm.RumbleCustomPercent = 250;
            Assert.Equal(customIndex, vm.RumbleIndex);
            Assert.True(vm.IsCustomRumble);
            Assert.Equal(200, vm.RumbleCustomPercent);
            Assert.Equal(200, new SettingsManager(_root).Load().EffectiveRumblePercent);

            // Repeated out-of-range input still notifies UI to snap back to 200.
            changed.Clear();
            vm.RumbleCustomPercent = 300;
            Assert.Equal(200, vm.RumbleCustomPercent);
            Assert.True(vm.IsCustomRumble);
            Assert.Contains(nameof(ControllerSettingsViewModel.RumbleCustomPercent), changed);

            // Negative value clamps to 0 while remaining in Custom mode.
            vm.RumbleCustomPercent = -10;
            Assert.Equal(customIndex, vm.RumbleIndex);
            Assert.True(vm.IsCustomRumble);
            Assert.Equal(0, vm.RumbleCustomPercent);
            Assert.Equal(0, new SettingsManager(_root).Load().EffectiveRumblePercent);

            // Picking a preset afterwards applies its value and exits Custom mode.
            vm.RumbleIndex = 4;
            Assert.Equal(4, vm.RumbleIndex);
            Assert.False(vm.IsCustomRumble);
            Assert.Equal(40, vm.RumbleCustomPercent);
            Assert.Equal(40, new SettingsManager(_root).Load().EffectiveRumblePercent);
        }

        [Fact]
        public async Task LoadedCustomPercentStaysInCustomModeWhenEditedToPreset()
        {
            var main = await CreateReadyMainViewModelAsync(new AppSettings
            {
                Rumble = 1,
                RumblePercent = 42
            });
            var vm = new ControllerSettingsViewModel(main);
            var customIndex = vm.RumbleLabels.Length - 1;

            Assert.Equal(customIndex, vm.RumbleIndex);
            Assert.True(vm.IsCustomRumble);
            Assert.Equal(42, vm.RumbleCustomPercent);

            vm.RumbleCustomPercent = 40;
            Assert.Equal(customIndex, vm.RumbleIndex);
            Assert.True(vm.IsCustomRumble);
            Assert.Equal(40, vm.RumbleCustomPercent);

            vm.RumbleIndex = 4;
            Assert.Equal(4, vm.RumbleIndex);
            Assert.False(vm.IsCustomRumble);
            Assert.Equal(40, vm.RumbleCustomPercent);
        }

        [Fact]
        public void TiltSettingsForwardStrengthToggleAndInvertEvenWhenPhysicalMotionIsOff()
        {
            Directory.CreateDirectory(_root);
            var env = new LauncherService(_root).BuildEnvironmentVariables(new AppSettings
            {
                MotionControls = false,
                TiltToggle = true,
                TiltStrength = 150,
                TiltInvertX = true,
                TiltInvertY = true,
            }, null, "NVIDIA");

            Assert.Equal("0", env["ASTROHYBRID_PAD_MOTION"]);
            Assert.Equal("1", env["ASTROHYBRID_TILT_TOGGLE"]);
            Assert.Equal("150", env["ASTROHYBRID_TILT_STRENGTH"]);
            Assert.Equal("1", env["ASTROHYBRID_TILT_INVERT_X"]);
            Assert.Equal("1", env["ASTROHYBRID_TILT_INVERT_Y"]);
        }

        public void Dispose()
        {
            if (Directory.Exists(_root))
            {
                try { Directory.Delete(_root, true); } catch { }
            }
        }
    }
}
