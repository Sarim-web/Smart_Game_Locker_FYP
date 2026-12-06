using System.Windows;
using System.Windows.Media.Animation;
using GAMORAX.Core.Application.Enforcement;
using GAMORAX.Core.Domain.Entities;
using GAMORAX.Core.Infrastructure.Storage;
using GAMORAX.UI.Helpers;

namespace GAMORAX.UI.Views;

/// <summary>
/// Start-up screen. There is no public sign-up: Child accounts are created by the Parent in Settings.
///   Setup    -> first run only: creates the one Parent account (then its recovery key is shown once)
///   SignIn   -> username + password (Parent or Child)
///   Recover  -> Parent forgot the password: username + recovery key + new password (then a NEW key is shown)
/// All checks (validation, hashing, lockout) are done in the backend (AuthService + SQLite Users table).
/// </summary>
public partial class LoginWindow : Window
{
    private enum Mode { Setup, SignIn, Recover }

    private readonly AppServices _services;
    private Mode _mode;
    private UserRole _side = UserRole.Child;   // the Child | Parent toggle on the Sign In screen

    /// <param name="notice">Optional message to show at once, e.g. why the parent was signed out.</param>
    /// <param name="side">Which side of the toggle starts selected (the dashboard passes the role that just signed out).</param>
    public LoginWindow(AppServices services, string? notice = null, UserRole side = UserRole.Child)
    {
        InitializeComponent();
        _services = services;
        _side = side;
        SetMode(_services.Auth.HasAnyAccount() ? Mode.SignIn : Mode.Setup);
        if (notice != null) ShowMessage(notice);

        _guardTimer.Tick += GuardTimer_Tick;
        _guardTimer.Start();
        Closed += (_, _) => _guardTimer.Stop();
    }

    // ============================== NOBODY SIGNED IN: NO GAMES ==============================

    private readonly System.Windows.Threading.DispatcherTimer _guardTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private GameGuard? _guard;
    private bool _guardBusy;

    /// <summary>
    /// While the login screen is open nobody is signed in, so nothing could be timed: every library game and
    /// every launcher game is closed (signing out mid-game therefore does not give free play time).
    /// </summary>
    private async void GuardTimer_Tick(object? sender, EventArgs e)
    {
        if (_guardBusy || !_services.Auth.HasAnyAccount()) return;
        _guardBusy = true;
        try
        {
            var processes = await Task.Run(_services.Tracker.GetRunningProcesses);
            var mustClose = GameRules.WhatMustClose(null, _services.Library.GetGames(), processes, timeUsedUp: false);
            _guard ??= new GameGuard(_services.Closer);
            if (_guard.Apply(mustClose) is string message)
            {
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
                ShowMessage(message);
            }
        }
        catch (Exception ex)
        {
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(AppPaths.DataFolder, "errors.log"), $"[{DateTime.Now}] {ex}\n\n"); }
            catch (System.IO.IOException) { }
        }
        finally { _guardBusy = false; }
    }

    // ============================== CLOSING ==============================

    private bool _closingAllowed;

    /// <summary>
    /// Once accounts exist, the login screen cannot be closed (that would stop all checks): ✕ and Alt+F4
    /// minimise it instead. The parent exits GAMORAX from Settings; Windows shutdown / sign-out still closes it.
    /// </summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_closingAllowed && !App.ExitAllowed && _services.Auth.HasAnyAccount())
        {
            e.Cancel = true;
            WindowState = WindowState.Minimized;
        }
        base.OnClosing(e);
    }

    private void RoleSide_Click(object sender, RoutedEventArgs e)
    {
        _side = sender == ParentSideButton ? UserRole.Parent : UserRole.Child;
        SetMode(Mode.SignIn);
        UsernameBox.Focus();
    }

    private void SetMode(Mode mode)
    {
        _mode = mode;
        static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

        SignUpOnlyFields.Visibility = Show(mode == Mode.Setup);
        RecoveryFields.Visibility = Show(mode == Mode.Recover);
        ConfirmFields.Visibility = Show(mode != Mode.SignIn);
        CloseWindowButtonLogin.ToolTip = mode == Mode.Setup ? "Close" : "Minimise (GAMORAX keeps running)";
        bool parentSide = _side == UserRole.Parent;
        RoleToggle.Visibility = Show(mode == Mode.SignIn);
        ChildSideButton.Tag = parentSide ? null : "Selected";
        ParentSideButton.Tag = parentSide ? "Selected" : null;
        // "Use recovery key" belongs to the parent only; a child who forgets asks the parent instead.
        SwitchRow.Visibility = Show(mode == Mode.Recover || (mode == Mode.SignIn && parentSide));
        MessageBorder.Visibility = Visibility.Collapsed;
        PasswordBox.Clear();
        ConfirmBox.Clear();

        (CardTitle.Text, CardSubtitle.Text, SubmitText.Text) = mode switch
        {
            Mode.Setup => ("Set up the parent account", "Welcome to GAMORAX! First, create the parent (administrator) account.", "Create Parent Account"),
            Mode.Recover => ("Reset parent password", "Enter the recovery key you saved when the parent account was created.", "Reset Password"),
            _ when parentSide => ("Welcome back", "Parent sign-in: manage games, limits and children.", "Sign In as Parent"),
            _ => ("Welcome back", "Sign in to play and see your time for today.", "Sign In")
        };
        (SwitchQuestion.Text, SwitchText.Text) = mode == Mode.Recover
            ? ("Remembered it?", "Back to sign in")
            : ("Parent forgot the password?", "Use recovery key");

        UsernameBox.Tag = mode == Mode.Setup ? "Choose a username" : mode == Mode.Recover ? "Parent username" : "Enter your username";
        PasswordLabel.Text = mode == Mode.Recover ? "New password" : "Password";
        PasswordHint.Text = mode == Mode.SignIn ? "Enter your password" : "8+ characters, letters and numbers";

        RoleNote.Text = mode switch
        {
            Mode.Setup => "Only this account can manage games, limits and children. Children's accounts are added later in Settings.",
            Mode.Recover => "A new recovery key is made after the reset; the old one stops working.",
            _ when parentSide => "Only the parent account can sign in here.",
            _ => "No account yet, or forgot your password? Ask a parent: they manage children in Settings."
        };
    }

    private void Switch_Click(object sender, RoutedEventArgs e)
    {
        SetMode(_mode == Mode.Recover ? Mode.SignIn : Mode.Recover);
        UsernameBox.Focus();
    }

    private void Submit_Click(object sender, RoutedEventArgs e)
    {
        var auth = _services.Auth;
        string? newKey = null;

        if (_mode == Mode.Setup)
        {
            var created = auth.CreateParent(FullNameBox.Text, UsernameBox.Text, PasswordBox.Password, ConfirmBox.Password);
            if (!created.Success) { ShowMessage(created.Message); return; }
            newKey = created.RecoveryKey;
        }
        else if (_mode == Mode.Recover)
        {
            var reset = auth.ResetParentPassword(UsernameBox.Text, RecoveryKeyBox.Text, PasswordBox.Password, ConfirmBox.Password);
            if (!reset.Success) { ShowMessage(reset.Message); return; }
            newKey = reset.RecoveryKey;
        }

        // On the Sign In screen the account must match the chosen side; setup and reset are always the parent.
        var login = auth.Login(UsernameBox.Text, PasswordBox.Password, _mode == Mode.SignIn ? _side : null);
        if (!login.Success)
        {
            ShowMessage(login.Message);
            PasswordBox.Clear();
            PasswordBox.Focus();
            return;
        }

        if (newKey != null) ShowRecoveryKey(newKey);   // signed in already; the dashboard opens after "Continue"
        else OpenDashboard();
    }

    // ============================== RECOVERY KEY ==============================

    private void ShowRecoveryKey(string key)
    {
        KeyText.Text = key;
        FormPanel.Visibility = Visibility.Collapsed;
        KeyPanel.Visibility = Visibility.Visible;
        SavedKeyCheck.Focus();
    }

    private void CopyKey_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(KeyText.Text);
            CopyKeyText.Text = "  Copied";
        }
        catch (System.Runtime.InteropServices.ExternalException) { CopyKeyText.Text = "  Copy failed - write it down"; }
    }

    private void SavedKey_Changed(object sender, RoutedEventArgs e) => ContinueButton.IsEnabled = SavedKeyCheck.IsChecked == true;

    private void SavedKeyLabel_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
        SavedKeyCheck.IsChecked = SavedKeyCheck.IsChecked != true;

    private void Continue_Click(object sender, RoutedEventArgs e) => OpenDashboard();

    // ============================== HELPERS ==============================

    private void OpenDashboard()
    {
        new MainWindow(_services).Show();
        _closingAllowed = true;
        Close();
    }

    private void ShowMessage(string message)
    {
        MessageText.Text = message;
        MessageBorder.Visibility = Visibility.Visible;
    }

    /// <summary>Hides the grey placeholder text once the user types a password.</summary>
    private void Password_Changed(object sender, RoutedEventArgs e)
    {
        PasswordHint.Visibility = PasswordBox.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ConfirmHint.Visibility = ConfirmBox.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Simple entrance animation: fade in and slide into place.</summary>
    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(700);

        BrandPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
        BrandMove.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty,
            new DoubleAnimation(-30, 0, duration) { EasingFunction = ease });

        var cardDelay = TimeSpan.FromMilliseconds(150);
        LoginCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { BeginTime = cardDelay });
        CardMove.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
            new DoubleAnimation(30, 0, duration) { BeginTime = cardDelay, EasingFunction = ease });

        (_mode == Mode.Setup ? FullNameBox : UsernameBox).Focus();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    /// <summary>
    /// ✕ on the recovery-key step signs the parent out again and goes back to Sign In (nothing half-open is left).
    /// Otherwise ✕ tries to close: allowed only before any account exists, else the window is minimised (see OnClosing).
    /// </summary>
    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (KeyPanel.Visibility == Visibility.Visible)
        {
            _services.Auth.Logout();
            KeyPanel.Visibility = Visibility.Collapsed;
            FormPanel.Visibility = Visibility.Visible;
            _side = UserRole.Parent;
            SetMode(Mode.SignIn);
        }
        Close();
    }
}
