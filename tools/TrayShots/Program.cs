using System.Drawing.Imaging;
using System.Reflection;
using FocusGuard.Core;
using FocusGuard.Tray;

namespace TrayShots;

/// <summary>
/// TrayShots.exe &lt;folder&gt;: saves a picture of the Phones page with no phones, with a code, and with phones, then
/// the Activity page, the Homework and PC time pages, the report dialog, the pop-ups, the time left over a full-screen window and the Requests page.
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
        var status = new StatusInfo { Enabled = true, PinSet = true, AppVersion = "0.7.0", SiteHistoryOn = true, SiteHistoryTold = true }; // Told, or a question would wait for an answer.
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
        phones.ShowOffer(new PhoneOffer("https://focusguard.uk/app/#1." + new string('a', 22) + "." + new string('b', 22) + "." + new string('C', 87) + "." + new string('d', 20), DateTimeOffset.Now.AddMinutes(15)));
        Save("phones-code");
        form.ShowStatus(status with { Phones = new() { new("a", "Mum's iPhone", DateTimeOffset.Now, true), new("b", "Dad's Pixel", DateTimeOffset.Now, false) } });
        Save("phones-list");
        showPage.Invoke(form, new object[] { "activity" });
        Save("activity");
        // Activity with repeats joined and a filter chosen.
        var list = typeof(ParentForm).GetField("_activity", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
        var now = DateTimeOffset.Now;
        var entries = new List<ActivityEntry>();
        for (var i = 0; i < 12; i++) entries.Add(new ActivityEntry(now.AddMinutes(-i), ActivityType.Blocked, "wa_3rd_party_host_64", "Not on the allowed list"));
        entries.Add(new ActivityEntry(now.AddMinutes(-20), ActivityType.Alert, "Safe Mode", "Windows was started in Safe Mode."));
        entries.Add(new ActivityEntry(now.AddMinutes(-30), ActivityType.Setting, "Parent panel", "Opened with the PIN at this PC"));
        list.GetType().GetMethod("SetEntries")!.Invoke(list, new object[] { entries, "Nothing here yet", ActivityList.NoActivity });
        Save("activity-joined");
        typeof(ParentForm).GetMethod("ShowActivity", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, new object[] { 1 });
        Save("activity-to-check");
        var pages = (Dictionary<string, Control>)typeof(ParentForm).GetField("_pages", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
        // Names long enough to need a second line.
        form.ShowStatus(status with { StopStartupApps = true, StartupStopped = new() { "Steam", "Discord", "Epic Games Launcher", "Battle.net Update Agent for Windows", "Spotify" } });
        showPage.Invoke(form, new object[] { "settings" });
        Save("settings");
        Check("settings", pages["settings"]);
        form.ShowStatus(status with { SeenApps = new() { new SeenApp { ExeName = "acme.exe", DisplayName = "Acme Tray", Path = @"C:\Program Files\Acme\acme.exe", Starts = 1, RuleId = "acme", RuleName = "Acme Tray", Group = Group.Always, Unchecked = true } } });
        showPage.Invoke(form, new object[] { "apps" });
        Save("apps");
        var groups = AppGroups.AddUtilities(AppGroups.Ensure(new LimiterConfig())).Groups;
        SeenApp Tool(string name) => new() { ExeName = name + ".exe", DisplayName = name, Path = $@"C:\Program Files\{name}\{name}.exe", RuleId = name, RuleName = name, Group = Group.Scheduled, GroupId = AppGroups.UtilitiesId, GroupName = "Utilities", GroupAlways = true, AutoSorted = true };
        form.ShowStatus(status with { Groups = groups, SeenApps = new() { Tool("7-Zip"), Tool("Google Drive"), Tool("WinRAR") } });
        SaveWindow("apps-utilities", form, check: false);
        showPage.Invoke(form, new object[] { "schedule" });
        foreach (var group in new[] { "games", AppGroups.UtilitiesId })
        {
            typeof(ParentForm).GetMethod("SelectGroup", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, new object[] { group });
            SaveWindow("schedule-" + group, form, check: false);
            Check("schedule-" + group, pages["schedule"]);
        }
        // Homework times on a group's chart, then the Homework page's three views, also at the narrowest window.
        var homework = status with
        {
            Homework = HomeworkTimes.Starter with { On = true }, Groups = AppGroups.Ensure(new LimiterConfig()).Groups, WebsitesOn = true,
            SeenApps = new() { new SeenApp { ExeName = "word.exe", DisplayName = "Microsoft Word", Path = @"C:\Program Files\Office\word.exe", RuleId = "word", RuleName = "Microsoft Word", Group = Group.Always, InHomework = true } },
        };
        form.ShowStatus(homework);
        typeof(ParentForm).GetMethod("SelectGroup", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, new object[] { "games" });
        SaveWindow("schedule-homework", form, check: false);
        Check("schedule-homework", pages["schedule"]);
        showPage.Invoke(form, new object[] { "homework" });
        var view = typeof(HomeworkPage).GetMethod("Show", BindingFlags.Instance | BindingFlags.NonPublic)!;
        foreach (var narrow in new[] { "", "-narrow" })
        {
            if (narrow.Length > 0) form.Size = form.MinimumSize;
            for (var i = 0; i < 3; i++)
            {
                view.Invoke(pages["homework"], new[] { Enum.ToObject(view.GetParameters()[0].ParameterType, i) });
                var name = "homework-" + new[] { "times", "works", "add" }[i] + narrow;
                SaveWindow(name, form, check: false);
                Check(name, pages["homework"]);
            }
        }
        form.Size = size;
        form.ShowStatus(status with { PcHours = PcHours.Starter with { On = true } });
        showPage.Invoke(form, new object[] { "pctime" });
        SaveWindow("pctime", form, check: false);
        Check("pctime", pages["pctime"]);
        form.Size = form.MinimumSize;
        // Off, with times that take two lines.
        form.ShowStatus(status with { PcHours = new PcHours { Schedule = AppGroups.StarterSchedule() } });
        SaveWindow("pctime-narrow", form, check: false);
        Check("pctime-narrow", pages["pctime"]);
        form.Size = size;
        form.ShowStatus(status);
        using (var report = new ReportDialog("FocusGuard 0.7.1, Windows 10.0.26100.0\nReport made 22 December 2026 10:00\nBlocking is on. Apps on no list are blocked.\n\nPrograms closed in the last 30 days: 1\n\nsndhelper.exe (Sound helper)\n  C:\\Program Files\\Sound Maker\\sndhelper.exe\n  Signed by: Sound Maker Ltd\n  Closed 14 times, last on 22 December 2026 09:12. Now: on no list.\n", "1234"))
        {
            report.Show();
            Application.DoEvents();
            using var picture = new Bitmap(report.Width, report.Height);
            report.DrawToBitmap(picture, new Rectangle(Point.Empty, report.Size));
            picture.Save(Path.Combine(folder, "report.png"), ImageFormat.Png);
            Check("report", report);
        }
        var soon = DateTimeOffset.Now.AddSeconds(28);
        using (var popUp = new BlockedDialog())
        {
            popUp.Add(new[] { "Steam", "Steam Client WebHelper", "Steam Client Service", "Counter-Strike 2" }
                .Select((n, i) => new NoticeItem($"app{i}", n, i == 3 ? NoticeKind.Closed : NoticeKind.Countdown, "Not on the allowed list") { ClosesAt = i == 3 ? null : soon }));
            popUp.Show();
            SaveWindow("several-closing", popUp);
        }
        using (var popUp = new BlockedDialog())
        {
            popUp.Add(Enumerable.Range(1, 9).Select(i => new NoticeItem($"app{i}", $"Game {i}", NoticeKind.Closed, "Blocked")));
            popUp.Show();
            SaveWindow("many-closed", popUp, check: false); // Its list scrolls.
        }
        using (var pin = new PinPromptDialog(about: "This allows 12 things for 15 minutes: " + string.Join(", ", Enumerable.Range(1, 12).Select(i => $"A program with quite a long name no. {i}")) + "."))
        {
            pin.Show();
            SaveWindow("pin-several", pin);
        }
        // The time left, over a window that fills the screen and has put itself on top, as some games do.
        using (var game = new Form { FormBorderStyle = FormBorderStyle.None, BackColor = Color.DarkSlateBlue, StartPosition = FormStartPosition.Manual, Bounds = Screen.PrimaryScreen!.Bounds, TopMost = true, Text = "Pretend game" })
        using (var bar = new TimeLeftWindow())
        {
            game.Show();
            // Windows can take a moment to make it the window in use.
            for (var tries = 0; tries < 20 && GetForegroundWindow() != game.Handle; tries++) { game.Activate(); Wait(250); }
            var before = GetForegroundWindow();
            Console.WriteLine($"time-left: the pretend game is in use: {before == game.Handle}");
            bar.Set(new() { new ClosingSoon("game", "Minecraft", DateTimeOffset.Now.AddSeconds(58), "Its time is up", Grace: true) }, null);
            StaysQuiet("time-left", bar);
            var corner = Screen.PrimaryScreen!.WorkingArea;
            if (bar.Right != corner.Right - 16 || bar.Bottom != corner.Bottom - 16) Fault($"time-left: at {bar.Bounds}, not in the bottom right corner of {corner}");
            SaveWindow("time-left", bar);
            game.TopMost = false;
            game.TopMost = true; // On top again, above the bar.
            game.BringToFront();
            Wait(1000);
            if (!Above(bar.Handle, game.Handle)) Fault("time-left: the game covers it");
            using var screen = new Bitmap(game.Width, game.Height);
            using (var g = Graphics.FromImage(screen)) g.CopyFromScreen(game.Location, Point.Empty, game.Size);
            screen.Save(Path.Combine(folder, "time-left-screen.png"), ImageFormat.Png);
            Console.WriteLine($"SHOT time-left-screen {Convert.ToBase64String(File.ReadAllBytes(Path.Combine(folder, "time-left-screen.png")))}");
            bar.Set(new() { new ClosingSoon("game", "A game with a name that is far too long to fit on one line of the bar in the corner", DateTimeOffset.Now.AddSeconds(58)), new ClosingSoon("two", "Steam", DateTimeOffset.Now.AddSeconds(58)) }, null);
            SaveWindow("time-left-long", bar);
            bar.Set(new(), 590);
            SaveWindow("time-left-pc", bar);
            bar.Set(new(), null);
            if (bar.Visible) Fault("time-left: it stays after nothing is closing");
            using (var popUp = new BlockedDialog())
            {
                popUp.Add(new[] { new NoticeItem("game", "Minecraft", NoticeKind.EndingSoon) { ClosesAt = DateTimeOffset.Now.AddMinutes(5) } });
                popUp.Show();
                QuietTop.Raise(popUp);
                StaysQuiet("pop-up", popUp);
            }
            using (var locks = new PcLocksSoonDialog(new PcTimeLeft(600, false, null)))
            {
                locks.Show();
                StaysQuiet("pc-locks-soon", locks);
            }

            // It has to stay up in front of the game, and never be the window in use, not even for a moment.
            void StaysQuiet(string name, Form window)
            {
                var looks = "";
                for (var look = 0; look < 40; look++)
                {
                    looks += !window.Visible ? "h" : GetForegroundWindow() != before ? "k" : !Above(window.Handle, game.Handle) ? "b" : ".";
                    Wait(50);
                }
                Console.WriteLine($"{name}: over 2 seconds: {looks}");
                if (looks.Contains('h')) Fault($"{name}: it isn't showing all the time");
                if (looks.Contains('k')) Fault($"{name}: it took the keyboard from the game");
                if (looks.Contains('b')) Fault($"{name}: the game covers it");
            }
        }
        var asked = DateTimeOffset.Now;
        form.ShowStatus(status with
        {
            PendingRequests = new() { new(asked, "a", "Steam", 30), new(asked, "b", "Steam Client WebHelper", 30), new(asked, "c", "Counter-Strike 2", 30), new(asked.AddMinutes(-3), "d", "Minecraft", 15) },
        });
        showPage.Invoke(form, new object[] { "requests" });
        SaveWindow("requests-several", form, check: false);
        showPage.Invoke(form, new object[] { "now" });
        SaveWindow("now-several", form, check: false);
        return faults == 0 ? 0 : 1;

        void Fault(string what) { faults++; Console.WriteLine($"FAULT {what}"); }

        static void Wait(int milliseconds)
        {
            for (var until = Environment.TickCount64 + milliseconds; Environment.TickCount64 < until; Thread.Sleep(20)) Application.DoEvents();
        }

        // Windows lists its windows from the front to the back.
        static bool Above(IntPtr first, IntPtr second)
        {
            for (var w = GetTopWindow(IntPtr.Zero); w != IntPtr.Zero; w = GetWindow(w, 2))
                if (w == first) return true;
                else if (w == second) return false;
            return false;
        }

        void SaveWindow(string name, Form window, bool check = true)
        {
            Application.DoEvents();
            using var picture = new Bitmap(window.Width, window.Height);
            window.DrawToBitmap(picture, new Rectangle(Point.Empty, window.Size));
            var file = Path.Combine(folder, name + ".png");
            picture.Save(file, ImageFormat.Png);
            Console.WriteLine($"SHOT {name} {Convert.ToBase64String(File.ReadAllBytes(file))}");
            if (check) Check(name, window);
        }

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
            // A page that scrolls can be taller than the window: what matters is that it fits in the part you can scroll to.
            var height = parent is ScrollableControl { AutoScroll: true } ? Math.Max(area.Bottom, parent.ClientSize.Height) : parent.ClientSize.Height;
            foreach (var c in shown)
            {
                Console.WriteLine($"  {parent.GetType().Name} > {c.GetType().Name} {c.Bounds} {c.Text.ReplaceLineEndings(" / ")}");
                if (c.Left < 0 || c.Top < 0 || c.Right > parent.ClientSize.Width || c.Bottom > height) Fault($"{c.GetType().Name} \"{c.Text}\" is cut off: {c.Bounds} in {parent.ClientSize}, inner area {area}");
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

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr parent);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint which);
}
