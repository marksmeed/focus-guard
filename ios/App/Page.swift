import SwiftUI
import WebKit

/// The screens: the page in the "web" folder of this app, put together by build-web.mjs. Nothing is loaded from a website.
@MainActor
final class Page: NSObject, WKNavigationDelegate, WKUIDelegate {
    static let shared = Page()
    static let scheme = "focuscollie"
    private static let home = URL(string: "\(scheme)://localhost/")!

    private(set) var view: WKWebView!
    private let bridge = Bridge()
    private var started = false
    private var cleared = false
    private var opening = 0
    private var waiting: String?

    override private init() {
        super.init()
        let settings = WKWebViewConfiguration()
        settings.setURLSchemeHandler(PageFiles(), forURLScheme: Self.scheme)
        settings.userContentController.addScriptMessageHandler(bridge, contentWorld: .page, name: "native")
        view = WKWebView(frame: .zero, configuration: settings)
        view.navigationDelegate = self
        view.uiDelegate = self
        view.scrollView.contentInsetAdjustmentBehavior = .never
        view.allowsLinkPreview = false
        view.backgroundColor = UIColor(named: "Paper")
        view.isOpaque = false
        #if DEBUG
        view.isInspectable = true
        #endif
        Task { await open() }
    }

    /// iOS can start an app before the phone is unlocked, when the keys can't be read and it would look like a new install.
    private func open(attempt: Int = 1) async {
        opening += 1
        let this = opening
        while !UIApplication.shared.isProtectedDataAvailable { try? await Task.sleep(nanoseconds: 300_000_000) }
        #if DEBUG
        if !cleared, ProcessInfo.processInfo.arguments.contains("-fresh") { // For UITests. Link.swift clears the rest.
            await WKWebsiteDataStore.default().removeData(ofTypes: WKWebsiteDataStore.allWebsiteDataTypes(), modifiedSince: .distantPast)
        }
        cleared = true
        #endif
        // Nothing else would ever fill an empty page, so it is loaded again if it doesn't say that it has started.
        Task {
            try? await Task.sleep(nanoseconds: UInt64(12 * attempt) * 1_000_000_000)
            guard !started, this == opening else { return }
            NSLog("FocusCollie: the page hasn't started, attempt %d", attempt)
            await open(attempt: min(attempt + 1, 5))
        }
        // The second time it doesn't wait for iOS to answer about alerts, in case that is what took so long. hasStarted() asks again.
        if attempt == 1 { await tellAlerts() } else { tell("default") }
        guard this == opening else { return }
        view.load(URLRequest(url: Self.home))
    }

    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: Error) {
        NSLog("FocusCollie: the page didn't load: %@", String(describing: error))
    }

    /// The page asks at once whether alerts are allowed, so it is told before anything else runs.
    private func tellAlerts() async { tell(await Alerts.shared.permission()) }

    private func tell(_ permission: String) {
        let start = "window.nativeStart = { alerts: '\(permission)' };"
        let scripts = view.configuration.userContentController
        scripts.removeAllUserScripts()
        scripts.addUserScript(WKUserScript(source: start, injectionTime: .atDocumentStart, forMainFrameOnly: true))
        #if DEBUG
        // The page's title says what was pressed last and what went wrong, for UITests.
        scripts.addUserScript(WKUserScript(source: """
            addEventListener('click', e => { document.title = `Pressed ${e.target.innerText?.slice(0, 30)}`; }, true);
            addEventListener('error', e => { document.title += `. Error: ${e.message}, line ${e.lineno}`; });
            addEventListener('unhandledrejection', e => { document.title += `. Error: ${e.reason?.stack ?? e.reason}`; });
            """, injectionTime: .atDocumentStart, forMainFrameOnly: true))
        #endif
        if started { view.evaluateJavaScript(start + " true") }
    }

    /// The app is on screen again. Alerts may have been turned on or off in Settings meanwhile.
    func shown() async { if started { await tellAlerts() } }

    /// The page can be told where to go from now on.
    func hasStarted() {
        started = true
        Task { await tellAlerts() }
        if let waiting { go(waiting) }
    }

    func go(_ place: String) {
        guard place.range(of: "^#[\\w./-]+$", options: .regularExpression) != nil else { return }
        guard started else { waiting = place; return }
        waiting = nil
        view.evaluateJavaScript("nativeGo('\(place)'); true")
    }

    // MARK: Links

    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction) async -> WKNavigationActionPolicy {
        guard let url = action.request.url else { return .cancel }
        return url.scheme == Self.scheme && url.host == "localhost" ? .allow : .cancel
    }

    /// Links to websites open in Safari.
    func webView(_ webView: WKWebView, createWebViewWith configuration: WKWebViewConfiguration, for action: WKNavigationAction, windowFeatures: WKWindowFeatures) -> WKWebView? {
        if let url = action.request.url, url.scheme == "https" { UIApplication.shared.open(url) }
        return nil
    }

    /// iOS can stop the page to save memory. It opens again, locked.
    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) {
        started = false
        Task { await open() }
    }
}

struct PageView: UIViewRepresentable {
    func makeUIView(context: Context) -> WKWebView { Page.shared.view }
    func updateUIView(_ view: WKWebView, context: Context) {}
}

/// Gives the page its files.
final class PageFiles: NSObject, WKURLSchemeHandler {
    private static let types = ["html": "text/html", "js": "text/javascript", "mjs": "text/javascript", "css": "text/css", "svg": "image/svg+xml", "png": "image/png", "woff2": "font/woff2"]

    func webView(_ webView: WKWebView, start task: WKURLSchemeTask) {
        let folder = Bundle.main.bundleURL.appendingPathComponent("web").standardizedFileURL
        guard let url = task.request.url else { return }
        let file = folder.appendingPathComponent(url.path.isEmpty || url.path == "/" ? "index.html" : url.path).standardizedFileURL
        guard file.path.hasPrefix(folder.path + "/"), let type = Self.types[file.pathExtension], let data = try? Data(contentsOf: file),
              let answer = HTTPURLResponse(url: url, statusCode: 200, httpVersion: "HTTP/1.1", headerFields: ["Content-Type": "\(type); charset=utf-8", "Content-Length": "\(data.count)", "Cache-Control": "no-store"])
        else { task.didFailWithError(URLError(.fileDoesNotExist)); return }
        task.didReceive(answer)
        task.didReceive(data)
        task.didFinish()
    }

    func webView(_ webView: WKWebView, stop task: WKURLSchemeTask) {}
}
