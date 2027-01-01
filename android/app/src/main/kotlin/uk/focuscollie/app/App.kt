package uk.focuscollie.app

import android.app.Application
import java.util.concurrent.Executors

const val TAG = "FocusCollie"

/** What the screens and a closed app that gets an alert both use. */
class App : Application() {
    val work = Executors.newCachedThreadPool()
    private val safe by lazy { Safe(this) }
    private val saved by lazy { SavedAlerts(folder("alerts")) }
    /** Only for the page's own questions (Bridge.ask), which can say that it went wrong: making it opens the keys, and fails if they can't be read. */
    val link by lazy { Link(this, safe, saved) }
    val alerts by lazy { Alerts(this, safe, { link }, saved) }
    @Volatile var relay = "https://focusguard.uk/api/relay.php"

    /** For the app lock (phone/lock.js): kept beside the keys, so one can't be cleared without the other. */
    fun kept(id: String) = safe.get("app.$id")
    fun keep(id: String, data: ByteArray?) { if (data == null) safe.delete("app.$id") else safe.set("app.$id", data) }
    fun savedAlerts() = saved.all()
}
