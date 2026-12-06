using System.Windows;

namespace GAMORAX.UI.Views;

/// <summary>Shows a new recovery key once, so the parent can select or copy it.</summary>
public partial class RecoveryKeyWindow : Window
{
    public RecoveryKeyWindow(string key)
    {
        InitializeComponent();
        KeyBox.Text = key;
        MouseLeftButtonDown += (_, _) => { try { DragMove(); } catch (InvalidOperationException) { } };
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(KeyBox.Text);
            CopyText.Text = "  Copied";
        }
        catch (System.Runtime.InteropServices.ExternalException) { CopyText.Text = "  Copy failed - write it down"; }
    }

    private void Done_Click(object sender, RoutedEventArgs e) => Close();
}
