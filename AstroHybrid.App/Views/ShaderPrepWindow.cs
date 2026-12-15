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
    public sealed class ShaderPrepWindow : Window
    {
        private enum Outcome { Done, PlayNow, Closed }

        private readonly LauncherService _launcher;
        private readonly Dictionary<string, string> _variables;
        private readonly CancellationTokenSource _stop = new();
        private readonly Stopwatch _clock = new();
        private readonly DispatcherTimer _timer;
        private readonly TextBlock _status;
        private readonly TextBlock _elapsed;
        private readonly ProgressBar _bar;
        private ShaderPrepProgress? _progress;
        private Outcome _outcome = Outcome.Closed;
        private bool _finished;

        private ShaderPrepWindow(LauncherService launcher, Dictionary<string, string> variables)
        {
            _launcher = launcher;
            _variables = variables;
            Title = "AstroHybrid - Preparing Shaders";
            Width = 480;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (TryFindResource("BackgroundBrush") is System.Windows.Media.Brush bg) Background = bg;

            var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
            panel.Children.Add(Text("Preparing shaders for first launch", "TitleTextStyle", new Thickness(0, 0, 0, 8)));
            panel.Children.Add(Text("Building the Vulkan shader cache once so levels load without first-time compilation stutter.", "BodyTextStyle", new Thickness(0, 0, 0, 14)));
            _bar = new ProgressBar { Height = 10, IsIndeterminate = true, Minimum = 0, Maximum = 100 };
            if (TryFindResource("ModernProgressBarStyle") is Style barStyle) _bar.Style = barStyle;
            panel.Children.Add(_bar);
            _status = Text("Starting shader preparation...", "BodyTextStyle", new Thickness(0, 12, 0, 0));
            panel.Children.Add(_status);
            _elapsed = Text("", "MutedTextStyle", new Thickness(0, 4, 0, 0));
            panel.Children.Add(_elapsed);
            panel.Children.Add(Text("You can skip this and compile shaders while playing, though the first run of each level may stutter. What is already prepared is kept: the next start continues from there.", "MutedTextStyle", new Thickness(0, 20, 0, 10)));
            var playNow = new Button { Content = "Play now", HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 180, Padding = new Thickness(16, 8, 16, 8) };
            if (TryFindResource("SecondaryButtonStyle") is Style buttonStyle) playNow.Style = buttonStyle;
            playNow.Click += (s, e) => { _outcome = Outcome.PlayNow; _stop.Cancel(); };
            panel.Children.Add(playNow);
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
            var passes = ShaderPrep.ListSettings(System.IO.Path.Combine(_launcher.RootDirectory, "Build", "RunHybrid")).Count;
            _progress = new ShaderPrepProgress(passes);
            try { await _launcher.PrepareShadersAsync(_variables, status, _stop.Token, _progress, () => _clock.Elapsed); }
            catch { }
            _timer.Stop();
            _finished = true;
            if (!_stop.IsCancellationRequested) _outcome = Outcome.Done;
            Close();
        }

        public static bool PrepareBeforePlay(LauncherService launcher, Dictionary<string, string> variables)
        {
            var app = Application.Current;
            var window = new ShaderPrepWindow(launcher, variables);
            var owner = app?.MainWindow;
            if (owner != null && owner != window && owner.IsVisible) window.Owner = owner;
            var mode = app?.ShutdownMode ?? ShutdownMode.OnExplicitShutdown;
            if (app != null) app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { window.ShowDialog(); }
            finally { if (app != null) app.ShutdownMode = mode; }
            return window._outcome != Outcome.Closed;
        }
    }
}
