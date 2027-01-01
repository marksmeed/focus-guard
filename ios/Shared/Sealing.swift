import CryptoKit
import Foundation

/// Bytes as text, in the form used everywhere in the phone link.
enum Base64Url {
    static func encode(_ data: Data) -> String {
        data.base64EncodedString().replacingOccurrences(of: "+", with: "-").replacingOccurrences(of: "/", with: "_").replacingOccurrences(of: "=", with: "")
    }

    static func decode(_ text: String) -> Data? {
        var base64 = text.replacingOccurrences(of: "-", with: "+").replacingOccurrences(of: "_", with: "/")
        base64 += String(repeating: "=", count: (4 - base64.count % 4) % 4)
        return Data(base64Encoded: base64)
    }

    static func random(_ count: Int) -> Data { SymmetricKey(size: SymmetricKeySize(bitCount: count * 8)).withUnsafeBytes { Data($0) } }
}

/// The same sealing as PhoneCrypto on the PC and phone/link.js: see docs/phone-link.md.
enum Sealing {
    enum Failure: Error { case notOurs }

    static func derive(_ secret: Data, salt: Data = Data(), info: String, bytes: Int = 32) -> SymmetricKey {
        HKDF<SHA256>.deriveKey(inputKeyMaterial: SymmetricKey(data: secret), salt: salt, info: Data(info.utf8), outputByteCount: bytes)
    }

    /// The nonce, the sealed text and the tag, one after the other.
    static func seal(_ plain: Data, with key: SymmetricKey, place: String) throws -> String {
        guard let sealed = try AES.GCM.seal(plain, using: key, authenticating: Data(place.utf8)).combined else { throw Failure.notOurs }
        return Base64Url.encode(sealed)
    }

    static func open(_ message: String, with key: SymmetricKey, place: String) throws -> Data {
        guard let data = Base64Url.decode(message) else { throw Failure.notOurs }
        return try AES.GCM.open(AES.GCM.SealedBox(combined: data), using: key, authenticating: Data(place.utf8))
    }

    /// Opens an alert (RFC 8291), which the PC seals in the same way for every kind of phone.
    static func openAlert(_ sealed: Data, with own: P256.KeyAgreement.PrivateKey, auth: Data) throws -> Data {
        let bytes = [UInt8](sealed)
        // Salt, record size, key length (65), the PC's key, then one record.
        guard bytes.count > 86 + 16, bytes[20] == 65 else { throw Failure.notOurs }
        let salt = Data(bytes[0..<16]), theirs = Data(bytes[21..<86])
        let shared = try own.sharedSecretFromKeyAgreement(with: P256.KeyAgreement.PublicKey(x963Representation: theirs))
        let base = shared.hkdfDerivedSymmetricKey(using: SHA256.self, salt: auth, sharedInfo: Data("WebPush: info\0".utf8) + own.publicKey.x963Representation + theirs, outputByteCount: 32)
        let key = HKDF<SHA256>.deriveKey(inputKeyMaterial: base, salt: salt, info: Data("Content-Encoding: aes128gcm\0".utf8), outputByteCount: 16)
        let nonce = HKDF<SHA256>.deriveKey(inputKeyMaterial: base, salt: salt, info: Data("Content-Encoding: nonce\0".utf8), outputByteCount: 12).withUnsafeBytes { Data($0) }
        let box = try AES.GCM.SealedBox(nonce: AES.GCM.Nonce(data: nonce), ciphertext: Data(bytes[86..<(bytes.count - 16)]), tag: Data(bytes[(bytes.count - 16)...]))
        let padded = try AES.GCM.open(box, using: key)
        // The text ends with a 2, then perhaps zeros.
        guard let end = padded.lastIndex(where: { $0 != 0 }), padded[end] == 2 else { throw Failure.notOurs }
        return Data(padded[padded.startIndex..<end])
    }
}
