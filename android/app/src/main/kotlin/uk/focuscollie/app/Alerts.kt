package uk.focuscollie.app

import android.annotation.SuppressLint
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.ServiceConnection
import android.os.Bundle
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.Message
import android.os.Messenger
import android.util.Log
import java.io.File
import java.security.KeyFactory
import java.security.interfaces.ECPublicKey
import java.security.spec.PKCS8EncodedKeySpec
import java.util.UUID
import java.util.concurrent.CompletableFuture
import java.util.concurrent.TimeUnit
import org.json.JSONArray
import org.json.JSONObject

/** An alert from the PC (PhoneLink.cs, wherever it calls Sealed). */
class Alert(val title: String?, val body: String?, val tag: String?, val pc: String?, private val open: String?) {
    /** Which page a tap opens. News, "Not heard from" and "No word from" open on the alert itself, as in phone/sw.js. */
    val page get() = if (tag != null && NEWS.containsMatchIn(tag)) "alert" else open ?: "requests"

    /** Where nativeGo takes the page. */
    fun place(at: Long) = "#$page" + (if (pc == null) "" else "/$pc" + if (page == "alert") "/$at" else "")

    companion object {
        private val NEWS = Regex("-(news(-[\\w-]+)?|quiet|away)$")
        fun read(json: String) = JSONObject(json).run { Alert(text("title"), text("body"), text("tag"), text("pc"), text("open")) }
        private fun JSONObject.text(name: String) = (opt(name) as? String)?.ifEmpty { null }
    }
}

/** The alerts of the last 7 days, so the app can show the one that was tapped. Each has a file of its own. */
class SavedAlerts(private val folder: File) {
    private fun files() = folder.listFiles().orEmpty().filter { it.extension == "json" }.sortedByDescending { at(it) }
    private fun at(file: File) = file.name.substringBefore('-').toLongOrNull() ?: 0

    @Synchronized fun save(alert: Alert, at: Long) {
        val json = JSONObject().put("title", alert.title).put("body", alert.body).put("pc", alert.pc).put("tag", alert.tag).put("at", at)
        File(folder, "$at-${UUID.randomUUID()}.json").writeText(json.toString())
        files().forEachIndexed { i, old -> if (i >= KEEP_MOST || at - at(old) > KEEP_FOR) old.delete() }
    }

    /** Newest first. */
    @Synchronized fun all(): List<JSONObject> = files().mapNotNull { runCatching { JSONObject(it.readText()) }.getOrNull() }

    @Synchronized fun forget(pc: String) = files().forEach { if (runCatching { JSONObject(it.readText()).optString("pc") }.getOrNull() == pc) it.delete() }

    private companion object {
        const val KEEP_FOR = 7 * 86_400_000L
        const val KEEP_MOST = 50
    }
}

/**
 * Alerts for this phone, through Google's push service. The app asks Google Play services for an address in the way Chrome does
 * for a website, so the PC and relay.php treat this phone like any browser: the PC seals each alert for the key made here, and
 * Google can't read it. There is no Google account or Firebase project behind it.
 */
class Alerts(private val context: Context, private val safe: Safe, private val link: () -> Link, private val saved: SavedAlerts) {
    private val manager = context.getSystemService(NotificationManager::class.java)
    private val settings = context.getSharedPreferences("alerts", Context.MODE_PRIVATE)
    private var address: JSONObject? = null

    // ---------- Permission ----------

    /** In a browser's words. Older versions of Android allow alerts without asking, but here they are only on once the parent turns them on. */
    fun permission() = when {
        !settings.getBoolean("asked", false) -> "default"
        manager.areNotificationsEnabled() -> "granted"
        else -> "denied"
    }
    fun asked() = settings.edit().putBoolean("asked", true).apply()

    // ---------- Where Google sends them ----------

    /** Null when there isn't one yet and it isn't to be made. Google is asked again each time the app starts, in case it has changed. */
    @Synchronized fun address(make: Boolean): JSONObject? {
        address?.let { return it }
        if (!make) return null
        val sender = link().alertKey()
        val kept = safe.get(NAME)?.let { JSONObject(String(it)) }?.takeIf { it.getString("sender") == sender }
        val keys = kept ?: Curve.make().let { own ->
            JSONObject().put("sender", sender).put("name", UUID.randomUUID().toString()).put("own", Base64Url.encode(own.private.encoded))
                .put("public", Base64Url.encode(Curve.write(own.public as ECPublicKey))).put("auth", Base64Url.encode(Base64Url.random(16)))
        }
        val token = register(keys)
        if (kept == null) safe.set(NAME, keys.toString().toByteArray())
        return JSONObject().put("endpoint", "https://fcm.googleapis.com/fcm/send/$token").put("p256dh", keys.getString("public")).put("auth", keys.getString("auth"))
            .also { address = it }
    }

    /** New keys are made next time. */
    @Synchronized fun stop() {
        val keys = runCatching { safe.get(NAME)?.let { JSONObject(String(it)) } }.getOrNull()
        safe.delete(NAME)
        address = null
        if (keys != null) try { register(keys, delete = true) } catch (e: Exception) { Log.w(TAG, "Google wasn't told", e) } // It can't be read any more either way.
    }

    private fun register(keys: JSONObject, delete: Boolean = false): String {
        val subtype = "wp:${keys.getString("name")}"
        val kid = "0:${keys.getString("name")}"
        val sender = keys.getString("sender")
        val answer = play(REGISTER, Bundle().apply {
            putString("scope", "GCM")
            for (name in listOf("sender", "subscription", "X-subscription")) putString(name, sender)
            for (name in listOf("subtype", "X-subtype")) putString(name, subtype)
            putString("kid", kid)
            if (delete) putString("delete", "1")
        })
        val token = answer?.getString("registration_id")?.removePrefix("$kid:")
        if (token == null || !token.matches(Regex("[\\w:.%-]+"))) {
            Log.w(TAG, "Google gave no address: ${answer?.getString("error")}")
            throw Failure("no alerts")
        }
        return token
    }

    /** Asks Google Play services for something and waits for its answer. */
    private fun play(what: Int, data: Bundle, wait: Boolean = true): Bundle? {
        val service = CompletableFuture<Messenger>()
        val answer = CompletableFuture<Bundle?>()
        val connection = object : ServiceConnection {
            override fun onServiceConnected(name: ComponentName, binder: IBinder) { service.complete(Messenger(binder)) }
            override fun onServiceDisconnected(name: ComponentName) { answer.completeExceptionally(Failure("no alerts")) }
            override fun onNullBinding(name: ComponentName) { service.completeExceptionally(Failure("no alerts")) }
        }
        val replies = Messenger(object : Handler(Looper.getMainLooper()) {
            override fun handleMessage(message: Message) { answer.complete(message.data.getBundle("data")) }
        })
        try {
            if (!context.bindService(Intent("com.google.android.c2dm.intent.REGISTER").setPackage(PLAY), connection, Context.BIND_AUTO_CREATE)) throw Failure("no alerts")
            service.get(10, TimeUnit.SECONDS).send(Message.obtain().apply {
                this.what = what
                arg1 = 1
                replyTo = replies
                this.data = Bundle().apply { putBoolean("oneWay", !wait); putString("pkg", context.packageName); putBundle("data", data) }
            })
            return if (wait) answer.get(20, TimeUnit.SECONDS) else null
        } finally { context.unbindService(connection) }
    }

    // ---------- When one arrives ----------

    fun arrived(sealed: ByteArray, name: String?) {
        val at = System.currentTimeMillis()
        val alert = try {
            val keys = JSONObject(String(safe.get(NAME) ?: return)) // Alerts were turned off since.
            if (name != "wp:${keys.getString("name")}") return
            val own = KeyFactory.getInstance("EC").generatePrivate(PKCS8EncodedKeySpec(Base64Url.decode(keys.getString("own"))))
            Alert.read(String(Sealing.openAlert(sealed, own, Base64Url.decode(keys.getString("public"))!!, Base64Url.decode(keys.getString("auth"))!!)))
        } catch (e: Exception) {
            Log.w(TAG, "Couldn't open an alert", e)
            Alert(null, null, null, null, null)
        }
        if (alert.body != null) runCatching { saved.save(alert, at) }
        show(alert, at)
    }

    @SuppressLint("NotificationPermission") // Android leaves it out if alerts aren't allowed.
    private fun show(alert: Alert, at: Long) {
        manager.createNotificationChannel(NotificationChannel(NAME, "Alerts from the PC", NotificationManager.IMPORTANCE_HIGH).apply { description = "Requests for more time, and news about the PC" })
        val open = Intent(context, MainActivity::class.java).putExtra(MainActivity.GO, alert.place(at)).setIdentifier(alert.place(at)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        val words = alert.body ?: "Open the app to see what’s new."
        manager.notify(alert.tag ?: "$at", 1, Notification.Builder(context, NAME).setSmallIcon(R.drawable.alert).setColor(context.getColor(R.color.teal))
            .setContentTitle(alert.title ?: "FocusCollie").setContentText(words).setStyle(Notification.BigTextStyle().bigText(words)).setWhen(at).setShowWhen(true).setAutoCancel(true)
            .setCategory(Notification.CATEGORY_MESSAGE)
            .setContentIntent(PendingIntent.getActivity(context, 0, open, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)).build())
    }

    private companion object {
        const val NAME = "alerts"
        const val PLAY = "com.google.android.gms"
        const val REGISTER = 1
    }
}

/** Runs when an alert arrives, even when the app is closed. */
class AlertReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val sealed = intent.getByteArrayExtra("rawData") ?: return
        val app = context.applicationContext as App
        val done = goAsync()
        app.work.execute { try { app.alerts.arrived(sealed, intent.getStringExtra("subtype")) } finally { done.finish() } }
    }
}
