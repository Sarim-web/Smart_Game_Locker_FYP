using System.Windows;
using System.Windows.Input;
using GAMORAX.Core.Application.Accounts;
using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.UI.Views;

/// <summary>
/// Parent adds a child account (child == null) or sets a new password for one child.
/// The backend (IAuthService) checks the rules and refuses anyone who is not the parent.
/// </summary>
public partial class ChildAccountWindow : Window
{
    private readonly IAuthService _auth;
    private readonly UserAccount _parent;
    private readonly UserAccount? _child;

    public ChildAccountWindow(IAuthService auth, UserAccount parent, UserAccount? child = null)
    {
        InitializeComponent();
        _auth = auth;
        _parent = parent;
        _child = child;

        if (child != null)
        {
            TitleText.Text = $"New password for {child.DisplayName}";
            IntroText.Text = $"Sets a new password for @{child.Username}. Their play time and history stay the same.";
            NameFields.Visibility = Visibility.Collapsed;
            SaveText.Text = "Save Password";
        }
        Loaded += (_, _) => (child == null ? (UIElement)FullNameBox : PasswordBox).Focus();
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
    }

    /// <summary>What happened, for the dashboard's toast (null if cancelled).</summary>
    public string? Summary { get; private set; }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var result = _child == null
            ? _auth.CreateChild(_parent, FullNameBox.Text, UsernameBox.Text, PasswordBox.Password, ConfirmBox.Password)
            : _auth.ResetChildPassword(_parent, _child.Username, PasswordBox.Password, ConfirmBox.Password);

        if (!result.Success)
        {
            MessageText.Text = result.Message;
            MessageBorder.Visibility = Visibility.Visible;
            return;
        }
        Summary = result.Message;
        DialogResult = true;
    }
}
