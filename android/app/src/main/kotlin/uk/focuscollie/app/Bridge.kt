package uk.focuscollie.app

import android.util.Log
import android.webkit.JavascriptInterface
import org.json.JSONArray
import org.json.JSONObject

/**
 * Answers what the page asks the app (Web/bridge.js), with the same questions as on the iPhone. Every answer is { ok } or
 * { error }. Only the page inside the app can ask: MainActivity opens no other, and its rules (index.html) allow no frames.
 */
class Bridge(private val screen: MainActivity) {
    private val app = screen.application as App

    /** The page asks at once whether alerts are allowed, so it is told before anything else runs. */
    @JavascriptInterface fun start(): String = JSONObject().put("alerts", app.alerts.permission()).toString()

    @JavascriptInterface fun ask(id: Int, text: String) = app.work.execute {
        val answer = JSONObject()
        try {
            val asked = JSONObject(text)
            answer.put("ok", answer(asked.getString("op"), asked) ?: JSONObject.NULL)
        } catch (e: Failure) { answer.put("error", e.code) }
        catch (e: Exception) {
            Log.w(TAG, "Couldn't answer the page", e)
            answer.put("error", "failed")
        }
        screen.tell("nativeAnswer($id, $answer)")
    }

    private fun answer(op: String, asked: JSONObject): Any? {
        fun text(name: String) = asked.getString(name)
        when (op) {
            "started" -> screen.pageStarted()

            "pcs" -> return app.link.all()
            "pair" -> return app.link.pair(text("pc"), text("secret"), text("pcPublic"), text("name"))
            "poll" -> return app.link.poll(text("pc"), asked.optBoolean("line", true))
            "keep" -> app.link.keep(text("pc"), asked.optJSONObject("queued"))
            "send" -> return app.link.send(text("pc"), asked.getJSONObject("command"))
            "leave" -> app.link.leave(text("pc"))
            "forget" -> app.link.forget(text("pc"))

            "get" -> return app.kept(text("id"))?.let { JSONObject(String(it)) }
            "put" -> asked.getJSONObject("item").let { app.keep(it.getString("id"), it.toString().toByteArray()) }
            "delete" -> app.keep(text("id"), null)

            "alerts" -> return JSONArray(app.savedAlerts())
            "askAlerts" -> return screen.askAlerts()
            "alertAddress" -> return app.alerts.address(asked.optBoolean("make"))
            "stopAlerts" -> { app.alerts.stop(); return true }
            "badge" -> {} // Android puts a dot on the icon by itself while an alert is waiting.

            "face" -> return screen.face.state()
            "faceOn" -> return screen.face.turnOn()
            "faceOff" -> screen.face.turnOff()
            "faceCheck" -> return screen.face.check()
            "faceStop" -> screen.runOnUiThread { screen.face.stop() }

            else -> throw Failure("bad op")
        }
        return null
    }
}
