using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AstroHybrid.App.Services;

namespace AstroHybrid.App.Views
{
    // The shader preparation in the chosen mode (Advanced page, "Shader preparation"): before Play when the caches
    // lack something for the current settings, or on its own from Prepare now. It shows the stage, the share done and
    // the time left (ShaderPrepProgress, from the helper's lines). Stopping keeps what is compiled: the helper saves
    // its caches every 30 s, and the next preparation continues from there.
    public sealed class ShaderPrepWindow : Window
    {
        private enum Outcome { Done, PlayNow, Closed }

        private readonly LauncherService _launcher;
        private readonly Dictionary<string, string> _variables;
        private readonly ShaderPrep.Mode _mode;
        private readonly bool _prepareOnly;
        private readonly bool _retryFailed;
        private readonly CancellationTokenSource _stop = new();
        private readonly Stopwatch _clock = new();
        private readonly DispatcherTimer _timer;
        private readonly TextBlock _status;
        private readonly TextBlock _elapsed;
        private readonly ProgressBar _bar;
        private ShaderPrepProgress? _progress;
        private Outcome _outcome = Outcome.Closed;
        private bool _finished;

        public ShaderPrep.Result? Result { get; private set; }

        private ShaderPrepWindow(LauncherService launcher, Dictionary<string, string> variables, ShaderPrep.Mode mode, bool prepareOnly,
            bool retryFailed)
        {
            _launcher = launcher;
            _variables = variables;
            _mode = mode;
            _prepareOnly = prepareOnly;
            _retryFailed = retryFailed;
            Title = $"AstroHybrid - Preparing Shaders ({ShaderPrep.ModeName(mode)})";
            Width = 500;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (TryFindResource("BackgroundBrush") is System.Windows.Media.Brush bg) Background = bg;

            var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
            panel.Children.Add(Text(prepareOnly ? $"Preparing shaders: {ShaderPrep.ModeName(mode)}" : $"Preparing shaders before playing: {ShaderPrep.ModeName(mode)}",
                "TitleTextStyle", new Thickness(0, 0, 0, 8)));
            panel.Children.Add(Text(mode == ShaderPrep.Mode.Advanced
                ? "Building the Vulkan shader cache for the normal lists and the advanced list (bosses, later zones, cutscenes and effects that first appear deep into a level), so they play without first-time compilation stutter. This takes longer than Normal."
                : "Building the Vulkan shader cache once so levels load without first-time compilation stutter.",
                "BodyTextStyle", new Thickness(0, 0, 0, 14)));
            _bar = new ProgressBar { Height = 10, IsIndeterminate = true, Minimum = 0, Maximum = 100 };
            if (TryFindResource("ModernProgressBarStyle") is Style barStyle) _bar.Style = barStyle;
            panel.Children.Add(_bar);
            _status = Text("Starting shader preparation...", "BodyTextStyle", new Thickness(0, 12, 0, 0));
            panel.Children.Add(_status);
            _elapsed = Text("", "MutedTextStyle", new Thickness(0, 4, 0, 0));
            panel.Children.Add(_elapsed);
            panel.Children.Add(Text(prepareOnly
                ? "You can stop at any time: what is already compiled is kept, and the next preparation (Prepare now or Play) continues from there."
                : "You can compile shaders while playing. On the first visit to a level, the game may stutter or briefly show missing objects. The next preparation keeps the progress already saved.",
                "MutedTextStyle", new Thickness(0, 20, 0, 10)));
            var stop = new Button
            {
                Content = prepareOnly ? "Stop, keep progress" : "Play now",
                HorizontalAlignment = HorizontalAlignment.Right,
                MinWidth = 180,
                Padding = new Thickness(16, 8, 16, 8)
            };
            if (TryFindResource("SecondaryButtonStyle") is Style buttonStyle) stop.Style = buttonStyle;
            stop.Click += (s, e) => { _outcome = Outcome.PlayNow; _stop.Cancel(); };
            panel.Children.Add(stop);
            Content = panel;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) => Tick();
            Loaded += async (s, e) => await RunAsync();
            Closing += (s, e) => { if (!_finished) _stop.Cancel(); };
        }

        private TextBlock Text(string text, string style, Thickness margin)
        {
            var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = margin };
            if (TryFindResource(style) is Style found) block.Style = found;
            return block;
        }

        // Elapsed time, the share done and the time left (ShaderPrepProgress, from the helper's progress lines).
        private void Tick()
        {
            var elapsed = _clock.Elapsed;
            var text = $"Elapsed {(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
            var progress = _progress;
            if (progress != null)
            {
                double fraction;
                TimeSpan? remaining;
                lock (progress)
                {
                    fraction = progress.Fraction;
                    remaining = progress.Remaining(elapsed);
                }
                if (fraction > 0)
                {
                    _bar.IsIndeterminate = false;
                    _bar.Value = Math.Round(fraction * 100, 1);
                    text += $" - {(int)(fraction * 100)}% - {ShaderPrepProgress.FormatRemaining(remaining)}";
                }
            }
            _elapsed.Text = text;
        }

        private async Task RunAsync()
        {
            _clock.Start();
            _timer.Start();
            var status = new Progress<string>(text => _status.Text = text);
            // The passes this preparation runs, for the bar's weights: the advanced list alone after Normal.
            var passes = await _launcher.PendingShaderPassesAsync(_variables, _mode, _retryFailed);
            _progress = new ShaderPrepProgress(ShaderPrepProgress.WeightsFor(passes));
            try { Result = await _launcher.PrepareShadersAsync(_variables, status, _stop.Token, _progress, () => _clock.Elapsed, _mode, _retryFailed); }
            catch { Result = ShaderPrep.Result.Failed; }
            _timer.Stop();
            _finished = true;
            if (!_stop.IsCancellationRequested) _outcome = Outcome.Done;
            Close();
        }

        // Before Play: false when the window was closed (no game start).
        public static bool PrepareBeforePlay(LauncherService launcher, Dictionary<string, string> variables, ShaderPrep.Mode mode)
        {
            var window = Show(launcher, variables, mode, prepareOnly: false, retryFailed: false);
            return window._outcome != Outcome.Closed;
        }

        // Prepare now (Advanced page): the result, or Cancelled when stopped or closed.
        public static ShaderPrep.Result PrepareOnly(LauncherService launcher, Dictionary<string, string> variables, ShaderPrep.Mode mode)
        {
            var window = Show(launcher, variables, mode, prepareOnly: true, retryFailed: true);
            return window._outcome == Outcome.Done ? window.Result ?? ShaderPrep.Result.Failed : ShaderPrep.Result.Cancelled;
        }

        private static ShaderPrepWindow Show(LauncherService launcher, Dictionary<string, string> variables, ShaderPrep.Mode mode, bool prepareOnly,
            bool retryFailed)
        {
            var app = Application.Current;
            var window = new ShaderPrepWindow(launcher, variables, mode, prepareOnly, retryFailed);
            var owner = app?.MainWindow;
            if (owner != null && owner != window && owner.IsVisible) window.Owner = owner;
            var shutdown = app?.ShutdownMode ?? ShutdownMode.OnExplicitShutdown;
            if (app != null) app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { window.ShowDialog(); }
            finally { if (app != null) app.ShutdownMode = shutdown; }
            return window;
        }
    }
}
