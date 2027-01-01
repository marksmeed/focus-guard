package uk.focuscollie.app

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.AtomicFile
import android.util.Log
import java.io.File
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/** Folders that never go into a backup. */
fun Context.folder(name: String) = File(noBackupFilesDir, name).apply { mkdirs() }

/** Written as a whole or not at all, even if the phone turns off halfway. */
fun File.writeWhole(data: ByteArray) {
    val file = AtomicFile(this)
    val out = file.startWrite()
    try { out.write(data); file.finishWrite(out) } catch (e: Exception) { file.failWrite(out); throw e }
}

/**
 * Small secrets, in files sealed with a key that can't leave this phone (Android's Keystore). The app can read them while the
 * phone is locked, to open alerts, as long as it was unlocked once since it was turned on.
 */
class Safe(context: Context) {
    private val folder = context.folder("safe")

    private fun file(name: String) = File(folder, name).also { require(name.matches(Regex("[\\w.-]+"))) }

    private fun key() = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }.getKey(KEY, null) as? SecretKey

    private fun newKey(): SecretKey {
        folder.listFiles()?.forEach { it.delete() } // Nothing can open these without the old key.
        return KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore").run {
            init(KeyGenParameterSpec.Builder(KEY, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT).setKeySize(256)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).build())
            generateKey()
        }
    }

    /**
     * Null when nothing was kept. When something was, but it can't be opened now, that is a failure: the page would otherwise take this
     * for a new phone, and forget the phone PIN. "slow" makes it say to open the app again, and change nothing.
     */
    @Synchronized fun get(name: String): ByteArray? {
        val file = file(name)
        if (!file.exists()) return null
        return try {
            val key = key() ?: return null // Android has lost it, and what it sealed with it.
            val sealed = AtomicFile(file).readFully()
            Cipher.getInstance(AES).run {
                init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(128, sealed, 0, NONCE))
                updateAAD(name.toByteArray())
                doFinal(sealed, NONCE, sealed.size - NONCE)
            }
        } catch (e: Exception) {
            Log.w(TAG, "Couldn't open what was kept", e)
            throw Failure("slow")
        }
    }

    @Synchronized fun set(name: String, data: ByteArray) {
        val cipher = Cipher.getInstance(AES).apply { init(Cipher.ENCRYPT_MODE, key() ?: newKey()); updateAAD(name.toByteArray()) }
        file(name).writeWhole(cipher.iv + cipher.doFinal(data))
    }

    @Synchronized fun delete(name: String) = AtomicFile(file(name)).delete()

    private companion object {
        const val KEY = "safe"
        const val AES = "AES/GCM/NoPadding"
        const val NONCE = 12
    }
}
