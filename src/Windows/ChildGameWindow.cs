using System.Runtime.InteropServices;
using System.Text;

namespace Apap.Windows;

// The child first opens a launcher. Fit the actual game after it creates its window,
// including a new window after a restart. Leave subsequent manual adjustments alone.
public sealed class ChildGameWindow
{
    private Client _game;
    private string _path = "";
    private int _attempts, _stable;
    private bool _finished;

    public bool? Check(string gamePath)
    {
        if (string.IsNullOrWhiteSpace(gamePath)) return null;
        using var dpi = new WindowTarget.PhysicalPixels();
        if (_path != gamePath || !WindowTarget.TryMeasure(_game.Handle, out var client) || client.ProcessId != _game.ProcessId)
        {
            var window = WindowTarget.Find(new(ProcessName: Path.GetFileNameWithoutExtension(gamePath)));
            if (!WindowTarget.TryMeasure(window, out client)) return null;
            using var process = GameDevice.OpenProcess(0x1000, false, client.ProcessId);
            var path = new StringBuilder(32768);
            int size = path.Capacity;
            if (process.IsInvalid || !GameDevice.QueryFullProcessImageNameW(process, 0, path, ref size) ||
                !gamePath.Equals(path.ToString(), StringComparison.OrdinalIgnoreCase)) return null;
            _path = gamePath;
            _game = client;
            _attempts = _stable = 0;
            _finished = false;
        }
        if (_finished || client.Width < 800 || client.Height < 450) return null;
        var hwnd = client.Handle;
        const int caption = 0x00C00000, styleIndex = -16;
        var style = GetWindowLongPtrW(hwnd, styleIndex);
        if (style == 0) return null;
        bool framed = (style & caption) == caption;
        if (framed && !IsZoomed(hwnd) && client is { Width: 1920, Height: 1080, X: 0, Y: 0 })
        {
            if (++_stable < 5) return null;
            _finished = true;
            return true;
        }
        _stable = 0;
        if (++_attempts > 10)
        {
            _finished = true;
            return false;
        }
        if (IsZoomed(hwnd)) ShowWindowAsync(hwnd, 9); // SW_RESTORE before measuring the normal frame
        else if (!framed)
        {
            SetWindowLongPtrW(hwnd, styleIndex, style | caption);
            SetWindowPos(hwnd, 0, 0, 0, 0, 0, 0x4037); // async frame change, no move/size/activation/z-order
        }
        else if (WindowTarget.GetWindowRect(hwnd, out var outer))
        {
            // The child desktop itself is 1080p. Keep the entire client on it, with the frame outside.
            SetWindowPos(hwnd, 0, outer.Left - client.X, outer.Top - client.Y,
                1920 + outer.Right - outer.Left - client.Width, 1080 + outer.Bottom - outer.Top - client.Height,
                0x4014); // async, no activation or z-order change
        }
        return null;
    }

    [DllImport("user32")] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32")] private static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32")] private static extern nint GetWindowLongPtrW(nint hwnd, int index);
    [DllImport("user32")] private static extern nint SetWindowLongPtrW(nint hwnd, int index, nint value);
    [DllImport("user32")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
}
