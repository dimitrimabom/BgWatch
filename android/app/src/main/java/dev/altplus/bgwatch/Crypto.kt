package dev.altplus.bgwatch

import java.io.DataInputStream
import java.io.OutputStream
import java.nio.ByteBuffer
import java.security.SecureRandom
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * Même format que BgWatch sur le PC (PhoneCrypto) : longueur sur 4 octets, nonce de 12 octets, texte chiffré
 * AES-256-GCM et étiquette de 16 octets ; le sens de la trame est authentifié avec elle.
 */
object Crypto {
    const val TO_PHONE = "pc>phone"
    const val TO_PC = "phone>pc"
    private const val MAX_FRAME = 16 * 1024
    private val random = SecureRandom()

    fun seal(key: ByteArray, direction: String, json: String): ByteArray {
        val nonce = ByteArray(12).also { random.nextBytes(it) }
        val c = Cipher.getInstance("AES/GCM/NoPadding")
        c.init(Cipher.ENCRYPT_MODE, SecretKeySpec(key, "AES"), GCMParameterSpec(128, nonce))
        c.updateAAD(direction.toByteArray(Charsets.US_ASCII))
        val sealed = c.doFinal(json.toByteArray(Charsets.UTF_8))
        return ByteBuffer.allocate(4 + 12 + sealed.size).putInt(12 + sealed.size).put(nonce).put(sealed).array()
    }

    fun open(key: ByteArray, direction: String, body: ByteArray): String? {
        if (body.size < 28) return null
        return try {
            val c = Cipher.getInstance("AES/GCM/NoPadding")
            c.init(Cipher.DECRYPT_MODE, SecretKeySpec(key, "AES"), GCMParameterSpec(128, body, 0, 12))
            c.updateAAD(direction.toByteArray(Charsets.US_ASCII))
            String(c.doFinal(body, 12, body.size - 12), Charsets.UTF_8)
        } catch (e: Exception) {
            null
        }
    }

    /** Lit une trame du PC ; null si elle est invalide (mauvaise clé, trop grande). */
    fun read(input: DataInputStream, key: ByteArray): String? {
        val n = input.readInt()
        if (n < 28 || n > MAX_FRAME) return null
        val body = ByteArray(n)
        input.readFully(body)
        return open(key, TO_PHONE, body)
    }

    fun write(out: OutputStream, key: ByteArray, json: String) {
        out.write(seal(key, TO_PC, json))
        out.flush()
    }
}
