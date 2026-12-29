package uk.focuscollie.app

import java.math.BigInteger
import java.nio.file.Files
import java.security.GeneralSecurityException
import java.security.KeyFactory
import java.security.interfaces.ECPublicKey
import java.security.spec.ECPrivateKeySpec
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertThrows
import org.junit.Test

class SealingTest {
    private fun bytes(value: Int, count: Int) = ByteArray(count) { value.toByte() }

    // The same values as in the iPhone app's tests. They were worked out with Node's own crypto.
    @Test fun keysAreTheSameAsElsewhere() {
        assertEquals("lB4g5gY_35Dldk9W9omQdyxNMLCgyvpLCGC_FAIiq2U", Base64Url.encode(Sealing.derive(bytes(7, 32), bytes(9, 16), "focusguard/up/v1|pc|phone")))
        assertEquals("iKQnTT_8dTPkgBrnf9Hdmg", Base64Url.encode(Sealing.derive(bytes(5, 16), info = "focusguard/pair-id/v1", bytes = 16)))
    }

    @Test fun sealedMessages() {
        val key = Sealing.derive(bytes(7, 32), bytes(9, 16), "focusguard/up/v1|pc|phone")
        val message = "AwMDAwMDAwMDAwMDpzbbE-0pJAOONhgF8C95ZLXUrgLQMYeee8xSwtZYPMnyLdgxFiH9uDQ"
        assertEquals("""{"v":5,"d":{"pc":"HOME"}}""", String(Sealing.open(message, key, "down|pc|phone|now")))
        assertThrows("A message only opens in its own place", GeneralSecurityException::class.java) { Sealing.open(message, key, "down|pc|phone|apps") }
        assertThrows(GeneralSecurityException::class.java) { Sealing.open("AAAA", key, "down|pc|phone|now") }
        val own = Sealing.seal("hello".toByteArray(), key, "up|pc|phone")
        assertEquals("hello", String(Sealing.open(own, key, "up|pc|phone")))
        assertNotEquals(own, Sealing.seal("hello".toByteArray(), key, "up|pc|phone"))
    }

    /** The example in RFC 8291, appendix A. */
    @Test fun alertsOpen() {
        val rules = (Curve.make().public as ECPublicKey).params
        val own = KeyFactory.getInstance("EC").generatePrivate(ECPrivateKeySpec(BigInteger(1, Base64Url.decode("q1dXpw3UpT5VOmu_cf_v6ih07Aems3njxI-JWgLcM94")), rules))
        val public = Base64Url.decode("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4")!!
        val auth = Base64Url.decode("BTBZMqHH6r4Tts7J_aSIgg")!!
        val sealed = Base64Url.decode("DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN")!!
        assertEquals("When I grow up, I want to be a watermelon", String(Sealing.openAlert(sealed, own, public, auth)))
        sealed[sealed.size - 1] = (sealed.last().toInt() xor 1).toByte()
        assertThrows(GeneralSecurityException::class.java) { Sealing.openAlert(sealed, own, public, auth) }
        assertThrows(GeneralSecurityException::class.java) { Sealing.openAlert(ByteArray(20), own, public, auth) }
    }

    @Test fun keysAreReadAndWritten() {
        repeat(300) { // Some have a zero at the start.
            val key = Curve.make().public as ECPublicKey
            assertEquals(65, Curve.write(key).size)
            assertArrayEquals(Curve.write(key), Curve.write(Curve.read(Curve.write(key))))
        }
        val wrong = Curve.write(Curve.make().public as ECPublicKey).also { it[64] = (it[64].toInt() xor 1).toByte() }
        assertThrows("Not on the curve", GeneralSecurityException::class.java) { Curve.read(wrong) }
    }

    @Test fun alertsOpenTheRightPage() {
        assertEquals("#requests", Alert.read("{}").place(5))
        assertEquals("#requests/pc1", Alert.read("""{"tag":"abc","open":"requests","pc":"pc1"}""").place(5))
        assertEquals("#alert/pc1/5", Alert.read("""{"tag":"abc-news-x1","open":"activity","pc":"pc1"}""").place(5))
        assertEquals("alert", Alert.read("""{"tag":"abc-quiet"}""").page)
        assertEquals("activity", Alert.read("""{"tag":"abc","open":"activity"}""").page)
    }

    @Test fun oldAlertsGo() {
        val saved = SavedAlerts(Files.createTempDirectory("alerts").toFile())
        val now = 1_800_000_000_000
        saved.save(Alert("Old", "x", null, "a", null), now - 8 * 86_400_000L)
        for (i in 0 until 60) saved.save(Alert("New $i", "x", null, if (i % 2 == 0) "a" else "b", null), now + i)
        assertEquals(50, saved.all().size)
        assertEquals("New 59", saved.all().first().getString("title"))
        saved.forget("a")
        assertEquals(setOf("b"), saved.all().map { it.getString("pc") }.toSet())
    }
}
