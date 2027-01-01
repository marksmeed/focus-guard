import CryptoKit
import XCTest
@testable import FocusCollie

final class SealingTests: XCTestCase {
    private func bytes(_ value: UInt8, _ count: Int) -> Data { Data(repeating: value, count: count) }
    private func data(_ key: SymmetricKey) -> Data { key.withUnsafeBytes { Data($0) } }

    // Worked out with Node's own crypto, so both ends agree on more than this code.
    func testKeysAreTheSameAsElsewhere() {
        XCTAssertEqual(Base64Url.encode(data(Sealing.derive(bytes(7, 32), salt: bytes(9, 16), info: "focusguard/up/v1|pc|phone"))), "lB4g5gY_35Dldk9W9omQdyxNMLCgyvpLCGC_FAIiq2U")
        XCTAssertEqual(Base64Url.encode(data(Sealing.derive(bytes(5, 16), info: "focusguard/pair-id/v1", bytes: 16))), "iKQnTT_8dTPkgBrnf9Hdmg")
    }

    func testSealedMessages() throws {
        let key = Sealing.derive(bytes(7, 32), salt: bytes(9, 16), info: "focusguard/up/v1|pc|phone")
        let message = "AwMDAwMDAwMDAwMDpzbbE-0pJAOONhgF8C95ZLXUrgLQMYeee8xSwtZYPMnyLdgxFiH9uDQ"
        XCTAssertEqual(String(decoding: try Sealing.open(message, with: key, place: "down|pc|phone|now"), as: UTF8.self), #"{"v":5,"d":{"pc":"HOME"}}"#)
        XCTAssertThrowsError(try Sealing.open(message, with: key, place: "down|pc|phone|apps"), "A message only opens in its own place")
        XCTAssertThrowsError(try Sealing.open("AAAA", with: key, place: "down|pc|phone|now"))
        let own = try Sealing.seal(Data("hello".utf8), with: key, place: "up|pc|phone")
        XCTAssertEqual(try Sealing.open(own, with: key, place: "up|pc|phone"), Data("hello".utf8))
        XCTAssertNotEqual(own, try Sealing.seal(Data("hello".utf8), with: key, place: "up|pc|phone"))
    }

    /// The example in RFC 8291, appendix A.
    func testAlertsOpen() throws {
        let own = try P256.KeyAgreement.PrivateKey(rawRepresentation: XCTUnwrap(Base64Url.decode("q1dXpw3UpT5VOmu_cf_v6ih07Aems3njxI-JWgLcM94")))
        let auth = try XCTUnwrap(Base64Url.decode("BTBZMqHH6r4Tts7J_aSIgg"))
        var sealed = try XCTUnwrap(Base64Url.decode("DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN"))
        XCTAssertEqual(String(decoding: try Sealing.openAlert(sealed, with: own, auth: auth), as: UTF8.self), "When I grow up, I want to be a watermelon")
        sealed[sealed.count - 1] ^= 1
        XCTAssertThrowsError(try Sealing.openAlert(sealed, with: own, auth: auth))
        XCTAssertThrowsError(try Sealing.openAlert(Data(count: 20), with: own, auth: auth))
    }

    func testAlertsOpenTheRightPage() {
        XCTAssertEqual(Alert(tag: "abc", open: "requests").page, "requests")
        XCTAssertEqual(Alert(tag: "abc-news-x1", open: "activity").page, "alert")
        XCTAssertEqual(Alert(tag: "abc-quiet").page, "alert")
        XCTAssertEqual(Alert().page, "requests")
    }

    func testOldAlertsGo() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        let now: Int64 = 1_800_000_000_000
        try SavedAlert.save(SavedAlert(title: "Old", at: now - 8 * 86_400_000), in: folder)
        for i in 0..<60 { try SavedAlert.save(SavedAlert(title: "New \(i)", at: now + Int64(i)), in: folder) }
        let kept = SavedAlert.all(in: folder).map(\.alert.title)
        XCTAssertEqual(kept.count, 50)
        XCTAssertEqual(kept.first, "New 59")
    }

    func testTheKeychainKeepsAndForgets() throws {
        try Keychain.set("test", Data("a".utf8))
        try Keychain.set("test", Data("b".utf8))
        XCTAssertEqual(try Keychain.get("test"), Data("b".utf8))
        Keychain.delete("test")
        XCTAssertNil(try Keychain.get("test"))
    }

    func testACodeInAPhotoIsRead() throws {
        let maker = try XCTUnwrap(CIFilter(name: "CIQRCodeGenerator"))
        maker.setValue(Data("https://focusguard.uk/app/#1.x".utf8), forKey: "inputMessage")
        let small = try XCTUnwrap(maker.outputImage).transformed(by: CGAffineTransform(scaleX: 8, y: 8))
        let picture = try XCTUnwrap(CIContext().createCGImage(small, from: small.extent))
        XCTAssertEqual(Scanner.read(UIImage(cgImage: picture)), "https://focusguard.uk/app/#1.x")
        XCTAssertNil(Scanner.read(UIImage(systemName: "star")!))
    }
}
