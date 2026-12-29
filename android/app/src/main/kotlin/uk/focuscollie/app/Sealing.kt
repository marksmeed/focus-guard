package uk.focuscollie.app

import java.math.BigInteger
import java.security.GeneralSecurityException
import java.security.KeyFactory
import java.security.KeyPair
import java.security.KeyPairGenerator
import java.security.PrivateKey
import java.security.SecureRandom
import java.security.interfaces.ECPublicKey
import java.security.spec.ECFieldFp
import java.security.spec.ECGenParameterSpec
import java.security.spec.ECPoint
import java.security.spec.ECPublicKeySpec
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.KeyAgreement
import javax.crypto.Mac
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/** Bytes as text, in the form used everywhere in the phone link. */
object Base64Url {
    fun encode(data: ByteArray): String = Base64.getUrlEncoder().withoutPadding().encodeToString(data)
    fun decode(text: String): ByteArray? = try { Base64.getUrlDecoder().decode(text) } catch (_: IllegalArgumentException) { null }
    fun random(count: Int) = ByteArray(count).also(SecureRandom()::nextBytes)
}

/** Keys on the P-256 curve, sent as 65 bytes: a 4, then x and y. */
object Curve {
    private const val HALF = 32

    fun make(): KeyPair = KeyPairGenerator.getInstance("EC").apply { initialize(ECGenParameterSpec("secp256r1")) }.generateKeyPair()

    fun write(key: ECPublicKey): ByteArray = byteArrayOf(4) + half(key.w.affineX) + half(key.w.affineY)

    private fun half(value: BigInteger): ByteArray {
        val bytes = value.toByteArray().dropWhile { it == 0.toByte() }.toByteArray()
        return ByteArray(HALF - bytes.size) + bytes
    }

    /** Throws if this isn't a point on the curve. */
    fun read(bytes: ByteArray): ECPublicKey {
        if (bytes.size != 1 + 2 * HALF || bytes[0] != 4.toByte()) throw GeneralSecurityException("Not a key")
        val x = BigInteger(1, bytes.copyOfRange(1, 1 + HALF))
        val y = BigInteger(1, bytes.copyOfRange(1 + HALF, bytes.size))
        val rules = (make().public as ECPublicKey).params
        val p = (rules.curve.field as ECFieldFp).p
        if (x >= p || y >= p || (y * y - (x * x * x + rules.curve.a * x + rules.curve.b)).mod(p).signum() != 0) throw GeneralSecurityException("Not on the curve")
        return KeyFactory.getInstance("EC").generatePublic(ECPublicKeySpec(ECPoint(x, y), rules)) as ECPublicKey
    }

    fun share(own: PrivateKey, theirs: ECPublicKey): ByteArray = KeyAgreement.getInstance("ECDH").run { init(own); doPhase(theirs, true); generateSecret() }
}

/** The same sealing as PhoneCrypto on the PC and phone/link.js: see docs/phone-link.md. */
object Sealing {
    private const val NONCE = 12
    private const val TAG = 16

    private fun hmac(key: ByteArray, vararg parts: ByteArray): ByteArray = Mac.getInstance("HmacSHA256").run {
        init(SecretKeySpec(key, "HmacSHA256"))
        parts.forEach(::update)
        doFinal()
    }

    /** HKDF with SHA-256 (RFC 5869). */
    fun derive(secret: ByteArray, salt: ByteArray = ByteArray(0), info: ByteArray, bytes: Int = 32): ByteArray {
        val key = hmac(if (salt.isEmpty()) ByteArray(32) else salt, secret)
        var out = ByteArray(0)
        var last = ByteArray(0)
        var n = 1
        while (out.size < bytes) {
            last = hmac(key, last, info, byteArrayOf(n++.toByte()))
            out += last
        }
        return out.copyOf(bytes)
    }
    fun derive(secret: ByteArray, salt: ByteArray = ByteArray(0), info: String, bytes: Int = 32) = derive(secret, salt, info.toByteArray(), bytes)

    private fun aes(mode: Int, key: ByteArray, nonce: ByteArray) =
        Cipher.getInstance("AES/GCM/NoPadding").apply { init(mode, SecretKeySpec(key, "AES"), GCMParameterSpec(8 * TAG, nonce)) }

    /** The nonce, the sealed text and the tag, one after the other. */
    fun seal(plain: ByteArray, key: ByteArray, place: String): String {
        val nonce = Base64Url.random(NONCE)
        return Base64Url.encode(nonce + aes(Cipher.ENCRYPT_MODE, key, nonce).run { updateAAD(place.toByteArray()); doFinal(plain) })
    }

    /** Throws if it wasn't sealed with this key for this place. */
    fun open(message: String, key: ByteArray, place: String): ByteArray {
        val data = Base64Url.decode(message)
        if (data == null || data.size < NONCE + TAG) throw GeneralSecurityException("Too short")
        return aes(Cipher.DECRYPT_MODE, key, data.copyOf(NONCE)).run { updateAAD(place.toByteArray()); doFinal(data, NONCE, data.size - NONCE) }
    }

    /** Opens an alert (RFC 8291), which the PC seals in the same way for every kind of phone. */
    fun openAlert(sealed: ByteArray, own: PrivateKey, ownPublic: ByteArray, auth: ByteArray): ByteArray {
        // Salt, record size, key length (65), the PC's key, then one record.
        if (sealed.size <= 86 + TAG || sealed[20] != 65.toByte()) throw GeneralSecurityException("Not an alert")
        val salt = sealed.copyOf(16)
        val theirs = sealed.copyOfRange(21, 86)
        val base = derive(Curve.share(own, Curve.read(theirs)), auth, "WebPush: info\u0000".toByteArray() + ownPublic + theirs)
        val key = derive(base, salt, "Content-Encoding: aes128gcm\u0000", 16)
        val nonce = derive(base, salt, "Content-Encoding: nonce\u0000", NONCE)
        val padded = aes(Cipher.DECRYPT_MODE, key, nonce).doFinal(sealed, 86, sealed.size - 86)
        // The text ends with a 2, then perhaps zeros.
        val end = padded.indexOfLast { it != 0.toByte() }
        if (end < 0 || padded[end] != 2.toByte()) throw GeneralSecurityException("No end")
        return padded.copyOf(end)
    }
}
