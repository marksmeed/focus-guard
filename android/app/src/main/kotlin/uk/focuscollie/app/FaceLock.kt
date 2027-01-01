package uk.focuscollie.app

import android.app.Activity
import android.hardware.biometrics.BiometricManager
import android.hardware.biometrics.BiometricPrompt
import android.os.Build
import android.os.CancellationSignal
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyPermanentlyInvalidatedException
import android.security.keystore.KeyProperties
import android.util.Log
import java.security.KeyStore
import java.util.concurrent.CompletableFuture
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import org.json.JSONObject

/**
 * Fingerprint or face for the app lock. Unlike in a browser, the phone's own PIN or pattern doesn't count, because a child may
 * know it. Someone who knows it can also add their own fingerprint, which makes Android destroy the key made here, so that
 * turns this off until the phone PIN has been typed.
 */
class FaceLock(private val activity: Activity) {
    private val keys = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
    private var asking: CancellationSignal? = null

    private fun can(): Boolean {
        val manager = activity.getSystemService(BiometricManager::class.java)
        @Suppress("DEPRECATION")
        val answer = if (Build.VERSION.SDK_INT >= 30) manager.canAuthenticate(BiometricManager.Authenticators.BIOMETRIC_STRONG) else manager.canAuthenticate()
        return answer == BiometricManager.BIOMETRIC_SUCCESS
    }

    /** Ready to use once Android has checked who is there. Null without a key. Throws if the key was destroyed. */
    private fun cipher(): Cipher? {
        val key = keys.getKey(KEY, null) as? SecretKey ?: return null
        return Cipher.getInstance("AES/GCM/NoPadding").apply { init(Cipher.ENCRYPT_MODE, key) }
    }

    fun state(): JSONObject {
        var changed = false
        val on = try { cipher() != null } catch (e: KeyPermanentlyInvalidatedException) { changed = true; false } catch (e: Exception) { Log.w(TAG, "No face key", e); false }
        return JSONObject().put("can", can()).put("on", on).put("changed", changed)
    }

    fun turnOn(): Boolean {
        turnOff()
        if (!can()) return false
        val on = try {
            KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore").run {
                init(KeyGenParameterSpec.Builder(KEY, KeyProperties.PURPOSE_ENCRYPT).setKeySize(256).setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                    .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).setUserAuthenticationRequired(true).setInvalidatedByBiometricEnrollment(true)
                    .apply { if (Build.VERSION.SDK_INT >= 30) setUserAuthenticationParameters(0, KeyProperties.AUTH_BIOMETRIC_STRONG) }.build())
                generateKey()
            }
            ask("Use this to open FocusCollie")
        } catch (e: Exception) { Log.w(TAG, "Couldn't turn on", e); false }
        if (!on) turnOff()
        return on
    }

    fun turnOff() = keys.deleteEntry(KEY)

    fun check(): Boolean = try { ask("Open FocusCollie") } catch (e: Exception) { Log.w(TAG, "Couldn't check", e); false }

    /** Waits for the parent. True only if the key could then be used, which Android's own secure part decides. */
    private fun ask(title: String): Boolean {
        val cipher = cipher() ?: return false
        val answer = CompletableFuture<Boolean>()
        activity.runOnUiThread {
            stop()
            val signal = CancellationSignal().also { asking = it }
            try {
                BiometricPrompt.Builder(activity).setTitle(title).setNegativeButton("Use the PIN", activity.mainExecutor) { _, _ -> answer.complete(false) }.build()
                    .authenticate(BiometricPrompt.CryptoObject(cipher), signal, activity.mainExecutor, object : BiometricPrompt.AuthenticationCallback() {
                        override fun onAuthenticationSucceeded(result: BiometricPrompt.AuthenticationResult) {
                            answer.complete(runCatching { result.cryptoObject!!.cipher!!.doFinal(ByteArray(16)) }.isSuccess)
                        }
                        override fun onAuthenticationError(code: Int, words: CharSequence) { answer.complete(false) }
                    })
            } catch (e: Exception) { answer.completeExceptionally(e) }
        }
        return answer.get()
    }

    /** On the main thread. */
    fun stop() {
        asking?.cancel()
        asking = null
    }

    private companion object { const val KEY = "face" }
}
