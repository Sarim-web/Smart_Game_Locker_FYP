using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace GAMORAX.Overlay;

/// <summary>
/// A system-wide keyboard shortcut (for example Alt+V) that works while a game is in front.
/// Windows sends the key press to GAMORAX only: the game does not receive it, and it keeps the
/// keyboard focus (nothing is clicked or activated). Uses a hidden message-only window, so no
/// keyboard hook is installed (anti-cheat friendly, no input lag).
/// </summary>
public sealed class GlobalHotKey : IDisposable
{
    private const int WmHotKey = 0x0312;
    private const uint ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModNoRepeat = 0x4000;
    private static readonly IntPtr MessageOnlyParent = new(-3);   // HWND_MESSAGE

    private static int _nextId = 0x4700;
    private readonly int _id = Interlocked.Increment(ref _nextId);
    private readonly HwndSource _window;

    public GlobalHotKey(ModifierKeys modifiers, Key key)
    {
        _window = new HwndSource(new HwndSourceParameters("GAMORAX hotkey") { ParentWindow = MessageOnlyParent, WindowStyle = 0 });
        _window.AddHook(WndProc);

        uint mods = ModNoRepeat   // holding the keys down fires once, not repeatedly
                    | (modifiers.HasFlag(ModifierKeys.Alt) ? ModAlt : 0)
                    | (modifiers.HasFlag(ModifierKeys.Control) ? ModControl : 0)
                    | (modifiers.HasFlag(ModifierKeys.Shift) ? ModShift : 0);
        IsRegistered = RegisterHotKey(_window.Handle, _id, mods, (uint)KeyInterop.VirtualKeyFromKey(key));
    }

    /// <summary>False when another program already owns this shortcut.</summary>
    public bool IsRegistered { get; }

    /// <summary>Raised on the UI thread each time the shortcut is pressed.</summary>
    public event Action? Pressed;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotKey && wParam.ToInt32() == _id)
        {
            Pressed?.Invoke();
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (IsRegistered) UnregisterHotKey(_window.Handle, _id);
        _window.RemoveHook(WndProc);
        _window.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
