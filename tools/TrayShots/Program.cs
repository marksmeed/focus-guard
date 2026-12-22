using System.Drawing.Imaging;
using System.Reflection;
using FocusGuard.Core;
using FocusGuard.Tray;

namespace TrayShots;

/// <summary>
/// TrayShots.exe &lt;folder&gt;: saves a picture of the Phones page with no phones, with a code, and with phones, then
/// the Activity page and the report dialog.
/// Fails when something on the page is cut off or covers something else.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var folder = Directory.CreateDirectory(args[0]).FullName;
        using var form = new ParentForm("1234");
        form.Show();
        var showPage = typeof(ParentForm).GetMethod("ShowPage", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var phones = (PhonesPage)typeof(ParentForm).GetField("_phones", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
        var faults = 0;
        var status = new StatusInfo { Enabled = true, PinSet = true, AppVersion = "0.7.0" };
        form.ShowStatus(status);
        // The Now page's Today strip with big counts, at the normal size and at the narrowest window.
        var games = new AppGroup { Id = "games", Name = "Games" };
        form.ShowStatus(status with { ClosedToday = 240, AskedToday = 5, AlertsToday = 20, Groups = new() { games }, UsedToday = new() { ["games"] = 0 } });
        showPage.Invoke(form, new object[] { "now" });
        SaveWhole("now-busy");
        var size = form.Size;
        form.Size = form.MinimumSize;
        SaveWhole("now-busy-narrow");
        form.Size = size;
        form.ShowStatus(status);
        showPage.Invoke(form, new object[] { "phones" });
        Save("phones-none");
        phones.ShowOffer(new PhoneOffer("https://focusguard.uk/app/#1." + new string('a', 22) + "." + new string('b', 22) + "." + new string('C', 87), DateTimeOffset.Now.AddMinutes(15)));
        Save("phones-code");
        form.ShowStatus(status with { Phones = new() { new("a", "Mum's iPhone", DateTimeOffset.Now, true), new("b", "Dad's Pixel", DateTimeOffset.Now, false) } });
        Save("phones-list");
        showPage.Invoke(form, new object[] { "activity" });
        Save("activity");
        var pages = (Dictionary<string, Control>)typeof(ParentForm).GetField("_pages", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
        showPage.Invoke(form, new object[] { "settings" });
        Save("settings");
        Check("settings", pages["settings"]);
        form.ShowStatus(status with { SeenApps = new() { new SeenApp { ExeName = "acme.exe", DisplayName = "Acme Tray", Path = @"C:\Program Files\Acme\acme.exe", Starts = 1, RuleId = "acme", RuleName = "Acme Tray", Group = Group.Always, Unchecked = true } } });
        showPage.Invoke(form, new object[] { "apps" });
        Save("apps");
        var groups = AppGroups.AddUtilities(AppGroups.Ensure(new LimiterConfig())).Groups;
        SeenApp Tool(string name) => new() { ExeName = name + ".exe", DisplayName = name, Path = $@"C:\Program Files\{name}\{name}.exe", RuleId = name, RuleName = name, Group = Group.Scheduled, GroupId = AppGroups.UtilitiesId, GroupName = "Utilities", GroupAlways = true, AutoSorted = true };
        form.ShowStatus(status with { Groups = groups, SeenApps = new() { Tool("7-Zip"), Tool("Google Drive"), Tool("WinRAR") } });
        Save("apps-utilities");
        showPage.Invoke(form, new object[] { "schedule" });
        foreach (var group in new[] { "games", AppGroups.UtilitiesId })
        {
            typeof(ParentForm).GetMethod("SelectGroup", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, new object[] { group });
            Save("schedule-" + group);
            Check("schedule-" + group, pages["schedule"]);
        }
        using (var report = new ReportDialog("FocusGuard 0.7.1, Windows 10.0.26100.0\nReport made 22 December 2026 10:00\nBlocking is on. Apps on no list are blocked.\n\nPrograms closed in the last 30 days: 1\n\nsndhelper.exe (Sound helper)\n  C:\\Program Files\\Sound Maker\\sndhelper.exe\n  Signed by: Sound Maker Ltd\n  Closed 14 times, last on 22 December 2026 09:12. Now: on no list.\n", "1234"))
        {
            report.Show();
            Application.DoEvents();
            using var picture = new Bitmap(report.Width, report.Height);
            report.DrawToBitmap(picture, new Rectangle(Point.Empty, report.Size));
            picture.Save(Path.Combine(folder, "report.png"), ImageFormat.Png);
            Check("report", report);
        }
        return faults == 0 ? 0 : 1;

        void Save(string name)
        {
            Application.DoEvents();
            using var picture = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(picture, new Rectangle(Point.Empty, form.Size));
            picture.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
            Console.WriteLine($"{name}: page {phones.Width} x {phones.Height}");
            Check(name, phones);
        }

        void SaveWhole(string name)
        {
            Application.DoEvents();
            using var picture = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(picture, new Rectangle(Point.Empty, form.Size));
            picture.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
            var strip = (Control)typeof(ParentForm).GetField("_todayGrid", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
            Console.WriteLine($"{name}: strip {strip.Width} x {strip.Height}");
            Check(name, strip);
        }

        void Check(string name, Control parent)
        {
            var shown = parent.Controls.Cast<Control>().Where(c => c.Visible).ToList();
            var area = parent.DisplayRectangle;
            foreach (var c in shown)
            {
                Console.WriteLine($"  {parent.GetType().Name} > {c.GetType().Name} {c.Bounds} {c.Text.ReplaceLineEndings(" / ")}");
                if (c.Left < 0 || c.Top < 0 || c.Right > parent.ClientSize.Width || c.Bottom > parent.ClientSize.Height) Fault($"{c.GetType().Name} \"{c.Text}\" is cut off: {c.Bounds} in {parent.ClientSize}, inner area {area}");
                if (c is Label or ButtonBase)
                {
                    var needs = c.GetPreferredSize(c is Label ? new Size(c.Width, 0) : Size.Empty);
                    if (needs.Width > c.Width || needs.Height > c.Height) Fault($"\"{c.Text}\" needs {needs} but has {c.Size}");
                }
                foreach (var other in shown.Where(o => o != c && shown.IndexOf(o) > shown.IndexOf(c) && o.Bounds.IntersectsWith(c.Bounds)))
                    Fault($"{c.GetType().Name} \"{c.Text}\" covers {other.GetType().Name} \"{other.Text}\"");
                Check(name, c);
            }

            void Fault(string what) { faults++; Console.WriteLine($"FAULT {name}: {what}"); }
        }
    }
}
