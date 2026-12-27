using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Diagnostics;
using AstroHybrid.App.Models;
using AstroHybrid.App.Services;

namespace AstroHybrid.App.ViewModels
{
    public enum LauncherPage
    {
        Home,
        GraphicsSettings,
        ControllerSettings,
        CheatsSettings,
        Trophies,
        AdvancedSettings,
        Installation
    }

    public class MainWindowViewModel : ViewModelBase
    {
        private readonly SettingsManager _settingsManager;
        private readonly InstallationManager _installationManager;
        private readonly HardwareDetector _hardwareDetector;
        private readonly ControllerDetector _controllerDetector;
        private readonly LauncherService _launcherService;
        private readonly string _rootDirectory;

        public SettingsManager SettingsManager => _settingsManager;

        private LauncherPage _currentPage = LauncherPage.Home;
        private AppSettings _settings = new();
        private InstallationState? _installationState;
        private HardwareInfo? _hardwareInfo;
        private ObservableCollection<ControllerInfo> _controllers = new();
        private ControllerInfo? _selectedController;
        private bool _isLaunching;
        private bool _isLoading;
        private string _statusMessage = "";

        // Update service
        private UpdateService? _updateService;
        private UpdateState _updateState = new();
        private bool _showUpdateNotification = false;

        public static MainWindowViewModel? Current { get; private set; }

        // The game folder (the one with Run-AstroHybrid.bat).
        public string RootDirectory => _rootDirectory;
        internal bool XessRuntimeInstalled => LauncherService.XessFolder(_rootDirectory) != null;
        internal int EffectiveUpscale => Settings.Upscale == 3 && !XessRuntimeInstalled ? 0 : Settings.Upscale;

        public MainWindowViewModel(string rootDirectory)
        {
            Current = this;
            _rootDirectory = rootDirectory;
            _settingsManager = new SettingsManager(rootDirectory);
            _installationManager = new InstallationManager(rootDirectory, _settingsManager);
            _hardwareDetector = new HardwareDetector();
            _controllerDetector = new ControllerDetector();
            _launcherService = new LauncherService(rootDirectory);
            _updateService = new UpdateService(rootDirectory, _settingsManager);

            _installationManager.StatusChanged += msg => StatusMessage = msg;
            _installationManager.ProgressChanged += pct => { /* could show progress */ };

            _updateService.StateChanged += OnUpdateStateChanged;
            _updateService.DownloadProgressChanged += (progress, status) =>
            {
                UpdateState.DownloadProgress = progress;
                UpdateState.DownloadStatus = status;
                OnPropertyChanged(nameof(UpdateState));
            };
            _updateService.StatusChanged += msg => StatusMessage = msg;

            NavigateCommand = new RelayCommand<LauncherPage>(page => CurrentPage = page);
            LaunchGameCommand = new RelayCommand(async () => await LaunchGameAsync(), () => !IsLaunching && !IsBuildChangeActive);
            ApplyBestSettingsCommand = new RelayCommand(ApplyBestSettings);
            OpenSupportCommand = new RelayCommand(() => OpenLink(SupportUrl));
            OpenContributeCommand = new RelayCommand(() => OpenLink(ContributeUrl));
            RefreshControllersCommand = new RelayCommand(RefreshControllers);
            RepairInstallationCommand = new RelayCommand(async () => await RepairInstallationAsync());
            RebuildInstallationCommand = new RelayCommand(async () => await RebuildInstallationAsync());
            OpenInstallFolderCommand = new RelayCommand(() => _installationManager.OpenInstallFolder());
            OpenLogFolderCommand = new RelayCommand(() => _installationManager.OpenLogFolder());
            ExportSupportLogsCommand = new RelayCommand(ExportSupportLogs);
            ChangeInstallLocationCommand = new RelayCommand(async () => await ChangeInstallLocationAsync());
            UninstallCommand = new RelayCommand(async () => await UninstallAsync());

            // Update commands
            CheckForUpdatesCommand = new RelayCommand(async () => await CheckForUpdatesAsync(true));
             DownloadUpdateCommand = new RelayCommand(async () => await DownloadAndInstallUpdateAsync(), () => HasUpdateAction && !UpdateState.IsDownloading && !UpdateState.IsInstalling);
            IgnoreUpdateCommand = new RelayCommand(IgnoreUpdate);
            DismissUpdateNotificationCommand = new RelayCommand(() => ShowUpdateNotification = false);
            DismissExternalStutterAdvisoryCommand = new RelayCommand(() =>
            {
                _externalStutterAdvisoryDismissed = true;
                OnPropertyChanged(nameof(HasExternalStutterAdvisory));
            });
            RestartToUpdateCommand = new RelayCommand(async () => await RestartToUpdateAsync(), () => UpdateState.IsReadyToRestart);
            LoadReleaseHistoryCommand = new RelayCommand(async () => await LoadReleaseHistoryAsync());
            InstallSelectedReleaseCommand = new RelayCommand(async () => await InstallSelectedReleaseAsync());

            _ = InitializeAsync();
        }

        public override void OnPropertyChanged(string? propertyName = null)
        {
            base.OnPropertyChanged(propertyName);
            if (propertyName == nameof(Settings) && !IsLoading && _settingsManager != null)
            {
                try { _settingsManager.Save(Settings); } catch { }
            }
        }

        public LauncherPage CurrentPage
        {
            get => _currentPage;
            set => SetProperty(ref _currentPage, value);
        }

        public AppSettings Settings
        {
            get => _settings;
            set => SetProperty(ref _settings, value);
        }

        public InstallationState? InstallationState
        {
            get => _installationState;
            set
            {
                if (SetProperty(ref _installationState, value))
                    _ = RefreshHeroImageAsync();
            }
        }

        private System.Windows.Media.ImageSource? _heroImage;
        private bool _heroLoaded;

        /// <summary>Key art from the player's own dump (sce_sys/pic0.png), shown behind the launcher. Null when none is found.</summary>
        public System.Windows.Media.ImageSource? HeroImage
        {
            get => _heroImage;
            private set => SetProperty(ref _heroImage, value);
        }

        private async Task RefreshHeroImageAsync()
        {
            if (_heroLoaded) return;
            var roots = new[]
            {
                _settings?.GameDumpPath,
                _installationState?.GameDumpPath,
                _installationState?.InstallPath == null ? null : Path.Combine(_installationState.InstallPath, "app0"),
                Path.Combine(_rootDirectory, "Build", "RunHybrid", "app0"),
            };
            var image = await Task.Run(() =>
            {
                // Backfill missing sce_sys artwork/trophies for existing .pkg installs (#555).
                GameSource.EnsurePackageMetadata(_rootDirectory, PackageReader.ToolPath(_rootDirectory));
                foreach (var root in roots)
                {
                    if (string.IsNullOrEmpty(root)) continue;
                    foreach (var name in new[] { "pic0.png", "pic1.png", "pic2.png" })
                    {
                        try
                        {
                            var file = Path.Combine(root, "sce_sys", name);
                            if (!File.Exists(file)) continue;
                            // Decode once at window size: a 4K PNG then costs ~6 MB instead of ~33 MB.
                            var bmp = new System.Windows.Media.Imaging.BitmapImage();
                            bmp.BeginInit();
                            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                            bmp.DecodePixelWidth = 1600;
                            bmp.UriSource = new Uri(file, UriKind.Absolute);
                            bmp.EndInit();
                            bmp.Freeze();
                            return (System.Windows.Media.ImageSource)bmp;
                        }
                        catch { }
                    }
                }
                // Fallback: read artwork directly from a configured .pkg/image if not yet extracted.
                var pkg = GameSetup.ReadApp0Image(Path.Combine(_rootDirectory, "Build", "RunHybrid"))
                          ?? (GameSource.IsImage(_settings?.GameDumpPath) ? _settings?.GameDumpPath?.Trim().Trim('"') : null);
                var tool = PackageReader.ToolPath(_rootDirectory);
                if (!string.IsNullOrWhiteSpace(pkg) && File.Exists(pkg) && File.Exists(tool))
                {
                    foreach (var name in new[] { "pic0.png", "pic1.png", "pic2.png" })
                    {
                        try
                        {
                            var bytes = PackageReader.ReadEntry(pkg!, "sce_sys/" + name, tool);
                            if (bytes == null || bytes.Length == 0) continue;
                            using var ms = new MemoryStream(bytes);
                            var bmp = new System.Windows.Media.Imaging.BitmapImage();
                            bmp.BeginInit();
                            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                            bmp.DecodePixelWidth = 1600;
                            bmp.StreamSource = ms;
                            bmp.EndInit();
                            bmp.Freeze();
                            return (System.Windows.Media.ImageSource)bmp;
                        }
                        catch { }
                    }
                }
                return null;
            });
            if (image != null) { _heroLoaded = true; HeroImage = image; }
        }

        public HardwareInfo? HardwareInfo
        {
            get => _hardwareInfo;
            set => SetProperty(ref _hardwareInfo, value);
        }

        public ObservableCollection<ControllerInfo> Controllers
        {
            get => _controllers;
            set => SetProperty(ref _controllers, value);
        }

        public ControllerInfo? SelectedController
        {
            get => _selectedController;
            set => SetProperty(ref _selectedController, value);
        }

        public UpdateState UpdateState
        {
            get => _updateState;
            set => SetProperty(ref _updateState, value);
        }

        public bool HasUpdateAction => (UpdateState.UpdateAvailable || UpdateState.IgnoredUpdate != null) && !UpdateState.IsReadyToRestart;

        // The update is downloaded and unpacked: the banner and the dock show "Restart launcher".
        public bool IsUpdateReady => UpdateState.IsReadyToRestart;

        public bool HasIgnoredUpdate => !UpdateState.UpdateAvailable && UpdateState.IgnoredUpdate != null;

        public bool ShowUpdateNotification
        {
            get => _showUpdateNotification;
            set => SetProperty(ref _showUpdateNotification, value);
        }

        public bool IsLaunching
        {
            get => _isLaunching;
            set => SetProperty(ref _isLaunching, value);
        }

        public bool IsLoading
        {
            get => _isLoading;
            set => SetProperty(ref _isLoading, value);
        }

        public string StatusMessage
        {
            get => _statusMessage;
            set => SetProperty(ref _statusMessage, value);
        }

        public string AppVersionText
        {
            get
            {
                var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
                return v != null ? $"AstroHybrid v{v.Major}.{v.Minor}.{v.Build}" : "AstroHybrid";
            }
        }

        public ICommand NavigateCommand { get; }
        public ICommand LaunchGameCommand { get; }
        public ICommand ApplyBestSettingsCommand { get; }

        // "Fund me" card in the sidebar and the "help the project" banner on the Overview page.
        public const string SupportUrl = "https://ko-fi.com/justhappyguy";
        public const string ContributeUrl = "https://github.com/imnotsharingmyname/pcportastrobot";
        public ICommand OpenSupportCommand { get; }
        public ICommand OpenContributeCommand { get; }

        private void OpenLink(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                StatusMessage = "Could not open the browser";
                MessageBox.Show($"Could not open {url}\n{ex.Message}", "AstroHybrid", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        public ICommand RefreshControllersCommand { get; }
        public ICommand RepairInstallationCommand { get; }
        public ICommand RebuildInstallationCommand { get; }
        public ICommand OpenInstallFolderCommand { get; }
        public ICommand OpenLogFolderCommand { get; }
        public ICommand ExportSupportLogsCommand { get; }
        public ICommand ChangeInstallLocationCommand { get; }
        public ICommand UninstallCommand { get; }

        // Update commands
        public ICommand CheckForUpdatesCommand { get; }
        public ICommand DownloadUpdateCommand { get; }
        public ICommand IgnoreUpdateCommand { get; }
        public ICommand DismissUpdateNotificationCommand { get; }
        public ICommand DismissExternalStutterAdvisoryCommand { get; }
        public ICommand RestartToUpdateCommand { get; }

        private string _externalStutterAdvisorySummary = string.Empty;
        private bool _externalStutterAdvisoryDismissed;

        public string ExternalStutterAdvisorySummary
        {
            get => _externalStutterAdvisorySummary;
            private set
            {
                if (SetProperty(ref _externalStutterAdvisorySummary, value))
                    OnPropertyChanged(nameof(HasExternalStutterAdvisory));
            }
        }

        public bool HasExternalStutterAdvisory =>
            !_externalStutterAdvisoryDismissed && !string.IsNullOrEmpty(_externalStutterAdvisorySummary);

        private void RefreshExternalStutterAdvisories()
        {
            var advisories = ExternalStutterAdvisor.DetectCurrent();
            ExternalStutterAdvisorySummary = ExternalStutterAdvisor.FormatSummary(advisories);
            if (advisories.Count > 0)
            {
                Debug.WriteLine($"[ExternalStutterAdvisor] {ExternalStutterAdvisorySummary.Replace(Environment.NewLine, " | ")}");
            }
        }

        private async Task InitializeAsync()
        {
            IsLoading = true;
            StatusMessage = "Loading...";

            try
            {
                // Load settings
                Settings = _settingsManager.Load();

                // Check installation state
                InstallationState = await _installationManager.GetInstallationStateAsync();

                // Detect hardware
                HardwareInfo = await Task.Run(() => _hardwareDetector.DetectHardware());
                // The card chosen on the Graphics page (issue #24), -1 = automatic.
                HardwareInfo.SelectGpu(Settings.Gpu);
                OnPropertyChanged(nameof(HardwareInfo));

                // Detect controllers
                await RefreshControllersAsync();

                // Detect external stutter sources (animated wallpapers, overlays, Power Saver) without closing anything
                await Task.Run(RefreshExternalStutterAdvisories);

                // Apply best settings if first run
                if (Settings.ApplyBestOnStart && InstallationState?.IsInstalled == true)
                {
                    Settings.ApplyBestOnStart = false;
                    ApplyBestSettings();
                }

                Settings.NormalizeResolution();
                ResolveAutoGraphics();
                bool fsrFrameGen = LauncherService.FsrFrameGenRuntimeAvailable(_rootDirectory);
                if (HardwareInfo != null)
                    Settings.Sanitize(HardwareInfo.SupportsDlss, HardwareInfo.SupportsFrameGeneration, HardwareInfo.SupportsReflex, HardwareInfo.MaxFrameGenMultiplier, fsrFrameGen,
                                      HardwareInfo.SupportsXess);
                else
                    Settings.Sanitize(supportsFsrFrameGen: fsrFrameGen);
                _settingsManager.Save(Settings);

                StatusMessage = InstallationState?.IsInstalled == true ? "Ready" : "Setup required";

                // A game converted by an earlier version on a CPU that is not an AMD one still holds AMD-only
                // instructions and hangs after the title screen: convert it again, once.
                var runHybrid = System.IO.Path.Combine(_rootDirectory, "Build", "RunHybrid");
                var features = GameFeatures.Load(runHybrid);
                var setup = new GameSetup(_rootDirectory);
                if (InstallationState?.IsInstalled == true && setup.IsReleaseLayout && features != null && !features.IntelConversion &&
                    GameSetup.NeedsIntelConversion() && !string.IsNullOrEmpty(Settings.GameDumpPath))
                {
                    var answer = MessageBox.Show(
                        "This PC's processor needs an updated conversion of the game (it fixes the hang after the title screen on Intel processors).\n\nConvert the game again now? It takes about a minute.",
                        "AstroHybrid", MessageBoxButton.YesNo, MessageBoxImage.Information);
                    if (answer == MessageBoxResult.Yes)
                    {
                        StatusMessage = "Converting the game for this processor...";
                        try
                        {
                            await _installationManager.RepairAsync();
                            InstallationState = await _installationManager.GetInstallationStateAsync();
                            StatusMessage = "Ready";
                        }
                        catch (Exception ex)
                        {
                            StatusMessage = $"Conversion failed: {ex.Message}";
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Error: {ex.Message}";
            }
            finally
            {
                IsLoading = false;
            }

            // Auto-check for updates in background (after UI is responsive), never when launched by RecompLauncher
            if (Settings.AutoCheckUpdates && Environment.GetEnvironmentVariable("RECOMPLAUNCHER") != "1")
            {
                _ = CheckForUpdatesAfterStartupAsync();
            }
        }

        private async Task CheckForUpdatesAfterStartupAsync()
        {
            await Task.Delay(3000); // Let the UI settle before checking.
            await CheckForUpdatesAsync();
        }

        // Advanced page, "Shader preparation": the state line for the saved mode, and Prepare now.
        public Task<string> DescribeShaderPreparationAsync() => _launcherService.DescribeShaderPreparationAsync(Settings, HardwareInfo);

        // Null when nothing is left to prepare in the chosen mode (a failed advanced list is tried again).
        public async Task<ShaderPrep.Result?> PrepareShadersNowAsync()
        {
            if (IsLaunching || IsBuildChangeActive || InstallationState?.IsInstalled != true || _launcherService.IsGameRunning())
                return ShaderPrep.Result.Cancelled;
            try { _settingsManager.Save(Settings); } catch { }
            var variables = await _launcherService.PreparationVariablesAsync(Settings, HardwareInfo);
            var mode = ShaderPrep.EffectiveMode(ShaderPrep.ModeFromSetting(Settings.ShaderPrepMode), variables);
            if ((await _launcherService.PendingShaderPassesAsync(variables, mode, retryFailed: true)).Count == 0) return null;
            IsLaunching = true;
            try { return AstroHybrid.App.Views.ShaderPrepWindow.PrepareOnly(_launcherService, variables, mode); }
            finally { IsLaunching = false; }
        }

        private async Task LaunchGameAsync()
        {
            if (IsLaunching || IsBuildChangeActive)
            {
                StatusMessage = "Finish changing builds and restart the launcher before playing";
                return;
            }
            if (InstallationState?.IsInstalled != true)
            {
                MessageBox.Show("Please complete the setup first.", "AstroHybrid", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var gpuWarning = HardwareDetector.DescribeGpuRequirementWarning(HardwareInfo);
            if (!string.IsNullOrEmpty(gpuWarning))
            {
                var proceed = MessageBox.Show(
                    $"{gpuWarning}\n\nTry launching anyway?",
                    "AstroHybrid - GPU Requirement Warning",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);
                if (proceed != MessageBoxResult.Yes)
                    return;
            }

            IsLaunching = true;
            StatusMessage = "Launching Astro Bot...";
            // Free the decoded key art while the game runs; it reloads when the game exits.
            HeroImage = null;
            _heroLoaded = false;

            try
            {
                if (!await EnsureGameLinkAsync())
                    return;
                if (!await ClearPreviousGameAsync())
                    return;
                var launchStartedUtc = DateTime.UtcNow;
                // Determine which launcher to use based on settings
                int exitCode;
                if (Settings.FrameGenMode != 0)
                {
                    exitCode = await _launcherService.LaunchGameAsync(Settings, HardwareInfo);
                }
                else if (Settings.Upscale != 0)
                {
                    exitCode = await _launcherService.LaunchGameAsync(Settings, HardwareInfo);
                }
                else
                {
                    exitCode = await _launcherService.LaunchGameAsync(Settings, HardwareInfo);
                }

                StatusMessage = exitCode == 0 ? "Game exited normally" : $"Game exited with code {exitCode}";
                if (exitCode != 0)
                {
                    var detail = DescribeExitFailure(exitCode, _launcherService.LastLaunchStartedUtc ?? launchStartedUtc);
                    if (!string.IsNullOrEmpty(detail))
                    {
                        MessageBox.Show(detail, "AstroHybrid - Game Exited With Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }
            }
            catch (GameInstanceException ex)
            {
                StatusMessage = ex.Message.Split('\n')[0];
                MessageBox.Show(ex.Message, "AstroHybrid", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                StatusMessage = $"Launch error: {ex.Message}";
                MessageBox.Show($"Failed to launch game:\n{ex.Message}", "AstroHybrid", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                IsLaunching = false;
                _ = RefreshHeroImageAsync();
            }
        }

        // A game of this installation that is already running stays as it is unless the player asks to end it
        // (#629: a frozen game left behind). Returns false when the start is off.
        private async Task<bool> ClearPreviousGameAsync()
        {
            bool closing = false;
            var game = await Task.Run(() => _launcherService.DescribeGame(out closing));
            if (game == null) return true;
            if (closing)
            {
                StatusMessage = "Waiting for Windows to finish closing the previous game...";
                return true; // LaunchGameAsync waits for it, for a limited time.
            }
            var answer = MessageBox.Show(
                $"Astro Bot is already running from this folder ({game}).\n\n" +
                "If it is frozen, AstroHybrid can end it and start it again. Progress since the last save is lost.\n\nEnd the running game?",
                "AstroHybrid", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
            {
                StatusMessage = "Astro Bot is already running";
                return false;
            }
            StatusMessage = "Ending the running game...";
            await Task.Run(() => _launcherService.EndRunningGames());
            StatusMessage = "Launching Astro Bot...";
            return true;
        }

        // Why files of this installation cannot be replaced now, or null.
        private string? GameInTheWay(string action)
        {
            if (!IsLaunching)
            {
                if (_launcherService.DescribeGame(out bool closing) == null) return null;
                if (closing) return $"Windows is still closing Astro Bot. Wait a moment, or restart Windows, before {action}";
            }
            return $"Close Astro Bot before {action}";
        }

        private void ApplyBestSettings()
        {
            if (HardwareInfo == null) return;

            var best = PickBestSettings(HardwareInfo);

            Settings.Lighting = 0; // Faster lighting
            Settings.Fps = 0; // 30 FPS steady
            Settings.Speed = 0; // 100% real-time
            Settings.Size = best.Size;
            Settings.Ultrawide = best.Ultrawide;
            Settings.Fullscreen = true;
            Settings.Upscale = best.Upscale;
            Settings.FrameGenMode = best.FrameGen;
            Settings.FrameGenTarget = best.Target;
            Settings.LowLatency = best.LowLatency;
            Settings.UpscaleAuto = true;
            Settings.FrameGenAuto = true;
            Settings.Controller = 0; // Auto
            Settings.RumblePercent = 70; // Medium
            Settings.Rumble = RumbleSetting.ToLegacyIndex(70);

            _settingsManager.Save(Settings);
            StatusMessage = "Applied best settings for this PC";
        }

        // Graphics page "Auto": the upscaler and frame generation the selected card supports best.
        // Called at start-up and when the card, resolution or choice changes.
        public void ResolveAutoGraphics()
        {
            if (HardwareInfo == null) return;
            var best = PickBestSettings(HardwareInfo);
            if (Settings.UpscaleAuto)
                Settings.Upscale = HardwareDetector.RecommendUpscaler(HardwareInfo, Settings.Size, XessRuntimeInstalled);
            if (Settings.FrameGenAuto)
            {
                bool wasOff = Settings.FrameGenMode == 0;
                Settings.FrameGenMode = Settings.Upscale != 1 ? 0 : best.FrameGen;
                if (wasOff && Settings.FrameGenMode != 0) Settings.FrameGenTarget = best.Target;
            }
            if (Settings.Upscale != 1) Settings.FrameGenMode = 0;
            // AMD FSR frame generation is the other frame generator: off while NVIDIA's is on.
            if (Settings.FrameGenMode != 0) Settings.FsrFrameGen = false;
        }

        // Restore Defaults on the Graphics page: graphics only. Controller, language, game folder and
        // advanced (system) options stay as they are.
        public void RestoreGraphicsDefaults()
        {
            if (HardwareInfo == null) return;
            var defaults = new AppSettings();
            var best = PickBestSettings(HardwareInfo);
            Settings.Lighting = defaults.Lighting;
            Settings.Fps = defaults.Fps;
            Settings.Size = best.Size;
            Settings.Ultrawide = best.Ultrawide;
            Settings.Fullscreen = defaults.Fullscreen;
            Settings.WindowSize = defaults.WindowSize;
            Settings.VSync = defaults.VSync;
            Settings.Overlay = defaults.Overlay;
            Settings.DlssQuality = defaults.DlssQuality;
            Settings.PresentFilter = defaults.PresentFilter;
            Settings.DlssPreset = defaults.DlssPreset;
            Settings.UpscalerViewCache = defaults.UpscalerViewCache;
            Settings.DlssgDisplayFit = defaults.DlssgDisplayFit;
            Settings.DlssgDisplayCap = defaults.DlssgDisplayCap;
            Settings.Gpu = -1;
            HardwareInfo.SelectGpu(-1);
            best = PickBestSettings(HardwareInfo);
            Settings.UpscaleAuto = true;
            Settings.FrameGenAuto = true;
            Settings.Upscale = best.Upscale;
            Settings.FrameGenMode = best.FrameGen;
            Settings.FrameGenTarget = best.Target;
            Settings.LowLatency = best.LowLatency;
            _settingsManager.Save(Settings);
            StatusMessage = "Graphics settings restored to the defaults for this PC";
            OnPropertyChanged(nameof(HardwareInfo));
            OnPropertyChanged(nameof(Settings));
        }

        internal (int Size, bool Ultrawide, int Upscale, int FrameGen, int Target, bool LowLatency) BestSettingsFor(HardwareInfo pc) => PickBestSettings(pc);

        private void RefreshControllers()
        {
            _ = RefreshControllersAsync();
        }

        // The controller choice stays the user's (Auto lets the game pick the pad that is pressed).
        private async Task RefreshControllersAsync()
        {
            var detected = await Task.Run(() => _controllerDetector.DetectControllers());
            Controllers.Clear();
            foreach (var c in detected)
                Controllers.Add(c);

        }

        // A moved or disconnected dump leaves Build\RunHybrid\app0 pointing nowhere, and the game then stops at
        // start (#44). Check before launching and offer the repair instead. Returns true when the game may start.
        private async Task<bool> EnsureGameLinkAsync()
        {
            string? problem;
            try
            {
                problem = GameSetup.DescribeBrokenGameLink(System.IO.Path.Combine(_rootDirectory, "Build", "RunHybrid"));
            }
            catch
            {
                return true; // never block a launch because the check itself failed
            }
            if (problem == null)
                return true;

            bool dumpFound = GameSource.Exists(Settings.GameDumpPath);
            var message = $"Astro Bot can't start: {problem}.\n\n" +
                          (dumpFound
                              ? "This usually means the game links are out of date. Repair the installation now?"
                              : $"The game dump{(string.IsNullOrEmpty(Settings.GameDumpPath) ? "" : $" ({Settings.GameDumpPath})")} was moved, renamed or is on a drive that is not connected. " +
                                "Connect the drive and press Play again, or choose the dump's new folder and repair now?");
            if (MessageBox.Show(message, "AstroHybrid", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return false;
            await RepairInstallationAsync();
            return false;
        }

        // Repair and rebuild use the same source types as initial setup.
        private async Task<string?> SelectRepairSourceAsync()
        {
            if (GameSource.Exists(Settings.GameDumpPath))
                return Settings.GameDumpPath;

            var choice = MessageBox.Show("Select your game source.\n\nYes: extracted game folder\nNo: standalone ZArchive (.zar), PS5 fake package (.pkg) or image (.ffpfsc, .ffpfs, .ffpkg, .exfat)\nCancel: keep the saved path",
                "Select game source", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            string selected;
            if (choice == MessageBoxResult.Yes)
            {
                using var dialog = new System.Windows.Forms.FolderBrowserDialog
                {
                    Description = "Select the extracted Astro Bot dump folder",
                    ShowNewFolderButton = false
                };
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return null;
                selected = dialog.SelectedPath;
            }
            else if (choice == MessageBoxResult.No)
            {
                var dialog = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Select your Astro Bot ZArchive, package or image",
                    Filter = "Game archives (*.zar, *.pkg, *.ffpfsc, *.ffpfs, *.ffpkg, *.exfat)|*.zar;*.pkg;*.ffpfsc;*.ffpfs;*.ffpkg;*.exfat|ZArchive files (*.zar)|*.zar|PS5 fake packages (*.pkg)|*.pkg|PS5 images (*.ffpfsc, *.ffpfs, *.ffpkg, *.exfat)|*.ffpfsc;*.ffpfs;*.ffpkg;*.exfat",
                    CheckFileExists = true,
                    Multiselect = false
                };
                if (dialog.ShowDialog() != true) return null;
                selected = dialog.FileName;
            }
            else return null;

            var info = await new GameValidator().ValidateGameDumpAsync(selected);
            if (!info.IsValid)
            {
                MessageBox.Show(info.ValidationError ?? "That source is not an Astro Bot dump.", "AstroHybrid", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
            if (!string.IsNullOrEmpty(info.Warning))
                MessageBox.Show(info.Warning, "AstroHybrid - Game version", MessageBoxButton.OK, MessageBoxImage.Warning);
            return selected;
        }

        private async Task RepairInstallationAsync()
        {
            var source = await SelectRepairSourceAsync();
            if (source == null) return;

            var result = MessageBox.Show("This will rebuild the installation from your game dump. Continue?",
                "Repair Installation", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (result != MessageBoxResult.Yes) return;

            IsLoading = true;
            StatusMessage = "Repairing installation...";

            try
            {
                Settings.GameDumpPath = source;
                _settingsManager.Save(Settings);
                var success = await _installationManager.RepairAsync();
                if (success)
                {
                    InstallationState = await _installationManager.GetInstallationStateAsync();
                    StatusMessage = "Repair complete";
                }
                else
                {
                    StatusMessage = "Repair failed";
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Repair error: {ex.Message}";
            }
            finally
            {
                IsLoading = false;
            }
        }

        private async Task RebuildInstallationAsync()
        {
            var source = await SelectRepairSourceAsync();
            if (source == null) return;

            var result = MessageBox.Show("This will completely rebuild the installation. Continue?",
                "Rebuild Installation", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (result != MessageBoxResult.Yes) return;

            IsLoading = true;
            StatusMessage = "Rebuilding installation...";

            try
            {
                Settings.GameDumpPath = source;
                _settingsManager.Save(Settings);
                var success = await _installationManager.RebuildAsync();
                if (success)
                {
                    InstallationState = await _installationManager.GetInstallationStateAsync();
                    StatusMessage = "Rebuild complete";
                }
                else
                {
                    StatusMessage = "Rebuild failed";
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Rebuild error: {ex.Message}";
            }
            finally
            {
                IsLoading = false;
            }
        }

        private async Task ChangeInstallLocationAsync()
        {
            var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Select new installation location",
                ShowNewFolderButton = true
            };

            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                IsLoading = true;
                StatusMessage = "Moving installation...";

                try
                {
                    await _installationManager.ChangeInstallLocationAsync(dialog.SelectedPath);
                    InstallationState = await _installationManager.GetInstallationStateAsync();
                    StatusMessage = "Installation moved successfully";
                }
                catch (Exception ex)
                {
                    StatusMessage = $"Move error: {ex.Message}";
                }
                finally
                {
                    IsLoading = false;
                }
            }
        }

        private async Task UninstallAsync()
        {
            var result = MessageBox.Show("This will remove all AstroHybrid generated files. Your original game dump will NOT be deleted. Continue?",
                "Uninstall AstroHybrid", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes) return;

            result = MessageBox.Show("Are you sure? This cannot be undone.",
                "Confirm Uninstall", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes) return;

            IsLoading = true;
            StatusMessage = "Uninstalling...";

            try
            {
                await _installationManager.UninstallAsync(true); // Keep game dump
                InstallationState = await _installationManager.GetInstallationStateAsync();
                Settings.FirstRunComplete = false;
                _settingsManager.Save(Settings);
                StatusMessage = "Uninstall complete. Run setup to reinstall.";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Uninstall error: {ex.Message}";
            }
            finally
            {
                IsLoading = false;
            }
        }

        // Best settings logic (ported from AstroBotLauncher.cs)
        private (int Size, bool Ultrawide, int Upscale, int FrameGen, int Target, bool LowLatency) PickBestSettings(HardwareInfo pc)
        {
            int size = HardwareDetector.RecommendResolution(pc);
            var best = (Size: size, Ultrawide: AppSettings.GetAspectRatio(size) != 16,
                        Upscale: 0, FrameGen: 0, Target: 2, LowLatency: false);

            best.Upscale = HardwareDetector.RecommendUpscaler(pc, best.Size, XessRuntimeInstalled);
            best.LowLatency = pc.RtxSeries >= 20;

            if (pc.RtxSeries >= 40)
            {
                best.FrameGen = 1; // Auto
                int goal = pc.RtxSeries >= 50 && pc.RefreshRate >= 120 ? 120 :
                          pc.RtxSeries >= 50 && pc.RefreshRate >= 90 ? 90 : 60;
                var targetValues = new[] { 0, 50, 60, 90, 120, 144, 165 };
                best.Target = Array.IndexOf(targetValues, goal);
                if (best.Target < 0) best.Target = 2;
            }

            return best;
        }

        // Update service event handlers
        internal static bool BuildChangeBlocksLaunch(UpdateState state) =>
            state.IsDownloading || state.IsInstalling || state.IsReadyToRestart;

        private bool IsBuildChangeActive => _releaseOperation || BuildChangeBlocksLaunch(UpdateState) ||
            _updateService?.HasPendingUpdate == true;

        private void OnUpdateStateChanged(UpdateState state)
        {
            UpdateState = state;

            // Show notification when update becomes available
            if (state.UpdateAvailable && state.LatestUpdate != null && !state.IsChecking)
            {
                // Don't show if user dismissed or if we're currently downloading/installing
                if (!ShowUpdateNotification && !state.IsDownloading && !state.IsInstalling)
                {
                    ShowUpdateNotification = true;
                }
            }
            else if (!state.UpdateAvailable && !state.IsBusy && !state.IsReadyToRestart)
            {
                ShowUpdateNotification = false;
            }
            // Keep the banner (and its progress line) on screen for the whole update.
            if (state.IsBusy || state.IsReadyToRestart)
            {
                ShowUpdateNotification = true;
            }

            // Refresh command states
            OnPropertyChanged(nameof(UpdateState));
            OnPropertyChanged(nameof(HasUpdateAction));
            OnPropertyChanged(nameof(HasIgnoredUpdate));
            OnPropertyChanged(nameof(IsUpdateReady));
            (DownloadUpdateCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (RestartToUpdateCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (LaunchGameCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }

        private async Task CheckForUpdatesAsync(bool forceCheck = false)
        {
            if (_updateService == null) return;

            if (!forceCheck && Settings.AutoCheckUpdates == false)
            {
                return;
            }

            await _updateService.CheckForUpdatesAsync(forceCheck);
        }

        private async Task DownloadAndInstallUpdateAsync()
        {
            if (_releaseOperation || _updateService == null || UpdateState.IsDownloading || UpdateState.IsInstalling || UpdateState.IsReadyToRestart) return;
            if (GameInTheWay("updating") is string busy) { StatusMessage = busy; return; }

            var updateInfo = UpdateState.LatestUpdate ?? UpdateState.IgnoredUpdate;
            if (updateInfo == null) return;
            ShowUpdateNotification = true;

            _releaseOperation = true;
            try
            {
                // Download the update
                var downloadSuccess = await _updateService.DownloadUpdateAsync(updateInfo);
                if (!downloadSuccess)
                {
                    return;
                }

                // Install the update
                var installSuccess = await _updateService.InstallUpdateAsync(updateInfo);
                if (installSuccess)
                {
                    // The banner now shows "Restart launcher" (RestartToUpdateAsync finishes the update).
                    // Clear ignored version since we updated
                    var settings = _settingsManager.Load();
                    settings.IgnoredUpdateVersion = null;
                    _settingsManager.Save(settings);
                }
            }
            finally { _releaseOperation = false; }
        }

        public ObservableCollection<UpdateInfo> ReleaseHistory { get; } = new();
        private UpdateInfo? _selectedRelease;
        public UpdateInfo? SelectedRelease { get => _selectedRelease; set => SetProperty(ref _selectedRelease, value); }
        public ICommand LoadReleaseHistoryCommand { get; }
        public ICommand InstallSelectedReleaseCommand { get; }
        private bool _releaseOperation;

        private async Task LoadReleaseHistoryAsync()
        {
            if (_releaseOperation || _updateService == null) return;
            _releaseOperation = true;
            try {
                StatusMessage = "Loading previous releases...";
                var releases = await _updateService.GetReleaseHistoryAsync();
                ReleaseHistory.Clear();
                foreach (var release in releases) ReleaseHistory.Add(release);
                SelectedRelease = ReleaseHistory.FirstOrDefault();
                StatusMessage = releases.Count == 0 ? "No Windows releases found" : "Choose a release, then install it";
            } catch (Exception error) { StatusMessage = "Release list failed: " + error.Message; }
            finally { _releaseOperation = false; }
        }

        private async Task InstallSelectedReleaseAsync()
        {
            var release = SelectedRelease;
            if (_releaseOperation || _updateService == null || release == null || UpdateState.IsDownloading || UpdateState.IsInstalling || UpdateState.IsReadyToRestart) return;
            if (GameInTheWay("changing builds") is string busy) { StatusMessage = busy; return; }
            if (UpdateService.IsManagedByRecompLauncher()) { StatusMessage = "Change builds through RecompLauncher for this managed installation"; return; }
            if (MessageBox.Show($"Install {release.ReleaseName}?\n\nThis replaces the launcher and runtime after restart. Your game dump and saves are retained. Older builds may not support your current settings or saves. Back up saves before downgrading.",
                "Change AstroHybrid build", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            _releaseOperation = true;
            try {
                ShowUpdateNotification = true;
                if (await _updateService.DownloadUpdateAsync(release)) await _updateService.InstallUpdateAsync(release);
            } finally { _releaseOperation = false; }
        }

        private async Task RestartToUpdateAsync()
        {
            if (_updateService == null) return;
            if (GameInTheWay("finishing the update") is string busy)
            {
                MessageBox.Show(busy + ", then press Restart launcher.",
                    "AstroHybrid", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            try
            {
                await _updateService.RestartToApplyUpdateAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"The update could not be finished: {ex.Message}\n\nPress Update to download it again.",
                    "AstroHybrid", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void IgnoreUpdate()
        {
            if (UpdateState.LatestUpdate != null)
            {
                _updateService?.IgnoreVersion(UpdateState.LatestUpdate.Version);
                ShowUpdateNotification = false;
                UpdateState.IgnoredVersion = UpdateState.LatestUpdate.Version;
                UpdateState.IgnoredUpdate = UpdateState.LatestUpdate;
                UpdateState.LatestUpdate = null;
                UpdateState.UpdateAvailable = false;
                OnPropertyChanged(nameof(UpdateState));
                OnPropertyChanged(nameof(HasUpdateAction));
                OnPropertyChanged(nameof(HasIgnoredUpdate));
            }
        }

        private void RestartLauncher()
        {
            try
            {
                var exePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    UseShellExecute = true
                };
                Process.Start(psi);
                System.Windows.Application.Current.Shutdown();
            }
            catch
            {
                // Fallback: just close
                System.Windows.Application.Current.Shutdown();
            }
        }

        private string DescribeExitFailure(int exitCode, DateTime launchStartedUtc) =>
            DescribeExitFailure(_rootDirectory, exitCode, Settings.GameVersion, launchStartedUtc);

        internal static string DescribeExitFailure(string rootDirectory, int exitCode, string? gameVersion, DateTime launchStartedUtc)
        {
            var attemptStartUtc = launchStartedUtc.Kind == DateTimeKind.Local
                ? launchStartedUtc.ToUniversalTime()
                : DateTime.SpecifyKind(launchStartedUtc, DateTimeKind.Utc);

            string logSnippet = "";
            foreach (var logName in new[] { "hybrid-run.err.log", "hybrid-run.out.log" })
            {
                try
                {
                    var path = Path.Combine(rootDirectory, "Logs", logName);
                    if (!File.Exists(path)) continue;
                    // Only inspect logs written during the current launch attempt; keep older logs
                    // untouched on disk for support bundles when a launch aborts before rewriting them.
                    if (File.GetLastWriteTimeUtc(path) < attemptStartUtc) continue;
                    var hint = HintFromLog(ReadCrashLogSample(path), gameVersion, out bool wholeMessage);
                    if (hint == null) continue;
                    if (wholeMessage) return hint;
                    logSnippet = hint;
                    break;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            if (string.IsNullOrEmpty(logSnippet))
                logSnippet = DescribeKnownExitCode(exitCode, Path.Combine(rootDirectory, "Build", "RunHybrid"));

            if (string.IsNullOrEmpty(logSnippet)) return "";
            return $"Astro Bot exited with code {exitCode}.\n\n{logSnippet}\n\nLogs are in Logs\\hybrid-run.out.log and Logs\\hybrid-run.err.log (or use 'Export Support Logs' on the Installation page).";
        }

        internal static string DescribeKnownExitCode(int exitCode, string? runHybridPath = null)
        {
            if (exitCode == 321)
                return "AstroHybrid runtime failure (code 321). This code alone does not identify the cause. Check Logs\\hybrid-run.out.log and Logs\\hybrid-run.err.log for the first error.";
            if (exitCode == -1073741819)
                return "Access violation (0xC0000005). Try 'Repair Installation' or 'Rebuild Installation' on the Installation page.";
            if (exitCode == -1073740791)
                return "The game stopped itself after a fatal error (0xC0000409). The last lines of Logs\\hybrid-run.err.log say which one; please attach both logs when you report it.";
            if (exitCode == -1073741515)
            {
                var missing = FindMissingRuntimeFiles(runHybridPath);
                if (missing.Count > 0)
                {
                    return $"A required runtime file is missing (0xC0000135): {string.Join(", ", missing)}. " +
                           "Extract the complete AstroHybrid release zip (and check that antivirus did not quarantine any DLL), then try again.";
                }
                return "A required DLL was not found at startup (0xC0000135). Install or repair the Microsoft Visual C++ 2015-2022 Redistributable (x64), ensure your Vulkan GPU driver is up to date, and verify antivirus did not quarantine any files in Build\\RunHybrid.";
            }
            if (exitCode == -1073741511)
            {
                return "A DLL entry point was not found at startup (0xC0000139). This usually happens when files from different AstroHybrid releases are mixed together or an outdated Visual C++ / system DLL is loaded. " +
                       "Extract the latest AstroHybrid release into a clean folder (keep Build\\RunHybrid\\_sd_mem for your saves), install the latest Microsoft Visual C++ 2015-2022 Redistributable (x64), and run 'Rebuild Installation'.";
            }
            return "";
        }

        private static System.Collections.Generic.List<string> FindMissingRuntimeFiles(string? runHybridPath)
        {
            var missing = new System.Collections.Generic.List<string>();
            if (string.IsNullOrEmpty(runHybridPath) || !Directory.Exists(runHybridPath))
                return missing;

            string[] required =
            {
                "kyty_gpu.dll",
                "astrohybrid_host.dll",
                Path.Combine("libs", "libkernel.prx"),
                Path.Combine("libs", "libc.prx")
            };
            foreach (var rel in required)
            {
                if (!File.Exists(Path.Combine(runHybridPath, rel)))
                    missing.Add(rel);
            }
            return missing;
        }

        // Preserve startup failures and final crash messages without loading multi-GB
        // session logs into RAM on the UI thread. The full logs remain on disk.
        public static string ReadCrashLogSample(string path)
        {
            const int sampleBytes = 128 * 1024;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            var length = stream.Length;
            var head = new byte[(int)Math.Min(length, length <= sampleBytes * 2L ? length : sampleBytes)];
            int ReadSample(byte[] buffer)
            {
                int read = 0;
                while (read < buffer.Length)
                {
                    int count = stream.Read(buffer, read, buffer.Length - read);
                    if (count == 0) break;
                    read += count;
                }
                return read;
            }
            if (length <= sampleBytes * 2L)
            {
                var count = ReadSample(head);
                using var reader = new StreamReader(new MemoryStream(head, 0, count), true);
                return reader.ReadToEnd();
            }

            // Detect the BOM from the beginning; decode the tail in the same encoding.
            int headCount = ReadSample(head);
            using var headReader = new StreamReader(new MemoryStream(head, 0, headCount), true);
            var first = headReader.ReadToEnd();
            var encoding = headReader.CurrentEncoding;
            long tailOffset = length - sampleBytes;
            int alignment = encoding.CodePage == 12000 || encoding.CodePage == 12001 ? 4 :
                            encoding.CodePage == 1200 || encoding.CodePage == 1201 ? 2 : 1;
            tailOffset -= tailOffset % alignment;
            stream.Position = tailOffset;
            var tail = new byte[(int)(length - tailOffset)];
            int tailCount = ReadSample(tail);
            return first + "\n--- middle of log omitted ---\n" + encoding.GetString(tail, 0, tailCount);
        }

        // Turns the text of a game log into advice for the player, or null when nothing known is in it.
        // wholeMessage: the hint replaces the whole dialog text (no exit code / log paths around it).
        public static string? HintFromLog(string text, string? gameVersion, out bool wholeMessage)
        {
            wholeMessage = false;
            bool Has(string s) => text.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0;
            if (Has("could not reserve") && Has("guest direct memory")) {
                wholeMessage = true;
                return "Windows could not allocate the guest's direct-memory backing store (13.5 GB commit). This is system commit/page-file pressure — NOT GPU VRAM and NOT missing mesh shader support. Enable a system-managed paging file on a drive with enough free space, close memory-heavy applications, then restart the game. Do not delete game files or saves.";
            }
            if (Has("VK_ERROR_DEVICE_LOST") || Has("ErrorDeviceLost"))
            {
                var hangMatch = System.Text.RegularExpressions.Regex.Match(text, @"likely hang\s+([^\r\n]+)");
                var detail = hangMatch.Success ? $"\n\nLast unfinished GPU operation: {hangMatch.Groups[1].Value.Trim()}" : "";
                var diagTip = Has("KYTY_DEVICE_FAULT_DIAGNOSTICS=0")
                    ? " To identify the exact GPU draw/shader on retry, launch with KYTY_DEVICE_FAULT_DIAGNOSTICS=1 and use 'Export Support Logs'."
                    : "";
                // The fixed internal resolutions run a patched executable (LauncherService, ASTROHYBRID_EXE); its name
                // is in the log. With the stock light tables, Fixed 1080p hangs the GPU in Mana Tree (path_maker_mana_tree).
                var fixedMatch = System.Text.RegularExpressions.Regex.Match(text, @"AstroBot[\w.-]*-(Fixed1080p|Fixed4K)[\w.-]*\.exe", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var resolutionTip = fixedMatch.Success
                    ? $" This run used {(fixedMatch.Groups[1].Value.EndsWith("4K", StringComparison.OrdinalIgnoreCase) ? "Fixed 4K temporal output" : "Fixed 1920 × 1080")}: if it stops at the same place again, set the Render profile to 'Dynamic (game)' in Graphics Settings and retry."
                    : "";
                return $"Vulkan reported device loss (driver reset or GPU fault). The exit code alone does not prove VRAM exhaustion. Try Frame Generation off and disable third-party GPU overlays when reproducing, and attach both run logs.{resolutionTip}{diagTip}{detail}";
            }
            if (Has("ErrorOutOfDeviceMemory") || Has("failed to create image") || Has("allocate sparse image memory failed"))
                return "Vulkan could not allocate GPU resources. This can involve the device VRAM budget, allocation limits or system backing memory (common on 8 GB VRAM / 16 GB RAM laptops) even when Task Manager shows free VRAM. Try Fixed 1080p render resolution, Frame Generation off, and closing background apps; attach both run logs if it persists.";
            bool meshShaderMissing =
                Has("has no mesh shaders") ||
                Has("no VK_EXT_mesh_shader") ||
                Has("VK_EXT_mesh_shader without the meshShader feature") ||
                (Has("VK_EXT_mesh_shader") && (Has("does not support") || Has("not supported") || Has("missing") || Has("failed"))) ||
                (Has("meshShader") && (Has("does not support") || Has("not supported") || Has("missing") || Has("failed")));
            if (meshShaderMissing)
            {
                wholeMessage = true;
                var gpuMatch = System.Text.RegularExpressions.Regex.Match(text, @"[Tt]he GPU ""([^""\r\n]+)"" (?:does not support it|has no mesh shaders)");
                var gpuLead = gpuMatch.Success
                    ? $"The GPU \"{gpuMatch.Groups[1].Value}\" or its Vulkan driver does not support VK_EXT_mesh_shader (required by Astro Bot's NGG mesh shaders)."
                    : "Your GPU or Vulkan driver does not support VK_EXT_mesh_shader (required by Astro Bot's NGG mesh shaders).";
                return $"{gpuLead}\n\n" +
                       "There is no setting or configuration option to bypass this requirement — hardware mesh shaders are strictly required.\n\n" +
                       "If you have an NVIDIA GTX 16 / RTX 20+, AMD RX 6000+, or Intel Arc GPU, update your GPU drivers or select your discrete GPU in Graphics Settings.\n" +
                       "(Older GPUs such as NVIDIA GTX 10 series or older — e.g. GTX 1080 — AMD RX 5000/RDNA1 or older, and Intel UHD/Iris Xe lack hardware mesh shader support.)";
            }
            // Kyty fatal "Not implemented (...)" assertion (e.g. #354).
            var kytyNotImpl = System.Text.RegularExpressions.Regex.Match(text, @"Not implemented\s*\(([^)\r\n]+)\)\s*in\s+([^\r\n]+)");
            if (kytyNotImpl.Success)
            {
                var rawLoc = kytyNotImpl.Groups[2].Value.Trim();
                int slash = rawLoc.LastIndexOfAny(new[] { '/', '\\' });
                var location = slash >= 0 ? rawLoc.Substring(slash + 1) : rawLoc;
                return $"The renderer hit an unimplemented GPU command ({kytyNotImpl.Groups[1].Value.Trim()} in {location}). Please attach both run logs and note the level where it occurred.";
            }
            // A PS5 system function the runtime does not provide yet (#73, #53): name it so it can be reported.
            var notImplemented = System.Text.RegularExpressions.Regex.Match(text, @"what\(\):\s+(\S[^\r\n]*?) not implemented");
            if (notImplemented.Success)
                return $"The game called a PS5 system function that AstroHybrid does not support yet ({notImplemented.Groups[1].Value}). Please report this with the logs; it usually happens at the same place every time.";
            // Linux ptrace/seccomp restriction blocking self process_vm_readv (#623).
            if (Has("process_vm_readv failed with errno 1"))
                return "The runtime could not read guest memory via process_vm_readv (errno 1 / EPERM). On Linux this is caused by a sandbox, container, or kernel ptrace restriction; check kernel.yama.ptrace_scope or sandbox permissions.";
            // Boot-time AudioPropagation query failure (#571).
            var audioProp = System.Text.RegularExpressions.Regex.Match(text, @"sceAudioPropagationSystemQueryMemory failed\s*:\s*(0x[0-9a-fA-F]+)");
            if (audioProp.Success)
                return $"Audio initialization failed in sceAudioPropagationSystemQueryMemory ({audioProp.Groups[1].Value}). Please export and attach support logs (include your Windows audio output device/channel format).";
            if (Has("param.json or param.sfo not found"))
                return "The game's files could not be found (param.json). The dump was probably moved, renamed or is on a drive that is not connected. Reconnect it, or use 'Repair Installation' on the Installation page and pick the dump's current folder.";
            // Game asserts in the asset loader (#54, #47, #80, #130): seen only on game version 01.007.000.
            if (Has("ObjectDefinitionContext") || Has("Duplicated definition name") ||
                (Has("Xml.cpp:") && Has("is broken and failed to load")))
            {
                return "The game stopped in its asset loader (\"Duplicated definition name\" / \"Xml file is broken\"). " +
                       ((gameVersion ?? "").StartsWith(GameValidator.KnownBadVersion)
                           ? "Your dump is game version 01.007.000, which is known to crash this way. Please update the dump to 01.019.000 and run 'Repair Installation'."
                           : "This is known from game version 01.007.000; 01.019.000 is recommended. If your dump is already 01.019.000, please report it with the logs.");
            }
            // Concise AnyPS5 fatal crash summary (prevents thread-dump tails from hiding the real crash site).
            var fatalMatch = System.Text.RegularExpressions.Regex.Match(
                text,
                @"FATAL:\s*([^\r\n]+)(?:\r?\n\s*rip\s+([^\r\n]+))?(?:\r?\n\s*((?:read|write) of [^\r\n]+|guest assert/break[^\r\n]*))?");
            if (fatalMatch.Success)
            {
                var summary = "Fatal error: " + fatalMatch.Groups[1].Value.Trim();
                if (fatalMatch.Groups[2].Success && !string.IsNullOrWhiteSpace(fatalMatch.Groups[2].Value))
                    summary += $"\nLocation: {fatalMatch.Groups[2].Value.Trim()}";
                if (fatalMatch.Groups[3].Success && !string.IsNullOrWhiteSpace(fatalMatch.Groups[3].Value))
                    summary += $"\nDetail: {fatalMatch.Groups[3].Value.Trim()}";
                return summary + "\n\nUse 'Export Support Logs' on the Installation page when reporting this issue.";
            }
            return null;
        }

        // CreateEntryFromFile refuses a log that a running game, or one Windows cannot close, still writes to.
        internal static void AddToArchive(ZipArchive archive, string file)
        {
            using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var entry = archive.CreateEntry(Path.GetFileName(file));
            entry.LastWriteTime = File.GetLastWriteTime(file);
            using var target = entry.Open();
            source.CopyTo(target);
        }

        private void ExportSupportLogs()
        {
            try
            {
                var logsDir = Path.Combine(_rootDirectory, "Logs");
                Directory.CreateDirectory(logsDir);
                var zipPath = Path.Combine(logsDir, $"astrohybrid-support-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
                using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                {
                    var candidates = new[]
                    {
                        Path.Combine(logsDir, "setup.log"),
                        Path.Combine(logsDir, "setup-relinker.log"),
                        Path.Combine(logsDir, "hybrid-run.out.log"),
                        Path.Combine(logsDir, "hybrid-run.err.log"),
                        Path.Combine(logsDir, "astrohybrid-debug.log"),
                        Path.Combine(_rootDirectory, "Build", "astrohybrid-settings.json"),
                        Path.Combine(_rootDirectory, "Build", "RunHybrid", "astrohybrid-game.json")
                    };
                    foreach (var file in candidates)
                    {
                        if (File.Exists(file))
                        {
                            AddToArchive(archive, file);
                        }
                    }
                }
                StatusMessage = $"Exported support logs to {Path.GetFileName(zipPath)}";
                MessageBox.Show($"Support logs bundle created (no copyrighted game files included):\n{zipPath}",
                    "Export Support Logs", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to export logs: {ex.Message}", "Export Support Logs", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
