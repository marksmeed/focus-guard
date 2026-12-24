using System.Runtime.InteropServices;

namespace FocusGuard.Tray;

/// <summary>
/// Makes a change to many controls appear in one go. Windows draws each control by itself, and on many PCs waits for the
/// screen after each one, so a page with 30 of them can be seen filling in. Between Begin and Dispose nothing is drawn;
/// then everything is drawn out of sight and shown at once.
/// </summary>
internal readonly struct DrawnTogether : IDisposable
{
    private const int GwlExStyle = -20, WsExComposited = 0x02000000;
    private const uint Invalidate = 0x1, Erase = 0x4, AllChildren = 0x80, UpdateNow = 0x100;

    private readonly Control? _area;

    private DrawnTogether(Control area) => _area = area;

    public static DrawnTogether Begin(Control area)
    {
        if (!area.IsHandleCreated || !area.Visible) return default; // Not on the screen yet.
        SetComposited(area, true);
        return new DrawnTogether(area);
    }

    public void Dispose()
    {
        if (_area is not { IsDisposed: false, IsHandleCreated: true } area) return;
        RedrawWindow(area.Handle, IntPtr.Zero, IntPtr.Zero, Invalidate | Erase | AllChildren | UpdateNow);
        // Only for this one drawing: always on, every small change would draw the whole page again.
        SetComposited(area, false);
    }

    private static void SetComposited(Control area, bool on)
    {
        var style = GetWindowLong(area.Handle, GwlExStyle);
        SetWindowLong(area.Handle, GwlExStyle, on ? style | WsExComposited : style & ~WsExComposited);
    }

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr window, IntPtr area, IntPtr region, uint flags);
}
