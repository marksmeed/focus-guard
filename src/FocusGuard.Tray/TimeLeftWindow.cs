using System.Media;
using System.Runtime.InteropServices;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// A bar in the bottom right corner of the screen, above the taskbar, with the time left, shown over a full-screen game. It never takes the keyboard, clicks go
/// straight through it, and it puts itself back on top when a game does the same. A game that has the screen to itself
/// ("exclusive" full screen) can still hide it, so then the warning is spoken as well.
/// </summary>
internal sealed class TimeLeftWindow : Form
{
    /// <summary>The Windows tests look for this.</summary>
    public const string WindowTitle = "FocusCollie time left";
    private const int WidestText = 640;

    private readonly TimeLeftBar _bar = new();
    private readonly GlyphBadge _badge = new(40) { Location = PxPoint(16, 14) };
    private readonly Label _title = new() { AutoSize = true, MaximumSize = PxSize(WidestText, 0), Font = Theme.CardTitle, ForeColor = Color.White, Location = PxPoint(70, 11), UseMnemonic = false };
    private readonly Label _detail = new() { AutoSize = true, Font = Theme.Body, ForeColor = Color.White, Text = "Save your game or your work now." };
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 250 };
    private List<ClosingSoon> _closing = new();
    private long? _pcLocksAt;

    public TimeLeftWindow()
    {
        Text = WindowTitle;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Font = Theme.Body;
        Opacity = 0.94;
        Controls.AddRange(new Control[] { _badge, _title, _detail });
        _tick.Tick += (_, _) => Look();
        Disposed += (_, _) => _tick.Dispose();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= ExTransparent | ExLayered | ExNoActivate | ExToolWindow | QuietTop.ExTopMost;
            return p;
        }
    }

    /// <summary>Takes in the latest from the service. The bar counts down by itself in between.</summary>
    /// <param name="pcSecondsLeft">Until the PC locks, if that is soon.</param>
    public void Set(List<ClosingSoon> closing, int? pcSecondsLeft)
    {
        _closing = closing;
        _pcLocksAt = pcSecondsLeft is { } s ? Environment.TickCount64 + s * 1000L : null;
        Look();
        if (closing.Count > 0 || pcSecondsLeft is not null) _tick.Start(); else _tick.Stop();
    }

    private void Look()
    {
        var now = DateTimeOffset.Now;
        DateTimeOffset? locks = _pcLocksAt is { } at ? now.AddMilliseconds(at - Environment.TickCount64) : null;
        if (_bar.Update(_closing, locks, now) is not { } notice)
        {
            if (Visible) Hide();
            return;
        }
        ShowNotice(notice, ScreenInUse());
        if (!notice.Announce) return;
        SystemSounds.Exclamation.Play();
        if (HasScreenToItself()) Say(notice.Title);
    }

    internal void ShowNotice(TimeLeftNotice notice, Rectangle screen)
    {
        if (_title.Text != notice.Title || !Visible)
        {
            BackColor = notice.Urgent ? Theme.Warn : Theme.AccentDark;
            _badge.Set(Theme.Glyph.Hourglass, BackColor, Color.White);
            _title.Text = notice.Title;
            _detail.Location = new Point(Px(70), _title.Bottom + Px(2));
            ClientSize = new Size(Math.Max(_title.Right, _detail.Right) + Px(24), Math.Max(_detail.Bottom + Px(12), _badge.Bottom + Px(14)));
        }
        var place = new Point(screen.Right - Width - Px(16), screen.Bottom - Height - Px(16));
        if (Location != place) Location = place;
        if (!Visible) Show();
        QuietTop.Raise(this); // Games that keep themselves on top would cover it again.
    }

    /// <summary>The screen with the window being used, or the main one, without its taskbar.</summary>
    private static Rectangle ScreenInUse()
    {
        var window = GetForegroundWindow();
        return window != IntPtr.Zero ? Screen.FromHandle(window).WorkingArea : Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
    }

    private static bool HasScreenToItself() => SHQueryUserNotificationState(out var state) == 0 && state == Direct3DFullScreen;

    /// <summary>Says it with Windows' own voice, on a thread of its own because it takes a few seconds.</summary>
    private static void Say(string text)
    {
        var thread = new Thread(() =>
        {
            try
            {
                if (Type.GetTypeFromProgID("SAPI.SpVoice") is not { } type || Activator.CreateInstance(type) is not { } voice) return;
                type.InvokeMember("Speak", System.Reflection.BindingFlags.InvokeMethod, null, voice, new object[] { text, SpeakPlainText });
                Marshal.FinalReleaseComObject(voice);
            }
            catch (Exception ex) when (ex is COMException or System.Reflection.TargetInvocationException)
            {
                // No voice or no speakers. The sound and the bar are still there.
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private const int ExTransparent = 0x20, ExToolWindow = 0x80, ExLayered = 0x80000, ExNoActivate = 0x8000000;
    private const int Direct3DFullScreen = 3;
    /// <summary>So that a name with a &lt; in it isn't read as speech markup.</summary>
    private const int SpeakPlainText = 16;
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
}
