using System.Runtime.InteropServices;

namespace FocusGuard.Tray;

/// <summary>
/// A window without the Windows title bar, in the same style as Setup: drawn with its own caption buttons,
/// dragged by any area handed to <see cref="DragFrom"/>, with a drop shadow and (optionally) resizable edges.
/// </summary>
internal class ChromeForm : Form
{
    private const int WM_NCHITTEST = 0x84;
    private const int WM_NCLBUTTONDOWN = 0xA1;
    private const int HTCAPTION = 2;
    private const int Grip = 6;

    public ChromeForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        DoubleBuffered = true;
        // No outline: the shadow and Windows 11's rounded corners mark the edge.
        BackColor = Color.White;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Rounding.Round(Handle);
    }

    /// <summary>When true, the window can be resized by its edges and corners.</summary>
    public bool Resizable { get; set; }

    /// <summary>Lets the window be moved by dragging these controls (empty space, headers, side panels).</summary>
    public void DragFrom(params Control[] controls)
    {
        foreach (var c in controls)
        {
            c.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                if (e.Clicks == 2 && Resizable) { ToggleMaximise(); return; }
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
            };
        }
    }

    public void ToggleMaximise()
    {
        MaximizedBounds = Screen.FromControl(this).WorkingArea; // don't cover the taskbar
        WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
            cp.Style |= 0x20000;      // WS_MINIMIZEBOX, so the taskbar button minimises and restores it
            if (!TakesFocusWhenShown) cp.ExStyle |= QuietTop.ExTopMost;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != WM_NCHITTEST || !Resizable || WindowState == FormWindowState.Maximized) return;
        var p = PointToClient(new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16))));
        var left = p.X < Grip;
        var right = p.X >= ClientSize.Width - Grip;
        var top = p.Y < Grip;
        var bottom = p.Y >= ClientSize.Height - Grip;
        var hit = (left, right, top, bottom) switch
        {
            (true, _, true, _) => 13,  // HTTOPLEFT
            (_, true, true, _) => 14,  // HTTOPRIGHT
            (true, _, _, true) => 16,  // HTBOTTOMLEFT
            (_, true, _, true) => 17,  // HTBOTTOMRIGHT
            (true, _, _, _) => 10,     // HTLEFT
            (_, true, _, _) => 11,     // HTRIGHT
            (_, _, true, _) => 12,     // HTTOP
            (_, _, _, true) => 15,     // HTBOTTOM
            _ => 0,
        };
        if (hit != 0) m.Result = (IntPtr)hit;
    }

    /// <summary>
    /// Windows often opens a window behind the active one when it was asked for from the tray (after a double-click, the
    /// PIN check runs first), so the box inside has the cursor but typing goes elsewhere. Bring the window to the front
    /// and make it active before the Shown handlers put the cursor in their first box.
    /// </summary>
    protected override void OnShown(EventArgs e)
    {
        if (TakesFocusWhenShown) BringToForeground();
        base.OnShown(e);
    }

    /// <summary>
    /// False for windows that pop up by themselves while someone is busy: they come up in front of everything, but don't take
    /// the keyboard. Such a window mustn't set TopMost (see <see cref="QuietTop"/>).
    /// </summary>
    protected virtual bool TakesFocusWhenShown => true;

    protected override bool ShowWithoutActivation => !TakesFocusWhenShown;

    internal void BringToForeground()
    {
        if (!IsHandleCreated) return;
        var foreground = GetForegroundWindow();
        if (foreground != Handle)
        {
            var theirs = GetWindowThreadProcessId(foreground, IntPtr.Zero);
            var ours = GetCurrentThreadId();
            // Joining a window that has stopped answering could hang this app too, so only try the plain way then.
            var attached = theirs != 0 && theirs != ours && !IsHungAppWindow(foreground) && AttachThreadInput(ours, theirs, true);
            try
            {
                BringWindowToTop(Handle);
                SetForegroundWindow(Handle);
            }
            finally
            {
                if (attached) AttachThreadInput(ours, theirs, false);
            }
        }
        Activate();
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr processId);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
}

/// <summary>
/// Keeps a window in front of everything without making it the one in use. The TopMost property can't do that: with it,
/// showing the window takes the keyboard, whatever ShowWithoutActivation says.
/// </summary>
internal static class QuietTop
{
    /// <summary>For the window's CreateParams.</summary>
    public const int ExTopMost = 0x8;
    private const uint NoSize = 0x1, NoMove = 0x2, NoActivate = 0x10;

    /// <summary>In front again, e.g. of a game that keeps itself on top.</summary>
    public static void Raise(Form window) => SetWindowPos(window.Handle, new IntPtr(-1), 0, 0, 0, 0, NoSize | NoMove | NoActivate);

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}

/// <summary>Minimise, maximise and close buttons drawn as Segoe icons, for windows without a Windows title bar.</summary>
internal sealed class CaptionButton : Label
{
    public const string Close = "\uE8BB";
    public const string Minimise = "\uE921";
    public const string Maximise = "\uE922";

    private readonly Color _back;
    private readonly Color _fore;

    public CaptionButton(string glyph, Color back, Color fore)
    {
        _back = back;
        _fore = fore;
        Text = glyph;
        Font = Theme.Icon(9f);
        AutoSize = false;
        Size = new Size(46, 34);
        TextAlign = ContentAlignment.MiddleCenter;
        BackColor = back;
        ForeColor = fore;
        Margin = Padding.Empty;
        new ToolTip().SetToolTip(this, glyph == Close ? "Close" : glyph == Minimise ? "Minimise" : "Maximise");
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        if (Text == Close) { BackColor = Color.FromArgb(196, 43, 28); ForeColor = Color.White; }
        else BackColor = ControlPaint.Dark(_back, 0.05f);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        BackColor = _back;
        ForeColor = _fore;
    }
}

/// <summary>A coloured title bar for small windows: logo, "FocusCollie" and a close button. The window is dragged by it.</summary>
internal sealed class TitleBar : Panel
{
    private readonly Label _title;
    private readonly Label _shield;
    private readonly CaptionButton _close;

    public TitleBar(ChromeForm form, string title, Color back)
    {
        Dock = DockStyle.Top;
        Height = 34;
        BackColor = back;
        _shield = new Label
        {
            Text = Theme.Mark is null ? Theme.Glyph.Shield : "", Font = Theme.Icon(11f), ForeColor = Color.White, AutoSize = false, Size = new Size(30, 34),
            Image = Theme.Mark is { } mark ? new Bitmap(mark, new Size(20, 20)) : null, ImageAlign = ContentAlignment.MiddleCenter,
            Location = new Point(10, 0), TextAlign = ContentAlignment.MiddleCenter, BackColor = back,
        };
        _title = new Label
        {
            Text = title, Font = Theme.BodyBold, ForeColor = Color.White, AutoSize = true, Location = new Point(40, 8), BackColor = back,
        };
        _close = new CaptionButton(CaptionButton.Close, back, Color.White) { Dock = DockStyle.Right };
        _close.Click += (_, _) => form.Close();
        Controls.AddRange(new Control[] { _close, _shield, _title });
        form.DragFrom(this, _title, _shield);
    }

    /// <summary>Recolours the bar, e.g. amber for "closes soon" and rose for "was closed".</summary>
    public void SetColour(Color back)
    {
        BackColor = _shield.BackColor = _title.BackColor = back;
        _close.BackColor = back;
    }
}

/// <summary>Menus in the FocusGuard style: white, teal highlight, thin border, Segoe text.</summary>
internal sealed class MenuRenderer : ToolStripProfessionalRenderer
{
    public MenuRenderer() : base(new Colours()) { RoundedEdges = false; }

    public static void Apply(ToolStrip menu)
    {
        if (menu is ToolStripDropDown dropDown) dropDown.HandleCreated += (_, _) => Rounding.Round(dropDown.Handle, small: true);
        menu.Renderer = new MenuRenderer();
        menu.Font = Theme.Body;
        menu.BackColor = Color.White;
        menu.ForeColor = Theme.Text;
        menu.Padding = new Padding(4, 6, 4, 6);
        foreach (ToolStripItem item in menu.Items) Style(item);
        menu.ItemAdded += (_, e) => Style(e.Item);
    }

    private static void Style(ToolStripItem item)
    {
        item.ForeColor = Theme.Text;
        if (item is ToolStripMenuItem mi)
        {
            mi.Padding = new Padding(6, 6, 10, 6);
            if (mi.DropDown is ToolStripDropDownMenu dd && dd.Renderer is not MenuRenderer) Apply(dd);
        }
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Theme.Text : Theme.TextSecondary;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Theme.TextSecondary;
        base.OnRenderArrow(e);
    }

    private sealed class Colours : ProfessionalColorTable
    {
        private static readonly Color Hover = Theme.AccentLight;
        public override Color ToolStripDropDownBackground => Color.White;
        public override Color ImageMarginGradientBegin => Color.White;
        public override Color ImageMarginGradientMiddle => Color.White;
        public override Color ImageMarginGradientEnd => Color.White;
        public override Color MenuBorder => Theme.Border;
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color MenuItemPressedGradientBegin => Hover;
        public override Color MenuItemPressedGradientEnd => Hover;
        public override Color SeparatorDark => Theme.Border;
        public override Color SeparatorLight => Color.White;
    }
}

/// <summary>Rounded window corners on Windows 11 (ignored on Windows 10).</summary>
internal static class Rounding
{
    public static void Round(IntPtr hwnd, bool small = false)
    {
        try
        {
            var preference = small ? 3 : 2; // DWMWCP_ROUNDSMALL : DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref preference, sizeof(int));
        }
        catch
        {
            // Older Windows: square corners.
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
