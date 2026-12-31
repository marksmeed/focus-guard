using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FocusGuard.Core;
using Interop.UIAutomationClient;

namespace FocusGuard.Tray;

/// <summary>
/// Reads and works Chrome, Edge and Brave windows through Windows' accessibility features (UI Automation), the way a
/// screen reader does: the address bar, the tabs and the Reload button. Page contents are never read.
/// </summary>
internal sealed class BrowserWindows
{
    private const int NamePropertyId = 30005, ControlTypePropertyId = 30003, ClassNamePropertyId = 30012;
    private const int ButtonType = 50000, EditType = 50004, TabItemType = 50019, DocumentType = 50030;
    private const int InvokePatternId = 10000, ValuePatternId = 10002, SelectionItemPatternId = 10010;
    private const int MaxElements = 1500;

    private readonly IUIAutomation _uia = new CUIAutomation8();
    private readonly IUIAutomationCondition _any;
    private readonly IUIAutomationCacheRequest _cache;
    private readonly Dictionary<IntPtr, IUIAutomationElement> _addressBars = new();
    /// <summary>The extension page each window's address bar last showed, or null when it showed anything else.</summary>
    private readonly Dictionary<IntPtr, string?> _inExtension = new();

    public BrowserWindows()
    {
        _any = _uia.CreateTrueCondition();
        _cache = _uia.CreateCacheRequest();
        foreach (var id in new[] { NamePropertyId, ControlTypePropertyId, ClassNamePropertyId }) _cache.AddProperty(id);
    }

    /// <summary>A browser window. Its title is the open page's title followed by the browser's name.</summary>
    public sealed record Window(IntPtr Handle, int ProcessId, string Title, bool Minimised);

    public List<Window> List()
    {
        var pids = new HashSet<int>();
        foreach (var (exe, _) in Browsers.Controlled)
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
                using (p) pids.Add(p.Id);
        var windows = new List<Window>();
        if (pids.Count > 0)
        {
            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h)) return true;
                GetWindowThreadProcessId(h, out var pid);
                if (!pids.Contains(pid)) return true;
                var text = new StringBuilder(64);
                GetClassName(h, text, text.Capacity);
                if (text.ToString() != "Chrome_WidgetWin_1") return true;
                var title = Title(h);
                if (title.Length > 0) windows.Add(new Window(h, pid, title, IsIconic(h)));
                return true;
            }, IntPtr.Zero);
        }
        foreach (var gone in _addressBars.Keys.Except(windows.Select(w => w.Handle)).ToList()) _addressBars.Remove(gone);
        foreach (var gone in _inExtension.Keys.Except(windows.Select(w => w.Handle)).ToList()) _inExtension.Remove(gone);
        return windows;
    }

    /// <summary>The processes with a Firefox window, on any desktop and minimised ones too.</summary>
    public static List<int> Firefox()
    {
        var found = new HashSet<int>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            var name = new StringBuilder(64);
            GetClassName(h, name, name.Capacity);
            if (name.ToString() is "MozillaWindowClass" or "MozillaDialogClass" && GetWindowThreadProcessId(h, out var pid) != 0) found.Add(pid);
            return true;
        }, IntPtr.Zero);
        return found.ToList();
    }

    public static string Title(IntPtr window)
    {
        var text = new StringBuilder(1024);
        GetWindowText(window, text, text.Capacity);
        return text.ToString();
    }

    /// <summary>
    /// The address of the page showing in a window, or null if it can't be read. While someone is typing in the address
    /// bar it holds what they typed, so the page's own address is used instead.
    /// </summary>
    public string? Address(IntPtr window)
    {
        try
        {
            if (!_addressBars.TryGetValue(window, out var bar))
            {
                bar = Find(window, e => e.CachedClassName == "OmniboxViewViews") ?? Find(window, e => e.CachedControlType == EditType);
                if (bar is null) return PageAddress(window);
                _addressBars[window] = bar;
            }
            var text = Value(bar);
            if (bar.CurrentHasKeyboardFocus == 0)
            {
                _inExtension[window] = SiteNames.PageFromAddress(text) is { } shown && SiteNames.IsInExtension(shown) ? shown : null;
                return text;
            }
            var page = PageAddress(window);
            if (SiteNames.PageFromAddress(page) is not { } typing || !SiteNames.IsInExtension(typing)) return page;
            // Many people have a new tab page that comes from an extension. The browser shows no address for it, as for
            // its own, and starts with the address bar ready to type in. That's not a page someone went to.
            if (string.IsNullOrEmpty(text)) _inExtension[window] = null;
            return SiteNames.PageFromAddress(text) == typing || (_inExtension.TryGetValue(window, out var before) && before == typing) ? page : "";
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            _addressBars.Remove(window); // The bar was rebuilt, e.g. after full screen: find it again next time.
            return null;
        }
    }

    /// <summary>
    /// False when a window isn't answering Windows at all. Reading anything from it would then hold up the look at every
    /// other window, so it's asked first.
    /// </summary>
    public static bool Answers(IntPtr window) => SendMessageTimeout(window, 0, IntPtr.Zero, IntPtr.Zero, AbortIfHung, 1000, out _) != IntPtr.Zero;

    /// <summary>
    /// False when a window gives nothing away at all, e.g. because the browser isn't answering. Windows that simply have no address, such as a pop-out video, do show their buttons.
    /// </summary>
    public bool CanRead(Window window)
    {
        var process = OpenProcess(ProcessTerminate, false, window.ProcessId);
        if (process == IntPtr.Zero) return false;
        CloseHandle(process);
        return Try(() => Search(_uia.ElementFromHandle(window.Handle), e => e.CachedControlType is ButtonType or DocumentType or EditType or TabItemType, 1).Count > 0);
    }

    /// <summary>True when the address bar can be read and is empty, as on a new tab: no website is open.</summary>
    public bool ShowsNoAddress(IntPtr window) => Try(() => _addressBars.TryGetValue(window, out var bar) && Value(bar) == "");

    /// <summary>The page's own address, for windows with no address bar (installed web apps, full screen).</summary>
    private string? PageAddress(IntPtr window) =>
        Find(window, e => e.CachedControlType == DocumentType) is { } page ? Value(page) : null;

    private static string? Value(IUIAutomationElement element) =>
        (element.GetCurrentPattern(ValuePatternId) as IUIAutomationValuePattern)?.CurrentValue;

    public sealed record Tab(string Name, bool Selected, IUIAutomationElement Element);

    public List<Tab> Tabs(IntPtr window) => Try(() => All(window, e => e.CachedControlType == TabItemType)
        .Select(e => new Tab(e.CachedName ?? "", (e.GetCurrentPattern(SelectionItemPatternId) as IUIAutomationSelectionItemPattern)?.CurrentIsSelected == 1, e))
        .ToList()) ?? new List<Tab>();

    public bool Select(Tab tab) => Try(() =>
    {
        if (tab.Element.GetCurrentPattern(SelectionItemPatternId) is not IUIAutomationSelectionItemPattern item) return false;
        item.Select();
        return true;
    });

    /// <summary>Whether another tab is showing instead. False when it can't be told.</summary>
    public bool IsBehind(Tab tab) => Try(() => tab.Element.GetCurrentPattern(SelectionItemPatternId) is IUIAutomationSelectionItemPattern item && item.CurrentIsSelected == 0);

    /// <summary>Reloads the page showing, so the browser checks it against the rules again.</summary>
    public void Reload(IntPtr window)
    {
        if (Try(() => Find(window, e => e.CachedClassName == "ReloadButton") is { } button && Press(button))) return;
        PostMessage(window, WmKeyDown, VkF5, (IntPtr)0x003F0001); // No toolbar (web app or full screen): the F5 key.
        PostMessage(window, WmKeyUp, VkF5, unchecked((IntPtr)(int)0xC03F0001));
    }

    /// <summary>
    /// Closes the tab showing. Closing a window's only tab closes the window, and often the whole browser with it, so an
    /// empty tab is opened first. Returns false when it couldn't be closed that way.
    /// </summary>
    public bool CloseTab(IntPtr window)
    {
        var title = Title(window);
        for (var i = 0; i < 4; i++)
        {
            // The browser can be rebuilding its tabs at that moment, and is ready again a little later.
            if (i > 0) Thread.Sleep(300);
            if (Title(window) != title) return false; // Another page by now, which may be an allowed one.
            var missing = "the tabs";
            if (Try(() =>
            {
                var tabs = Tabs(window);
                if (tabs.FirstOrDefault(t => t.Selected) is not { } tab) { missing = $"the tab showing, of {tabs.Count}"; return false; }
                if (tabs.Count == 1 && !OpenTab(window)) { missing = "a new tab"; return false; }
                missing = "its close button";
                return Search(tab.Element, e => e.CachedControlType == ButtonType, 1).FirstOrDefault() is { } button && Press(button);
            })) return true;
            Trace.WriteLine($"FocusGuard websites: couldn't use {missing}");
            if (missing == "a new tab") return false; // That one has waited already.
        }
        return false;
    }

    /// <summary>Asks the browser itself to close the tab showing, for when its close button can't be used.</summary>
    public static void AskToCloseTab(IntPtr window) => PostMessage(window, WmCommand, CloseTabCommand, IntPtr.Zero);

    /// <summary>Opens an empty tab and waits for it.</summary>
    private bool OpenTab(IntPtr window)
    {
        var before = Tabs(window).Count;
        bool Opened()
        {
            for (var i = 0; i < 10; i++)
            {
                if (Tabs(window).Count > before) return true;
                Thread.Sleep(200);
            }
            return false;
        }
        if (Find(window, e => e.CachedControlType == ButtonType && e.CachedClassName.StartsWith("NewTab", StringComparison.Ordinal)) is { } button && Press(button) && Opened()) return true;
        Trace.WriteLine("FocusCollie websites: no New tab button that works, so asking the window itself");
        PostMessage(window, WmCommand, NewTabCommand, IntPtr.Zero);
        return Opened();
    }

    public static void CloseWindow(IntPtr window) => PostMessage(window, WmClose, IntPtr.Zero, IntPtr.Zero);

    private static bool Press(IUIAutomationElement button)
    {
        if (button.GetCurrentPattern(InvokePatternId) is not IUIAutomationInvokePattern invoke) return false;
        invoke.Invoke();
        return true;
    }

    private static T? Try<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException) { return default; }
    }

    private IUIAutomationElement? Find(IntPtr window, Func<IUIAutomationElement, bool> match) => Search(_uia.ElementFromHandle(window), match, 1).FirstOrDefault();

    private List<IUIAutomationElement> All(IntPtr window, Func<IUIAutomationElement, bool> match) => Search(_uia.ElementFromHandle(window), match, 300);

    /// <summary>Looks through the browser's own controls, level by level, without going into the page itself.</summary>
    private List<IUIAutomationElement> Search(IUIAutomationElement root, Func<IUIAutomationElement, bool> match, int max)
    {
        var found = new List<IUIAutomationElement>();
        var queue = new Queue<IUIAutomationElement>();
        queue.Enqueue(root);
        var looked = 0;
        while (queue.Count > 0 && looked < MaxElements)
        {
            var children = queue.Dequeue().FindAllBuildCache(TreeScope.TreeScope_Children, _any, _cache);
            for (var i = 0; children is not null && i < children.Length; i++)
            {
                looked++;
                var child = children.GetElement(i);
                if (match(child))
                {
                    found.Add(child);
                    if (found.Count >= max) return found;
                }
                else if (child.CachedControlType != DocumentType) queue.Enqueue(child);
            }
        }
        return found;
    }

    /// <summary>The browser's controls as text, for working out what a new browser version changed.</summary>
    public string Describe(IntPtr window)
    {
        var text = new StringBuilder();
        Search(_uia.ElementFromHandle(window), e =>
        {
            text.AppendLine($"{e.CachedControlType} [{e.CachedClassName}] {e.CachedName}");
            return false;
        }, 1);
        return text.ToString();
    }

    private const uint WmClose = 0x0010, WmKeyDown = 0x0100, WmKeyUp = 0x0101;
    /// <summary>The numbers Chrome, Edge and Brave give their own "New tab" and "Close tab" commands.</summary>
    private const uint WmCommand = 0x0111;
    private static readonly IntPtr NewTabCommand = (IntPtr)34014, CloseTabCommand = (IntPtr)34015;
    private static readonly IntPtr VkF5 = (IntPtr)0x74;

    private delegate bool EnumProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int max);
    /// <summary>False while the PC is locked, or Windows is showing a secure screen of its own.</summary>
    public static bool DesktopShowing()
    {
        var desktop = OpenInputDesktop(0, false, 0x0001);
        if (desktop == IntPtr.Zero) return false;
        CloseDesktop(desktop);
        return true;
    }

    /// <summary>
    /// The window in front and the program it belongs to, while somebody is using the PC: not when it is locked, or nobody has
    /// touched the mouse or keyboard for <paramref name="most"/>.
    /// </summary>
    public static (IntPtr Handle, int ProcessId)? InUse(TimeSpan most)
    {
        var last = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        if (!DesktopShowing() || !GetLastInputInfo(ref last) || unchecked((uint)Environment.TickCount - last.At) > most.TotalMilliseconds) return null;
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out var process) == 0) return null;
        return (window, process);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size; public uint At; }

    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    private const uint ProcessTerminate = 0x0001, AbortIfHung = 0x0002;
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint milliseconds, out IntPtr result);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
