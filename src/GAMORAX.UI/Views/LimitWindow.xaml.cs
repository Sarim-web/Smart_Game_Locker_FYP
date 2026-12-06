using System.Windows;
using GAMORAX.Core.Application.Sessions;

namespace GAMORAX.UI.Views;

/// <summary>Asks the parent for the daily play-time limit in minutes.</summary>
public partial class LimitWindow : Window
{
    public LimitWindow(int currentMinutes)
    {
        InitializeComponent();
        MinutesBox.Text = currentMinutes.ToString();
        Loaded += (_, _) => { MinutesBox.Focus(); MinutesBox.SelectAll(); };
    }

    public int Minutes { get; private set; }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(MinutesBox.Text.Trim(), out int minutes) || minutes < TimeLimitSettings.MinMinutes || minutes > TimeLimitSettings.MaxMinutes)
        {
            ErrorText.Text = $"Enter a number from {TimeLimitSettings.MinMinutes} to {TimeLimitSettings.MaxMinutes}.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        Minutes = minutes;
        DialogResult = true;
    }
}
