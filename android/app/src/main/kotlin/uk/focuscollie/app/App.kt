package uk.focuscollie.app

import android.app.Application
import java.util.concurrent.Executors

const val TAG = "FocusCollie"

/** What the screens and a closed app that gets an alert both use. */
class App : Application() {
    val work = Executors.newCachedThreadPool()
    private val safe by lazy { Safe(this) }
    private val saved by lazy { SavedAlerts(folder("alerts")) }
    val link by lazy { Link(this, safe, saved) }
    val alerts by lazy { Alerts(this, safe, link, saved) }

    /** For the app lock (phone/lock.js): kept beside the keys, so one can't be cleared without the other. */
    fun kept(id: String) = safe.get("app.$id")
    fun keep(id: String, data: ByteArray?) { if (data == null) safe.delete("app.$id") else safe.set("app.$id", data) }
    fun savedAlerts() = saved.all()
}
