using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace PcHealth.Core;

/// <summary>
/// A system-wide keyboard shortcut (default Ctrl+Alt+H) that brings the main window to the front
/// from any app. Uses RegisterHotKey on a hidden message window.
/// </summary>
public static class Hotkey
{
    private const int Id = 0x4843; // "HC"
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8, MOD_NOREPEAT = 0x4000;
    private static HwndSource? _window;
    private static bool _registered;

    /// <summary>Registers (or removes) the shortcut from the settings. Returns a Japanese problem text, or null when it works.</summary>
    public static string? Apply()
    {
        if (_window == null)
        {
            _window = new HwndSource(new HwndSourceParameters("PcHealthHotkey") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) /* HWND_MESSAGE */ });
            _window.AddHook(WndProc);
        }
        if (_registered) { UnregisterHotKey(_window.Handle, Id); _registered = false; }
        var s = App.Settings;
        if (!s.HotkeyEnabled) return null;
        if (!TryParse(s.Hotkey, out uint mods, out uint vk)) return $"「{s.Hotkey}」は組み合わせとして読めません";
        _registered = RegisterHotKey(_window.Handle, Id, mods | MOD_NOREPEAT, vk);
        return _registered ? null : $"{s.Hotkey.Replace("+", " + ")} はほかのアプリが使っています。別の組み合わせを選んでください。";
    }

    public static bool TryParse(string text, out uint mods, out uint vk)
    {
        mods = 0; vk = 0;
        foreach (var part in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= MOD_CONTROL; break;
                case "alt": mods |= MOD_ALT; break;
                case "shift": mods |= MOD_SHIFT; break;
                case "win": mods |= MOD_WIN; break;
                default:
                    if (!Enum.TryParse<Key>(part, true, out var key)) return false;
                    vk = (uint)KeyInterop.VirtualKeyFromKey(key);
                    break;
            }
        }
        return mods != 0 && vk != 0;
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == Id)
        {
            App.Current.ShowMain();
            handled = true;
        }
        return IntPtr.Zero;
    }

    public static void Dispose()
    {
        if (_window == null) return;
        if (_registered) UnregisterHotKey(_window.Handle, Id);
        _window.Dispose();
        _window = null;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
