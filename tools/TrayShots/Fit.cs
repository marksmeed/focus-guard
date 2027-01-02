using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FocusGuard.Core;

namespace TrayShots;

/// <summary>Finds what is cut off or covers something else in a window. SetupShots uses this too, on .NET Framework.</summary>
internal static class Fit
{
    /// <summary>Prints everything in <paramref name="parent"/>, and a FAULT line for each thing that doesn't fit. Returns how many.</summary>
    public static int Check(string name, Control parent)
    {
        var faults = 0;
        var shown = parent.Controls.Cast<Control>().Where(c => c.Visible).ToList();
        var area = parent.DisplayRectangle;
        // A page that scrolls can be taller than the window: what matters is that it fits in the part you can scroll to.
        var height = parent is ScrollableControl { AutoScroll: true } ? Math.Max(area.Bottom, parent.ClientSize.Height) : parent.ClientSize.Height;
        foreach (var c in shown)
        {
            Console.WriteLine($"  {parent.GetType().Name} > {c.GetType().Name} {c.Bounds} {c.Text.Replace("\r\n", " / ").Replace("\n", " / ")}");
            if (c.Left < 0 || c.Top < Math.Min(0, area.Top) || c.Right > parent.ClientSize.Width || c.Bottom > height) Fault($"{c.GetType().Name} \"{c.Text}\" is cut off: {c.Bounds} in {parent.ClientSize}, inner area {area}");
            if (c is Label or ButtonBase)
            {
                var needs = c.GetPreferredSize(c is Label ? new Size(c.Width, 0) : Size.Empty);
                if (needs.Width > c.Width || needs.Height > c.Height) Fault($"\"{c.Text}\" needs {needs} but has {c.Size}");
            }
            foreach (var other in shown.Where(o => o != c && shown.IndexOf(o) > shown.IndexOf(c) && o.Bounds.IntersectsWith(c.Bounds)))
                Fault($"{c.GetType().Name} \"{c.Text}\" covers {other.GetType().Name} \"{other.Text}\"");
            faults += Check(name, c);
        }
        return faults;

        void Fault(string what) { faults++; Console.WriteLine($"FAULT {name}: {what}"); }
    }

    /// <summary>Draws everything in the language of SHOTS_LANGUAGE, such as "de". Each text that stays in English is printed once, as ENGLISH.</summary>
    public static void SpeakAsAsked()
    {
        var language = Environment.GetEnvironmentVariable("SHOTS_LANGUAGE") is { Length: > 0 } asked ? asked : "en";
        var said = new HashSet<string>();
        Words.LeftInEnglish = text => { if (said.Add(text)) Console.WriteLine("ENGLISH " + text.Replace("\r\n", " / ").Replace("\n", " / ")); };
        Words.Use(language);
        Words.WriteEnglish();
        Console.WriteLine("Language: " + Words.Language);
    }

    /// <summary>
    /// Whether this program was started at the scaling it was asked to draw (150, say). Without this a run at 100% would pass as one at 150%.
    /// </summary>
    public static bool RightScaling(string? percent)
    {
        var drawn = (int)Math.Round(FocusGuard.Scaling.Zoom * 100);
        Console.WriteLine($"Drawn at {drawn}%, on a screen of {Screen.PrimaryScreen!.Bounds.Size} with room for {Screen.PrimaryScreen.WorkingArea.Size}");
        if (percent is null || percent == drawn.ToString()) return true;
        Console.WriteLine($"FAULT it should be drawn at {percent}%");
        return false;
    }
}
