package uk.focuscollie.app

import android.Manifest
import android.annotation.SuppressLint
import android.app.Activity
import android.content.ActivityNotFoundException
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.view.Gravity
import android.view.View
import android.view.WindowInsets
import android.view.WindowManager
import android.webkit.PermissionRequest
import android.webkit.RenderProcessGoneDetail
import android.webkit.ValueCallback
import android.webkit.WebChromeClient
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.FrameLayout
import android.widget.TextView
import android.window.OnBackInvokedDispatcher
import java.io.ByteArrayInputStream
import java.io.IOException
import java.util.concurrent.CompletableFuture

/** The screens: the page in this app's "web" folder, put together by build-web.mjs. Nothing is loaded from a website. */
class MainActivity : Activity() {
    private val app get() = application as App
    val face by lazy { FaceLock(this) }
    private var view: WebView? = null // Null if this phone's own is too old.
    private var started = false
    private var waiting: String? = null
    private var askingAlerts: CompletableFuture<String>? = null
    private var askingCamera: PermissionRequest? = null
    private var choosing: ValueCallback<Array<Uri>>? = null

    @SuppressLint("SetJavaScriptEnabled")
    override fun onCreate(state: Bundle?) {
        super.onCreate(state)
        if (BuildConfig.DEBUG) {
            WebView.setWebContentsDebuggingEnabled(true)
            intent.getStringExtra("relay")?.let { app.link.relay = it } // For tests. A released app only talks to the real one.
        }
        // The list of open apps doesn't show what is on the page. Before Android 13, see onPause.
        if (Build.VERSION.SDK_INT >= 33) setRecentsScreenshotEnabled(false)

        if (!canShowPage()) { setContentView(TextView(this).apply {
            text = "FocusCollie needs a newer Android System WebView. Update it in Google Play, together with Chrome, then open FocusCollie again."
            textSize = 18f
            gravity = Gravity.CENTER
            setPadding(64, 64, 64, 64)
        }); return }
        val view = WebView(this).also { this.view = it }
        view.settings.apply {
            javaScriptEnabled = true
            domStorageEnabled = true
            allowFileAccess = false
            mediaPlaybackRequiresUserGesture = false // The picture from the camera.
        }
        view.setBackgroundColor(getColor(R.color.paper))
        view.isVerticalScrollBarEnabled = false
        view.addJavascriptInterface(Bridge(this), "android")
        view.webViewClient = Pages()
        view.webChromeClient = Asks()
        val room = FrameLayout(this)
        room.addView(view)
        setContentView(room)
        if (Build.VERSION.SDK_INT >= 30) {
            @Suppress("DEPRECATION") // Newer ones do this by themselves.
            window.setDecorFitsSystemWindows(false)
            room.setOnApplyWindowInsetsListener { _, insets -> keepClear(room, insets) }
        }
        if (Build.VERSION.SDK_INT >= 33) onBackInvokedDispatcher.registerOnBackInvokedCallback(OnBackInvokedDispatcher.PRIORITY_DEFAULT, ::back)
        view.loadUrl(HOME)
        if (state == null) open(intent)
    }

    /** Android draws the page with a part that is updated by itself, except on a phone that never gets updates. */
    private fun canShowPage() = (WebView.getCurrentWebViewPackage()?.versionName?.substringBefore('.')?.toIntOrNull() ?: 0) >= 108

    /** The page stays out from behind the clock, the buttons at the bottom and the keyboard. */
    private fun keepClear(room: View, insets: WindowInsets): WindowInsets {
        if (Build.VERSION.SDK_INT < 30) return insets
        val edge = insets.getInsets(WindowInsets.Type.systemBars() or WindowInsets.Type.displayCutout() or WindowInsets.Type.ime())
        room.setPadding(edge.left, edge.top, edge.right, edge.bottom)
        return WindowInsets.CONSUMED
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        open(intent)
    }

    /** From a tapped alert, or from the phone's camera app, which opened a PC's code: an address on focusguard.uk. What matters comes after the #. */
    private fun open(intent: Intent) {
        if (intent.flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY != 0) return // Opened from the list of open apps, which starts it in the same way again.
        go(intent.getStringExtra(GO) ?: intent.data?.fragment?.let { "#$it" } ?: return)
    }

    override fun onStart() { super.onStart(); view?.onResume() }
    override fun onStop() { view?.onPause(); super.onStop() }

    override fun onResume() {
        super.onResume()
        if (Build.VERSION.SDK_INT < 33) window.clearFlags(WindowManager.LayoutParams.FLAG_SECURE)
        // Alerts may have been turned on or off in the phone's settings meanwhile.
        if (started) tell("nativeStart.alerts = '${app.alerts.permission()}'")
    }

    override fun onPause() {
        if (Build.VERSION.SDK_INT < 33) window.addFlags(WindowManager.LayoutParams.FLAG_SECURE)
        super.onPause()
    }

    override fun onDestroy() {
        face.stop()
        askingAlerts?.complete(app.alerts.permission())
        view?.destroy()
        super.onDestroy()
    }

    // ---------- The page ----------

    fun tell(script: String) = runOnUiThread { if (!isDestroyed) view?.evaluateJavascript(script, null) }

    /** The page can be told where to go from now on. */
    fun pageStarted() = runOnUiThread {
        started = true
        waiting?.let(::go)
    }

    private fun go(place: String) {
        if (!place.matches(Regex("#[\\w./-]+"))) return
        if (!started) { waiting = place; return }
        waiting = null
        tell("nativeGo('$place')")
    }

    /** Closes what is open or goes back to Home first, like other apps. */
    private fun back() {
        val view = view
        if (!started || view == null) { moveTaskToBack(true); return }
        view.evaluateJavascript("nativeBack()") { if (it != "true") moveTaskToBack(true) }
    }
    @SuppressLint("GestureBackNavigation", "MissingSuperCall") // Newer ones call back() themselves: see onCreate.
    @Deprecated("Before Android 13") override fun onBackPressed() = back()

    private inner class Pages : WebViewClient() {
        /** Every file comes from inside the app, and there is nothing else. */
        override fun shouldInterceptRequest(view: WebView, request: WebResourceRequest): WebResourceResponse {
            val name = request.url.path.orEmpty().removePrefix("/").ifEmpty { "index.html" }
            val type = TYPES[name.substringAfterLast('.')]
            val headers = mapOf("Cache-Control" to "no-store")
            if (request.url.scheme == "https" && request.url.host == HOST && type != null) try {
                return WebResourceResponse(type, if (type.startsWith("text/") || type.startsWith("image/svg")) "utf-8" else null, 200, "OK", headers, assets.open("web/$name"))
            } catch (_: IOException) {}
            return WebResourceResponse("text/plain", "utf-8", 404, "Not found", headers, ByteArrayInputStream(ByteArray(0)))
        }

        /** Links to websites open in the browser. */
        override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
            if (request.url.host == HOST) return false
            if (request.url.scheme == "https" && request.hasGesture()) try { startActivity(Intent(Intent.ACTION_VIEW, request.url)) } catch (_: ActivityNotFoundException) {}
            return true
        }

        /** Android can stop the page to save memory. It opens again, locked. */
        override fun onRenderProcessGone(view: WebView, detail: RenderProcessGoneDetail): Boolean {
            started = false
            recreate()
            return true
        }
    }

    // ---------- What the parent is asked ----------

    private inner class Asks : WebChromeClient() {
        override fun onPermissionRequest(request: PermissionRequest) {
            if (request.origin.host != HOST || PermissionRequest.RESOURCE_VIDEO_CAPTURE !in request.resources) { request.deny(); return }
            if (checkSelfPermission(Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED) { request.grant(CAMERA); return }
            askingCamera?.deny()
            askingCamera = request
            requestPermissions(arrayOf(Manifest.permission.CAMERA), ASK_CAMERA)
        }
        override fun onPermissionRequestCanceled(request: PermissionRequest) { if (askingCamera == request) askingCamera = null }

        /** A photo of the code. */
        override fun onShowFileChooser(view: WebView, done: ValueCallback<Array<Uri>>, asked: FileChooserParams): Boolean {
            choosing?.onReceiveValue(null)
            choosing = done
            try { startActivityForResult(asked.createIntent(), CHOOSE) } catch (_: ActivityNotFoundException) { choosing = null; return false }
            return true
        }
    }

    /** Waits for the answer, so not on the main thread. */
    fun askAlerts(): String {
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
            val answer = CompletableFuture<String>()
            runOnUiThread {
                askingAlerts?.complete("default")
                askingAlerts = answer
                requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), ASK_ALERTS)
            }
            return answer.get()
        }
        app.alerts.asked()
        return app.alerts.permission()
    }

    override fun onRequestPermissionsResult(asked: Int, names: Array<out String>, results: IntArray) {
        super.onRequestPermissionsResult(asked, names, results)
        when (asked) {
            ASK_CAMERA -> {
                askingCamera?.run { if (results.firstOrNull() == PackageManager.PERMISSION_GRANTED) grant(CAMERA) else deny() }
                askingCamera = null
            }
            ASK_ALERTS -> {
                app.alerts.asked()
                askingAlerts?.complete(app.alerts.permission())
                askingAlerts = null
            }
        }
    }

    @Deprecated("The newer way needs a library")
    override fun onActivityResult(asked: Int, result: Int, data: Intent?) {
        super.onActivityResult(asked, result, data)
        if (asked != CHOOSE) return
        choosing?.onReceiveValue(WebChromeClient.FileChooserParams.parseResult(result, data))
        choosing = null
    }

    companion object {
        const val GO = "go"
        private const val HOST = "appassets.androidplatform.net" // Google keeps this address for pages inside apps.
        private const val HOME = "https://$HOST/"
        private const val ASK_CAMERA = 1
        private const val ASK_ALERTS = 2
        private const val CHOOSE = 3
        private val CAMERA = arrayOf(PermissionRequest.RESOURCE_VIDEO_CAPTURE)
        private val TYPES = mapOf("html" to "text/html", "js" to "text/javascript", "mjs" to "text/javascript", "css" to "text/css", "svg" to "image/svg+xml", "png" to "image/png", "woff2" to "font/woff2")
    }
}
