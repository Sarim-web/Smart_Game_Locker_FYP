using System.Windows;
using GAMORAX.Core.Infrastructure.Storage;
using GAMORAX.UI.Views;

namespace GAMORAX.UI;

/// <summary>
/// Start-up: builds the backend services once (<see cref="AppServices.CreateLocal"/>) and hands them
/// to the first window. Every window receives the services through its constructor.
/// </summary>
public partial class App : Application
{
    /// <summary>
    /// True when GAMORAX may really close: the parent chose "Exit GAMORAX", or Windows is shutting down / signing out.
    /// Otherwise the windows refuse to close, so a child cannot stop the checks by closing GAMORAX.
    /// </summary>
    public static bool ExitAllowed { get; private set; }

    /// <summary>Parent only (the caller checks): closes GAMORAX completely.</summary>
    public static void ExitByParent()
    {
        ExitAllowed = true;
        Current.Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        ExitAllowed = true;   // never block Windows shutdown or sign-out
        base.OnSessionEnding(e);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // Show a friendly message instead of crashing on an unexpected error.
        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(AppPaths.DataFolder, "errors.log"),
                    $"[{DateTime.Now}] {args.Exception}\n\n");
            }
            catch (System.IO.IOException) { }
            MessageBox.Show(args.Exception.Message, "GAMORAX - Unexpected error",
                MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        base.OnStartup(e);

        if (!BecomeTheOnlyCopy())
        {
            Shutdown();   // the running copy has been brought to the front instead
            return;
        }

        var services = AppServices.CreateLocal(AppPaths.DataFolder);
        new LoginWindow(services).Show();
    }

    // ============================== ONE COPY ONLY ==============================

    private static System.Threading.Mutex? _onlyCopy;
    private static System.Threading.EventWaitHandle? _showRequest;

    /// <summary>
    /// Only one GAMORAX may run per data folder: two copies would both charge the same child (time counted
    /// twice) and only one could own the Alt+V hotkey. A second copy asks the first one to come to the front,
    /// then quits. The names include the data folder, so a test copy with its own GAMORAX_DATA_DIR still runs.
    /// </summary>
    private bool BecomeTheOnlyCopy()
    {
        string id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(AppPaths.DataFolder.ToLowerInvariant())))[..16];

        _onlyCopy = new System.Threading.Mutex(true, $@"Local\GAMORAX-{id}", out bool first);
        _showRequest = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, $@"Local\GAMORAX-show-{id}");

        if (!first)
        {
            _showRequest.Set();
            return false;
        }

        var listener = new System.Threading.Thread(() =>
        {
            while (_showRequest.WaitOne())
                Dispatcher.BeginInvoke(BringToFront);
        }) { IsBackground = true, Name = "GAMORAX second-copy listener" };
        listener.Start();
        return true;
    }

    /// <summary>Shows the open GAMORAX window (login screen or dashboard), also when it was minimised.</summary>
    private void BringToFront()
    {
        var window = Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && (w is LoginWindow || w is MainWindow))
                     ?? Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible);
        if (window == null) return;
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        window.Topmost = true;    // Windows may refuse a plain Activate from the background
        window.Topmost = false;
        window.Focus();
    }
}
