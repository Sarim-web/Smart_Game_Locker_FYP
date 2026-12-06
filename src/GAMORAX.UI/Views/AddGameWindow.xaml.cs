using System.Windows;
using GAMORAX.UI.Helpers;
using Microsoft.Win32;
using GAMORAX.Core.Application.Library;
using GAMORAX.Core.Domain.Entities;
using GAMORAX.Core.Infrastructure.Catalog;

namespace GAMORAX.UI.Views;

/// <summary>One row in the "Add Games" list.</summary>
public class FoundGameItem
{
    public FoundGameItem(Game game, bool alreadyAdded)
    {
        Card = new GameCardItem(game);
        AlreadyAdded = alreadyAdded;
        IsSelected = !alreadyAdded;   // new games are ticked by default
    }

    public GameCardItem Card { get; }
    public bool AlreadyAdded { get; }
    public bool IsSelected { get; set; }
    public bool CanSelect => !AlreadyAdded;
    public Visibility AlreadyAddedVisibility => AlreadyAdded ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>
/// Dialog that scans the launchers (backend GameScanner) and lets the parent pick games.
/// Games already in the library are shown but cannot be ticked, so no duplicate shortcut is created.
/// </summary>
public partial class AddGameWindow : Window
{
    private readonly IGameScanner _scanner;
    private readonly IGameLibrary _library;
    private readonly UserAccount _parent;
    private List<FoundGameItem> _items = new();

    public AddGameWindow(IGameScanner scanner, IGameLibrary library, UserAccount parent)
    {
        InitializeComponent();
        _scanner = scanner;
        _library = library;
        _parent = parent;
    }

    /// <summary>How many games were really added (read by the dashboard after the dialog closes).</summary>
    public int AddedCount { get; private set; }

    private async void Window_Loaded(object sender, RoutedEventArgs e) => await ScanAsync();

    private async Task ScanAsync()
    {
        ShowState("", "Scanning launchers...", "Looking for Steam, Epic Games, Riot Games and GOG installs.", spinning: true);
        FoundList.ItemsSource = null;   // show the spinner, not the old list, while rescanning
        RescanButton.IsEnabled = false;
        var started = DateTime.Now;

        // Scanning reads many files, so run it in the background to keep the window responsive.
        var result = await Task.Run(() => _scanner.ScanAll());
        var shown = DateTime.Now - started;
        if (shown < TimeSpan.FromMilliseconds(800)) await Task.Delay(TimeSpan.FromMilliseconds(800) - shown);   // let the spinner be seen

        // Keep any .exe the user browsed for earlier, then add the scan results.
        var manual = _items.Where(i => i.Card.Game.Source == GameSources.Manual).ToList();
        _items = manual
            .Concat(result.Games.Select(g => new FoundGameItem(g, _library.IsDuplicate(g))))
            .ToList();

        ProblemsText.Text = result.Problems.Count > 0 ? "Some launchers could not be read: " + string.Join("; ", result.Problems) : "";
        ProblemsText.Visibility = result.Problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RescanButton.IsEnabled = true;
        ShowList();
    }

    private void ShowList()
    {
        FoundList.ItemsSource = null;
        FoundList.ItemsSource = _items;

        if (_items.Count == 0)
            ShowState("", "No launcher games found", "Steam, Epic Games, Riot Games or GOG games were not found on this PC. Use “Browse .exe...” to add a game manually.");
        else
            StatePanel.Visibility = Visibility.Collapsed;

        UpdateAddButton();
    }

    private void ShowState(string glyph, string title, string text, bool spinning = false)
    {
        StateSpinner.Visibility = spinning ? Visibility.Visible : Visibility.Collapsed;
        StateIcon.Visibility = spinning ? Visibility.Collapsed : Visibility.Visible;
        StateIcon.Text = glyph;
        StateTitle.Text = title;
        StateText.Text = text;
        StatePanel.Visibility = Visibility.Visible;
    }

    private void UpdateAddButton()
    {
        int count = _items.Count(i => i.IsSelected && i.CanSelect);
        AddButtonText.Text = $"Add Selected ({count})";
        AddButton.IsEnabled = count > 0;
    }

    private void Check_Click(object sender, RoutedEventArgs e) => UpdateAddButton();

    private async void Rescan_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    /// <summary>Lets the user pick any game .exe (standalone / other launchers).</summary>
    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose the game's .exe file",
            Filter = "Game executable (*.exe)|*.exe"
        };
        if (dialog.ShowDialog(this) != true) return;

        // A common mistake: picking the downloaded installer instead of the installed game.
        if (GameScanner.LooksLikeInstaller(dialog.FileName))
        {
            var answer = MessageBox.Show(this,
                "This looks like an installer or setup file, not the game itself.\n\n" +
                "Install the game first, then choose the game's own .exe from its install folder.\n\nAdd it anyway?",
                "Add Games", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
        }

        var game = GameScanner.FromExe(dialog.FileName);

        bool alreadyListed = _items.Any(i => GameLibraryService.SamePath(i.Card.Game.ExePath, game.ExePath));
        if (alreadyListed)
        {
            MessageBox.Show(this, $"{game.Name} is already in the list.", "Add Games", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _items.Insert(0, new FoundGameItem(game, _library.IsDuplicate(game)));
        ShowList();
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var selected = _items.Where(i => i.IsSelected && i.CanSelect).Select(i => i.Card.Game);
        AddedCount = _library.AddGames(_parent, selected);   // backend skips duplicates again, just in case
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
