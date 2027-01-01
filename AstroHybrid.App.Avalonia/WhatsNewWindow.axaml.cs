using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using AstroHybrid.App.Services;

namespace AstroHybrid.App.Avalonia;

/// <summary>What this version fixed, shown once after an update (see WhatsNew).</summary>
public partial class WhatsNewWindow : Window
{
    public WhatsNewWindow()
    {
        InitializeComponent();
        UpdatedTo.Text = "Updated to " + WhatsNew.Version;
        foreach (var item in WhatsNew.Items)
        {
            Fixes.Children.Add(new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    Line(item.Key, 15, FontWeight.SemiBold, "#EDF3FF"),
                    Line(item.Value, 13.5, FontWeight.Normal, "#C0CADA"),
                },
            });
        }
        Opened += (_, _) => CloseButton.Focus();

        static TextBlock Line(string text, double size, FontWeight weight, string colour) => new()
        {
            Text = text, FontSize = size, FontWeight = weight, Foreground = Brush.Parse(colour), TextWrapping = TextWrapping.Wrap,
        };
    }

    private void Dismiss(object? sender, RoutedEventArgs e) => Close();
}
