using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Effects;
using AstroHybrid.App.Services;

namespace AstroHybrid.App.Views
{
    /// <summary>The list of fixes, shown once on the first start after an update (see WhatsNew).</summary>
    public partial class WhatsNewWindow : Window
    {
        public WhatsNewWindow()
        {
            InitializeComponent();
            UpdatedTo.Text = "Updated to " + WhatsNew.Version;
            Fixes.ItemsSource = WhatsNew.Items;
            Loaded += (s, e) => CloseButton.Focus();
        }

        /// <summary>Shows the list over the launcher window when this version's was not shown yet, and waits for it.</summary>
        public static void ShowIfNew(string rootDirectory, Window owner)
        {
            var news = new WhatsNew(rootDirectory);
            if (!news.ShouldShow) return;

            var window = new WhatsNewWindow
            {
                Owner = owner,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                // The card's transparent margin may reach past the launcher window.
                MaxHeight = Math.Min(SystemParameters.WorkArea.Height, owner.ActualHeight * 0.94 + 80),
            };
            var behind = owner.Content as UIElement;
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
            news.MarkSeen();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}
