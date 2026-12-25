using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using FocusGuard.Core;
using Microsoft.Web.WebView2.Core;

namespace FocusGuard.Tray;

/// <summary>
/// Takes a small picture of a website's front page for a parent. The page opens in Microsoft's WebView2 in a window nobody
/// sees, with an empty folder that is deleted afterwards: signed in nowhere, no sound, no downloads, and no way to this PC
/// or the home network.
/// </summary>
internal sealed class SitePicture : IDisposable
{
    private static readonly Size Page = new(1024, 768), Small = new(640, 480);
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(15), Settle = TimeSpan.FromSeconds(1.5);
    private static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private readonly CancellationTokenSource _stop = new();
    private string? _taking;
    private bool _tidied;

    /// <summary>Takes the picture the service is waiting for, one at a time.</summary>
    public async void Take(PreviewAsk? ask)
    {
        if (ask is null || _taking is not null || !Guid.TryParseExact(ask.Id, "N", out _)) return;
        _taking = ask.Id;
        try
        {
            if (!_tidied) await Task.Run(DeleteOld);
            _tidied = true;
            var taken = await TakeAsync(ask);
            if (!_stop.IsCancellationRequested) await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.PreviewTaken, Preview = taken with { Id = ask.Id } });
        }
        finally { _taking = null; }
    }

    private async Task<SitePreview> TakeAsync(PreviewAsk ask)
    {
        if (HomeworkWeb.ChangedFromOutside() || !HomeworkWeb.Installed()) return new SitePreview { Problem = SitePreviews.CantHere };
        var folder = Path.Combine(Local, SitePreviews.FolderFor(ask.Id));
        // Everything the page loads goes through here, and it only ever connects to the internet.
        using var way = new SiteChecker(_ => Decision.Allow("", null), _ => null, SafeSearch.HostFor);
        using var window = new Unseen { ClientSize = Page };
        CoreWebView2Controller? controller = null;
        uint browser = 0;
        try
        {
            var options = new CoreWebView2EnvironmentOptions(SitePreviews.Switches(way.Port)) { AllowSingleSignOnUsingOSPrimaryAccount = false, AreBrowserExtensionsEnabled = false, ExclusiveUserDataFolderAccess = true, IsCustomCrashReportingEnabled = true };
            var environment = await CoreWebView2Environment.CreateAsync(null, folder, options).WaitAsync(Longest, _stop.Token);
            window.Show();
            controller = await environment.CreateCoreWebView2ControllerAsync(window.Handle).WaitAsync(Longest, _stop.Token);
            controller.Bounds = new Rectangle(Point.Empty, Page);
            controller.IsVisible = true;
            var web = controller.CoreWebView2;
            browser = web.BrowserProcessId;
            Restrict(web);

            if (!await OpenAsync(web, "https://" + ask.Site + "/") && !await OpenAsync(web, "http://" + ask.Site + "/")) return new SitePreview { Problem = SitePreviews.TooSlow };
            await Task.Delay(Settle, _stop.Token); // Pictures on the page often come a moment after it.
            if (await IsForAdultsAsync(web)) return new SitePreview { Problem = SitePreviews.KnownBad };
            using var picture = new MemoryStream();
            await web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, picture).WaitAsync(TimeSpan.FromSeconds(5), _stop.Token);
            return Shrink(picture) is { } small ? new SitePreview { Picture = small } : new SitePreview { Problem = SitePreviews.CantHere };
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { return new SitePreview { Problem = SitePreviews.TooSlow }; }
        catch (Exception) { return new SitePreview { Problem = SitePreviews.CantHere }; }
        finally
        {
            try { controller?.Close(); }
            catch (Exception) { } // It had already gone.
            _ = Task.Run(() => DeleteWhenClosed(folder, browser));
        }
    }

    /// <summary>True once the page has loaded, or enough of it by the time limit to be worth a picture.</summary>
    private async Task<bool> OpenAsync(CoreWebView2 web, string address)
    {
        var done = new TaskCompletionSource<bool>();
        var drawn = false;
        void Drawn(object? sender, CoreWebView2DOMContentLoadedEventArgs e) => drawn = true;
        void Loaded(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            // Overtaken by the next page: that one will say.
            if (e.IsSuccess || e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled) done.TrySetResult(e.IsSuccess);
        }
        web.DOMContentLoaded += Drawn;
        web.NavigationCompleted += Loaded;
        try
        {
            web.Navigate(address);
            return await done.Task.WaitAsync(TimeSpan.FromSeconds(10), _stop.Token);
        }
        catch (TimeoutException) { return drawn; }
        finally
        {
            web.DOMContentLoaded -= Drawn;
            web.NavigationCompleted -= Loaded;
        }
    }

    /// <summary>The website labels itself as for adults, or it led to one that does.</summary>
    private static async Task<bool> IsForAdultsAsync(CoreWebView2 web)
    {
        if (Uri.TryCreate(web.Source, UriKind.Absolute, out var at) && PageLook.HasAdultName(at.IdnHost)) return true;
        var answer = await web.ExecuteScriptAsync("[...document.querySelectorAll('meta')].filter(m => /^rating$/i.test(m.name || m.httpEquiv)).map(m => m.content.slice(0, 200)).slice(0, 5)");
        return Ipc.Deserialize<List<string>>(answer)?.Any(PageLook.IsAdultLabel) == true;
    }

    private static void Restrict(CoreWebView2 web)
    {
        web.IsMuted = true;
        var settings = web.Settings;
        settings.AreDevToolsEnabled = settings.AreDefaultContextMenusEnabled = settings.AreBrowserAcceleratorKeysEnabled = settings.AreDefaultScriptDialogsEnabled = false;
        settings.IsPasswordAutosaveEnabled = settings.IsGeneralAutofillEnabled = false;
        settings.AreHostObjectsAllowed = settings.IsWebMessageEnabled = settings.IsStatusBarEnabled = false;
        static bool IsWeb(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
        web.NavigationStarting += (_, e) => e.Cancel = !IsWeb(e.Uri);
        web.FrameNavigationStarting += (_, e) => e.Cancel = !IsWeb(e.Uri) && e.Uri is not ("about:blank" or "about:srcdoc");
        web.NewWindowRequested += (_, e) => e.Handled = true;
        web.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        web.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; e.Handled = true; };
        HomeworkWeb.IfItCan(() => settings.IsReputationCheckingRequired = false); // Microsoft isn't told the address.
        HomeworkWeb.IfItCan(() => web.LaunchingExternalUriScheme += (_, e) => e.Cancel = true);
        HomeworkWeb.IfItCan(() => web.SaveAsUIShowing += (_, e) => e.Cancel = true);
        HomeworkWeb.IfItCan(() => web.BasicAuthenticationRequested += (_, e) => e.Cancel = true);
    }

    private static byte[]? Shrink(Stream picture)
    {
        picture.Position = 0;
        using var whole = Image.FromStream(picture);
        using var small = new Bitmap(Small.Width, Small.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(whole, new Rectangle(Point.Empty, Small));
        }
        var jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        foreach (var quality in new[] { 75L, 55L, 35L, 20L })
        {
            using var parameters = new EncoderParameters(1) { Param = { [0] = new EncoderParameter(Encoder.Quality, quality) } };
            using var bytes = new MemoryStream();
            small.Save(bytes, jpeg, parameters);
            if (bytes.Length <= SitePreviews.MostBytes) return bytes.ToArray();
        }
        return null;
    }

    /// <summary>The browser takes a moment to let go of its files.</summary>
    private static void DeleteWhenClosed(string folder, uint browser)
    {
        try
        {
            if (browser != 0)
                using (var process = System.Diagnostics.Process.GetProcessById((int)browser)) process.WaitForExit(TimeSpan.FromSeconds(10));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { } // Already closed.
        for (var tries = 0; tries < 5 && Directory.Exists(folder); tries++)
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(1000); }
        }
    }

    /// <summary>What was left when the PC was turned off in the middle.</summary>
    private static void DeleteOld()
    {
        try { Directory.Delete(Path.GetDirectoryName(Path.Combine(Local, SitePreviews.FolderFor("x")))!, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose() => _stop.Cancel();

    /// <summary>Far off every screen, not in the taskbar or Alt+Tab, and never given the keyboard.</summary>
    private sealed class Unseen : Form
    {
        public Unseen()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-32000, -32000);
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= 0x08000000 | 0x80; // WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW
                return p;
            }
        }
    }
}
