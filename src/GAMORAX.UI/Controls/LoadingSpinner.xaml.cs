using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace GAMORAX.UI.Controls;

/// <summary>Circular loading spinner. Turns only while visible, so a hidden spinner costs nothing.</summary>
public partial class LoadingSpinner : UserControl
{
    private static readonly DoubleAnimation Turn = new(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever };

    public LoadingSpinner()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
            Spin.BeginAnimation(RotateTransform.AngleProperty, IsVisible ? Turn : null);
    }
}
