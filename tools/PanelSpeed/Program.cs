using System.Diagnostics;
using System.Reflection;
using FocusGuard.Core;
using FocusGuard.Tray;

namespace PanelSpeed;

/// <summary>PanelSpeed.exe: how long the Parent panel takes to show each page, with 171 real programs, learning mode on.</summary>
internal static class Program
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["listen"]) return Listen();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        var exes = new[] { @"C:\Program Files", @"C:\Program Files (x86)", @"C:\Windows\System32" }
            .SelectMany(d => Directory.EnumerateFiles(d, "*.exe", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Take(57)).Take(171).ToList();
        var groups = AppGroups.AddUtilities(AppGroups.Ensure(new LimiterConfig())).Groups;
        var apps = exes.Select((p, i) => new SeenApp
        {
            Path = p, ExeName = Path.GetFileName(p), DisplayName = Path.GetFileNameWithoutExtension(p) + " " + i, Starts = i % 5, LastSeen = DateTimeOffset.Now, FirstSeen = DateTimeOffset.Now,
            RuleId = i % 3 == 0 ? null : "r" + i, RuleName = "r" + i, Group = i % 4 == 0 ? Group.Scheduled : Group.Always, GroupId = i % 4 == 0 ? "games" : null, GroupName = i % 4 == 0 ? "Games" : null, Installed = true,
        }).ToList();
        var found = exes.Select((p, i) => new FoundItem
        {
            Path = p, Name = Path.GetFileNameWithoutExtension(p) + " " + i, What = "An everyday tool that does something useful on this PC.", Company = "Example Ltd",
            Advice = i % 2 == 0 ? Advice.LeaveOpen : Advice.YouChoose, Known = i % 2 == 0, Decided = i % 3 != 0, WouldClose = true,
        }).ToList();
        var sites = Enumerable.Range(0, 60).Select(i => new SiteSummary { Site = $"site{i}.co.uk", Name = $"Site {i}", Domains = new() { $"site{i}.co.uk" }, Group = Group.Always, RuleId = i % 2 == 0 ? "s" + i : null, Visits = i, LastSeen = DateTimeOffset.Now }).ToList();
        StatusInfo Status() => new()
        {
            Enabled = true, PinSet = true, AppVersion = "0.9.0", SiteHistoryOn = true, SiteHistoryTold = true, WebsitesOn = true, Groups = groups, SeenApps = apps, Sites = sites, SendUnknown = true,
            ClosedToday = 24, AskedToday = 3, UsedToday = new() { ["games"] = 1200 },
            Learning = new LearningInfo { StartedAt = DateTimeOffset.Now.AddDays(-2), Until = DateTimeOffset.Now.AddDays(5), NeedYou = 14 },
        };
        var json = Ipc.Serialize(new IpcResponse { Ok = true, Status = Status(), Found = found });
        Ipc.Deserialize<IpcResponse>(json);
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < 10; i++) Ipc.Deserialize<IpcResponse>(json);
        Console.WriteLine($"reading a status: {clock.Elapsed.TotalMilliseconds / 10:0.0} ms, {json.Length / 1024} KB");

        clock.Restart();
        using var form = new ParentForm("1234");
        form.Show();
        form.ShowStatus(Status());
        Application.DoEvents();
        Console.WriteLine($"opening the panel: {clock.ElapsedMilliseconds} ms, window {form.Width}x{form.Height}, {form.DeviceDpi} dpi, {Count(form)} controls");
        if (args.Contains("max")) { form.WindowState = FormWindowState.Maximized; Application.DoEvents(); Console.WriteLine($"maximised {form.Width}x{form.Height}"); }
        var show = typeof(ParentForm).GetMethod("ShowPage", Any)!;
        var pages = (Dictionary<string, Control>)typeof(ParentForm).GetField("_pages", Any)!.GetValue(form)!;
        foreach (var page in pages.Values)
            if (page.GetType().GetMethod("SetFound", Any) is { } set) set.Invoke(page, new object[] { found });
        Application.DoEvents();
        if (args.Contains("aged"))
        {
            // An hour and a quarter of statuses, every 3 seconds, with something new in each.
            clock.Restart();
            for (var i = 0; i < 1500; i++)
            {
                form.ShowStatus(Status() with { ClosedToday = i, AlertsToday = i % 3, SeenApps = apps.Skip(i % 5).ToList(),
                    PendingRequests = Enumerable.Range(0, i % 4).Select(n => new TimeRequest(DateTimeOffset.Now, apps[n + 1].RuleId!, apps[n + 1].DisplayName, 30)).ToList() });
                if (i % 50 == 0) Application.DoEvents();
            }
            Console.WriteLine($"1500 statuses: {clock.ElapsedMilliseconds} ms, {GetGuiResources(Process.GetCurrentProcess().Handle, 0)} GDI, {GetGuiResources(Process.GetCurrentProcess().Handle, 1)} windows, {Count(form)} controls");
        }
        Console.WriteLine($"accessibility clients listening: {UiaClientsAreListening()}");
        if (args.Contains("stay"))
        {
            using var end = new System.Windows.Forms.Timer { Interval = 25_000, Enabled = true };
            end.Tick += (_, _) => Application.Exit();
            Application.Run(form);
            return 0;
        }
        if (args.Contains("same"))
        {
            // What is on the screen right after a switch, against the same page drawn again the usual way.
            Bitmap Shot() { var b = new Bitmap(form.Width, form.Height); using var g = Graphics.FromImage(b); g.CopyFromScreen(form.Location, Point.Empty, form.Size); return b; }
            void Settle() { for (var i = 0; i < 15; i++) { Application.DoEvents(); Thread.Sleep(20); } }
            Cursor.Position = new Point(form.Right + 5, form.Bottom + 5);
            foreach (var key in pages.Keys.Concat(pages.Keys))
            {
                show.Invoke(form, new object[] { key });
                Thread.Sleep(40);
                using var now = Shot();
                Settle();
                using var later = Shot();
                form.Invalidate(true);
                Settle();
                using var usual = Shot();
                static double Off(Bitmap a, Bitmap b) { int n = 0, of = 0; for (var y = 40; y < a.Height; y += 2) for (var x = 205; x < a.Width; x += 2) { of++; if (a.GetPixel(x, y) != b.GetPixel(x, y)) n++; } return 100.0 * n / of; }
                Console.WriteLine($"{key,-12} at once, off by {Off(now, usual),6:0.00}%   settled, off by {Off(later, usual),6:0.00}%");
            }
            return 0;
        }
        var keys = pages.Keys.ToList();
        Console.WriteLine($"{"page",-12}{"first: switch",14}{"draw",7}{"  again: switch",15}{"draw",7}{"status",9}{"draw",7}");
        var first = new Dictionary<string, (double, double)>();
        (double, double) Go(string key)
        {
            var c = Stopwatch.StartNew();
            show.Invoke(form, new object[] { key });
            var a = c.Elapsed.TotalMilliseconds;
            Application.DoEvents();
            return (a, c.Elapsed.TotalMilliseconds - a);
        }
        foreach (var key in keys) first[key] = Go(key);
        var rounds = args.Contains("long") ? 20 : 5;
        var again = keys.ToDictionary(k => k, _ => new List<(double A, double B, double C, double D)>());
        for (var r = 0; r < rounds; r++)
            foreach (var key in keys)
            {
                var (a, b) = Go(key);
                var c = Stopwatch.StartNew();
                form.ShowStatus(Status());
                var s = c.Elapsed.TotalMilliseconds;
                Application.DoEvents();
                again[key].Add((a, b, s, c.Elapsed.TotalMilliseconds - s));
            }
        foreach (var key in keys)
        {
            var l = again[key];
            Console.WriteLine($"{key,-12}{first[key].Item1,14:0}{first[key].Item2,7:0}{l.Average(x => x.A),15:0}{l.Average(x => x.B),7:0}{l.Average(x => x.C),9:0}{l.Average(x => x.D),7:0}");
        }
        return 0;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetGuiResources(IntPtr process, int kind);
    [System.Runtime.InteropServices.DllImport("UIAutomationCore.dll")] private static extern bool UiaClientsAreListening();

    /// <summary>Another program that follows what happens on the screen, as a screen reader or an automation tool does.</summary>
    private static int Listen()
    {
        var done = new ManualResetEvent(false);
        new Thread(() =>
        {
            var uia = new Interop.UIAutomationClient.CUIAutomation8();
            var root = uia.GetRootElement();
            var on = new Handler();
            uia.AddFocusChangedEventHandler(null, on);
            uia.AddStructureChangedEventHandler(root, Interop.UIAutomationClient.TreeScope.TreeScope_Subtree, null, on);
            uia.AddPropertyChangedEventHandler(root, Interop.UIAutomationClient.TreeScope.TreeScope_Subtree, null, on, new[] { 30005, 30010, 30022, 30001 });
            Console.WriteLine("listening");
            done.WaitOne();
        }) { IsBackground = true }.Start();
        done.WaitOne(TimeSpan.FromMinutes(3));
        return 0;
    }

    private sealed class Handler : Interop.UIAutomationClient.IUIAutomationFocusChangedEventHandler, Interop.UIAutomationClient.IUIAutomationStructureChangedEventHandler, Interop.UIAutomationClient.IUIAutomationPropertyChangedEventHandler
    {
        public void HandleFocusChangedEvent(Interop.UIAutomationClient.IUIAutomationElement sender) { }
        public void HandleStructureChangedEvent(Interop.UIAutomationClient.IUIAutomationElement sender, Interop.UIAutomationClient.StructureChangeType changeType, int[] runtimeId) { }
        public void HandlePropertyChangedEvent(Interop.UIAutomationClient.IUIAutomationElement sender, int propertyId, object newValue) { }
    }

    private static int Count(Control c) => 1 + c.Controls.Cast<Control>().Sum(Count);
}
