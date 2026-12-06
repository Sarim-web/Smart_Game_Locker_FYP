using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using GAMORAX.Contracts.Dtos;
using GAMORAX.Core.Application.Analytics;
using GAMORAX.Core.Application.Enforcement;
using GAMORAX.Core.Application.Policy;
using GAMORAX.Core.Application.Sessions;
using GAMORAX.Core.Domain.Entities;
using GAMORAX.Core.Infrastructure.Catalog;
using GAMORAX.Core.Infrastructure.Storage;
using GAMORAX.Overlay;
using GAMORAX.UI.Helpers;

namespace GAMORAX.UI.Views;

/// <summary>
/// The main dashboard window (same screen for Parent and Child; parent-only buttons are hidden for a child).
/// Every real action is a call into the backend through the interfaces in <see cref="AppServices"/>,
/// and the backend itself refuses parent-only actions from a child.
/// </summary>
public partial class MainWindow : Window
{
    private const int TrackerIntervalSeconds = 5;
    private const int RecentGamesCount = 8;
    private const double MaxBarHeight = 130;

    private readonly AppServices _s;
    private readonly UserAccount _user;   // who signed in to this window
    private List<Game> _games = new();
    private string _filter = "All";
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _trackerTimer = new() { Interval = TimeSpan.FromSeconds(TrackerIntervalSeconds) };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    public MainWindow(AppServices services)
    {
        InitializeComponent();
        _s = services;
        _user = services.Auth.CurrentUser ?? throw new InvalidOperationException("Sign in before opening the dashboard.");
        _lastCheck = services.Clock.Now;
        ShowUser();
        ApplyRole();
        RefreshAll();

        _clockTimer.Tick += (_, _) => { UpdateClock(); CheckParentIdle(); };
        _clockTimer.Start();
        UpdateClock();

        _trackerTimer.Tick += TrackerTimer_Tick;
        _trackerTimer.Start();

        _toastTimer.Tick += (_, _) => HideToast();
        StartInstallWatcher();
        RegisterHudHotKey();
        Closed += (_, _) =>
        {
            _clockTimer.Stop();
            _trackerTimer.Stop();
            _installWatcher?.Dispose();
            _hudHotKey?.Dispose();
            _timerWindow?.Close();
        };
    }

    // ============================== LOADING DATA ==============================

    /// <summary>Reloads everything from the backend and redraws the screen.</summary>
    private void RefreshAll()
    {
        _games = _s.Library.GetGames();
        ShowStats();
        ShowRecentGames();
        ShowLibrary();
        ShowActivity();
    }

    private void ShowUser()
    {
        string name = _user.DisplayName;
        UserNameText.Text = name;
        UserRoleText.Text = IsParent ? "Parent · Administrator" : "Child";
        UserInitials.Text = string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpper(w[0])));
        HeaderNameText.Text = $"{name} 👋";
    }

    /// <summary>A child does not see buttons it cannot use (the backend refuses those actions anyway).</summary>
    private void ApplyRole()
    {
        var parentOnly = IsParent ? Visibility.Visible : Visibility.Collapsed;
        foreach (var button in new[] { EmptyAddGameButton, LibraryAddGameButton, QuickLimitButton, QuickExtraTimeButton })
            button.Visibility = parentOnly;
        // Auto-Detect is for everyone: a child's finds are added locked, so only a parent can make them playable.
        if (!IsParent)
        {
            RecentEmptyHint.Text = "Use Auto-Detect Games, then ask a parent to unlock them.";
            DetectSubText.Text = "Find games · a parent unlocks them";
        }
        LimitSubText.Text = $"{_s.Limits.DailyMinutes} min per child per day";
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        ClockText.Text = now.ToString("h:mm tt");
        DateText.Text = now.ToString("MMM d, yyyy");
        GreetingText.Text = now.Hour < 12 ? "Good Morning," : now.Hour < 17 ? "Good Afternoon," : "Good Evening,";
    }

    private void ShowStats()
    {
        // A child sees only their own play time; the parent sees everyone's.
        var stats = DashboardService.Calculate(_games, _s.Tracker.GetUsageFor(_user), _s.Clock.Now.Date);

        TotalGamesText.Text = stats.TotalGames.ToString();
        LockedGamesText.Text = stats.LockedGames.ToString();
        ActiveRulesText.Text = stats.LockedGames.ToString();
        TodayUsageText.Text = DashboardService.FormatDuration(stats.TodaySeconds);
        YesterdayText.Text = $"Yesterday: {DashboardService.FormatDuration(stats.YesterdaySeconds)}";

        // ---- Weekly bars ----
        string[] days = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
        int todayIndex = ((int)_s.Clock.Now.DayOfWeek + 6) % 7;
        int max = Math.Max(1, stats.WeekSeconds.Max());
        var bars = new List<BarItem>();
        for (int i = 0; i < 7; i++)
        {
            bars.Add(new BarItem
            {
                Day = days[i],
                BarHeight = Math.Max(4, stats.WeekSeconds[i] * MaxBarHeight / max),
                Tooltip = $"{days[i]}: {DashboardService.FormatDuration(stats.WeekSeconds[i])}",
                BarBrush = i == todayIndex
                    ? (Brush)FindResource("AccentGradient")
                    : new SolidColorBrush(Color.FromArgb(0xB0, 0x5B, 0x7C, 0xFF))
            });
        }
        WeekBars.ItemsSource = bars;
        WeekTotalText.Text = $"This Week · {DashboardService.FormatDuration(stats.WeekSeconds.Sum())}";
        ChartEmptyText.Visibility = stats.HasUsageData ? Visibility.Collapsed : Visibility.Visible;
        WeekBars.Opacity = stats.HasUsageData ? 1 : 0.35;

        // ---- Donut: locked share of all games ----
        DonutTotalText.Text = stats.TotalGames.ToString();
        double lockedShare = stats.TotalGames == 0 ? 0 : (double)stats.LockedGames / stats.TotalGames;
        LegendLockedText.Text = $"{stats.LockedGames} ({lockedShare:P0})";
        LegendUnlockedText.Text = $"{stats.UnlockedGames} ({(stats.TotalGames == 0 ? 0 : 1 - lockedShare):P0})";
        DonutBase.Stroke = stats.TotalGames == 0 ? new SolidColorBrush(Color.FromArgb(0x33, 255, 255, 255))
                                                 : (Brush)FindResource("UnlockedBrush");
        DrawDonut(lockedShare);
    }

    /// <summary>
    /// Draws the red "locked" part of the ring using a dashed outline:
    /// the dash is as long as the locked share of the circle.
    /// </summary>
    private void DrawDonut(double share)
    {
        double thickness = DonutLocked.StrokeThickness;
        double radius = (DonutBase.Width is double.NaN ? 140 : DonutBase.Width) / 2 - thickness / 2;
        double circumference = 2 * Math.PI * radius / thickness;   // dash lengths are measured in "thicknesses"
        DonutLocked.Visibility = share > 0 ? Visibility.Visible : Visibility.Collapsed;
        DonutLocked.StrokeDashArray = new DoubleCollection { share * circumference, circumference };
    }

    private void ShowRecentGames()
    {
        var recent = _games
            .OrderByDescending(g => g.LastPlayed ?? g.AddedOn)
            .Take(RecentGamesCount)
            .Select(g => new GameCardItem(g, canManage: IsParent))
            .ToList();

        RecentGamesList.ItemsSource = recent;
        RecentEmptyState.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowLibrary()
    {
        string search = SearchBox.Text.Trim();
        var list = _games.Where(g =>
                (_filter == "All"
                 || (_filter == "Locked" && g.IsLocked)
                 || g.Source == _filter)
                && (search == "" || g.Name.Contains(search, StringComparison.OrdinalIgnoreCase)))
            .Select(g => new GameCardItem(g, canManage: IsParent))
            .ToList();

        LibraryList.ItemsSource = list;
        LibraryCountText.Text = $"{_games.Count} games in library · showing {list.Count}";
        LibraryEmptyState.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LibraryEmptyText.Text = _games.Count == 0 ? "Your library is empty — click “Add Game”" : "No games match this filter";
    }

    private void ShowActivity()
    {
        var items = _s.Library.GetRecentActivity(15)
            .Select(a => new ActivityItem(a, _games.FirstOrDefault(g => g.Id == a.GameId)))
            .ToList();
        ActivityList.ItemsSource = items;
        ActivityEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ============================== PLAYTIME TRACKING + DAILY TIME LIMIT ==============================

    private bool _tickBusy;

    /// <summary>
    /// Every 5 seconds:
    ///   1. find which library games are running (any launcher, any way they were started),
    ///   2. add the real elapsed time to the signed-in user's usage and budget,
    ///   3. show the HUD when needed and, for a child, close games when their time is up.
    /// A slow check never overlaps the next one, and an error is logged instead of repeating a pop-up every 5 seconds.
    /// </summary>
    private async void TrackerTimer_Tick(object? sender, EventArgs e)
    {
        if (_tickBusy) return;   // the previous check is still running: skip this one
        _tickBusy = true;
        try
        {
            var now = _s.Clock.Now;
            // A child's games are checked even with an empty library (launcher games not in the library are closed too).
            var processes = _games.Count == 0 && IsParent
                ? new List<(int Id, string Path)>()
                : await Task.Run(_s.Tracker.GetRunningProcesses);   // off the UI thread
            // A locked game is being closed for a child, so it neither counts time nor pops the HUD.
            var countable = HasLimit ? _games.Where(g => !g.IsLocked).ToList() : _games;
            var running = countable.Count == 0
                ? new List<Game>()
                : _s.Tracker.Tick(Me, countable, processes.Select(p => p.Path), TrackerIntervalSeconds, now);

            // Real time since the last check (not a fixed number), counted once even if several games run.
            if (_running.Count > 0 || running.Count > 0)
                _s.Budget.Consume(Me, (now - _lastCheck).TotalSeconds, now);
            _lastCheck = now;
            _running = running;

            NowPlayingPill.Visibility = running.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            NowPlayingText.Text = string.Join(", ", running.Select(g => g.Name));
            if (running.Count > 0) ShowStats();

            UpdateTimerWindow();
            Enforce(processes, now);
            RetryWatcherIfNoLaunchers();
        }
        catch (Exception ex)
        {
            LogError(ex);   // try again at the next tick
        }
        finally
        {
            _tickBusy = false;
        }
    }

    private static void LogError(Exception ex)
    {
        try { File.AppendAllText(Path.Combine(AppPaths.DataFolder, "errors.log"), $"[{DateTime.Now}] {ex}\n\n"); }
        catch (IOException) { }
    }

    private string Me => _user.Username;
    private bool IsParent => AccessPolicy.IsParent(_user);
    /// <summary>True for a child: the daily limit applies. A parent has no limit.</summary>
    private bool HasLimit => AccessPolicy.HasTimeLimit(_user);
    private int DailyMinutes => _s.Limits.DailyMinutes;   // kept in memory, not re-read every second

    private List<Game> _running = new();
    private DateTime _lastCheck;   // set in the constructor (home clock)

    // ---------- The ONE timer window (HUD) ----------

    /// <summary>How long the HUD stays on screen each time it pops up.</summary>
    private static readonly TimeSpan HudShowTime = TimeSpan.FromSeconds(10);

    private TimerWindow? _timerWindow;
    private GlobalHotKey? _hudHotKey;
    private bool _wasPlaying;
    private int _lastHudStage = -1;   // 0 plenty of time, 1 ≤ 5 min, 2 ≤ 1 min, 3 time up

    private TimerWindow Hud
    {
        get
        {
            // No −5 / +5 on the HUD: a child may not change time, and a parent has no limit to change.
            return _timerWindow ??= new TimerWindow(CurrentTimerState, canAdjust: false);
        }
    }

    /// <summary>Alt+V shows (or hides) the HUD from anywhere, also inside a game, without taking focus.</summary>
    private void RegisterHudHotKey()
    {
        _hudHotKey = new GlobalHotKey(ModifierKeys.Alt, Key.V);
        _hudHotKey.Pressed += () => Hud.Toggle(HudShowTime);
        if (!_hudHotKey.IsRegistered)
            Loaded += (_, _) => ShowToast("Alt+V is already used by another program — the HUD shortcut is off");
    }

    /// <summary>What the timer shows. Between 5-second checks it keeps counting from the clock, so it moves smoothly.</summary>
    private TimerState CurrentTimerState()
    {
        var now = _s.Clock.Now;
        bool counting = _running.Count > 0;
        double unsaved = counting ? Math.Min(PlayTimeBudget.MaxSecondsPerStep, (now - _lastCheck).TotalSeconds) : 0;   // since the last check
        var day = _s.Budget.Today(Me, now);
        string title = counting ? string.Join(" + ", _running.Select(g => g.Name)) : "No game running";

        if (!HasLimit)
        {
            // Parent: no countdown. Show how long they have played today instead.
            var played = TimeSpan.FromSeconds(day.UsedSeconds + unsaved);
            return new TimerState(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), title, "Played today · Parent has no limit",
                counting, TimerMood.Normal, TimerRules.Format(played));
        }

        var remaining = _s.Budget.Remaining(Me, now, DailyMinutes) - TimeSpan.FromSeconds(unsaved);
        if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
        var limit = TimeSpan.FromMinutes(DailyMinutes) + TimeSpan.FromSeconds(day.ExtraSeconds);
        var mood = TimerRules.MoodFor(remaining);
        string note = mood switch
        {
            TimerMood.TimeUp => _running.Count > 0 ? "Time used up — closing game" : "Today's time is used up",
            TimerMood.Warning => remaining <= TimerRules.LastWarningAt ? "Under 1 minute — save now!" : "5 minutes left — save soon",
            _ => counting ? $"Used today: {TimerRules.Format(TimeSpan.FromSeconds(day.UsedSeconds))}" : "Counts only while a game runs"
        };
        return new TimerState(remaining, limit, title, note, counting, mood, TimerRules.Format(remaining));
    }

    /// <summary>
    /// The HUD is not on screen all the time. It pops up for 10 seconds when a game starts and each time
    /// the time gets short (5 minutes left, 1 minute left, time up); Alt+V shows it whenever the player wants.
    /// </summary>
    private void UpdateTimerWindow()
    {
        bool playing = _running.Count > 0;
        SetGamingMode(playing);
        if (!playing)
        {
            _wasPlaying = false;     // the next game pops the HUD again
            _lastHudStage = -1;
            return;                  // a HUD already on screen still hides itself after its 10 seconds
        }

        var remaining = HasLimit ? _s.Budget.Remaining(Me, _s.Clock.Now, DailyMinutes) : TimeSpan.MaxValue;
        int stage = remaining <= TimeSpan.Zero ? 3
                  : remaining <= TimerRules.LastWarningAt ? 2
                  : remaining <= TimerRules.WarningAt ? 1
                  : 0;
        bool pop = !_wasPlaying || stage > _lastHudStage;   // a game just started, or the time got shorter
        _wasPlaying = true;
        _lastHudStage = stage;   // goes down again when the parent adds time, so later warnings pop again

        if (pop) Hud.ShowFor(HudShowTime);
    }

    // ---------- Game check: what may run right now (however it was started) ----------

    private GameGuard? _guard;

    /// <summary>
    /// Child only (a parent is never limited). Every 5 seconds, whatever started the game (GAMORAX, Steam,
    /// a desktop shortcut...): locked games, launcher games that are not in the library, and, once this child's
    /// time is used up, every library game are asked to close, and ended 10 seconds later if still running.
    /// Another child who signs in afterwards has their own budget and can play.
    /// </summary>
    private void Enforce(List<(int Id, string Path)> processes, DateTime now)
    {
        if (!HasLimit) return;
        bool usedUp = _s.Budget.IsUsedUp(Me, now, DailyMinutes);
        _guard ??= new GameGuard(_s.Closer);
        string? message = _guard.Apply(GameRules.WhatMustClose(_user, _games, processes, usedUp));
        if (message != null) ShowToast(message);
    }

    /// <summary>
    /// While a game runs GAMORAX lowers its own CPU priority, so Windows always gives the game
    /// the CPU first (no lag in online matches). Back to normal when no game is running.
    /// </summary>
    private void SetGamingMode(bool gaming)
    {
        try
        {
            System.Diagnostics.Process.GetCurrentProcess().PriorityClass =
                gaming ? System.Diagnostics.ProcessPriorityClass.BelowNormal : System.Diagnostics.ProcessPriorityClass.Normal;
        }
        catch (System.ComponentModel.Win32Exception) { /* not allowed: keep current priority */ }
    }

    private int _ticksSinceWatcherCheck;

    /// <summary>Steam/Epic not installed when GAMORAX started? Look for their folders again every 2 minutes.</summary>
    private void RetryWatcherIfNoLaunchers()
    {
        if (++_ticksSinceWatcherCheck < 120 / TrackerIntervalSeconds || _installWatcher == null || _installWatcher.WatchedFolderCount > 0) return;
        _ticksSinceWatcherCheck = 0;
        _installWatcher.Dispose();
        StartInstallWatcher();
    }

    // ============================== AUTO-DETECT NEW INSTALLS ==============================

    private InstallWatcher? _installWatcher;

    /// <summary>
    /// Watches the Steam/Epic install folders (and checks once for games installed while GAMORAX was closed).
    /// It only NOTICES new games: it tells the user and marks the Auto-Detect Games quick action, which is
    /// what actually adds them (with the spinner and the per-launcher result).
    /// </summary>
    private void StartInstallWatcher()
    {
        _installWatcher = InstallWatcher.CreateDefault(_s.Scanner, _s.Library.IsDuplicate);
        _installWatcher.NewGamesFound += games => Dispatcher.BeginInvoke(() => NoticeNewGames(games));
        Task.Run(() => _installWatcher.CheckNow());
    }

    private readonly HashSet<string> _noticed = new(StringComparer.OrdinalIgnoreCase);   // names already announced

    private void NoticeNewGames(List<Game> games)
    {
        var fresh = games.Where(g => !_s.Library.IsDuplicate(g) && _noticed.Add(g.Name)).ToList();
        if (fresh.Count == 0) return;

        string what = fresh.Count == 1 ? $"New game installed: {fresh[0].Name}" : $"{fresh.Count} new games installed";
        ShowToast($"{what} — use Auto-Detect Games to add it" + (IsParent ? "" : "; a parent then unlocks it"));
        ShowWaitingGames();
    }

    /// <summary>The Auto-Detect quick action says how many noticed games are waiting to be added.</summary>
    private void ShowWaitingGames()
    {
        int waiting = _noticed.Count;
        DetectSubText.Text = waiting > 0
            ? $"{waiting} new game{(waiting == 1 ? "" : "s")} found · click to add"
            : IsParent ? "Find installed games and add them" : "Find games · a parent unlocks them";
        DetectSubText.Foreground = waiting > 0 ? (Brush)FindResource("UnlockedBrush") : (Brush)FindResource("TextMuted");
    }

    // ---------- Auto-detect on demand (Quick Actions) ----------

    /// <summary>The spinner stays at least this long, so a fast scan is still seen (the scan itself is not slowed down).</summary>
    private static readonly TimeSpan MinSpinnerTime = TimeSpan.FromMilliseconds(1200);
    private static readonly TimeSpan ResultTime = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Scans Steam, Epic, Riot and GOG now and adds every installed game that is not in the library yet.
    /// Same detection as the background InstallWatcher, but started by hand and shown on screen.
    /// A parent's finds are playable at once; a child's are added locked until a parent unlocks them
    /// (the rule lives in the backend: GameLibraryService.AddDetectedGames).
    /// </summary>
    private async void DetectGames_Click(object sender, RoutedEventArgs e)
    {
        if (DetectOverlay.Visibility == Visibility.Visible) return;

        DetectSpinner.Visibility = Visibility.Visible;
        DetectDoneIcon.Visibility = Visibility.Collapsed;
        DetectBreakdown.Visibility = Visibility.Collapsed;
        DetectTitle.Text = "Detecting games…";
        DetectText.Text = "Checking Steam, Epic Games, Riot Games and GOG installs on this PC";
        DetectOverlay.Visibility = Visibility.Visible;

        var started = Stopwatch.StartNew();
        try
        {
            var result = await Task.Run(_s.Scanner.ScanAll);          // off the UI thread
            int added = _s.Library.AddDetectedGames(result.Games, _user); // duplicates are skipped
            if (started.Elapsed < MinSpinnerTime) await Task.Delay(MinSpinnerTime - started.Elapsed);

            DetectTitle.Text = added switch
            {
                0 => "Library is up to date",
                1 => "1 new game added",
                _ => $"{added} new games added"
            };
            DetectText.Text = result.Games.Count == 0
                ? "No installed launcher games were found on this PC."
                : $"{result.Games.Count} installed game{(result.Games.Count == 1 ? "" : "s")} found · {result.Games.Count - added} already in the library";
            if (added > 0 && !IsParent)
                DetectText.Text += $"\n{(added == 1 ? "It is" : "They are")} locked until a parent unlocks {(added == 1 ? "it" : "them")}.";
            string[] launchers = { GameSources.Steam, GameSources.Epic, GameSources.Riot, GameSources.Gog };
            DetectBreakdown.Text = string.Join("   ·   ", launchers.Select(l => $"{l}: {result.Games.Count(g => g.Source == l)}"))
                                   + (result.Problems.Count > 0 ? "\nCould not read: " + string.Join("; ", result.Problems) : "");
            DetectBreakdown.Visibility = Visibility.Visible;
            _noticed.Clear();          // everything the background watcher noticed is handled now
            ShowWaitingGames();
            if (added > 0) RefreshAll();
        }
        catch (Exception ex)
        {
            LogError(ex);
            DetectTitle.Text = "Detection failed";
            DetectText.Text = ex.Message;
        }

        DetectSpinner.Visibility = Visibility.Collapsed;
        DetectDoneIcon.Visibility = Visibility.Visible;
        await Task.Delay(ResultTime);
        DetectOverlay.Visibility = Visibility.Collapsed;
    }

    // ============================== NAVIGATION ==============================

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        string page = (string)((Button)sender).CommandParameter;
        ShowPage(page);
    }

    private void ShowPage(string page)
    {
        DashboardPage.Visibility = page == "Dashboard" ? Visibility.Visible : Visibility.Collapsed;
        GamesPage.Visibility = page == "Games" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;
        if (page == "Settings") { ShowSettings(); ShowSettingsTab(about: false); }
        bool comingSoon = page is not ("Dashboard" or "Games" or "Settings");
        ComingSoonPage.Visibility = comingSoon ? Visibility.Visible : Visibility.Collapsed;
        ComingSoonTitle.Text = page;

        // Highlight the selected menu item.
        foreach (var nav in new[] { NavDashboard, NavGames, NavLockRules, NavReports, NavParental, NavSettings })
            nav.Tag = (string)nav.CommandParameter == page ? "Selected" : null;
    }

    private void ViewAll_Click(object sender, RoutedEventArgs e) => ShowPage("Games");

    /// <summary>Parent sets the daily play-time limit: every child gets this many minutes of their own each day.</summary>
    private void SetLockRule_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireParent()) return;
        var dialog = new LimitWindow(DailyMinutes) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        string? error = _s.Limits.SetDailyMinutes(_user, dialog.Minutes);
        ShowToast(error ?? $"Daily limit set to {dialog.Minutes} minutes per child");
        LimitSubText.Text = $"{DailyMinutes} min per child per day";
        _timerWindow?.Refresh();
    }

    /// <summary>Parent gives one child more (or less) play time for today only.</summary>
    private void ExtraTime_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireParent()) return;
        var dialog = new ExtraTimeWindow(_s.Budget, _s.Limits, _s.Clock, _user, _s.Auth.GetChildren()) { Owner = this };
        dialog.ShowDialog();
        if (dialog.Summary != null) ShowToast(dialog.Summary);
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (SearchBox.Text.Length > 0 && GamesPage.Visibility != Visibility.Visible)
            ShowPage("Games");
        ShowLibrary();
    }

    private void Filter_Click(object sender, RoutedEventArgs e)
    {
        var clicked = (Button)sender;
        _filter = (string)clicked.Content;
        foreach (Button chip in FilterChips.Children)
            chip.Tag = chip == clicked ? "Selected" : null;
        ShowLibrary();
    }

    // ============================== GAME ACTIONS ==============================

    private void AddGame_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireParent()) return;

        var dialog = new AddGameWindow(_s.Scanner, _s.Library, _user) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            RefreshAll();
            ShowToast(dialog.AddedCount == 1 ? "1 game added to your library" : $"{dialog.AddedCount} games added to your library");
        }
    }

    private void Card_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => Play(GetGame(sender));
    private void MenuPlay_Click(object sender, RoutedEventArgs e) => Play(GetGame(sender));
    private void Lock_Click(object sender, RoutedEventArgs e) => ToggleLock(GetGame(sender));
    private void MenuLock_Click(object sender, RoutedEventArgs e) => ToggleLock(GetGame(sender));

    private void MenuFolder_Click(object sender, RoutedEventArgs e)
    {
        var game = GetGame(sender);
        if (game != null && Directory.Exists(game.InstallPath))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{game.InstallPath}\"") { UseShellExecute = true });
        else
            ShowToast("Install folder not found.");
    }

    private void MenuRemove_Click(object sender, RoutedEventArgs e)
    {
        var game = GetGame(sender);
        if (game == null || !RequireParent()) return;

        var answer = MessageBox.Show($"Remove \"{game.Name}\" from the GAMORAX library?\n(The game itself is not uninstalled.)",
            "Remove game", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        _s.Library.RemoveGame(_user, game.Id);
        RefreshAll();
        ShowToast($"{game.Name} removed from library");
    }

    private void Play(Game? game)
    {
        if (game == null) return;

        // Time check (children only): no new game once this child's time for today is used up.
        if (HasLimit && _s.Budget.IsUsedUp(Me, _s.Clock.Now, DailyMinutes))
        {
            ShowToast("Your play time for today is used up. Come back tomorrow.");
            return;
        }

        var (success, message) = _s.Library.Launch(game);
        ShowToast(message);
        if (success) RefreshAll();
        // The timer appears within 5 seconds, as soon as the game's process is seen running.
    }

    private void ToggleLock(Game? game)
    {
        if (game == null || !RequireParent()) return;
        _s.Library.SetLocked(_user, game.Id, !game.IsLocked);   // `game` keeps the OLD state, so the message below is right
        RefreshAll();
        ShowToast(game.IsLocked ? $"{game.Name} unlocked" : $"{game.Name} locked");
    }

    /// <summary>Gets the game behind a clicked card, button or menu item.</summary>
    private static Game? GetGame(object sender) =>
        ((sender as FrameworkElement)?.DataContext as GameCardItem)?.Game;

    /// <summary>Only parents may add, lock or remove games (the buttons are hidden for a child; the backend checks too).</summary>
    private bool RequireParent()
    {
        if (IsParent) return true;
        ShowToast("Only a parent account can do this.");
        return false;
    }

    // ============================== TOAST ==============================

    private void ShowToast(string message)
    {
        ToastText.Text = message;
        Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)));
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(300)));
    }

    // ============================== SETTINGS ==============================

    /// <summary>One row in Settings → Children.</summary>
    public record ChildRow(string Username, string DisplayName, string Initials, string Details)
    {
        public string ResetLabel => $"Reset password for {DisplayName}";
        public string RemoveLabel => $"Remove {DisplayName}";
    }

    private void SettingsTab_Click(object sender, RoutedEventArgs e) => ShowSettingsTab(about: sender == SettingsTabAbout);

    /// <summary>Settings has two tabs: "Manage Children" ("Account" for a child) and "About".</summary>
    private void ShowSettingsTab(bool about)
    {
        SettingsMainPanel.Visibility = about ? Visibility.Collapsed : Visibility.Visible;
        AboutPanel.Visibility = about ? Visibility.Visible : Visibility.Collapsed;
        SettingsTabMain.Tag = about ? null : "Selected";
        SettingsTabAbout.Tag = about ? "Selected" : null;
    }

    private void ShowSettings()
    {
        SettingsTabMainText.Text = IsParent ? "  Manage Children" : "  Account";
        ChildrenCard.Visibility = IsParent ? Visibility.Visible : Visibility.Collapsed;
        ParentSecurityPanel.Visibility = IsParent ? Visibility.Visible : Visibility.Collapsed;
        AccountText.Text = IsParent
            ? $"Signed in as {_user.DisplayName} (@{_user.Username}) · Parent, the only account that can manage games, limits and children."
            : $"Signed in as {_user.DisplayName} (@{_user.Username}) · Child · {DailyMinutes} min of play time per day. Ask a parent if you forget your password.";

        var version = typeof(MainWindow).Assembly.GetName().Version;
        VersionText.Text = $"Version {version?.ToString(3) ?? "1.0.0"} · Final Year Project";
        DataFolderText.Text = $"Data folder: {AppPaths.DataFolder}";

        if (!IsParent) return;
        var home = _s.Clock.HomeZone;
        var windows = _s.Clock.CurrentWindowsZone;
        bool differs = windows.Id != home.Id;
        TimeZoneText.Text = $"{home.DisplayName}. Days (and daily play time) start at midnight here."
            + (differs ? $"\n⚠ Windows is now set to {windows.DisplayName}. Changing the Windows time zone does not give anyone a new day." : "");
        UseWindowsZoneButton.Visibility = differs ? Visibility.Visible : Visibility.Collapsed;

        RecoveryStatusText.Text = _s.Auth.HasRecoveryKey(_user)
            ? "Lets you reset the parent password if you forget it. Lost it? Create a new one; the old key stops working."
            : "No recovery key yet. Create one now, so a forgotten parent password can be reset.";

        var children = _s.Auth.GetChildren();
        ChildrenList.ItemsSource = children.Select(c => new ChildRow(
            c.Username, c.DisplayName,
            string.Concat(c.DisplayName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpper(w[0]))),
            $"@{c.Username} · added {c.CreatedOn:MMM d, yyyy}")).ToList();
        NoChildrenText.Visibility = children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddChild_Click(object sender, RoutedEventArgs e) => OpenChildDialog(null);

    private void ResetChildPassword_Click(object sender, RoutedEventArgs e) =>
        OpenChildDialog(_s.Auth.GetChildren().FirstOrDefault(c => c.Username == (string)((Button)sender).Tag));

    private void OpenChildDialog(UserAccount? child)
    {
        if (!RequireParent()) return;
        var dialog = new ChildAccountWindow(_s.Auth, _user, child) { Owner = this };
        if (dialog.ShowDialog() != true || !IsLoaded) return;
        ShowSettings();
        ShowToast(dialog.Summary!);
    }

    private void RemoveChild_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireParent()) return;
        var child = _s.Auth.GetChildren().FirstOrDefault(c => c.Username == (string)((Button)sender).Tag);
        if (child == null) return;

        var answer = MessageBox.Show(this,
            $"Remove {child.DisplayName}'s account (@{child.Username})?\n\nTheir play time and usage history are deleted too. This cannot be undone.",
            "Remove child", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes || !IsLoaded) return;

        _s.Auth.RemoveChild(_user, child.Username);
        ShowSettings();
        ShowStats();
        ShowToast($"{child.DisplayName}'s account removed");
    }

    /// <summary>Parent moved to another time zone: make Windows' current zone the home zone.</summary>
    private void UseWindowsZone_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireParent()) return;
        _s.Clock.UseCurrentWindowsZone(_user);
        ShowSettings();
        RefreshAll();
        ShowToast($"Home time zone set to {_s.Clock.HomeZone.DisplayName}");
    }

    private void NewRecoveryKey_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireParent()) return;
        var answer = MessageBox.Show(this, "Create a new recovery key? The old key will stop working.",
            "Recovery key", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes || !IsLoaded) return;

        string key = _s.Auth.CreateNewRecoveryKey(_user);
        new RecoveryKeyWindow(key) { Owner = this }.ShowDialog();
        if (IsLoaded) ShowSettings();
    }

    // ============================== PARENT AUTO SIGN-OUT ==============================

    /// <summary>The parent is signed out after this long with no mouse or keyboard use anywhere on the PC.</summary>
    private static readonly TimeSpan ParentIdleLimit = TimeSpan.FromMinutes(10);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct LastInputInfo { public uint Size; public uint Time; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    /// <summary>Time since the last mouse or keyboard input on the whole PC (not only in GAMORAX).</summary>
    private static TimeSpan SystemIdleTime()
    {
        var info = new LastInputInfo { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref info)
            ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time))
            : TimeSpan.Zero;
    }

    /// <summary>Called every second by the clock timer. Children stay signed in: their own timer limits them.</summary>
    private void CheckParentIdle()
    {
        if (!IsParent || SystemIdleTime() < ParentIdleLimit) return;
        SignOut("You were signed out after 10 minutes without activity.");
    }

    // ============================== WINDOW ==============================

    private void Logout_Click(object sender, RoutedEventArgs e) => SignOut(null);

    private bool _closingAllowed;

    private void SignOut(string? notice)
    {
        if (_closingAllowed) return;   // already signing out
        foreach (Window owned in OwnedWindows) owned.Close();   // open dialogs close with the dashboard
        _s.Auth.Logout();
        new LoginWindow(_s, notice, _user.Role).Show();   // the toggle stays on the side that signed out
        _closingAllowed = true;
        Close();
    }

    /// <summary>
    /// ✕ / Alt+F4 sign out instead of quitting, so GAMORAX keeps checking games at the login screen
    /// (a child cannot switch the limits off by closing it). The parent can exit from Settings → Account.
    /// </summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_closingAllowed && !App.ExitAllowed)
        {
            e.Cancel = true;
            Dispatcher.BeginInvoke(() => SignOut(null));
        }
        base.OnClosing(e);
    }

    private void ExitApp_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireParent()) return;
        var answer = MessageBox.Show(this,
            "Exit GAMORAX completely?\n\nWhile it is closed, no time limits or game locks are checked.",
            "Exit GAMORAX", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes) App.ExitByParent();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => SignOut(null);

    /// <summary>When maximized, Windows hides ~7px of the edges, so add a little extra margin.</summary>
    private void Window_StateChanged(object? sender, EventArgs e)
    {
        bool max = WindowState == WindowState.Maximized;
        RootLayout.Margin = new Thickness(max ? 22 : 16);
        MaximizeButton.Content = max ? "" : "";
    }
}