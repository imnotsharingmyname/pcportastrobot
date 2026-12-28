using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AstroHybrid.App.Models;
using AstroHybrid.App.Services;
using AstroHybrid.App.ViewModels;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class HdrOptionsTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "astrohybrid-hdr-" + Guid.NewGuid().ToString("N"));

        private static HdrDisplayInfo Oled(bool hdrOn) => new HdrDisplayInfo
        {
            DeviceName = @"\\.\DISPLAY2", IsPrimary = true, HdrOn = hdrOn,
            MaxLuminance = 1013, MaxFullFrameLuminance = 266, MinLuminance = 0.0001, Width = 3440, Height = 1440,
        };

        private Dictionary<string, string> Environment(AppSettings settings, HdrDisplayInfo? display)
        {
            var launcher = new LauncherService(_root) { HdrDisplayProbe = () => display };
            return launcher.BuildEnvironmentVariables(settings, null, "NVIDIA");
        }

        [Fact]
        public void HdrOffAndAutomaticWithoutWindowsHdrLeaveTheEnvironmentAsBefore()
        {
            var off = Environment(new AppSettings { HdrMode = HdrOptions.Off }, Oled(true));
            var automatic = Environment(new AppSettings { HdrMode = HdrOptions.Automatic, HdrPeak = 800 }, Oled(false));
            var noDisplay = Environment(new AppSettings { HdrMode = HdrOptions.Automatic }, null);

            Assert.DoesNotContain(off.Keys, k => k.StartsWith("KYTY_GPU_HDR", StringComparison.Ordinal));
            Assert.Equal(off.OrderBy(p => p.Key), automatic.OrderBy(p => p.Key));
            Assert.Equal(off.OrderBy(p => p.Key), noDisplay.OrderBy(p => p.Key));
        }

        [Fact]
        public void ANewInstallationKeepsHdrOffEvenWithWindowsHdrOn()
        {
            Assert.Equal(HdrOptions.Off, new AppSettings().HdrMode);
            Assert.DoesNotContain(Environment(new AppSettings(), Oled(true)).Keys, name => name.StartsWith("KYTY_GPU_HDR", StringComparison.Ordinal));
        }

        [Fact]
        public void AutomaticWithWindowsHdrUsesTheDisplayValues()
        {
            var env = Environment(new AppSettings { HdrMode = HdrOptions.Automatic }, Oled(true));

            Assert.Equal("auto", env["KYTY_GPU_HDR"]);
            Assert.Equal("200", env["KYTY_GPU_HDR_PAPER_WHITE"]);
            // Peak, full frame and black come from DXGI in the renderer itself.
            Assert.False(env.ContainsKey("KYTY_GPU_HDR_PEAK"));
            Assert.False(env.ContainsKey("KYTY_GPU_HDR_FULL_FRAME"));
            Assert.False(env.ContainsKey("KYTY_GPU_HDR_BLACK"));
        }

        [Fact]
        public void OnPassesTheCalibration()
        {
            var settings = new AppSettings { HdrMode = HdrOptions.On, HdrPeak = 950, HdrFullFrame = 250, HdrPaperWhite = 180, HdrBlack = 0 };
            var env = Environment(settings, Oled(false));

            Assert.Equal("on", env["KYTY_GPU_HDR"]);
            Assert.Equal("950", env["KYTY_GPU_HDR_PEAK"]);
            Assert.Equal("250", env["KYTY_GPU_HDR_FULL_FRAME"]);
            Assert.Equal("180", env["KYTY_GPU_HDR_PAPER_WHITE"]);
            Assert.Equal("0", env["KYTY_GPU_HDR_BLACK"]);
        }

        [Fact]
        public void HdrSettingsDoNotRepeatTheShaderPreparation()
        {
            var sdr = new Dictionary<string, string> { ["KYTY_UNIFORM_BUFFERS"] = "1" };
            var hdr = new Dictionary<string, string>(sdr);
            HdrOptions.ApplyEnvironment(hdr, HdrOptions.On, 950, 250, 180, 0.02, Oled(true));

            Assert.Equal(5, hdr.Keys.Count(k => k.StartsWith("KYTY_GPU_HDR", StringComparison.Ordinal)));
            Assert.Equal(ShaderPrep.SwitchDigest(sdr), ShaderPrep.SwitchDigest(hdr));
        }

        [Theory]
        [InlineData(HdrOptions.Automatic, true, true)]
        [InlineData(HdrOptions.Automatic, false, false)]
        [InlineData(HdrOptions.On, false, true)]
        [InlineData(HdrOptions.Off, true, false)]
        [InlineData(7, true, true)]
        public void RequestedFollowsTheModeAndWindowsHdr(int mode, bool hdrOn, bool expected)
        {
            Assert.Equal(expected, HdrOptions.Requested(mode, Oled(hdrOn)));
        }

        [Fact]
        public void DefaultsComeFromTheDisplay()
        {
            var display = Oled(true);
            Assert.Equal(1013, HdrOptions.EffectivePeak(0, display));
            Assert.Equal(266, HdrOptions.EffectiveFullFrame(0, 0, display));
            Assert.Equal(0.0, HdrOptions.EffectiveBlack(-1, display));
            Assert.Equal(200, HdrOptions.EffectivePaperWhite(0));
            Assert.Equal(1000, HdrOptions.EffectivePeak(0, null));
            Assert.Equal(4000, HdrOptions.EffectivePeak(9000, display));
            Assert.Equal(500, HdrOptions.EffectiveFullFrame(900, 500, display));
            Assert.Equal(0.05, HdrOptions.EffectiveBlack(-1, new HdrDisplayInfo { MinLuminance = 0.05 }), 6);
            Assert.Equal(80, HdrOptions.EffectivePaperWhite(10));
        }

        [Fact]
        public void WarningsCoverWindowsHdrAndDoubleHdr()
        {
            Assert.Empty(HdrOptions.Warnings(HdrOptions.Off, Oled(false), true, true));
            var off = HdrOptions.Warnings(HdrOptions.Automatic, Oled(false), true, true);
            Assert.Single(off);
            Assert.Contains("Windows HDR is off", off[0]);
            var on = HdrOptions.Warnings(HdrOptions.Automatic, Oled(true), true, true);
            Assert.Equal(2, on.Count);
            Assert.Contains(on, w => w.Contains("Auto HDR"));
            Assert.Contains(on, w => w.Contains("RTX HDR"));
            Assert.Empty(HdrOptions.Warnings(HdrOptions.Automatic, Oled(true), false, false));
        }

        [Theory]
        [InlineData(0.0, 0.0)]
        [InlineData(100.0, 0.508078)]
        [InlineData(203.0, 0.580690)]
        [InlineData(1000.0, 0.751827)]
        [InlineData(10000.0, 1.0)]
        public void PqMatchesSt2084(double nits, double code)
        {
            Assert.Equal(code, HdrOptions.PqFromNits(nits), 5);
            Assert.Equal(nits, HdrOptions.NitsFromPq(HdrOptions.PqFromNits(nits)), 3);
        }

        [Fact]
        public void PackedGreyIsOpaqueTenBitPq()
        {
            var texel = HdrOptions.PackPqGrey(100);
            var code = texel & 0x3FF;
            Assert.Equal(Math.Round(0.508078 * 1023), code);
            Assert.Equal(code, (texel >> 10) & 0x3FF);
            Assert.Equal(code, (texel >> 20) & 0x3FF);
            Assert.Equal(3u, texel >> 30);
        }

        [Theory]
        [InlineData("SwapEffectUpgradeEnable=1;AutoHDREnable=1;", true)]
        [InlineData("AutoHDREnable=0;", false)]
        [InlineData("AutoHDREnable=2097;", true)]
        [InlineData("SwapEffectUpgradeEnable=1;", null)]
        [InlineData("", null)]
        public void AutoHdrRegistryValues(string value, bool? expected)
        {
            Assert.Equal(expected, HdrDisplay.AutoHdrValue(value));
        }

        [Fact]
        public void CalibrationResultRoundTripsAndClamps()
        {
            var result = HdrCalibrationResult.Parse(new HdrCalibrationResult { Peak = 1010, FullFrame = 270, PaperWhite = 190 }.Serialize());
            Assert.NotNull(result);
            Assert.Equal(1010, result!.Peak);
            Assert.Equal(270, result.FullFrame);
            Assert.Equal(190, result.PaperWhite);

            var clamped = HdrCalibrationResult.Parse("peak=20000\nfullframe=30000\npaperwhite=5\n");
            Assert.Equal(HdrOptions.MaxPeak, clamped!.Peak);
            Assert.Equal(HdrOptions.MaxPeak, clamped.FullFrame);
            Assert.Equal(HdrOptions.MinPaperWhite, clamped.PaperWhite);
            Assert.Null(HdrCalibrationResult.Parse("peak=1000\n"));
        }

        [Fact]
        public void CalibrationScreensShowTheSymbolInsideTheChosenField()
        {
            const int width = 640, height = 360;
            var texels = new uint[width * height];
            var values = new HdrCalibrationResult { Peak = 1000, FullFrame = 260, PaperWhite = 200 };
            var black = HdrOptions.PackPqGrey(0);
            var symbol = HdrOptions.PackPqGrey(10000);
            var band = HdrCalibration.TextBandHeight(height);

            HdrCalibration.FillPattern(texels, width, height, 0, values);
            var size = (int)Math.Sqrt(0.10 * width * height);
            var top = (height - band - size) / 2;
            var cy = top + size / 2;
            Assert.Equal(black, texels[0]);
            Assert.Equal(symbol, texels[cy * width + width / 2]);
            Assert.Equal(HdrOptions.PackPqGrey(1000), texels[(top + 2) * width + (width - size) / 2 + 2]);

            HdrCalibration.FillPattern(texels, width, height, 1, values);
            Assert.Equal(HdrOptions.PackPqGrey(260), texels[0]);
            Assert.Equal(symbol, texels[((height - band) / 2) * width + width / 2]);
            Assert.Equal(black, texels[(height - 1) * width]);

            HdrCalibration.FillPattern(texels, width, height, 2, values);
            Assert.Contains(HdrOptions.PackPqGrey(200), texels);
            Assert.DoesNotContain(symbol, texels);
        }

        [Fact]
        public void EveryHdrBindingOfTheGraphicsPageExistsOnItsViewModel()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "AstroHybrid.App", "Views", "GraphicsSettingsView.xaml")))
                directory = directory.Parent;
            Assert.NotNull(directory);
            var xaml = File.ReadAllText(Path.Combine(directory!.FullName, "AstroHybrid.App", "Views", "GraphicsSettingsView.xaml"));
            var names = Regex.Matches(xaml, @"\{Binding\s+(?:Path=)?(?<name>\w*Hdr\w*)")
                .Cast<Match>().Select(m => m.Groups["name"].Value).Distinct().ToList();

            Assert.Contains("HdrModeIndex", names);
            Assert.Contains("CalibrateHdrCommand", names);
            foreach (var name in names)
                Assert.True(typeof(GraphicsSettingsViewModel).GetProperty(name) != null, name + " is bound but not on the view model");
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (Exception) { }
        }
    }
}
