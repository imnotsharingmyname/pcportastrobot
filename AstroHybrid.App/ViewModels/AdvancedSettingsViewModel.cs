using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows.Input;
using AstroHybrid.App.Models;
using AstroHybrid.App.Services;

namespace AstroHybrid.App.ViewModels
{
    public class AdvancedSettingsViewModel : ViewModelBase
    {
        private readonly MainWindowViewModel _mainViewModel;

        public AdvancedSettingsViewModel(MainWindowViewModel mainViewModel)
        {
            _mainViewModel = mainViewModel;
            _mainViewModel.PropertyChanged += (sender, e) =>
            {
                OnPropertyChanged(string.Empty);
                // A setting that changes what the preparation builds (lighting, executable, renderer switches, GPU) or
                // the end of a game: read the preparation state again.
                if (e.PropertyName == nameof(MainWindowViewModel.Settings) || e.PropertyName == nameof(MainWindowViewModel.IsLaunching))
                    _ = RefreshShaderPrepStatusAsync();
            };
            PrepareShadersNowCommand = new RelayCommand(async () => await PrepareShadersNowAsync(), () => !_preparing && !_mainViewModel.IsLaunching);
            _ = RefreshShaderPrepStatusAsync();
        }

        // Shader preparation: Normal (quick default) or Advanced (optional, longer before the first Play: more shaders
        // and pipelines, ShaderPrep.Mode). Saved with the other settings; Play prepares what the chosen mode lacks.
        public string[] ShaderPrepModeLabels => new[]
        {
            "Normal - quick (recommended)",
            "Advanced - longer, prepares bosses, later zones and cutscenes too"
        };

        public int ShaderPrepModeIndex
        {
            get => _mainViewModel.Settings.ShaderPrepMode == 1 ? 1 : 0;
            set
            {
                var mode = value == 1 ? 1 : 0;
                if (_mainViewModel.Settings.ShaderPrepMode != mode)
                {
                    _mainViewModel.Settings.ShaderPrepMode = mode;
                    OnPropertyChanged();
                    _mainViewModel.OnPropertyChanged(nameof(MainWindowViewModel.Settings));
                }
            }
        }

        public string ShaderPrepNote =>
            "Normal prepares the shader lists the game needs in most levels, in a few minutes. Advanced also prepares a " +
            "longer list recorded in bosses, later zones, cutscenes and effects that first show up deep into a level, so " +
            "fewer shaders compile while you play; it takes longer the first time. Switching from Normal to Advanced only " +
            "builds what is new, and you can stop at any time without losing what is compiled.";

        private string _shaderPrepStatus = "Reading the shader preparation state...";
        private bool _preparing;
        private int _statusRequest;

        public string ShaderPrepStatus
        {
            get => _shaderPrepStatus;
            private set { if (_shaderPrepStatus != value) { _shaderPrepStatus = value; OnPropertyChanged(); } }
        }

        public ICommand PrepareShadersNowCommand { get; }

        private async Task RefreshShaderPrepStatusAsync()
        {
            var request = ++_statusRequest;
            try
            {
                if (_mainViewModel.InstallationState?.IsInstalled != true) { ShaderPrepStatus = "Set up the game first."; return; }
                var text = await _mainViewModel.DescribeShaderPreparationAsync();
                if (request == _statusRequest) ShaderPrepStatus = text;
            }
            catch (Exception ex)
            {
                if (request == _statusRequest) ShaderPrepStatus = "Could not read the shader preparation state: " + ex.Message;
            }
        }

        private async Task PrepareShadersNowAsync()
        {
            if (_preparing) return;
            _preparing = true;
            try
            {
                var result = await _mainViewModel.PrepareShadersNowAsync();
                ShaderPrepStatus = result switch
                {
                    null => "Nothing left to prepare for the current settings. " + ShaderPrepStatus,
                    ShaderPrep.Result.Cancelled => "Preparation stopped; what was compiled is kept and the next one continues from there.",
                    ShaderPrep.Result.Failed => "The preparation did not finish (see Logs\\shader-prep.log). Play prepares again.",
                    ShaderPrep.Result.NoList => "No usable pipeline list for this game.",
                    _ => ShaderPrepStatus
                };
            }
            finally
            {
                _preparing = false;
                await RefreshShaderPrepStatusAsync();
            }
        }

        // Lighting/Renderer
        private static readonly string[] LightingLabelList = { "OFF - Faster lighting (Non-RT, recommended)", "ON - Ray Tracing (Original lighting)" };
        public string[] LightingLabels => LightingLabelList;

        public int LightingIndex
        {
            get => _mainViewModel.Settings.Lighting;
            set
            {
                if (_mainViewModel.Settings.Lighting != value)
                {
                    _mainViewModel.Settings.Lighting = value;
                    OnPropertyChanged();
                    _mainViewModel.OnPropertyChanged(nameof(MainWindowViewModel.Settings));
                }
            }
        }

        // Game Speed
        // Game language: the console language numbers the game asks for (AnyPS5's ANYPS5_LANGUAGE).
        public string[] LanguageLabels => LanguageNames;

        public int LanguageIndex
        {
            get => _mainViewModel.Settings.Language < 0 || _mainViewModel.Settings.Language > 30 ? 0 : _mainViewModel.Settings.Language + 1;
            set
            {
                int language = value <= 0 ? -1 : value - 1;
                if (_mainViewModel.Settings.Language != language)
                {
                    _mainViewModel.Settings.Language = language;
                    OnPropertyChanged();
                    _mainViewModel.OnPropertyChanged(nameof(MainWindowViewModel.Settings));
                }
            }
        }

        public string LanguageNote => "The language the game shows its text in. Auto follows your Windows language when the game has it.";

        private static readonly string[] LanguageNames =
        {
            "Auto (Windows language)", "Japanese", "English (United States)", "French", "Spanish", "German", "Italian", "Dutch",
            "Portuguese (Portugal)", "Russian", "Korean", "Chinese (Traditional)", "Chinese (Simplified)", "Finnish", "Swedish",
            "Danish", "Norwegian", "Polish", "Portuguese (Brazil)", "English (United Kingdom)", "Turkish", "Spanish (Latin America)",
            "Arabic", "French (Canada)", "Czech", "Hungarian", "Greek", "Romanian", "Thai", "Vietnamese", "Indonesian", "Ukrainian",
        };

        private static readonly string[] SpeedLabelList = { "100% - real time", "95%", "90%", "85%", "80%", "75% (recommended)" };
        public string[] SpeedLabels => SpeedLabelList;

        public int SpeedIndex
        {
            get => _mainViewModel.Settings.Speed;
            set
            {
                if (_mainViewModel.Settings.Speed != value)
                {
                    _mainViewModel.Settings.Speed = value;
                    OnPropertyChanged();
                    _mainViewModel.OnPropertyChanged(nameof(MainWindowViewModel.Settings));
                }
            }
        }

        public bool HangWatchdog
        {
            get => _mainViewModel.Settings.HangWatchdog;
            set
            {
                if (!Equals(_mainViewModel.Settings.HangWatchdog, value))
                {
                    _mainViewModel.Settings.HangWatchdog = value;
                    OnPropertyChanged();
                    _mainViewModel.OnPropertyChanged(nameof(MainWindowViewModel.Settings));
                }
            }
        }

        public bool ShaderCache
        {
            get => _mainViewModel.Settings.ShaderCache;
            set
            {
                if (!Equals(_mainViewModel.Settings.ShaderCache, value))
                {
                    _mainViewModel.Settings.ShaderCache = value;
                    OnPropertyChanged();
                    _mainViewModel.OnPropertyChanged(nameof(MainWindowViewModel.Settings));
                }
            }
        }

        public bool DrawPrepTuning
        {
            get => _mainViewModel.Settings.DrawPrepTuning;
            set
            {
                if (!Equals(_mainViewModel.Settings.DrawPrepTuning, value))
                {
                    _mainViewModel.Settings.DrawPrepTuning = value;
                    OnPropertyChanged();
                    _mainViewModel.OnPropertyChanged(nameof(MainWindowViewModel.Settings));
                }
            }
        }

        public string Priority
        {
            get => _mainViewModel.Settings.Priority;
            set
            {
                if (!Equals(_mainViewModel.Settings.Priority, value))
                {
                    _mainViewModel.Settings.Priority = value;
                    OnPropertyChanged();
                    _mainViewModel.OnPropertyChanged(nameof(MainWindowViewModel.Settings));
                }
            }
        }

        private static readonly string[] PriorityOptionList = { "normal", "abovenormal", "high" };
        public string[] PriorityOptions => PriorityOptionList;

        public int CpPriority
        {
            get => _mainViewModel.Settings.CpPriority;
            set
            {
                if (!Equals(_mainViewModel.Settings.CpPriority, value))
                {
                    _mainViewModel.Settings.CpPriority = value;
                    OnPropertyChanged();
                    _mainViewModel.OnPropertyChanged(nameof(MainWindowViewModel.Settings));
                }
            }
        }

        private static readonly int[] CpPriorityOptionList = { 1, 2 };
        public int[] CpPriorityOptions => CpPriorityOptionList;

        public bool MotionControls
        {
            get => _mainViewModel.Settings.MotionControls;
            set
            {
                if (!Equals(_mainViewModel.Settings.MotionControls, value))
                {
                    _mainViewModel.Settings.MotionControls = value;
                    OnPropertyChanged();
                    _mainViewModel.OnPropertyChanged(nameof(MainWindowViewModel.Settings));
                }
            }
        }

        public bool SkipIntro
        {
            get => _mainViewModel.Settings.SkipIntro;
            set
            {
                if (!Equals(_mainViewModel.Settings.SkipIntro, value))
                {
                    _mainViewModel.Settings.SkipIntro = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(SkipToTitleAvailable));
                    _mainViewModel.OnPropertyChanged(nameof(MainWindowViewModel.Settings));
                }
            }
        }

        public bool SkipToTitle
        {
            get => _mainViewModel.Settings.SkipToTitle;
            set
            {
                if (!Equals(_mainViewModel.Settings.SkipToTitle, value))
                {
                    _mainViewModel.Settings.SkipToTitle = value;
                    OnPropertyChanged();
                    _mainViewModel.OnPropertyChanged(nameof(MainWindowViewModel.Settings));
                }
            }
        }

        // Skip to World Map already skips the title screen, so the title option waits while it is on.
        public bool SkipToTitleAvailable => !SkipIntro;

        // Experimental Features
        public bool IsExperimentalExpanded { get; set; } = false;

        private static readonly string[] AsyncStagingOptionList = { "Automatic (AMD on, others off)", "Off (compatibility)", "On (experimental)" };
        public string[] AsyncStagingOptions => AsyncStagingOptionList;
        public int AsyncStagingIndex
        {
            get => _mainViewModel.Settings.AsyncVulkanStaging is bool enabled ? (enabled ? 2 : 1) : 0;
            set
            {
                if (value < 0 || value > 2) return;
                bool? next = value == 0 ? (bool?)null : value == 2;
                if (_mainViewModel.Settings.AsyncVulkanStaging == next) return;
                _mainViewModel.Settings.AsyncVulkanStaging = next;
                OnPropertyChanged();
                _mainViewModel.OnPropertyChanged(nameof(MainWindowViewModel.Settings));
            }
        }

        // Info texts
        public string LightingNote => "Faster lighting uses the game's non-tiled renderer (AstroBot-NonRT.exe) for better performance while keeping indirect lighting.";

        public string SpeedNote => "The game runs in real-time regardless of FPS. Lower values slow down the game simulation.";

        public string HangWatchdogNote => "Records diagnostics when the game hangs. Turn on when reporting a freeze; it costs about 1.8 ms per frame on RTX 50 cards, so it is off by default.";

        public string ShaderCacheNote => "Persistent shader and pipeline caches eliminate late shader compiles (100-117ms hitches). Requires title ID.";

        public string DrawPrepNote => "Raises draw-prep helper priority to match CP priority, reducing CP spin time by ~1.2ms/frame when other programs run.";

        public string PriorityNote => "Process priority (above normal recommended) and the command-processor thread priority (2 = highest) keep other programs off the reserved core.";

        public string MotionNote => "Enables physical accelerometer/gyroscope input on DualSense and Switch Pro controllers. Emulated right-stick tilt (View/Back + right stick) still works when this is off.";

        public string SkipIntroNote => "Skips the intro videos, the title screen and the save selection, and starts on the world map.";

        public string SkipToTitleNote => "Skips the Sony and PlayStation Studios intro and stops at the title screen, so you still pick your save. Not used while Skip to World Map is on.";

        public string ExperimentalWarning => "Experimental features may cause instability. Only enable if you understand the risks and are prepared to debug issues.";
    }
}
