global using static FocusGuard.Scaling;
using System;
using System.Drawing;
using System.Windows.Forms;

namespace FocusGuard;

/// <summary>
/// Sizes are written for Windows' 100% display scaling and turned into real pixels here, as each window is built. Windows
/// makes the words bigger by itself, so a size without this stays small and cuts them off at 125% or 150%.
/// Windows Forms' own scaling (AutoScaleDimensions) isn't used as well: it would count these twice, it misses anything added
/// to a window later, and it knows nothing about what is drawn by hand.
/// </summary>
internal static class Scaling
{
    /// <summary>1 at 100%, 1.5 at 150%. One for the whole app (or Setup, which uses this file too), as Windows gives it the main screen's (see Program: system aware).</summary>
    public static float Zoom { get; } = Read();

    private static float Read()
    {
        using var screen = Graphics.FromHwnd(IntPtr.Zero);
        return screen.DpiX / 96f;
    }

    public static int Px(int size) => (int)Math.Round(size * Zoom);
    public static Size PxSize(int width, int height) => new(Px(width), Px(height));
    public static Point PxPoint(int x, int y) => new(Px(x), Px(y));
    public static Padding PxPad(int all) => new(Px(all));
    public static Padding PxPad(int left, int top, int right, int bottom) => new(Px(left), Px(top), Px(right), Px(bottom));
}
