using System.Windows;
using System.Windows.Controls;
using GAMORAX.Core.Application.Sessions;
using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.UI.Views;

/// <summary>
/// The parent picks a child and adds or removes minutes for TODAY only. Every click is saved at once
/// (through the backend, which checks that a parent is doing it and never goes below zero).
/// </summary>
public partial class ExtraTimeWindow : Window
{
    private readonly IPlayTimeBudget _budget;
    private readonly ITimeLimitSettings _limits;
    private readonly IHomeClock _clock;
    private readonly UserAccount _parent;
    private UserAccount? _child;

    public ExtraTimeWindow(IPlayTimeBudget budget, ITimeLimitSettings limits, IHomeClock clock, UserAccount parent, List<UserAccount> children)
    {
        InitializeComponent();
        _budget = budget;
        _limits = limits;
        _clock = clock;
        _parent = parent;

        foreach (var child in children)
        {
            var chip = new Button { Style = (Style)FindResource("ChipButton"), Content = child.DisplayName, DataContext = child, Margin = new Thickness(0, 0, 8, 6) };
            chip.Click += (_, _) => Select(child, chip);
            ChildChips.Children.Add(chip);
        }

        bool any = children.Count > 0;
        NoChildrenText.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        ChildPanel.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (any) Select(children[0], (Button)ChildChips.Children[0]);
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
    }

    /// <summary>What was changed, for the dashboard's message after the dialog closes (null = nothing).</summary>
    public string? Summary { get; private set; }

    private void Select(UserAccount child, Button chip)
    {
        _child = child;
        foreach (Button b in ChildChips.Children) b.Tag = b == chip ? "Selected" : null;
        ChangeText.Text = " ";
        ShowChild();
    }

    private void ShowChild()
    {
        if (_child == null) return;
        var now = _clock.Now;
        var day = _budget.Today(_child.Username, now);
        var left = _budget.Remaining(_child.Username, now, _limits.DailyMinutes);

        LeftText.Text = $"{TimerRules.Format(left)} left today";
        int extraMinutes = (int)Math.Round(day.ExtraSeconds / 60);
        string extra = extraMinutes > 0 ? $"+{extraMinutes}" : extraMinutes.ToString();
        DetailText.Text = $"{_child.DisplayName} · daily limit {_limits.DailyMinutes} min · extra today {extra} min · played {TimerRules.Format(TimeSpan.FromSeconds(day.UsedSeconds))}";
    }

    private void Adjust_Click(object sender, RoutedEventArgs e)
    {
        if (_child == null) return;
        int minutes = int.Parse((string)((Button)sender).Tag);
        var now = _clock.Now;
        var before = _budget.Remaining(_child.Username, now, _limits.DailyMinutes);
        var after = _budget.AdjustToday(_parent, _child.Username, minutes, _limits.DailyMinutes, now);

        if (minutes < 0 && before <= TimeSpan.Zero)
            ChangeText.Text = $"{_child.DisplayName} has no time left today — nothing to take away.";
        else
        {
            ChangeText.Text = minutes > 0
                ? $"Added {minutes} min for {_child.DisplayName} (today only)."
                : $"Removed {TimerRules.Format(before - after)} from {_child.DisplayName} (today only).";
            Summary = $"{_child.DisplayName} now has {TimerRules.Format(after)} left today";
        }
        ShowChild();
    }

    private void Done_Click(object sender, RoutedEventArgs e) => Close();   // every change is already saved
}
