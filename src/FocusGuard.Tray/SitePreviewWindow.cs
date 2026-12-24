using System.Drawing.Drawing2D;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>Shows a parent the front page of a website their child asked for.</summary>
internal sealed class SitePreviewWindow : ChromeForm
{
    private readonly Label _note = new() { Dock = DockStyle.Bottom, Height = 44, Font = Theme.Hint, ForeColor = Theme.TextSecondary, BackColor = Theme.WindowBg, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(16, 0, 16, 0), UseMnemonic = false };
    private readonly Label _words = new() { Dock = DockStyle.Fill, Font = Theme.Body, ForeColor = Theme.TextSecondary, BackColor = Theme.WindowBg, TextAlign = ContentAlignment.MiddleCenter, Padding = new Padding(48), UseMnemonic = false };
    private readonly PictureBox _picture = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Theme.WindowBg, Visible = false };
    private readonly FlatButton _show = new("Show the picture", FlatButton.Kind.Primary) { Visible = false };
    private Image? _clear;

    /// <param name="load">Asks the service for the picture.</param>
    public SitePreviewWindow(string name, Func<Task<IpcResponse>> load)
    {
        Text = name;
        Icon = SystemIcons.Shield;
        Font = Theme.Body;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        KeyPreview = true;
        _words.Text = "Opening its front page. This can take a few seconds…";
        Controls.Add(_picture);
        Controls.Add(_words);
        Controls.Add(_note);
        Controls.Add(new TitleBar(this, name, Theme.Accent));
        _picture.Controls.Add(_show);
        _picture.Resize += (_, _) => PlaceButton();
        _show.Click += (_, _) => { _picture.Image = _clear; _show.Visible = false; };
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        ClientSize = new Size(672, 588);
        Load += async (_, _) => Show(await load());
    }

    private void PlaceButton()
    {
        _show.Location = new Point((_picture.Width - _show.Width) / 2, (_picture.Height - _show.Height) / 2);
        using var shape = Theme.Rounded(new Rectangle(1, 1, _show.Width - 2, _show.Height - 2), 6);
        _show.Region = new Region(shape); // No pale corners on the picture.
    }

    internal void Show(IpcResponse answer)
    {
        if (IsDisposed) return;
        if (answer.Preview?.Picture is not { } bytes)
        {
            _words.Text = answer.Preview is { Problem: { } problem } ? $"There’s no picture of this one, because {problem}.{(answer.Preview.About is { } what ? "\n\n" + what : "")}" : answer.Error ?? "That didn’t work. Try again.";
            return;
        }
        try
        {
            using var stream = new MemoryStream(bytes);
            using var picture = Image.FromStream(stream);
            _clear = new Bitmap(picture);
        }
        catch (ArgumentException)
        {
            _words.Text = $"There’s no picture of this one, because {SitePreviews.CantHere}.";
            return;
        }
        _note.Text = "Its front page today, seen from the PC and signed out." + (answer.Preview.About is { } about ? " " + about : answer.Preview.Blurred ? " FocusGuard doesn’t know this website, so the picture is blurred until you ask to see it." : "");
        _picture.Image = answer.Preview.Blurred ? Blur(_clear) : _clear;
        _show.Visible = answer.Preview.Blurred;
        _words.Visible = false;
        _picture.Visible = true;
        PlaceButton();
    }

    /// <summary>So coarse that only its colours are left.</summary>
    private static Bitmap Blur(Image clear)
    {
        using var tiny = new Bitmap(clear, new Size(16, 12));
        var blurred = new Bitmap(clear.Width, clear.Height);
        using var g = Graphics.FromImage(blurred);
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        using var edges = new System.Drawing.Imaging.ImageAttributes();
        edges.SetWrapMode(WrapMode.TileFlipXY);
        g.DrawImage(tiny, new Rectangle(Point.Empty, clear.Size), 0, 0, tiny.Width, tiny.Height, GraphicsUnit.Pixel, edges);
        return blurred;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (_picture.Image != _clear) _picture.Image?.Dispose();
            _clear?.Dispose();
        }
        base.Dispose(disposing);
    }
}
