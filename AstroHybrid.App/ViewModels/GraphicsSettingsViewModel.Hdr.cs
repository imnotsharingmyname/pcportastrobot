using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Input;
using AstroHybrid.App.Services;

namespace AstroHybrid.App.ViewModels
{
    // Graphics page, HDR card: native HDR output, the display's luminance and the PlayStation-style calibration.
    public partial class GraphicsSettingsViewModel
    {
        private HdrDisplayInfo? _hdrDisplay;
        private bool _hdrDisplayRead;
        private bool _hdrCalibrating;
        private string _hdrCalibrationNote = "";
        private ICommand? _calibrateHdrCommand;
        private ICommand? _resetHdrCommand;
        private ICommand? _refreshHdrCommand;

        private HdrDisplayInfo? HdrDisplayInfo
        {
            get
            {
                if (!_hdrDisplayRead)
                {
                    _hdrDisplay = HdrDisplay.Primary();
                    _hdrDisplayRead = true;
                }
                return _hdrDisplay;
            }
        }

        public string[] HdrModeLabels => HdrOptions.ModeLabels;

        public int HdrModeIndex
        {
            get => HdrOptions.ClampMode(_mainViewModel.Settings.HdrMode);
            set
            {
                var mode = HdrOptions.ClampMode(value);
                if (_mainViewModel.Settings.HdrMode == mode) return;
                _mainViewModel.Settings.HdrMode = mode;
                RaiseHdr();
            }
        }

        public bool HdrActive => HdrOptions.Requested(_mainViewModel.Settings.HdrMode, HdrDisplayInfo);
        public bool HdrControlsEnabled => HdrOptions.ClampMode(_mainViewModel.Settings.HdrMode) != HdrOptions.Off;
        public bool CanCalibrateHdr => HdrControlsEnabled && !_hdrCalibrating && HdrDisplayInfo?.HdrOn == true;

        public string HdrDisplayNote => HdrOptions.DisplaySummary(HdrDisplayInfo) + (HdrActive
            ? " The game outputs HDR10 on this display."
            : HdrControlsEnabled ? " The game stays in SDR." : " HDR is off: the game runs in SDR as before.");

        public IReadOnlyList<string> HdrWarnings => HdrOptions.Warnings(_mainViewModel.Settings.HdrMode, HdrDisplayInfo,
            HdrDisplay.AutoHdrForGame(GameExecutables()), IsNvidiaSelected());

        public bool HasHdrWarnings => HdrWarnings.Count > 0;

        public int HdrPeak
        {
            get => (int)Math.Round(HdrOptions.EffectivePeak(_mainViewModel.Settings.HdrPeak, HdrDisplayInfo));
            set
            {
                var peak = Math.Max(HdrOptions.MinPeak, Math.Min(HdrOptions.MaxPeak, value / 10 * 10));
                if (_mainViewModel.Settings.HdrPeak == peak) return;
                _mainViewModel.Settings.HdrPeak = peak;
                if (_mainViewModel.Settings.HdrFullFrame > peak) _mainViewModel.Settings.HdrFullFrame = peak;
                RaiseHdr();
            }
        }

        public string HdrPeakText => Nits(HdrPeak, _mainViewModel.Settings.HdrPeak <= 0);

        public int HdrFullFrame
        {
            get => (int)Math.Round(HdrOptions.EffectiveFullFrame(_mainViewModel.Settings.HdrFullFrame, _mainViewModel.Settings.HdrPeak, HdrDisplayInfo));
            set
            {
                var full = Math.Max(HdrOptions.MinFullFrame, Math.Min(HdrPeak, value / 10 * 10));
                if (_mainViewModel.Settings.HdrFullFrame == full) return;
                _mainViewModel.Settings.HdrFullFrame = full;
                RaiseHdr();
            }
        }

        public string HdrFullFrameText => Nits(HdrFullFrame, _mainViewModel.Settings.HdrFullFrame <= 0);

        public int HdrPaperWhite
        {
            get => HdrOptions.EffectivePaperWhite(_mainViewModel.Settings.HdrPaperWhite);
            set
            {
                var paper = HdrOptions.EffectivePaperWhite(value / 10 * 10);
                if (_mainViewModel.Settings.HdrPaperWhite == paper) return;
                _mainViewModel.Settings.HdrPaperWhite = paper;
                RaiseHdr();
            }
        }

        public string HdrPaperWhiteText => string.Format(CultureInfo.InvariantCulture, "{0} nits", HdrPaperWhite) +
            (HdrPaperWhite == HdrOptions.DefaultPaperWhite ? " (default)" : "") +
            (HdrPaperWhite >= HdrOptions.GameReferenceWhite ? " - the game's own brightness" : "");

        public double HdrBlack
        {
            get => HdrOptions.EffectiveBlack(_mainViewModel.Settings.HdrBlack, HdrDisplayInfo);
            set
            {
                var black = Math.Max(0.0, Math.Min(2.0, Math.Round(value, 2)));
                if (Math.Abs(_mainViewModel.Settings.HdrBlack - black) < 0.001) return;
                _mainViewModel.Settings.HdrBlack = black;
                RaiseHdr();
            }
        }

        public string HdrBlackText => string.Format(CultureInfo.InvariantCulture, "{0:0.00} nits", HdrBlack) +
            (_mainViewModel.Settings.HdrBlack < 0 ? " (display)" : "") + (HdrBlack <= 0 ? " - true black (OLED)" : "");

        public string HdrCalibrationNote
        {
            get => _hdrCalibrationNote;
            private set { _hdrCalibrationNote = value; OnPropertyChanged(); }
        }

        public ICommand CalibrateHdrCommand => _calibrateHdrCommand ??= new RelayCommand(() => _ = CalibrateHdrAsync(), () => CanCalibrateHdr);

        // Back to what Windows reports for the display (black 0 on OLED) and paper white 200.
        public ICommand ResetHdrCommand => _resetHdrCommand ??= new RelayCommand(() =>
        {
            _mainViewModel.Settings.HdrPeak = 0;
            _mainViewModel.Settings.HdrFullFrame = 0;
            _mainViewModel.Settings.HdrBlack = -1;
            _mainViewModel.Settings.HdrPaperWhite = HdrOptions.DefaultPaperWhite;
            HdrCalibrationNote = "Using the display's values.";
            RaiseHdr();
        });

        public ICommand RefreshHdrCommand => _refreshHdrCommand ??= new RelayCommand(() =>
        {
            _hdrDisplayRead = false;
            RaiseHdr();
        });

        private async Task CalibrateHdrAsync()
        {
            _hdrCalibrating = true;
            RaiseHdr();
            var resultPath = Path.Combine(Path.GetTempPath(), "astrohybrid-hdr-calibration-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                var settings = _mainViewModel.Settings;
                var arguments = string.Format(CultureInfo.InvariantCulture, "{0} \"{1}\" {2} {3} {4}", HdrCalibration.Argument,
                    resultPath, settings.HdrPeak, settings.HdrFullFrame, HdrPaperWhite);
                var exe = Assembly.GetExecutingAssembly().Location;
                var exitCode = await Task.Run(() =>
                {
                    using var process = Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = false });
                    if (process == null) return 3;
                    process.WaitForExit();
                    return process.ExitCode;
                });
                var result = exitCode == 0 && File.Exists(resultPath) ? HdrCalibrationResult.Parse(File.ReadAllText(resultPath)) : null;
                if (result != null)
                {
                    settings.HdrPeak = result.Peak;
                    settings.HdrFullFrame = result.FullFrame;
                    settings.HdrPaperWhite = result.PaperWhite;
                    HdrCalibrationNote = string.Format(CultureInfo.InvariantCulture,
                        "Calibrated: peak {0} nits, full screen {1} nits, paper white {2} nits.", result.Peak, result.FullFrame, result.PaperWhite);
                }
                else
                {
                    var error = File.Exists(resultPath + ".error") ? File.ReadAllText(resultPath + ".error").Split('\n')[0].Trim() : "";
                    HdrCalibrationNote = exitCode == 1 ? "Calibration cancelled: nothing changed."
                        : exitCode == 2 ? "Calibration needs Windows HDR on for the main display."
                        : "Calibration could not start" + (error.Length > 0 ? ": " + error : ".");
                }
            }
            catch (Exception ex)
            {
                HdrCalibrationNote = "Calibration could not start: " + ex.Message;
            }
            finally
            {
                TryDelete(resultPath);
                TryDelete(resultPath + ".error");
                _hdrCalibrating = false;
                _hdrDisplayRead = false;
                RaiseHdr();
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
        }

        private static string Nits(int value, bool fromDisplay) =>
            string.Format(CultureInfo.InvariantCulture, "{0} nits", value) + (fromDisplay ? " (display)" : "");

        private IEnumerable<string> GameExecutables()
        {
            var folder = Path.Combine(_mainViewModel.RootDirectory, "Build", "RunHybrid");
            try
            {
                return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.exe", SearchOption.TopDirectoryOnly) : Enumerable.Empty<string>();
            }
            catch (Exception)
            {
                return Enumerable.Empty<string>();
            }
        }

        private bool IsNvidiaSelected() =>
            (_mainViewModel.HardwareInfo?.SelectedGpu?.Vendor ?? "").IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0;

        private void RaiseHdr()
        {
            foreach (var name in new[] { nameof(HdrModeIndex), nameof(HdrActive), nameof(HdrControlsEnabled), nameof(CanCalibrateHdr),
                         nameof(HdrDisplayNote), nameof(HdrWarnings), nameof(HasHdrWarnings), nameof(HdrPeak), nameof(HdrPeakText),
                         nameof(HdrFullFrame), nameof(HdrFullFrameText), nameof(HdrPaperWhite), nameof(HdrPaperWhiteText),
                         nameof(HdrBlack), nameof(HdrBlackText) })
                OnPropertyChanged(name);
            CommandManager.InvalidateRequerySuggested();
            _mainViewModel.OnPropertyChanged(nameof(MainWindowViewModel.Settings));
        }
    }
}
