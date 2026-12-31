package uk.focuscollie.app

import android.content.Context
import android.util.AtomicFile
import android.util.Log
import java.io.File
import java.io.IOException
import java.net.HttpURLConnection
import java.net.SocketTimeoutException
import java.net.URL
import java.security.GeneralSecurityException
import java.security.MessageDigest
import java.security.interfaces.ECPublicKey
import kotlin.math.max
import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject

/** Codes the page has words for, such as "offline", "gone" and "expired". */
class Failure(val code: String) : Exception(code)

/**
 * The phone's end of the link to each PC: pairing, sealing and the relay. It does what phone/link.js does on other phones.
 * See docs/phone-link.md. What is kept is never changed in place, so it can be read while something else is being asked.
 */
class Link(context: Context, private val safe: Safe, private val alerts: SavedAlerts) {
    private class Secrets(val phone: String, val token: String, val up: ByteArray, val down: ByteArray)

    /** What is kept about a PC besides its keys. "n", "have" and "v" are as in phone/link.js, and "data" is what the PC last sent. */
    private val pcs = HashMap<String, JSONObject>()
    private val secrets = HashMap<String, Secrets>()
    private val folder = context.folder("pcs")
    @Volatile var relay = "https://focusguard.uk/api/relay.php"

    init {
        for (file in folder.listFiles().orEmpty().filter { it.extension == "json" }) try {
            val pc = JSONObject(String(AtomicFile(file).readFully()))
            val id = pc.getString("id")
            val kept = JSONObject(String(safe.get("pc.$id") ?: continue))
            secrets[id] = Secrets(kept.getString("phone"), kept.getString("token"), Base64Url.decode(kept.getString("up"))!!, Base64Url.decode(kept.getString("down"))!!)
            pcs[id] = pc
        } catch (e: Failure) { throw e } // Tried again when the page next asks. See Safe.get.
        catch (_: IOException) { throw Failure("slow") }
        catch (e: Exception) { Log.w(TAG, "Couldn't open a PC", e) }
    }

    private fun save(id: String) {
        val pc = pcs[id] ?: return
        val data = pc.getJSONObject("data")
        val kept = if (data.has("preview")) pc.with("data", data.with("preview", null)) else pc // Pictures of websites aren't kept on the phone.
        File(folder, "$id.json").writeWhole(kept.toString().toByteArray())
    }

    private fun shown(id: String): JSONObject {
        val pc = pcs.getValue(id)
        return JSONObject().put("id", id).put("phone", secrets.getValue(id).phone).put("data", pc.getJSONObject("data")).put("v", pc.getJSONObject("v")).putOpt("queued", pc.optJSONObject("queued"))
    }

    /** Rules that wait for a PC that is off, so the page can show them. Null when it has had them. */
    @Synchronized fun keep(id: String, queued: JSONObject?) {
        pcs[id] = (pcs[id] ?: return).with("queued", queued)
        save(id)
    }

    @Synchronized fun all() = JSONArray(pcs.keys.sortedBy { pcs.getValue(it).optLong("added") }.map(::shown))

    @Synchronized private fun known(id: String): Pair<JSONObject, Secrets> = (pcs[id] ?: throw Failure("gone")) to secrets.getValue(id)

    // ---------- The relay ----------

    private fun call(op: String, asked: JSONObject): JSONObject {
        val body = asked.with("op", op).toString().toByteArray()
        val web = URL(relay).openConnection() as HttpURLConnection
        val text = try {
            web.requestMethod = "POST"
            web.connectTimeout = 15_000
            web.readTimeout = 15_000
            web.instanceFollowRedirects = false
            web.useCaches = false
            web.setRequestProperty("Content-Type", "application/json")
            web.setRequestProperty("User-Agent", "FocusCollie") // Otherwise it says which phone this is.
            web.doOutput = true
            web.setFixedLengthStreamingMode(body.size) // Also keeps Android from sending it twice.
            web.outputStream.use { it.write(body) }
            (if (web.responseCode < 400) web.inputStream else web.errorStream)?.use { String(it.readBytes()) } ?: ""
        } catch (_: SocketTimeoutException) { throw Failure("timeout") } // The relay may still have had it.
        catch (_: IOException) { throw Failure("offline") }
        finally { web.disconnect() }
        val reply = try { JSONObject(text) } catch (_: JSONException) { throw Failure("server") }
        if (reply.opt("ok") != true) throw Failure(reply.optString("error").ifEmpty { "server" })
        return reply
    }

    /** The key that alerts through this relay are signed with. */
    fun alertKey(): String = call("key", JSONObject()).getString("key")

    private fun login(id: String, keys: Secrets) = JSONObject().put("pc", id).put("phone", keys.phone).put("token", keys.token)

    // ---------- Pairing ----------

    /** Asks the PC behind a code to accept this phone. The PC's first news, which arrives with polling, shows that it did. */
    fun pair(id: String, secret: String, pcPublic: String, name: String): JSONObject {
        if (!id.matches(Regex("[\\w-]{22}"))) throw Failure("expired")
        val code = Base64Url.decode(secret) ?: throw Failure("expired")
        val theirs = try { Curve.read(Base64Url.decode(pcPublic) ?: throw Failure("expired")) } catch (_: GeneralSecurityException) { throw Failure("expired") }
        val pairId = Sealing.derive(code, info = "focusguard/pair-id/v1", bytes = 16)
        val pairKey = Sealing.derive(code, info = "focusguard/pair/v1")
        val own = Curve.make()
        val shared = Curve.share(own.private, theirs)

        val phone = Base64Url.encode(Base64Url.random(16))
        val token = Base64Url.encode(Base64Url.random(32))
        fun key(way: String) = Sealing.derive(shared, code, "focusguard/$way/v1|$id|$phone")
        val keys = Secrets(phone, token, key("up"), key("down"))
        val tokenHash = MessageDigest.getInstance("SHA-256").digest(token.toByteArray()).joinToString("") { "%02x".format(it) }
        val about = JSONObject().put("pub", Base64Url.encode(Curve.write(own.public as ECPublicKey))).put("name", name).put("tokenHash", tokenHash)

        val body = Sealing.seal(about.toString().toByteArray(), pairKey, "pair|$id|$phone")
        call("phone.pair", login(id, keys).put("pair", Base64Url.encode(pairId)).put("body", body))
        synchronized(this) {
            safe.set("pc.$id", JSONObject().put("phone", phone).put("token", token).put("up", Base64Url.encode(keys.up)).put("down", Base64Url.encode(keys.down)).toString().toByteArray())
            secrets[id] = keys
            pcs[id] = JSONObject().put("id", id).put("added", System.currentTimeMillis()).put("n", 0).put("have", JSONObject()).put("v", JSONObject()).put("data", JSONObject())
            save(id)
            return shown(id)
        }
    }

    // ---------- News and commands ----------

    /** Fetches anything new. Without a line open it also asks for an address for one (openLine in phone/link.js). */
    fun poll(id: String, line: Boolean): JSONObject {
        val (asked, keys) = known(id)
        val reply = call("phone.poll", login(id, keys).put("have", asked.getJSONObject("have")).put("line", line))
        val now = System.currentTimeMillis()
        val clock = reply.optLong("time", now) - now // How far this phone's clock is from the relay's.
        val changed = JSONObject()
        val versions = synchronized(this) {
            if (secrets[id] !== keys) throw Failure("gone") // Disconnected while it was asked.
            var pc = pcs.getValue(id)
            var have = pc.getJSONObject("have")
            var versions = pc.getJSONObject("v")
            var data = pc.getJSONObject("data")
            val slots = reply.optJSONObject("slots") ?: JSONObject() // PHP writes an empty one as a list.
            for (slot in slots.keys()) {
                val news = slots.getJSONObject(slot)
                have = have.with(slot, news.get("version"))
                val snapshot = try { JSONObject(String(Sealing.open(news.getString("body"), keys.down, "down|$id|${keys.phone}|$slot"))) }
                catch (_: GeneralSecurityException) { continue } // Not sealed by this PC for this phone.
                catch (_: JSONException) { continue }
                val v = snapshot.optLong("v")
                if (!snapshot.has("d") || v <= versions.optLong(slot)) continue // An older one, sent again.
                versions = versions.with(slot, v)
                data = data.with(slot, snapshot.get("d"))
                changed.put(slot, snapshot.get("d"))
            }
            pc = pc.with("clock", clock).with("have", have).with("v", versions).with("data", data)
            pcs[id] = pc
            if (changed.length() > 0) save(id)
            versions
        }
        return JSONObject().put("changed", changed).put("v", versions).put("clock", clock).put("seenAt", now - reply.optLong("pcSeen") * 1000)
            .put("lineWorks", reply.opt("lineWorks") == true).put("line", reply.opt("line") as? String)
    }

    /** Sends one command, and returns the id its result comes back under. */
    fun send(id: String, command: JSONObject): String {
        val (_, keys) = known(id)
        val commandId = Base64Url.encode(Base64Url.random(6))
        val n = synchronized(this) {
            val pc = pcs[id] ?: throw Failure("gone")
            max(pc.optLong("n") + 1, System.currentTimeMillis() + pc.optLong("clock")).also {
                pcs[id] = pc.with("n", it)
                save(id) // First, so a number is never used twice.
            }
        }
        val body = Sealing.seal(command.with("id", commandId).put("n", n).toString().toByteArray(), keys.up, "up|$id|${keys.phone}")
        call("phone.send", login(id, keys).put("body", body).put("rules", command.optString("do") == "useRules")) // Rules are longer than the rest, and kept for a PC that is off.
        return commandId
    }

    /** Tells the relay that this phone is going. The page then has it forgotten. */
    fun leave(id: String) {
        try { call("phone.leave", login(id, known(id).second)) } catch (e: Failure) { if (e.code != "gone") throw e }
    }

    @Synchronized fun forget(id: String) {
        if (pcs.remove(id) == null) return
        secrets.remove(id)
        safe.delete("pc.$id")
        AtomicFile(File(folder, "$id.json")).delete()
        alerts.forget(id)
    }
}

/** A copy with one thing changed, or left out if it is null. */
fun JSONObject.with(name: String, value: Any?): JSONObject {
    val copy = JSONObject()
    for (key in keys()) copy.put(key, get(key))
    return if (value == null) copy.apply { remove(name) } else copy.put(name, value)
}
