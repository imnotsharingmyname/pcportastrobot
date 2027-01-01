using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AstroHybrid.App.Avalonia;

/// <summary>The same letter as the Windows launcher's Views/DeveloperMessageWindow, shown once.</summary>
public partial class DeveloperMessageWindow : Window
{
    public DeveloperMessageWindow()
    {
        InitializeComponent();
    }

    private void Dismiss(object? sender, RoutedEventArgs e) => Close();
}
