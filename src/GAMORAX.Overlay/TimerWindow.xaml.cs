using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using GAMORAX.Contracts.Dtos;

namespace GAMORAX.Overlay;

/// <summary>
/// The play-time HUD: ONE countdown for today's budget. It does not keep time itself:
/// every second (only while visible) it asks the dashboard for the current state, so switching games never resets it.
/// It is not on screen all the time: <see cref="ShowFor"/> shows it and it hides itself afterwards
/// (it stays while the mouse is over it, so the parent can press +5 / −5).
/// Low overhead: Background-priority ticks, text redrawn only when it changes, no-activate window
/// (it never pulls focus from the game). Visible over windowed / borderless games.
/// </summary>
public partial class TimerWindow : Window
{
    private const int StepMinutes = 5;

    private static readonly Brush Green = Frozen(0x3D, 0xDC, 0x97);
    private static readonly Brush Amber = Frozen(0xFF, 0xB8, 0x4D);
    private static readonly Brush Pink = Frozen(0xFF, 0x5C, 0x8A);
    private static readonly Brush Grey = Frozen(0x8E, 0x9A, 0xC4);

    private readonly Func<TimerState> _getState;
    private readonly DispatcherTimer _tick = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _hideTimer = new(DispatcherPriority.Background);
    private string _lastText = "";
    private (TimerMood Mood, bool Counting)? _lastLook;
    private bool _placed;

    public TimerWindow(Func<TimerState> getState, bool canAdjust)
    {
        InitializeComponent();
        _getState = getState;
        AdjustButtons.Visibility = canAdjust ? Visibility.Visible : Visibility.Collapsed;   // only the parent changes time
        PlaceInCorner();

        _tick.Tick += (_, _) => Refresh();
        _hideTimer.Tick += (_, _) =>
        {
            if (IsMouseOver) return;   // the user is using it: wait for the next check
            _hideTimer.Stop();
            Hide();
        };

        // Tick only while on screen: a hidden HUD costs nothing.
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { _lastText = ""; Refresh(); _tick.Start(); }
            else { _tick.Stop(); _hideTimer.Stop(); }
        };
        SizeChanged += (_, _) => { if (!_placed) PlaceInCorner(); };
        ProgressTrack.SizeChanged += (_, _) => SizeProgressBar();   // first layout happens after the first Refresh
        Closed += (_, _) => { _tick.Stop(); _hideTimer.Stop(); };
    }

    /// <summary>Raised when the parent presses +5 / −5 (minutes).</summary>
    public event Action<int>? AdjustRequested;

    /// <summary>Shows the HUD (without taking focus) and hides it again after <paramref name="duration"/>.</summary>
    public void ShowFor(TimeSpan duration)
    {
        if (!IsVisible) Show();
        else Refresh();
        _hideTimer.Stop();
        _hideTimer.Interval = duration;
        _hideTimer.Start();
    }

    /// <summary>For the shortcut key: shows the HUD for <paramref name="duration"/>, or hides it if it is already showing.</summary>
    public void Toggle(TimeSpan duration)
    {
        if (IsVisible) Hide();
        else ShowFor(duration);
    }

    public void Refresh()
    {
        if (!IsVisible) return;
        var s = _getState();
        var mood = s.Mood;   // decided by Core's TimerRules; the HUD only displays it

        string text = mood == TimerMood.TimeUp ? "Time's up!" : s.TimeText;
        if (text != _lastText)   // nothing is redrawn if the text is the same
        {
            TimeText.Text = text;
            _lastText = text;
            _share = s.DailyLimit.TotalSeconds <= 0 ? 0 : Math.Clamp(s.Remaining.TotalSeconds / s.DailyLimit.TotalSeconds, 0, 1);
            SizeProgressBar();
        }
        if (GameText.Text != s.Title) GameText.Text = s.Title;
        if (NoteText.Text != s.Note) NoteText.Text = s.Note;

        var look = (mood, s.Counting);
        if (look != _lastLook)
        {
            _lastLook = look;
            ApplyLook(mood, s.Counting);
        }
    }

    private double _share;   // part of today's time that is left (0..1)

    private void SizeProgressBar() => ProgressBar.Width = Math.Max(0, ProgressTrack.ActualWidth * _share);

    /// <summary>Colours + status word: Playing (green), Paused (grey), Low time (amber), Time up (pink).</summary>
    private void ApplyLook(TimerMood mood, bool counting)
    {
        var (word, color) = mood switch
        {
            TimerMood.TimeUp => ("TIME UP", Pink),
            TimerMood.Warning => ("LOW TIME", Amber),
            _ => counting ? ("PLAYING", Green) : ("PAUSED", Grey)
        };
        StatusText.Text = word;
        StatusText.Foreground = color;
        Dot.Fill = color;
        StatusPill.Background = WithAlpha(color, 0x26);

        var accent = mood == TimerMood.Normal ? (Brush)FindResource("HudAccent") : color;
        AccentStrip.Background = accent;
        ProgressBar.Background = accent;
        TimeText.Foreground = mood == TimerMood.Normal ? Brushes.White : color;
        TimeText.FontSize = mood == TimerMood.TimeUp ? 22 : 28;   // "Time's up!" is longer than "59:59"
        Frame.BorderBrush = mood == TimerMood.Normal ? WithAlpha(Brushes.White, 0x2E) : WithAlpha(color, 0x99);
        Opacity = counting || mood != TimerMood.Normal ? 1 : 0.85;   // a bit dimmer while paused (no game running)
    }

    private void Plus_Click(object sender, RoutedEventArgs e) { AdjustRequested?.Invoke(+StepMinutes); _lastText = ""; Refresh(); }
    private void Minus_Click(object sender, RoutedEventArgs e) { AdjustRequested?.Invoke(-StepMinutes); _lastText = ""; Refresh(); }

    private void Hide_Click(object sender, RoutedEventArgs e) => Hide();

    /// <summary>The HUD can be dragged anywhere; it then stays where it was put.</summary>
    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        DragMove();
        _placed = true;
    }

    /// <summary>Bottom-right corner of the screen, above the taskbar.</summary>
    private void PlaceInCorner()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - (ActualWidth > 0 ? ActualWidth : Width) - 16;
        Top = area.Bottom - (ActualHeight > 0 ? ActualHeight : EstimatedHeight) - 16;
    }

    private const double EstimatedHeight = 118;   // until the first layout gives the real height

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Brush WithAlpha(Brush brush, byte alpha)
    {
        var c = ((SolidColorBrush)brush).Color;
        var result = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        result.Freeze();
        return result;
    }

    // ---------- Window styles: never steal focus, hide from Alt+Tab, rounded corners ----------

    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        SetWindowLong(hwnd, GwlExStyle, GetWindowLong(hwnd, GwlExStyle) | WsExNoActivate | WsExToolWindow);
        int round = DwmwcpRound;
        DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int));   // Windows 11; ignored elsewhere
    }
}
