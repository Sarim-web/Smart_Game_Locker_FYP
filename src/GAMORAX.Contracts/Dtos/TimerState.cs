namespace GAMORAX.Contracts.Dtos;

/// <summary>What the countdown window should show right now.</summary>
public enum TimerMood
{
    Normal,     // plenty of time
    Warning,    // 5 minutes or less
    TimeUp      // budget used up
}

/// <summary>
/// Everything the timer overlay needs to draw itself. Built by the app every second;
/// the overlay only displays it (it has no logic of its own).
/// </summary>
/// <param name="TimeText">Remaining time already formatted, e.g. "59:30".</param>
public record TimerState(TimeSpan Remaining, TimeSpan DailyLimit, string Title, string Note, bool Counting,
    TimerMood Mood, string TimeText);
