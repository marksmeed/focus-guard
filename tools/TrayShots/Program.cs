using System.Drawing.Imaging;
using System.Reflection;
using FocusGuard.Core;
using FocusGuard.Tray;
using Button = System.Windows.Forms.Button;
using CheckBox = System.Windows.Forms.CheckBox;
using ComboBox = System.Windows.Forms.ComboBox;
using ContextMenuStrip = System.Windows.Forms.ContextMenuStrip;
using Form = System.Windows.Forms.Form;
using Label = System.Windows.Forms.Label;
using LinkLabel = System.Windows.Forms.LinkLabel;
using ListView = System.Windows.Forms.ListView;
using Panel = System.Windows.Forms.Panel;
using TextBox = System.Windows.Forms.TextBox;
using TextRenderer = System.Windows.Forms.TextRenderer;

namespace TrayShots;

/// <summary>
/// TrayShots.exe &lt;folder&gt; [percent]: saves a picture of the Phones page with no phones, with a code, and with phones, then
/// the Activity page, the Homework and Account hours pages, the report dialog, the pop-ups, the time left over a full-screen window and the Requests page.
/// Fails when something on the page is cut off or covers something else, or when Windows didn't start it at the scaling asked for
/// (tests/e2e/scaled.ps1 runs it at 125% and 150%).
/// </summary>
internal static class Program
{
    [STAThread]
    /// <summary>Made-up lessons for some children, on the five days after this one.</summary>
    private static HomeworkCard LessonsOf(int children, DateOnly today)
    {
        var subjects = new[] { "French", "Maths", "Art and Design", "Geography", "Computing", "Religious Studies", "English" };
        var at = new[] { "08:50", "09:50", "11:10", "12:10", "14:00", "15:00" };
        var names = new[] { "Sam", "Ben", "Alexandrina", "Max" };
        LessonsDay Day(int child, int ahead)
        {
            var date = today.AddDays(ahead);
            var none = ahead == 0 || child == 1 && ahead == 2; // One child has a day off that the other doesn't.
            return new LessonsDay
            {
                Date = date, Title = ahead == 0 ? $"Today, {date:dddd}" : ahead == 1 ? $"Tomorrow, {date:dddd}" : $"{date:dddd}", Text = none ? "School is closed." : null,
                Lessons = none ? new() : at.Take(5 + ahead % 2).Select((t, i) => new LessonLine(t, subjects[(i + child * 2 + ahead) % subjects.Length], i == 4 ? "Sports hall" : $"M{i + 1}", false)).ToList(),
            };
        }
        return new HomeworkCard
        {
            Children = children == 1 ? new() : Enumerable.Range(0, children).Select(c => new HomeworkChild { Id = $"c{c}", Name = names[c] }).ToList(),
            Lessons = Enumerable.Range(0, children).Select(c => new LessonsCard { Child = children == 1 ? "" : $"c{c}", From = "From GO 4 Schools", Days = Enumerable.Range(0, 6).Select(d => Day(c, d)).ToList() }).ToList(),
        };
    }

    private static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware); // As the real one is.
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var folder = Directory.CreateDirectory(args[0]).FullName;
        Fit.SpeakAsAsked();
        var cut = new HashSet<string>();
        FocusGuard.Tray.TextRenderer.CutOff = text => { if (cut.Add(text)) Console.WriteLine("CUT " + text.Replace("\n", " / ")); };
        if (!Fit.RightScaling(args.ElementAtOrDefault(1))) return 1;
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
        // The same with changes to look at, whose link is the longest.
        var changed = status with { ClosedToday = 24, AskedToday = 5, ChangesUnseen = 13, Groups = new() { games }, UsedToday = new() { ["games"] = 5400 } };
        form.ShowStatus(changed);
        SaveWhole("now-changes");
        form.Size = form.MinimumSize;
        SaveWhole("now-changes-narrow");
        form.Size = size;
        // For the website: blocking on, the usual groups, a parent email set (so no tip), the version being built.
        var built = typeof(ParentForm).Assembly.GetName().Version!;
        form.ShowStatus(status with
        {
            AppVersion = built.Revision > 0 ? built.ToString(4) : built.ToString(3), ParentEmailMasked = "m•••@example.com",
            ClosedToday = 3, AskedToday = 1, Groups = AppGroups.AddUtilities(AppGroups.Ensure(new LimiterConfig())).Groups, UsedToday = new() { ["games"] = 1800 },
        });
        typeof(ParentForm).GetMethod("ShowMessage", BindingFlags.Instance | BindingFlags.NonPublic, new[] { typeof(bool), typeof(string) })!.Invoke(form, new object?[] { true, null });
        var scale = form.DeviceDpi / 96f;
        foreach (var (name, height) in new[] { ("now-website", 572), ("now-website-tall", 704) })
        {
            form.Size = new Size((int)(900 * scale), (int)(height * scale));
            SaveWindow(name, form, check: false);
        }
        form.Size = size;
        form.ShowStatus(status);
        // Locked by a parent, with a long phone name, and the PIN box while the PIN is turned off.
        form.ShowStatus(status with { ParentLock = new ParentLock(DateTimeOffset.Now.AddDays(-1), "Alexandrina-Maximiliana’s iPhone"), PcAllowed = false });
        SaveWindow("now-locked", form);
        form.Size = form.MinimumSize;
        SaveWindow("now-locked-narrow", form, check: false);
        ModeLineWhole("now-locked-narrow");
        form.Size = size;
        form.ShowStatus(status);
        PinPromptDialog.PinOff = true;
        using (var off = new PinPromptDialog(null)) { off.Show(); SaveWindow("pin-off", off); }
        PinPromptDialog.PinOff = false;
        // Learning mode: the Now page while it lasts and at its end, and what was found.
        var all = AppGroups.AddUtilities(AppGroups.Ensure(new LimiterConfig())).Groups;
        var learning = status with { Groups = all, SendUnknown = false, Learning = new LearningInfo { StartedAt = DateTimeOffset.Now.AddDays(-2), Until = DateTimeOffset.Now.AddDays(5), NeedYou = 5 } };
        form.ShowStatus(learning);
        SaveWindow("now-learning", form, check: false);
        ModeLineWhole("now-learning");
        form.ShowStatus(learning with { Learning = learning.Learning! with { Until = DateTimeOffset.Now.AddHours(-1), Finished = true } });
        SaveWindow("now-learning-finished", form, check: false);
        ModeLineWhole("now-learning-finished");
        // Everything was checked before the days were over: with suggestions, in a small window, and with nothing left to do.
        var ready = learning with { Learning = learning.Learning! with { Finished = true, Early = true, NeedYou = 14, Unknown = 2, Choose = 3 } };
        form.ShowStatus(ready);
        SaveWindow("now-ready", form, check: false);
        ModeLineWhole("now-ready");
        form.Size = form.MinimumSize;
        SaveWindow("now-ready-narrow", form, check: false);
        ModeLineWhole("now-ready-narrow");
        form.Size = size;
        form.ShowStatus(ready with { Learning = ready.Learning! with { NeedYou = 0, Unknown = 0, Choose = 0 } });
        SaveWindow("now-ready-nothing-left", form, check: false);
        form.ShowStatus(learning with { Mode = "HomeworkMode", ModeUntil = DateTimeOffset.Now.AddMinutes(30), ActiveOverrides = new() { new Override { Kind = OverrideKind.HomeworkMode, Until = DateTimeOffset.Now.AddMinutes(30) } } });
        SaveWindow("now-learning-homework", form, check: false);
        ModeLineWhole("now-learning-homework");
        var apps = (AppsPage)typeof(ParentForm).GetField("_apps", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
        var pages = (Dictionary<string, Control>)typeof(ParentForm).GetField("_pages", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
        // The Apps page: while FocusGuard looks at the programs, then each view of them.
        void AppsView(string view) { showPage.Invoke(form, new object[] { "apps" }); Call(apps, "Show", view); }
        void AppsTab(bool others) => typeof(AppsPage).GetMethod("ShowTab", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(apps, new object[] { others });
        void Call(object on, string method, string value)
        {
            var show = on.GetType().GetMethods(BindingFlags.Instance | BindingFlags.NonPublic).Single(m => m.Name == method && m.DeclaringType == on.GetType() && m.GetParameters().Length == 1);
            show.Invoke(on, new[] { Enum.Parse(show.GetParameters()[0].ParameterType, value) });
        }
        void Page(string name, string page = "apps") { SaveWindow(name, form, check: false); Check(name, pages[page]); }
        UnknownProgram Sent(string name) => new(name, "Example Audio Ltd", "2.1.0", "Program Files", new string('a', 64), "Example Audio Suite", "exaudhlp.exe", "Example Audio / Telemetry / collectors", "Example Audio Service");
        FoundItem Item(string name, string company, string what, Advice advice, string? group = null, bool known = true) => new()
            { Path = $@"C:\Program Files\{name}\{name}.exe", Name = name, Company = company, What = what, Advice = advice, GroupId = group, Known = known, WouldClose = true, Send = known ? null : Sent(name) };
        var items = new List<FoundItem>
        {
            Item("Dolby Atmos", "Dolby Laboratories, Inc.", "Controls the sound on this PC. It came with the PC.", Advice.LeaveOpen),
            Item("HP Wolf Security", "HP Inc", "HP’s protection against viruses and unsafe attachments.", Advice.LeaveOpen) with { PcMaker = "HP" },
            Item("Armoury Crate", "ASUSTeK COMPUTER INC.", "Controls fans, lights and speed on ASUS gaming PCs. It can also start games, which keep their own rules.", Advice.LeaveOpen),
            Item("7-Zip", "Igor Pavlov", "An everyday tool.", Advice.LeaveOpen, "utilities"),
            Item("OMEN Gaming Hub", "HP Inc", "Controls the speed and lights on an HP gaming PC. It can also open games and play them online.", Advice.SetTimes, "games"),
            Item("Sound Helper", "Example Audio Ltd", ProgramGuide.UnknownText, Advice.YouChoose, known: false),
            Item("A program with a really very long name that goes on", "A company with a long name as well, Incorporated", ProgramGuide.UnknownText, Advice.YouChoose, known: false),
            Item("Realtek HD Audio", "Realtek Semiconductor Corp", "Part of Windows, or something this PC’s own hardware needs.", Advice.LeaveOpen) with { AlwaysOpen = true, WouldClose = false },
        };
        items.AddRange(new[] { "Capture", "Notes", "Scanner" }.Select(n => Item("Example " + n, "Example Audio Ltd", ProgramGuide.UnknownText, Advice.YouChoose, known: false)));
        items.Add(Item("Example Tool", "x", ProgramGuide.UnknownText, Advice.YouChoose, known: false) with { Company = null, Send = null });
        items.Add(Item("Mozilla Firefox", "Mozilla Corporation", "A web browser. FocusCollie’s website rules don’t work in it.", Advice.YouChoose));
        items.Add(Item("Example Data Collector", "Example Audio Ltd", ProgramGuide.NotFoundOutText, Advice.YouChoose, known: false) with { Known = true, Answered = true, Sent = true, Again = true });
        items.Add(Item("Device Platform", "HP Inc.", ProgramGuide.NotFoundOutText, Advice.YouChoose, known: false) with { Known = true, Answered = true, Sent = true, PcMaker = "HP", StaysOpen = true });
        // Less than a day ago, so that where each name waits a day, some still do.
        items = items.Select((item, i) => item with { ListedAt = DateTimeOffset.Now.AddHours(-i * 2), Sent = item.Sent || item.Name is "Sound Helper" or "Example Capture", LeftOut = item.Name == "Example Scanner" }).ToList();
        SeenApp Unsorted(FoundItem i) => new() { ExeName = Path.GetFileName(i.Path), DisplayName = i.Name, Path = i.Path, Starts = 2, LastSeen = DateTimeOffset.Now, Group = Group.Always };
        SeenApp Sorted(string name, Group group, string? kind = null) => new()
        {
            ExeName = name + ".exe", DisplayName = name, Path = $@"C:\Program Files\{name}\{name}.exe", Starts = 3, LastSeen = DateTimeOffset.Now, RuleId = name, RuleName = name, Group = group,
            GroupId = kind, GroupName = all.FirstOrDefault(g => g.Id == kind)?.Name,
        };
        var sorted = new List<SeenApp> { Sorted("Discord", Group.Scheduled, "social"), Sorted("Google Chrome", Group.Always), Sorted("Minecraft Launcher", Group.Scheduled, "games"), Sorted("Roblox", Group.Blocked), Sorted("Steam", Group.Scheduled, "games"), Sorted("Word", Group.Always) };
        var known = items.Append(Item("Roblox", "Roblox Corporation", "A game, or an app that opens games.", Advice.SetTimes, "games") with { Decided = true, Group = Group.Blocked }).ToList();
        learning = learning with { SeenApps = sorted.Concat(items.Where(i => !i.AlwaysOpen).Select(Unsorted)).ToList() };
        var finished = learning with { Learning = learning.Learning! with { Until = DateTimeOffset.Now.AddHours(-1), Finished = true } };
        form.ShowStatus(learning);
        AppsView("Unsorted");
        Page("apps-looking");
        apps.SetFound(known);
        Page("apps-suggestions");
        foreach (var view in new[] { "All", "Allowed", "Blocked" }) { AppsView(view); Page("apps-" + view.ToLowerInvariant()); }
        // One kind of app, which includes a blocked one that would belong there, and the programs that are never closed.
        var picker = (GroupPicker)typeof(AppsPage).GetField("_groups", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(apps)!;
        picker.Selected = "games";
        AppsView("All");
        Page("apps-games");
        picker.Selected = null;
        CheckGroupCounts();
        typeof(AppsPage).GetField("_showNeeded", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(apps, true);
        AppsView("All");
        Page("apps-needed");
        DrawUninstall();
        AppsView("Unsorted");
        form.ShowStatus(finished);
        Page("apps-finished");
        form.Size = form.MinimumSize;
        Page("apps-finished-narrow");
        AppsView("All");
        Page("apps-all-narrow");
        form.Size = size;
        // The ones it doesn't recognise, with sending off, on, and with blocking that closes them.
        AppsView("Unsorted");
        AppsTab(others: true);
        form.ShowStatus(learning);
        Page("apps-unknown-off");
        form.ShowStatus(learning with { SendUnknown = true, SendUnknownFrom = DateTimeOffset.Now.AddDays(-2) });
        Page("apps-unknown-wait");
        AppsView("All");
        Page("apps-wait");
        form.Size = form.MinimumSize;
        Page("apps-wait-narrow");
        showPage.Invoke(form, new object[] { "names" });
        Page("names-wait-narrow", "names");
        form.Size = size;
        AppsView("Unsorted");
        AppsTab(others: true);
        form.ShowStatus(learning with { SendUnknown = true, SendSoon = true });
        Page("apps-unknown");
        form.ShowStatus(learning with { SendUnknown = true, SendSoon = true, Learning = null, SeenApps = learning.SeenApps.Select(a => a.IsUnsorted ? a with { Group = Group.Blocked } : a).ToList() });
        Page("apps-unknown-closed");
        form.Size = form.MinimumSize;
        Page("apps-unknown-narrow");
        form.ShowStatus(learning with { SendUnknown = true, SendSoon = true });
        showPage.Invoke(form, new object[] { "names" });
        Page("names-narrow", "names");
        form.Size = size;
        Page("names", "names");
        // Everything accepted: the page says what to do next, while learning and once it has finished.
        var accepted = learning.SeenApps.Select(a => items.Any(i => i.Path == a.Path && i.Advice != Advice.YouChoose) ? a with { RuleId = a.DisplayName } : a).Where(a => a.DisplayName != "Mozilla Firefox").ToList();
        form.ShowStatus(learning with { SeenApps = accepted });
        AppsView("Unsorted");
        AppsTab(others: false);
        Page("apps-accepted");
        form.ShowStatus(finished with { SeenApps = accepted });
        AppsView("All");
        Page("apps-start");
        // "Not needed?", and what is asked and said on the way. The apps are taken from the real list, with made-up use.
        void DrawUninstall()
        {
            var guide = KnownPrograms.BuiltIn.Guide.ToList();
            var longAgo = DateTimeOffset.Now.AddDays(-40);
            InstalledProgram Has(string name, string maker) => new(name, maker, new[] { $@"C:\Program Files\{name}" }, $@"C:\Program Files\{name}\uninstall.exe", "", Key: "PC|" + name);
            var game = Sorted("Example Racing", Group.Scheduled, "games") with { LastSeen = DateTimeOffset.Now.AddDays(-23), ListedAt = longAgo };
            var drop = Sorted("HP QuickDrop", Group.Always) with { Starts = 0, LastSeen = DateTimeOffset.MinValue, Installed = true, ListedAt = longAgo };
            var about = guide.First(e => e.Name == "HP QuickDrop");
            form.ShowStatus(learning with { SeenApps = learning.SeenApps.Append(game).Append(drop).ToList() });
            apps.SetFound(known.Append(Item("Example Racing", "Example Games Ltd", "A game, or an app that opens games.", Advice.SetTimes, "games"))
                .Append(Item("HP QuickDrop", "HP Inc.", about.What, Advice.YouChoose) with { Need = about.Need, Why = about.Why }).ToList());
            AppsView("NotNeeded");
            Page("apps-not-needed-looking");
            apps.SetInstalled(new() { Has("Wondershare NativePush", "Wondershare Software"), Has("QuickTime 7", "Apple Inc."), Has("McAfee WebAdvisor", "McAfee, LLC"), Has("HP QuickDrop", "HP Inc."), Has("Example Racing", "Example Games Ltd") }, guide);
            Page("apps-not-needed");
            form.Size = form.MinimumSize;
            Page("apps-not-needed-narrow");
            form.Size = size;
            var offers = (List<UninstallOffer>)typeof(AppsPage).GetField("_offers", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(apps)!;
            foreach (var (name, app) in new[] { ("uninstall-ask", "Wondershare NativePush"), ("uninstall-ask-plain", "HP QuickDrop"), ("uninstall-ask-game", "Example Racing") })
            {
                using var ask = new UninstallDialog(offers.First(o => o.Name == app), canBlock: true);
                ask.Show();
                SaveWindow(name, ask);
            }
            foreach (var (name, make) in new (string, Func<UninstallOffer, Form>)[] { ("uninstall-waiting", UninstallNews.Waiting), ("uninstall-gone", UninstallNews.Gone) })
            {
                using var news = make(offers.First(o => o.NotNeeded));
                news.Show();
                SaveWindow(name, news);
            }
            apps.SetInstalled(new(), guide);
            Page("apps-not-needed-none");
            form.ShowStatus(learning);
            apps.SetFound(known);
        }

        // After "Check running programs": what is waiting, and what it says when nothing is.
        void AfterCheck(string name, int count, bool signedIn, string page)
        {
            showPage.Invoke(form, new object[] { "handling" });
            form.ShowStatus(status with { Groups = all, SeenApps = items.Where(i => !i.AlwaysOpen).Take(count).Select(i => Unsorted(i) with { RuleId = i.Name, Unchecked = true }).ToList() });
            typeof(ParentForm).GetMethod("ShowChecked", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, new object[] { new IpcResponse { Ok = true, LeftOpen = count, ChildSignedIn = signedIn } });
            SaveWindow(name, form, check: false);
            Check(name, pages[page]);
        }
        AfterCheck("checked-found", 6, true, "apps");
        AfterCheck("checked-nothing", 0, true, "handling");
        AfterCheck("checked-not-signed-in", 0, false, "handling");
        // Rules for websites, where every card's words must fit at every size.
        form.ShowStatus(status with { WebsitesOn = true });
        showPage.Invoke(form, new object[] { "webrules" });
        Page("websites-rules-sized", "webrules");
        form.ShowStatus(status with { WebsitesOn = true, NoAiAnswersReady = true });
        Page("websites-rules-ai-sized", "webrules");
        form.ShowStatus(status with { ListsCheckedAt = DateTimeOffset.Now, Lists = new() { new("Known programs", 4, null), new("App groups", 3, DateTimeOffset.Now), new("School websites", 1, null) } });
        showPage.Invoke(form, new object[] { "about" });
        // No service here, so what it would answer.
        var showFacts = typeof(ParentForm).GetMethod("ShowPcFacts", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Wait(300);
        showFacts.Invoke(form, new object[] { "Windows 11 Home 25H2 (build 26200.7462)", "ESET Security (on), Microsoft Defender Antivirus (off)" });
        var showSelf = typeof(ParentForm).GetMethod("ShowSelfCheck", BindingFlags.Instance | BindingFlags.NonPublic)!;
        SelfCheckInfo Self(bool running, params string[] wrong) => new(new SelfCheckResult(DateTimeOffset.Now, new[] { SelfCheck.Start, SelfCheck.Close, SelfCheck.Files, SelfCheck.Guard, SelfCheck.Icon, SelfCheck.Rules, SelfCheck.Website, SelfCheck.Updates }
            .Select(id => new SelfCheckItem(id, !wrong.Contains(id))).ToList()), running);
        showSelf.Invoke(form, new object[] { Self(false, SelfCheck.Close, SelfCheck.Files) });
        SaveWindow("about-self-check-wrong", form, check: false);
        Check("about-self-check-wrong", pages["about"]);
        showSelf.Invoke(form, new object[] { Self(true) });
        SaveWindow("about-self-check-running", form, check: false);
        showSelf.Invoke(form, new object[] { Self(false) });
        SaveWindow("about-lists", form, check: false);
        Check("about-lists", pages["about"]);
        // After "Check lists now": while it looks, and the longest answer.
        var five = status with { ListsCheckedAt = DateTimeOffset.Now, Lists = new() { new("Known programs", 7, null), new("App groups", 2, null), new("School websites", 1, null), new("AI helpers", 1, null), new("Homework websites", 1, null) } };
        form.ShowStatus(five with { ListsChecking = true });
        SaveWindow("about-lists-checking", form, check: false);
        form.ShowStatus(five with { ListsResult = "Updated just now: Known programs, App groups. Couldn't check: School websites, AI helpers, Homework websites." });
        SaveWindow("about-lists-checked", form, check: false);
        Check("about-lists-checked", pages["about"]);
        form.ShowStatus(five with { AppVersion = "0.9.6.1", BetaUpdates = true, UpdateStatus = "Up to date (checked 19:06)" });
        SaveWindow("about-beta-on", form, check: false);
        Check("about-beta-on", pages["about"]);
        CheckAboutLength("about-beta-on");
        form.ShowStatus(five with { AppVersion = "0.9.6.1", UpdateStatus = "Downloading version 0.9.7… 40%", UpdatePercent = 40 });
        SaveWindow("about-beta-off-again", form, check: false);
        Check("about-beta-off-again", pages["about"]);
        form.Size = form.MinimumSize;
        form.ShowStatus(five with { AppVersion = "0.9.6.1", BetaUpdates = true, UpdateStatus = "Version 0.9.6.2 didn't install last time; press Check for updates to try again" });
        SaveWindow("about-beta-narrow", form, check: false);
        Check("about-beta-narrow", pages["about"]);
        CheckAboutLength("about-beta-narrow");
        ((ScrollableControl)pages["about"]).AutoScrollPosition = new Point(0, 3000);
        SaveWindow("about-narrow-bottom", form, check: false);
        form.Size = size;
        Wait(200);
        CheckAboutLength("about, wide again");
        ((ScrollableControl)pages["about"]).AutoScrollPosition = new Point(0, 3000);
        SaveWindow("about-bottom", form, check: false);
        ((ScrollableControl)pages["about"]).AutoScrollPosition = new Point(0, 0);
        using (var beta = new BetaDialog())
        {
            beta.Show();
            SaveWindow("beta-ask", beta);
        }
        form.ShowStatus(learning);
        form.Size = form.MinimumSize;
        foreach (var (key, name) in new[] { ("now", "now-learning-narrow") })
        {
            showPage.Invoke(form, new object[] { key });
            SaveWindow(name, form, check: false);
        }
        form.Size = size;
        using (var notRight = new ReportDialog("FocusCollie 0.9.0, Windows 10.0.26100.0\nNot right? A parent thinks a suggestion is wrong.\n\nProgram: Sound Helper\nSigned by: Example Audio Ltd\nWhat FocusCollie said: We don’t know this one yet.\nWhat it suggested: You choose\n", "1234", "Sound Helper"))
        {
            notRight.Show();
            SaveWindow("not-right", notRight);
        }
        form.ShowStatus(status);
        showPage.Invoke(form, new object[] { "phones" });
        Save("phones-none");
        phones.ShowOffer(new PhoneOffer("https://focusguard.uk/app/#1." + new string('a', 22) + "." + new string('b', 22) + "." + new string('C', 87) + "." + new string('d', 20), DateTimeOffset.Now.AddMinutes(15)));
        Save("phones-code");
        form.ShowStatus(status with { Phones = new() { new("a", "Mum's iPhone", DateTimeOffset.Now, true), new("b", "Dad's Pixel", DateTimeOffset.Now, false) } });
        Save("phones-list");
        form.ShowStatus(status with { Phones = new() { new("a", "Mum's iPhone", DateTimeOffset.Now, true), new("b", "Dad's Pixel", DateTimeOffset.Now, false) }, SharedWith = new() { "LAPTOP-4F7K2Q9", "DESKTOP-STUDY" } });
        Save("phones-shared");
        form.Size = form.MinimumSize;
        Save("phones-shared-narrow");
        form.Size = size;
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
        // Pressing an entry goes to the setting behind it: a choice of two for a used-up limit, straight there for the rest.
        form.ShowStatus(status with
        {
            Groups = all,
            SeenApps = new() { new() { ExeName = "WhatsApp.Root.exe", DisplayName = "WhatsApp", Path = @"C:\WhatsApp.Root.exe", Starts = 1, LastSeen = now, RuleId = "wa", RuleName = "WhatsApp.Root", Group = Group.Scheduled, GroupId = "social", GroupName = "Social" } },
            Sites = new() { new() { Site = "youtube.com", Name = "YouTube", Domains = new() { "youtube.com" }, RuleId = "yt", Group = Group.Blocked } },
        });
        var used = new ActivityEntry(now, ActivityType.Blocked, "WhatsApp.Root", "Social limit reached for today");
        var links = new List<ActivityEntry>
        {
            used,
            new(now.AddMinutes(-3), ActivityType.LimitReached, "Social", "Used today's 1 hour"),
            new(now.AddMinutes(-9), ActivityType.Blocked, "YouTube", "Blocked unless a parent allows it. It's on the Parent panel's Websites page", Site: true),
            new(now.AddMinutes(-20), ActivityType.Alert, "Safe Mode", "Windows was started in Safe Mode."),
        };
        typeof(ParentForm).GetMethod("ShowActivity", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, new object[] { ActivityFilter.All });
        list.GetType().GetMethod("SetEntries")!.Invoke(list, new object[] { links, "Nothing here yet", ActivityList.NoActivity });
        SaveWindow("activity-links", form, check: false);
        var goTo = typeof(ParentForm).GetMethod("GoTo", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var both = ActivityPlaces.For(used, status with { Groups = all, SeenApps = new() { new() { RuleName = "WhatsApp.Root", Group = Group.Scheduled, GroupId = "social" } } });
        goTo.Invoke(form, new object[] { both[0] });
        SaveWindow("activity-to-times", form, check: false);
        // Changes that aren't saved yet are still there after a look at Activity.
        var dirty = typeof(ParentForm).GetField("_groupDirty", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var week = (WeekGrid)typeof(ParentForm).GetField("_grid", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
        week.ClearAll();
        showPage.Invoke(form, new object[] { "activity" });
        goTo.Invoke(form, new object[] { both[0] });
        if (dirty.GetValue(form) is not true || week.GetWindows().Count > 0) { faults++; Console.WriteLine("FAULT activity-to-times: the unsaved changes are gone"); }
        else Console.WriteLine("OK activity-to-times: the unsaved changes are kept");
        dirty.SetValue(form, false);
        goTo.Invoke(form, new object[] { both[0] });
        goTo.Invoke(form, new object[] { both[1] });
        SaveWindow("activity-to-app", form, check: false);
        goTo.Invoke(form, new object[] { new SettingPlace(SettingPage.Website, "", "YouTube") });
        SaveWindow("activity-to-website", form, check: false);
        // What FocusGuard changed by itself, with Undo on what can be undone.
        var changes = new List<ActivityEntry>
        {
            new(now, ActivityType.Sorted, "Roblox", OwnChanges.WhySorted("Games", SuggestionSource.KnownApp)) { RuleId = "roblox", CanUndo = true },
            OwnChanges.NewList(new SchoolSites { Sites = new() { "a.org" } }, new SchoolSites { Version = 4, Sites = new() { "a.org", "senecalearning.com", "sparxmaths.com" } }, now.AddMinutes(-9)),
            OwnChanges.NowKnown(new[] { "HP Wolf Security" }, wereWaiting: true, now.AddMinutes(-20)),
            OwnChanges.NewVersion("0.7.7", "0.7.9", now.AddDays(-1))!,
        };
        list.GetType().GetMethod("SetEntries")!.Invoke(list, new object[] { changes, "Nothing here yet", ActivityList.NoActivity });
        typeof(ParentForm).GetMethod("ShowActivity", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, new object[] { ActivityFilter.Changed });
        SaveWindow("activity-changes", form, check: false);
        form.Size = form.MinimumSize;
        SaveWindow("activity-changes-narrow", form, check: false);
        // Who signed in and out, with every filter's words in the narrowest window.
        var signIns = new List<ActivityEntry>
        {
            new(now.AddMinutes(-5), ActivityType.SignedIn, "Sam"),
            new(now.AddMinutes(-7), ActivityType.SignedOut, "Mum"),
            new(now.AddMinutes(-20), ActivityType.ScreenUnlocked, "Mum"),
            new(now.AddMinutes(-31), ActivityType.ScreenLocked, "Mum"),
            new(now.AddMinutes(-48), ActivityType.SignedIn, "Mum"),
            new(now.AddMinutes(-95), ActivityType.SignedIn, "Sam", SignInTracker.ByWindows),
            new(now.AddDays(-1), ActivityType.SignedOut, "Sam", SignInTracker.AboutThen),
            new(now.AddDays(-1).AddHours(-3), ActivityType.SignedIn, "Sam"),
        };
        list.GetType().GetMethod("SetEntries")!.Invoke(list, new object[] { signIns, "Nothing here yet", ActivityList.NoActivity });
        typeof(ParentForm).GetMethod("ShowActivity", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, new object[] { ActivityFilter.SignIns });
        SaveWindow("activity-sign-ins-narrow", form, check: false);
        form.Size = size;
        SaveWindow("activity-sign-ins", form, check: false);
        // Names long enough to need a second line.
        form.ShowStatus(status with { StopStartupApps = true, StartupStopped = new() { "Steam", "Discord", "Epic Games Launcher", "Battle.net Update Agent for Windows", "Spotify" },
            StopAppsOpening = true });
        form.ShowAppRulesNote(AppRulesWords.Working(new[] { "Roblox", "Steam" }));
        showPage.Invoke(form, new object[] { "handling" });
        Save("handling");
        Check("handling", pages["handling"]);
        ((ScrollableControl)pages["handling"]).AutoScrollPosition = new Point(0, 2000);
        SaveWindow("handling-bottom", form, check: false);
        form.ShowStatus(status with { NoAiAnswersReady = true, NoAiAnswersOn = true });
        showPage.Invoke(form, new object[] { "webrules" });
        Save("webrules");
        Check("webrules", pages["webrules"]);
        showPage.Invoke(form, new object[] { "settings" });
        Save("settings");
        Check("settings", pages["settings"]);
        ((ScrollableControl)pages["settings"]).AutoScrollPosition = new Point(0, 2000);
        SaveWindow("settings-bottom", form, check: false);
        // An antivirus, without a password, with one, two at once, and one with no such setting. Then its windows.
        var showAntivirus = typeof(ParentForm).GetMethod("ShowAntivirus", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ((ScrollableControl)pages["settings"]).AutoScrollPosition = new Point(0, 0);
        foreach (var (name, found, with) in new[] { ("settings-antivirus", "eset", ""), ("settings-antivirus-password", "bitdefender", "bitdefender"), ("settings-antivirus-two", "eset malwarebytes", "eset"), ("settings-antivirus-none", "mcafee", "") })
        {
            showAntivirus.Invoke(form, new object[] { new AntivirusInfo(found.Split(' ').ToList(), with.Split(' ').ToList(), new()) });
            Save(name);
            Check(name, pages["settings"]);
        }
        showAntivirus.Invoke(form, new object[] { new AntivirusInfo(new(), new(), new()) });
        foreach (var product in Antivirus.Products.Where(p => p.Steps.Length > 0))
        {
            using var steps = new AntivirusDialog(product, hasPassword: product.Id == "kaspersky");
            steps.Show();
            SaveWindow($"antivirus-{product.Id}", steps);
        }
        foreach (var change in Enum.GetValues<AntivirusChange>())
        {
            using var news = new AntivirusNewsDialog(new AntivirusNews(change == AntivirusChange.New ? "avast" : "eset", change, DateTimeOffset.Now.AddHours(-3)));
            news.Show();
            SaveWindow($"antivirus-news-{change}".ToLowerInvariant(), news);
        }
        showPage.Invoke(form, new object[] { "about" });
        SaveWindow("about", form, check: false);
        Check("about", pages["about"]);
        form.ShowStatus(status with { SeenApps = new() { new SeenApp { ExeName = "acme.exe", DisplayName = "Acme Tray", Path = @"C:\Program Files\Acme\acme.exe", Starts = 1, RuleId = "acme", RuleName = "Acme Tray", Group = Group.Always, Unchecked = true } } });
        showPage.Invoke(form, new object[] { "apps" });
        Save("apps");
        // Some of these are kept from starting with the PC, which is said on the small line under the name.
        SeenApp Row(string name, string exe, Group group, bool stopped, string? groupName = null, bool auto = false) => new()
        {
            ExeName = exe, DisplayName = name, Path = $@"C:\Program Files\{name}\{exe}", Starts = 3, LastSeen = DateTimeOffset.Now, RuleId = name, RuleName = name,
            Group = group, GroupId = groupName?.ToLowerInvariant(), GroupName = groupName, AutoSorted = auto, StartupStopped = stopped,
        };
        form.ShowStatus(status with { Groups = AppGroups.Ensure(new LimiterConfig()).Groups, SeenApps = new()
        {
            Row("Discord", "Discord.exe", Group.Scheduled, true, "Social"), Row("Epic Games Launcher", "EpicGamesLauncher.exe", Group.Scheduled, true, "Games", auto: true),
            Row("Google Chrome", "chrome.exe", Group.Always, false), Row("Minecraft Launcher", "MinecraftLauncher.exe", Group.Scheduled, false, "Games", auto: true),
            Row("Spotify", "Spotify.exe", Group.Blocked, true), Row("Steam", "steam.exe", Group.Blocked, true), Row("Word", "WINWORD.EXE", Group.Always, false),
        } });
        SaveWindow("apps-startup", form, check: false);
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
        CheckCopyTimes();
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
        var showView = typeof(HomeworkPage).GetMethod("Show", BindingFlags.Instance | BindingFlags.NonPublic)!;
        foreach (var narrow in new[] { "", "-narrow" })
        {
            if (narrow.Length > 0) form.Size = form.MinimumSize;
            for (var i = 0; i < 3; i++)
            {
                showView.Invoke(pages["homework"], new[] { Enum.ToObject(showView.GetParameters()[0].ParameterType, i) });
                var name = "homework-" + new[] { "times", "works", "add" }[i] + narrow;
                SaveWindow(name, form, check: false);
                Check(name, pages["homework"]);
            }
        }
        form.Size = size;
        form.ShowStatus(status with { PcHours = PcHours.Starter with { On = true }, LimitedAccounts = new() { "Sam" }, OtherAccounts = true });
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
        // Website limits and rewards: with nothing set up, in use, and in the smallest window.
        var play = AppGroups.AddUtilities(AppGroups.Ensure(new LimiterConfig())).Groups;
        var limits = status with { WebsitesOn = true, Groups = play };
        form.ShowStatus(limits);
        void Plans(string ending)
        {
            foreach (var key in new[] { "sitetime", "rewards" })
            {
                showPage.Invoke(form, new object[] { key });
                SaveWindow(key + ending, form, check: false);
                Check(key + ending, pages[key]);
            }
        }
        Plans("-empty");
        var reward = new RewardCard("Games", "GO 4 Schools and Sparx", 60, 20, 35, 20, 0, false, false, null, "20 minutes of Games earned", "Your parent has been asked to say yes.");
        limits = limits with
        {
            SiteLimits = new() { new SiteLimit { Site = "reddit.com", Name = "Reddit", DailyLimitMinutes = 30 }, new SiteLimit { Site = "a-website-with-a-long-name.example.com", Name = "a-website-with-a-long-name.example.com", WeekendLimitMinutes = 45 }, new SiteLimit { Site = "youtube.com", Name = "YouTube", DailyLimitMinutes = 60, WeekendLimitMinutes = 120 } },
            SiteLimitsToday = new() { new SiteLimitToday("reddit.com", "Reddit", 30, 1800), new SiteLimitToday("a-website-with-a-long-name.example.com", "a-website-with-a-long-name.example.com", null, 300), new SiteLimitToday("youtube.com", "YouTube", 60, 1500) },
            Rewards = new RewardPlan { On = true, GroupId = "games", Sites = Rewards.Websites.SelectMany(w => w.Sites).Append("senecalearning.com").ToList() },
            Day = new DaySummary { Reward = reward },
        };
        form.ShowStatus(limits);
        Plans("");
        ((ScrollableControl)pages["rewards"].Controls[0]).AutoScrollPosition = new Point(0, 3000);
        SaveWindow("rewards-bottom", form, check: false);
        form.Size = form.MinimumSize;
        Plans("-narrow");
        ((ScrollableControl)pages["rewards"].Controls[0]).AutoScrollPosition = new Point(0, 3000);
        SaveWindow("rewards-narrow-bottom", form, check: false);
        form.ShowStatus(limits with { WebsitesOn = false });
        Plans("-websites-off");
        form.Size = size;
        form.ShowStatus(status);
        // The same on the child's page: while they earn it, waiting for a parent, ready to start, and running, in one column and in two.
        var yourDay = new DaySummary
        {
            Title = "Your usual times", Detail = "Open right now: Games.", ParentSees = "Your parent can see which apps are on this PC and what you ask for.",
            Groups = new() { new DayGroup("games", "Games", true, "Open until 19:00", 45, 60) }, Coming = new() { new DayChange("19:00", "Games close.") }, Websites = limits.SiteLimitsToday.Where(l => l.LimitMinutes is not null).ToList(),
        };
        foreach (var (name, card) in new (string, RewardCard)[]
                 {
                     ("earning", reward with { WaitingMinutes = 0, Title = "35 of 60 minutes done", Detail = "1 hour on GO 4 Schools and Sparx earns 20 minutes of Games." }), ("waiting", reward),
                     ("ready", reward with { WaitingMinutes = 0, ReadyMinutes = 20, CanStart = true, Detail = "Start it when you like, today or tomorrow. It can’t be paused." }), ("running", reward with { WaitingMinutes = 0, Until = "17:20", Title = "Games until 17:20", Detail = "This is the extra time you earned." }),
                 })
            foreach (var wide in new[] { false, true })
            {
                using var childs = new DayWindow(() => Task.CompletedTask, _ => { }, () => Task.CompletedTask, new HomeworkActions(_ => Task.FromResult<string?>(null), _ => { }, _ => { }, _ => default, _ => { }));
                var toDo = LessonsOf(1, DateOnly.FromDateTime(DateTime.Today)) with { Rows = new() { new HomeworkRow { Id = "a", Subject = "Maths", Title = "Fractions worksheet", Due = "Due tomorrow", From = "GO 4 Schools" } } };
                // It is only offered once the group is closed.
                var day = name != "ready" ? yourDay : yourDay with { Detail = "Nothing with set times is open right now.", Groups = new() { new DayGroup("games", "Games", false, "Used up for today", 0, 60) }, Coming = new() };
                childs.ShowStatus(limits with { Day = day with { Reward = card }, HomeworkToDo = wide ? toDo : null });
                childs.Show();
                SaveWindow($"day-reward-{name}{(wide ? "-wide" : "")}", childs, check: false);
                Check($"day-reward-{name}", (Control)typeof(DayWindow).GetField("_reward", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(childs)!);
            }
        using (var report = new ReportDialog("FocusCollie 0.7.1, Windows 10.0.26100.0\nReport made 22 December 2026 10:00\nBlocking is on. Apps on no list are blocked.\n\nPrograms closed in the last 30 days: 1\n\nsndhelper.exe (Sound helper)\n  C:\\Program Files\\Sound Maker\\sndhelper.exe\n  Signed by: Sound Maker Ltd\n  Closed 14 times, last on 22 December 2026 09:12. Now: on no list.\n", "1234"))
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
        // The early warning, choosing how much more to ask for, and gone once a parent has said yes.
        using (var popUp = new BlockedDialog())
        {
            var ends = new ClosingSoon("game", "Minecraft", DateTimeOffset.Now.AddMinutes(10));
            popUp.Add(new[] { NoticeItem.From(ends) });
            popUp.Show();
            SaveWindow("closing-early", popUp);
            typeof(BlockedDialog).GetField("_asking", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(popUp, true);
            typeof(BlockedDialog).GetMethod("Rebuild", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(popUp, null);
            SaveWindow("closing-early-ask", popUp);
            popUp.Update(new(), DateTimeOffset.Now, new[] { "game" });
            if (popUp.Visible) Fault("closing-early: it stays after a parent allowed the game");
        }
        using (var popUp = new BlockedDialog())
        {
            popUp.Add(Enumerable.Range(1, 9).Select(i => new NoticeItem($"app{i}", $"Game {i}", NoticeKind.Closed, "Blocked")));
            popUp.Show();
            SaveWindow("many-closed", popUp, check: false); // Its list scrolls.
        }
        using (var pin = new PinPromptDialog("This allows 12 things for 15 minutes: " + string.Join(", ", Enumerable.Range(1, 12).Select(i => $"A program with quite a long name no. {i}")) + "."))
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
            if (bar.Right != corner.Right - FocusGuard.Scaling.Px(16) || bar.Bottom != corner.Bottom - FocusGuard.Scaling.Px(16)) Fault($"time-left: at {bar.Bounds}, not in the bottom right corner of {corner}");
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
            using (var example = BlockedDialog.Example(null))
            {
                example.Show();
                SaveWindow("example-message", example);
                foreach (var (name, action) in new[] { ("example-asked", "AskAsync"), ("example-parent", "ParentAllowAsync") })
                {
                    typeof(BlockedDialog).GetMethod(action, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(example, null);
                    SaveWindow(name, example);
                }
            }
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
            // The small warning for a blocked app that wouldn't close (SC9): it must stay above the game, like the hours' one.
            using (var stuck = new PcLocksSoonDialog(new PcTimeLeft(50, false, null, Reason: PcLockReason.Stuck, StuckApp: "Roblox", StuckRuleId: "r1")))
            {
                stuck.Show();
                SaveWindow("pc-locks-soon-stuck", stuck);
                StaysQuiet("pc-locks-soon-stuck", stuck);
            }
            using (var stuck = new PcLocksSoonDialog(new PcTimeLeft(50, false, null, Reason: PcLockReason.Stuck, StuckApp: "Alexandrina-Maximiliana", StuckRuleId: "r1")))
            {
                stuck.Show();
                SaveWindow("pc-locks-soon-stuck-long", stuck);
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
        // The screen outside the account hours: in the morning, at night and with a long wait, and its two cards, on screens of three sizes.
        var usual = Screen.PrimaryScreen!.Bounds.Size;
        foreach (var (name, area) in new[] { ("", new Size(1280, 720)), ("-small", new Size(800, 600)), ("-large", new Size(1920, 1080)) })
        {
            if (FocusGuard.Scaling.Zoom != 1 && area != usual) continue; // On another size of screen Windows would also change its scaling.
            if (!SetScreen(area)) { Console.WriteLine($"cover{name}: this machine can't show {area}"); continue; }
            Wait(500);
            var day = new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.Zero);
            var go = typeof(PcCover).GetMethod("Go", BindingFlags.Instance | BindingFlags.NonPublic)!;
            PcCover Cover(double hour, double opens, string who, HomeworkCard? homework = null) { var c = new PcCover(new PcTimeLeft(48, true, day.AddHours(opens)), homework, who, () => day.AddHours(hour)); c.Show(); return c; }
            using (var cover = Cover(7.7, 9, "Sam"))
            {
                if (cover.ClientSize != area) Fault($"cover{name}: it is {cover.ClientSize}, not {area}");
                SaveWindow("cover-morning" + name, cover);
                go.Invoke(cover, new[] { Enum.ToObject(go.GetParameters()[0].ParameterType, 1) });
                SaveWindow("cover-ask" + name, cover);
                go.Invoke(cover, new[] { Enum.ToObject(go.GetParameters()[0].ParameterType, 2) });
                typeof(PcCover).GetMethod("Result", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(cover, new object[] { false, "That PIN isn't right. Try again." });
                SaveWindow("cover-parent" + name, cover);
                cover.Finish();
            }
            // Windows' scaling at 150%, which makes the fonts bigger as well. Only while Windows itself is at 100%.
            if (FocusGuard.Scaling.Zoom == 1) using (var cover = new PcCover(new PcTimeLeft(48, true, day.AddHours(9)), null, "Sam", () => day.AddHours(7.7), 1.5f))
            {
                void Bigger(Control on) { foreach (Control c in on.Controls) { c.Font = new Font(c.Font.FontFamily, c.Font.Size * 1.5f, c.Font.Style); Bigger(c); } }
                cover.Show();
                Bigger(cover.Controls.OfType<SkyCard>().Single());
                go.Invoke(cover, new[] { Enum.ToObject(go.GetParameters()[0].ParameterType, 2) });
                if (area.Width >= 1280) SaveWindow("cover-parent-150" + name, cover);
                cover.Finish();
            }
            // A parent's own lock, and with the PIN turned off as well.
            foreach (var off in new[] { false, true })
            {
                var end = (off ? "-pin-off" : "") + name;
                using var cover = new PcCover(new PcTimeLeft(48, true, null, ByParent: true, PinOff: off), null, "Sam", () => day.AddHours(16.5));
                cover.Show();
                if (!off) SaveWindow("cover-locked" + end, cover);
                go.Invoke(cover, new[] { Enum.ToObject(go.GetParameters()[0].ParameterType, 2) });
                SaveWindow("cover-locked-parent" + end, cover);
                cover.Finish();
            }
            using (var cover = Cover(21.25, 33, "Sam")) { SaveWindow("cover-night" + name, cover); cover.Finish(); }
            using (var cover = Cover(14, 24 * 9 + 9, "Alexandrina-Maximiliana")) { SaveWindow("cover-long" + name, cover); cover.Finish(); }
            // With the lessons of one child, of two, and of four, who don't fit beside each other.
            foreach (var children in new[] { 1, 2, 4 })
            {
                using var cover = Cover(21.25, 40, "Sam", LessonsOf(children, DateOnly.FromDateTime(day.Date)));
                SaveWindow($"cover-lessons-{children}{name}", cover);
                var card = cover.Controls.OfType<SkyLessons>().Single();
                foreach (Control arrow in card.Controls) if (arrow.Visible && !card.ClientRectangle.Contains(arrow.Bounds)) Fault($"cover-lessons-{children}{name}: an arrow is outside the card");
                foreach (Control c in cover.Controls) if (c != card && c.Visible && c.Bounds.IntersectsWith(card.Bounds)) Fault($"cover-lessons-{children}{name}: {c.GetType().Name} \"{c.Text}\" is over the lessons");
                var arrows = card.Controls.OfType<SkyArrow>().ToList();
                arrows.Single(a => a.AccessibleName == Words.Tr("The next school day")).PerformClick();
                if (children > 2) arrows.Single(a => a.AccessibleName == Words.Tr("The next child")).PerformClick();
                SaveWindow($"cover-lessons-{children}-next{name}", cover);
                go.Invoke(cover, new[] { Enum.ToObject(go.GetParameters()[0].ParameterType, 2) });
                if (card.Visible) Fault($"cover-lessons-{children}{name}: the lessons are still there behind the PIN");
                cover.Finish();
            }
            // A parent's lock that ends by itself, by day.
            using (var cover = new PcCover(new PcTimeLeft(48, true, day.AddHours(15.5), ByParent: true), LessonsOf(2, DateOnly.FromDateTime(day.Date)), "Sam", () => day.AddHours(14.1)))
            {
                cover.Show();
                SaveWindow("cover-locked-until" + name, cover);
                cover.Update(new PcTimeLeft(40, true, null, ByParent: true), LessonsOf(2, DateOnly.FromDateTime(day.Date)));
                SaveWindow("cover-locked-lessons" + name, cover);
                cover.Finish();
            }
            // The stuck-app cover (an app FocusGuard was stopped from closing): four buttons in one row — Close app, Ask a
            // parent, Parent is here, Sign out — which may not fit a small screen or at 150% (SC9). The callbacks are no-ops here.
            PcCover Stuck(double hour, string app, bool pinOff = false, float? zoom = null) =>
                new(new PcTimeLeft(48, true, null, PinOff: pinOff, Reason: PcLockReason.Stuck, StuckApp: app, StuckRuleId: "r1"),
                    null, "Sam", () => day.AddHours(hour), zoom, onCloseApp: () => { }, onSignOut: () => { });
            void ButtonsFit(string shot, PcCover c)
            {
                var btns = c.Controls.OfType<SkyButton>().Where(b => b.Visible).ToList();
                foreach (var b in btns) if (!c.ClientRectangle.Contains(b.Bounds)) Fault($"{shot}: a button is off the screen");
                for (var i = 0; i < btns.Count; i++) for (var j = i + 1; j < btns.Count; j++)
                    if (btns[i].Bounds.IntersectsWith(btns[j].Bounds)) Fault($"{shot}: two buttons overlap");
            }
            foreach (var (app, tag) in new[] { ("Roblox", ""), ("Alexandrina-Maximiliana", "-long") })
            {
                using var cover = Stuck(16.5, app);
                cover.Show();
                SaveWindow("cover-stuck" + tag + name, cover);
                ButtonsFit("cover-stuck" + tag + name, cover);
                go.Invoke(cover, new[] { Enum.ToObject(go.GetParameters()[0].ParameterType, 2) }); // Allow = "Parent is here".
                SaveWindow("cover-stuck-parent" + tag + name, cover);
                cover.Finish();
            }
            using (var cover = Stuck(21.25, "Roblox")) { cover.Show(); SaveWindow("cover-stuck-night" + name, cover); cover.Finish(); }
            using (var cover = Stuck(16.5, "Roblox", pinOff: true))
            {
                cover.Show();
                go.Invoke(cover, new[] { Enum.ToObject(go.GetParameters()[0].ParameterType, 2) });
                SaveWindow("cover-stuck-pin-off" + name, cover);
                cover.Finish();
            }
            // Windows' scaling at 150%: PcCover sizes its own buttons from the zoom, so the fonts and widths stay in step.
            if (FocusGuard.Scaling.Zoom == 1) using (var cover = Stuck(16.5, "Roblox", zoom: 1.5f))
            {
                cover.Show();
                SaveWindow("cover-stuck-150" + name, cover);
                ButtonsFit("cover-stuck-150" + name, cover);
                cover.Finish();
            }
        }
        SetScreen(usual);
        Wait(500);
        form.Size = size; // A small screen shrinks it.
        using (var word = new WordDialog(_ => Task.FromResult<string?>(null), isSet: true))
        {
            word.Show();
            SaveWindow("memorable-word", word);
        }
        // A Windows account for the parent: the card in Settings in each state, then its windows.
        var someone = new ParentAccountInfo { Children = new() { "Sam" }, Phones = new() { "Mum’s iPhone" } };
        var own = new ParentAccountInfo { Name = "Parent", Children = new() { "Sam" }, Phones = new() { "Mum’s iPhone" } };
        showPage.Invoke(form, new object[] { "settings" });
        foreach (var (name, info) in new[] { ("offer", someone), ("ordinary", new ParentAccountInfo { Cannot = ParentAccounts.Cannot(new LimiterConfig(), Array.Empty<WindowsAccount>()) }),
            ("restart", own with { RestartNeeded = true }), ("on", own), ("waiting", own with { ResetAt = DateTimeOffset.Now.AddHours(20) }) })
        {
            form.ShowParentAccount(info);
            ((ScrollableControl)pages["settings"]).AutoScrollPosition = new Point(0, 400);
            SaveWindow($"settings-account-{name}", form, check: false);
            Check($"settings-account-{name}", pages["settings"]);
        }
        using (var make = new ParentAccountDialog(someone with { Others = new() { "Mum" } }, _ => Task.FromResult(IpcResponse.Success())))
        {
            make.Show();
            SaveWindow("account-make", make);
            make.ShowAsking(true);
            SaveWindow("account-make-phone", make);
        }
        using (var restart = new ParentAccountRestartDialog(own))
        {
            restart.Show();
            SaveWindow("account-restart", restart);
        }
        foreach (var (name, info, open) in new (string, ParentAccountInfo, Action<ParentAccountManageDialog>)[]
        {
            ("change", own, d => d.ShowChoices()), ("undo", own, d => d.ShowUndo()), ("forgot", own, d => d.ShowForgotten()), ("forgot-no-word", own with { NoEmailWay = "No memorable word is set." }, d => d.ShowForgotten()),
            ("forgot-waiting", own with { ResetAt = DateTimeOffset.Now.AddHours(20) }, d => d.ShowForgotten()), ("forgot-ready", own with { ResetAt = DateTimeOffset.Now, ResetReady = true }, d => d.ShowForgotten()), ("forgot-code", own, d => d.ShowCode("")),
        })
        {
            using var manage = new ParentAccountManageDialog(info, _ => Task.FromResult(IpcResponse.Success()));
            manage.Show();
            open(manage);
            SaveWindow($"account-{name}", manage);
        }
        using (var auth = new AuthenticatorDialog("JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP", Authenticator.Link("JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP", "SAM-PC"), _ => Task.FromResult<string?>(null)))
        {
            auth.Show();
            SaveWindow("authenticator", auth);
        }
        foreach (var (name, at) in new[] { ("forgot-pin-phone", (DateTimeOffset?)null), ("forgot-pin-waiting", DateTimeOffset.Now.AddHours(20)), ("forgot-pin-ready", DateTimeOffset.Now.AddHours(-1)) })
        {
            using var forgot = new ForgotPinDialog();
            forgot.Show();
            forgot.ShowWaiting(status with { ParentEmailMasked = "m*****@example.com", PinResetWaits = true, PinResetAt = at, PinResetReady = at < DateTimeOffset.Now });
            SaveWindow(name, forgot);
        }
        using (var forgot = new ForgotPinDialog())
        {
            forgot.Show();
            var sent = status with { ParentEmailMasked = "m*****@example.com", PinResetWaits = true, Phones = new() { new PhoneSummary("p", "Mum's iPhone", DateTimeOffset.Now, true) } };
            forgot.ShowSent(sent);
            SaveWindow("forgot-pin-code-and-phone", forgot);
            forgot.ShowSent(sent with { AuthenticatorOn = true });
            SaveWindow("forgot-pin-code-and-app", forgot);
            forgot.ShowWord();
            SaveWindow("forgot-pin-word", forgot);
            forgot.ShowAsking();
            SaveWindow("forgot-pin-allow", forgot);
        }
        form.ShowStatus(status with { ParentEmailMasked = "m*****@example.com", PinResetWaits = true, PinResetAt = DateTimeOffset.Now.AddHours(20) });
        showPage.Invoke(form, new object[] { "settings" });
        SaveWindow("settings-code-waiting", form);
        form.ShowStatus(status);
        var asked = DateTimeOffset.Now;
        form.ShowStatus(status with
        {
            PendingRequests = new() { new(asked, "a", "Steam", 30), new(asked, "b", "Steam Client WebHelper", 30), new(asked, "c", "Counter-Strike 2", 30), new(asked.AddMinutes(-3), "d", "Minecraft", 60), new(asked.AddMinutes(-9), "e", "A program with a name too long to fit beside the buttons on its row", 45) },
        });
        showPage.Invoke(form, new object[] { "requests" });
        SaveWindow("requests-several", form, check: false);
        using (var menu = (ContextMenuStrip)typeof(ParentForm).GetMethod("ShowTimeMenu", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, new object[] { form, "Minecraft", 60, (Func<object?, Task>)(_ => Task.CompletedTask) })!)
        {
            Application.DoEvents();
            using var picture = new Bitmap(menu.Width, menu.Height);
            menu.DrawToBitmap(picture, new Rectangle(Point.Empty, menu.Size));
            var file = Path.Combine(folder, "requests-time.png");
            picture.Save(file, ImageFormat.Png);
            Console.WriteLine($"SHOT requests-time {Convert.ToBase64String(File.ReadAllBytes(file))}");
        }
        using (var time = new LimitDialog("How long to allow", "Minecraft. The time starts now.", 60))
        {
            time.Show();
            SaveWindow("requests-other-time", time);
        }
        showPage.Invoke(form, new object[] { "now" });
        SaveWindow("now-several", form, check: false);
        var asking = new StatusInfo { PendingRequests = new() { new(asked, "d", "Minecraft", 60), new(asked.AddMinutes(-1), "e", "WWWWWWWWWWWWWWWWWWWWWWWWWWWWWW", 60) } };
        var allowed = new StatusInfo { ActiveOverrides = new() { new() { Kind = OverrideKind.UnlockItem, RuleId = "d", Until = asked.AddMinutes(15), Source = "phone" }, new() { Kind = OverrideKind.UnlockItem, RuleId = "e", Until = asked.AddMinutes(90), Source = "phone" } } };
        foreach (var answer in AskAnswer.Between(asking, allowed, DateTimeOffset.Now))
        {
            Toast.Pop(answer.Title, answer.Text);
            var toast = Application.OpenForms.OfType<Toast>().Last();
            var fits = answer.Title.StartsWith('M');
            SaveWindow(fits ? "child-allowed" : "child-allowed-long", toast, check: fits); // The long title is meant to end in dots.
            toast.Close();
        }
        form.ShowStatus(status with
        {
            PendingRequests = new() { new(asked, "d", "Minecraft", 15), new(asked.AddMinutes(-1), "site:mathsmill.example", "mathsmill.example", 60), new(asked.AddMinutes(-2), "site:long.example", "a-rather-long-name-for-videos-and-more.example", 60) },
            SiteQuestions = new() { new("mathsmill.example", SiteKinds.About("learning")!), new("puzzleyard.example", SiteKinds.About("games")!, "games", "Games"), new("a-rather-long-name-for-videos.example", SiteKinds.About("streaming")!, "games", "Games") },
        });
        SaveWindow("now-allow-website", form, check: false);
        showPage.Invoke(form, new object[] { "requests" });
        SaveWindow("requests-allow-website", form, check: false);
        using (var sent = new SentSitesDialog(new SentSite[]
               {
                   new("mathsmill.example", asked, "learning"), new("luckyspins.example", asked.AddMinutes(-20), "gambling"),
                   new("newplace.example", asked.AddMinutes(-31)), new("oddcorner.example", asked.AddDays(-1), SiteKinds.Unclear),
               }))
        {
            sent.Show();
            SaveWindow("websites-sent", sent);
        }
        byte[] page;
        using (var drawn = new Bitmap(640, 480))
        using (var bytes = new MemoryStream())
        {
            using (var g = Graphics.FromImage(drawn))
            {
                g.Clear(Color.FromArgb(234, 241, 255));
                using var heading = new Font("Segoe UI", 34, FontStyle.Bold, GraphicsUnit.Pixel);
                using var text = new Font("Segoe UI", 20, GraphicsUnit.Pixel);
                g.DrawString("Maths Mill", heading, Brushes.RoyalBlue, 36, 36);
                g.DrawString("Practise maths, a little every day", text, Brushes.Black, 38, 96);
                for (var i = 0; i < 3; i++) g.FillRectangle(Brushes.RoyalBlue, 40 + i * 190, 170, 170, 130);
            }
            drawn.Save(bytes, System.Drawing.Imaging.ImageFormat.Jpeg);
            page = bytes.ToArray();
        }
        foreach (var blurred in new[] { false, true })
        {
            var answer = new IpcResponse { Ok = true, Preview = new SitePreview { Site = "mathsmill.example", Picture = page, Blurred = blurred, About = blurred ? null : SiteKinds.About("learning") } };
            using var window = new SitePreviewWindow("mathsmill.example", () => Task.FromResult(answer));
            window.Show();
            SaveWindow(blurred ? "website-preview-blurred" : "website-preview", window, check: false);
        }
        return faults == 0 ? 0 : 1;

        // The About page scrolls to the end of its words, and not on into empty space.
        void CheckAboutLength(string name)
        {
            var about = (ScrollableControl)pages["about"];
            var end = about.Controls[0].Controls.OfType<Control>().Max(c => c.Top + c.GetPreferredSize(new Size(c.Width, 0)).Height);
            var length = about.DisplayRectangle.Height;
            Console.WriteLine($"{name}: the words end at {end}, the page at {length}, the window shows {about.ClientSize.Height}");
            if (length < end || length > Math.Max(end + 40, about.ClientSize.Height)) Fault($"{name}: the page's length doesn't match its words");
        }

        void Fault(string what) { faults++; Console.WriteLine($"FAULT {what}"); }

        static bool SetScreen(Size size)
        {
            var mode = new DisplayMode { Size = (short)System.Runtime.InteropServices.Marshal.SizeOf<DisplayMode>(), Fields = 0x80000 | 0x100000, Width = size.Width, Height = size.Height }; // DM_PELSWIDTH and DM_PELSHEIGHT
            return Screen.PrimaryScreen!.Bounds.Size == size || ChangeDisplaySettings(ref mode, 0) == 0;
        }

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

        // The list of groups on Apps and on Websites: choosing one group leaves the numbers beside the others as they were.
        void CheckGroupCounts()
        {
            const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
            var websites = (WebsitesPage)typeof(ParentForm).GetField("_websites", inside)!.GetValue(form)!;
            SiteSummary Site(string name, string group) => new() { Site = name + ".com", Name = name, Domains = new() { name + ".com" }, RuleId = name, Group = Group.Scheduled, GroupId = group };
            form.ShowStatus(learning with { Sites = new() { Site("game-one", "games"), Site("game-two", "games"), Site("chat", "social") } });
            foreach (var page in new Control[] { apps, websites })
            {
                var groups = (GroupPicker)page.GetType().GetField("_groups", inside)!.GetValue(page)!;
                string Counts(string? selected)
                {
                    groups.Selected = selected;
                    page.GetType().GetMethod("Fill", inside)!.Invoke(page, null);
                    return string.Join(", ", all.Select(g => $"{g.Name} {groups.CountOf(g.Id)}"));
                }
                var (none, games) = (Counts(null), Counts("games"));
                var ok = none == games && groups.CountOf("games") > 0 && groups.CountOf("social") > 0;
                Console.WriteLine($"{(ok ? "PASS" : "FAULT")} group counts on {page.GetType().Name}: {none}; with Games chosen: {games}");
                if (!ok) faults++;
                Counts(null);
            }
            form.ShowStatus(learning);
        }

        // Copying another group's times: shown but not saved, with the open group's own name, and a refresh keeps it.
        void CheckCopyTimes()
        {
            const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
            object Field(string name) => typeof(ParentForm).GetField(name, inside)!.GetValue(form)!;
            object? Call(string name, params object[] with) => typeof(ParentForm).GetMethod(name, inside)!.Invoke(form, with);
            void Expect(bool ok, string what)
            {
                Console.WriteLine($"{(ok ? "PASS" : "FAULT")} copy times: {what}");
                if (!ok) faults++;
            }
            var games = new AppGroup
            {
                Id = "games", Name = "Games", DailyLimitMinutes = 45, WeekendLimitMinutes = 180,
                Schedule = new()
                {
                    new() { Days = new() { DayOfWeek.Monday, DayOfWeek.Wednesday }, Start = new(16, 0), End = new(18, 0) },
                    new() { Days = new() { DayOfWeek.Saturday }, Start = new(10, 0), End = new(20, 0) },
                },
            };
            var social = new AppGroup { Id = "social", Name = "Social", Schedule = AppGroups.StarterSchedule() };
            var tools = new AppGroup { Id = "tools", Name = "Tools & more", AlwaysAllowed = true, DailyLimitMinutes = 30 };
            var three = status with { Groups = new() { games, social, tools } };
            form.ShowStatus(three);
            Call("SelectGroup", "social");
            var grid = (WeekGrid)Field("_grid");
            var expected = new WeekGrid();
            expected.SetWindows(games.Schedule);
            string Times(WeekGrid g) => string.Join("; ", g.GetWindows().Select(w => $"{string.Join(",", w.Days)} {w.Start}-{w.End}"));

            using (var menu = (ContextMenuStrip)Call("CopyMenu")!)
            {
                Expect(menu.Items.Cast<ToolStripItem>().Select(i => i.Text).SequenceEqual(new[] { Words.Tr("Games"), "Tools && more" }), "the menu lists the other groups");
                menu.Show(form, new Point(300, 300));
                Application.DoEvents();
                using (var picture = new Bitmap(menu.Width, menu.Height))
                {
                    menu.DrawToBitmap(picture, new Rectangle(Point.Empty, menu.Size));
                    var file = Path.Combine(folder, "schedule-copy-menu.png");
                    picture.Save(file, ImageFormat.Png);
                    Console.WriteLine($"SHOT schedule-copy-menu {Convert.ToBase64String(File.ReadAllBytes(file))}");
                }
                menu.Close();
                menu.Items[0].PerformClick();
            }
            Expect(Times(grid) == Times(expected), "the chart shows the other group's times");
            Expect(((Segmented)Field("_limit")).SelectedValue is 45 && ((Segmented)Field("_weekendLimit")).SelectedValue is 180, "both daily limits are copied, a custom one too");
            Expect(((TextBox)Field("_groupName")).Text == Words.Tr("Social") && (string)Field("_groupId") == "social", "the open group keeps its name");
            Expect(((FlatButton)Field("_saveGroup")).Enabled, "it waits for Save changes");
            form.ShowStatus(three);
            Expect(Times(grid) == Times(expected), "a refresh keeps the copied times");
            SaveWindow("schedule-copied", form, check: false);
            Check("schedule-copied", pages["schedule"]);
            var wide = form.Size;
            form.Size = form.MinimumSize;
            SaveWindow("schedule-copied-narrow", form, check: false);
            WordsWhole("schedule-copied-narrow", "_groupSummary");
            WordsWhole("schedule-copied-narrow", "_groupApps");
            // By the room it takes: HorizontalScroll.Visible can say yes with no bar on the screen.
            Expect(pages["schedule"].ClientSize.Height == pages["schedule"].Height, "Group times doesn't scroll sideways in the narrowest window");
            var copy = (FlatButton)Field("_copyTimes");
            var name = ((TextBox)Field("_groupName")).Parent!;
            Expect(copy.Parent!.ClientRectangle.Contains(copy.Bounds) && !copy.RectangleToScreen(copy.ClientRectangle).IntersectsWith(name.RectangleToScreen(name.ClientRectangle)), "the button fits beside the name in the narrowest window");
            form.Size = wide;

            Call("CopyTimesFrom", "tools");
            Expect(grid.IsFull && ((Segmented)Field("_limit")).SelectedValue is 0, "an always-allowed group copies as all day with no limit");

            // Put the page back as it was, with nothing waiting to be saved.
            typeof(ParentForm).GetField("_groupDirty", inside)!.SetValue(form, false);
            form.ShowStatus(status with { Groups = new() { games } });
            Expect(!((FlatButton)Field("_copyTimes")).Enabled, "nothing to copy from when there is only one group");
        }

        // Now's words that wrap, all of them: the line under the mode, and the Getting started steps.
        void ModeLineWhole(string name)
        {
            var page = (Control)typeof(ParentForm).GetField("_nowPage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
            foreach (Control card in page.Controls)
                if (card.Visible && card.Right > page.ClientSize.Width) CutOff(name, card, page);
            WordsWhole(name, "_statusSub");
            var steps = (Control)typeof(ParentForm).GetField("_gettingStartedSteps", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
            foreach (Control step in steps.Controls)
                if (step.Right > steps.ClientSize.Width || step.Bottom > steps.ClientSize.Height) CutOff(name, step, steps);
        }

        // Measured at the width the words really have: a label's own preferred size can be for another width.
        void WordsWhole(string name, string field)
        {
            var line = (Label)typeof(ParentForm).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
            var room = line.Parent!.ClientSize;
            var tall = TextRenderer.MeasureText(line.Text, line.Font, new Size(Math.Min(line.Width, room.Width - line.Left), int.MaxValue), TextFormatFlags.WordBreak).Height;
            if (tall > line.Height || line.Top + tall > room.Height) CutOff(name, line, line.Parent);
        }

        void CutOff(string name, Control what, Control room)
        {
            faults++;
            Console.WriteLine($"FAULT {name}: \"{what.Text}\" is cut off: {what.Bounds} in {room.ClientSize}");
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
            var file = Path.Combine(folder, name + ".png");
            picture.Save(file, ImageFormat.Png);
            Console.WriteLine($"{name}: page {phones.Width} x {phones.Height}");
            if (Words.Language != "en") Console.WriteLine($"SHOT {name} {Convert.ToBase64String(File.ReadAllBytes(file))}");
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

        void Check(string name, Control parent) => faults += Fit.Check(name, parent);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr parent);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint which);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int ChangeDisplaySettings(ref DisplayMode mode, uint flags);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct DisplayMode // DEVMODEW
    {
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        public short SpecVersion, DriverVersion, Size, DriverExtra;
        public int Fields, X, Y, Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TrueType, Collate;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public string Form;
        public short LogPixels;
        public int BitsPerPixel, Width, Height, Flags, Frequency, IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }
}
