import CryptoKit
import Foundation

/// The keys that alerts are sealed for.
struct AlertKeys: Codable {
    let own: Data
    let auth: Data

    private static let name = "alerts"

    static func load() throws -> AlertKeys? { try Keychain.get(name).flatMap { try? JSONDecoder().decode(AlertKeys.self, from: $0) } }

    static func make() throws -> AlertKeys {
        let keys = AlertKeys(own: P256.KeyAgreement.PrivateKey().rawRepresentation, auth: Base64Url.random(16))
        try Keychain.set(name, JSONEncoder().encode(keys), whileLocked: true) // AlertService runs then as well.
        return keys
    }

    static func delete() { Keychain.delete(name) }

    func privateKey() throws -> P256.KeyAgreement.PrivateKey { try P256.KeyAgreement.PrivateKey(rawRepresentation: own) }
}

/// An alert from the PC (PhoneLink.cs, wherever it calls Sealed).
struct Alert: Codable, Equatable {
    var title: String?
    var body: String?
    var tag: String?
    var pc: String?
    var open: String?
    var waiting: Int?

    /// Which page a tap opens. News, "Not heard from" and "No word from" open on the alert itself, as in phone/sw.js.
    var page: String {
        if let tag, tag.range(of: "-(news(-[\\w-]+)?|quiet|away)$", options: .regularExpression) != nil { return "alert" }
        return open ?? "requests"
    }
}

/// The alerts of the last 7 days, so the app can show the one that was tapped. Each has a file of its own, because the app
/// and the part that opens alerts can both be running.
struct SavedAlert: Codable, Equatable {
    var title: String?
    var body: String?
    var pc: String?
    var tag: String?
    var at: Int64

    static let keepFor: Int64 = 7 * 86_400_000, keepMost = 50

    static func save(_ alert: SavedAlert, in folder: URL = Shared.folder("alerts")) throws {
        try Shared.write(JSONEncoder().encode(alert), to: folder.appendingPathComponent("\(alert.at)-\(UUID().uuidString).json"))
        for (i, old) in all(in: folder).enumerated() where i >= keepMost || alert.at - old.alert.at > keepFor { try? FileManager.default.removeItem(at: old.file) }
    }

    /// Newest first.
    static func all(in folder: URL = Shared.folder("alerts")) -> [(file: URL, alert: SavedAlert)] {
        let files = (try? FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil)) ?? []
        return files.compactMap { file in
            guard let data = try? Data(contentsOf: file), let alert = try? JSONDecoder().decode(SavedAlert.self, from: data) else { return nil }
            return (file, alert)
        }.sorted { $0.alert.at > $1.alert.at }
    }

    static func forget(pc: String) {
        for old in all() where old.alert.pc == pc { try? FileManager.default.removeItem(at: old.file) }
    }
}
