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

    private static int Count(Control c) => 1 + c.Controls.Cast<Control>().Sum(Count);
}
