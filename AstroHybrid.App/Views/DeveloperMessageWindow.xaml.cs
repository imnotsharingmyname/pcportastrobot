using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using AstroHybrid.App.Services;

namespace AstroHybrid.App.Views
{
    /// <summary>The developer's message, shown once on the first start after an update (see DeveloperMessage) and from its icon in the title bar.</summary>
    public partial class DeveloperMessageWindow : Window
    {
        private const double CardMargin = 40, CardRadius = 22;

        public DeveloperMessageWindow()
        {
            InitializeComponent();
            Loaded += (s, e) =>
            {
                Letter.Focus();
                PlayEntrance();
            };
        }

        /// <summary>Shows the message when it was not read in this release yet.</summary>
        public static void ShowIfUnread(string rootDirectory, Window? owner)
        {
            var message = new DeveloperMessage(rootDirectory);
            if (!message.ShouldShow) return;
            ShowMessage(owner);
            message.MarkSeen();
        }

        /// <summary>
        /// Shows the message and waits for it to be closed. Over the launcher window, which is
        /// blurred meanwhile, or alone in the middle of the screen (owner null) before the setup wizard.
        /// </summary>
        public static void ShowMessage(Window? owner)
        {
            var window = new DeveloperMessageWindow();
            double height = SystemParameters.WorkArea.Height;
            var behind = owner?.Content as UIElement;
            if (owner != null)
            {
                window.Owner = owner;
                window.ShowInTaskbar = false;
                window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                height = Math.Min(height, owner.ActualHeight);
            }
            else
            {
                window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                height = Math.Min(height, 760); // the launcher window's height, not the whole of a tall screen
            }
            // The transparent margin around the card, where its shadow falls, may reach past the launcher window.
            window.MaxHeight = Math.Min(SystemParameters.WorkArea.Height, height * 0.94 + 2 * CardMargin);
            if (height < 600)
            {
                window.Hero.Height = 115;
                window.Heading.FontSize = 25;
            }

            try
            {
                if (behind != null)
                {
                    behind.Effect = new BlurEffect { Radius = 14 };
                    behind.Opacity = 0.4;
                }
                window.ShowDialog();
            }
            finally
            {
                if (behind != null)
                {
                    behind.Effect = null;
                    behind.Opacity = 1;
                }
            }
        }

        private void PlayEntrance()
        {
            if (!SystemParameters.ClientAreaAnimation) return;
            var duration = TimeSpan.FromSeconds(0.65);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            Card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
            CardOffset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, duration) { EasingFunction = ease });
            CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.98, 1, duration) { EasingFunction = ease });
            CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.98, 1, duration) { EasingFunction = ease });
        }

        // The picture follows the card's rounded top corners; the extra height keeps its lower corners square.
        private void Hero_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            var visible = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width, e.NewSize.Height + CardRadius), CardRadius, CardRadius);
            visible.Freeze();
            Hero.Clip = visible;
        }

        private void Letter_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            ReadProgress.ScaleX = e.ExtentHeight > 0 ? Math.Min(1, (e.VerticalOffset + e.ViewportHeight) / e.ExtentHeight) : 1;
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        }

        private void Dismiss_Click(object sender, RoutedEventArgs e) => Close();
    }
}
