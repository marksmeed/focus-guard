import CryptoKit
import Foundation

/// The phone's end of the link to each PC: pairing, sealing and the relay. It does what phone/link.js does on other phones.
/// See docs/phone-link.md.
@MainActor
final class Link {
    /// Codes the page has words for, such as "offline", "gone" and "expired".
    struct Failure: Error { let code: String }

    private struct Secrets: Codable {
        let phone: String, token: String
        let up: Data, down: Data
    }

    /// What is kept about a PC besides its keys. "n", "have" and "v" are as in phone/link.js, and "data" is what the PC last sent.
    private var pcs: [String: [String: Any]] = [:]
    private var secrets: [String: Secrets] = [:]
    private let folder = Shared.folder("pcs")
    private let relay: URL
    private let web: URLSession

    init() throws {
        var address = "https://focusguard.uk/api/relay.php"
        #if DEBUG
        address = ProcessInfo.processInfo.environment["RELAY"] ?? address
        #endif
        relay = URL(string: address)!
        let settings = URLSessionConfiguration.ephemeral
        settings.timeoutIntervalForRequest = 15
        settings.httpCookieStorage = nil
        settings.urlCache = nil
        web = URLSession(configuration: settings)

        // The Keychain outlives an app that is deleted, and what it held must not come back with the app. The mark is a file and
        // not a setting, because settings can read as empty before the phone's first unlock.
        let own = try FileManager.default.url(for: .applicationSupportDirectory, in: .userDomainMask, appropriateFor: nil, create: true)
        var mark = own.appendingPathComponent("installed")
        #if DEBUG
        if ProcessInfo.processInfo.arguments.contains("-fresh") { try? FileManager.default.removeItem(at: mark) }
        #endif
        if !FileManager.default.fileExists(atPath: mark.path) {
            Keychain.deleteAll()
            try? FileManager.default.removeItem(at: folder)
            _ = Shared.folder("pcs")
            try Data().write(to: mark, options: .noFileProtection)
            var values = URLResourceValues()
            values.isExcludedFromBackup = true
            try mark.setResourceValues(values)
        }
        try load()
    }

    private func load() throws {
        for file in (try? FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil)) ?? [] where file.pathExtension == "json" {
            guard let data = try? Data(contentsOf: file), let pc = try? JSONSerialization.jsonObject(with: data) as? [String: Any], let id = pc["id"] as? String,
                  let kept = try Keychain.get("pc.\(id)"), let keys = try? JSONDecoder().decode(Secrets.self, from: kept) else { continue }
            pcs[id] = pc
            secrets[id] = keys
        }
    }

    private func save(_ id: String) throws {
        guard var pc = pcs[id] else { return }
        if var data = pc["data"] as? [String: Any] {
            data["preview"] = nil // Pictures of websites aren't kept on the phone.
            pc["data"] = data
        }
        try Shared.write(JSONSerialization.data(withJSONObject: pc), to: folder.appendingPathComponent("\(id).json"))
    }

    private func shown(_ id: String) -> [String: Any] {
        var pc: [String: Any] = ["id": id, "phone": secrets[id]?.phone ?? "", "data": pcs[id]?["data"] ?? [:], "v": pcs[id]?["v"] ?? [:]]
        pc["queued"] = pcs[id]?["queued"]
        return pc
    }

    /// Rules that wait for a PC that is off, so the page can show them. Nil when it has had them.
    func keep(_ id: String, queued: [String: Any]?) throws {
        guard pcs[id] != nil else { return }
        pcs[id]?["queued"] = queued
        try save(id)
    }

    func all() -> [[String: Any]] { pcs.keys.sorted { (pcs[$0]?["added"] as? Double ?? 0) < (pcs[$1]?["added"] as? Double ?? 0) }.map(shown) }

    private func known(_ id: String) throws -> (pc: [String: Any], keys: Secrets) {
        guard let pc = pcs[id], let keys = secrets[id] else { throw Failure(code: "gone") }
        return (pc, keys)
    }

    // MARK: The relay

    private func call(_ op: String, _ asked: [String: Any]) async throws -> [String: Any] {
        var request = URLRequest(url: relay)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONSerialization.data(withJSONObject: asked.merging(["op": op]) { $1 })
        let data: Data
        do { data = try await web.data(for: request).0 }
        catch let error as URLError where error.code == .timedOut { throw Failure(code: "timeout") } // The relay may still have had it.
        catch { throw Failure(code: "offline") }
        let reply = try? JSONSerialization.jsonObject(with: data) as? [String: Any]
        guard let reply, reply["ok"] as? Bool == true else { throw Failure(code: reply?["error"] as? String ?? "server") }
        return reply
    }

    private func login(_ id: String, _ keys: Secrets) -> [String: Any] { ["pc": id, "phone": keys.phone, "token": keys.token] }

    // MARK: Pairing

    /// Asks the PC behind a code to accept this phone. The PC's first news, which arrives with polling, shows that it did.
    func pair(pc id: String, secret: String, pcPublic: String, name: String) async throws -> [String: Any] {
        guard id.range(of: "^[\\w-]{22}$", options: .regularExpression) != nil, let secret = Base64Url.decode(secret), let theirs = Base64Url.decode(pcPublic),
              let theirKey = try? P256.KeyAgreement.PublicKey(x963Representation: theirs) else { throw Failure(code: "expired") }
        let pairId = Sealing.derive(secret, info: "focusguard/pair-id/v1", bytes: 16).withUnsafeBytes { Data($0) }
        let pairKey = Sealing.derive(secret, info: "focusguard/pair/v1")
        let own = P256.KeyAgreement.PrivateKey()
        let shared = try own.sharedSecretFromKeyAgreement(with: theirKey).withUnsafeBytes { Data($0) }

        let phone = Base64Url.encode(Base64Url.random(16)), token = Base64Url.encode(Base64Url.random(32))
        let key = { (way: String) in Sealing.derive(shared, salt: secret, info: "focusguard/\(way)/v1|\(id)|\(phone)").withUnsafeBytes { Data($0) } }
        let keys = Secrets(phone: phone, token: token, up: key("up"), down: key("down"))
        let tokenHash = SHA256.hash(data: Data(token.utf8)).map { String(format: "%02x", $0) }.joined()
        let about = try JSONSerialization.data(withJSONObject: ["pub": Base64Url.encode(own.publicKey.x963Representation), "name": name, "tokenHash": tokenHash])

        let body = try Sealing.seal(about, with: pairKey, place: "pair|\(id)|\(phone)")
        _ = try await call("phone.pair", login(id, keys).merging(["pair": Base64Url.encode(pairId), "body": body]) { $1 })
        try Keychain.set("pc.\(id)", JSONEncoder().encode(keys))
        secrets[id] = keys
        pcs[id] = ["id": id, "added": Date().timeIntervalSince1970, "n": 0, "have": [String: Any](), "v": [String: Any](), "data": [String: Any]()]
        try save(id)
        return shown(id)
    }

    // MARK: News and commands

    /// Fetches anything new. Without a line open it also asks for an address for one (openLine in phone/link.js).
    func poll(_ id: String, line: Bool) async throws -> [String: Any] {
        let (pc, keys) = try known(id)
        let reply = try await call("phone.poll", login(id, keys).merging(["have": pc["have"] ?? [:], "line": line]) { $1 })
        guard var pc = pcs[id] else { throw Failure(code: "gone") } // Disconnected while it was asked.

        let now = Date().timeIntervalSince1970 * 1000
        let clock = (reply["time"] as? Double ?? now) - now // How far this phone's clock is from the relay's.
        pc["clock"] = clock
        var have = pc["have"] as? [String: Any] ?? [:], versions = pc["v"] as? [String: Any] ?? [:], data = pc["data"] as? [String: Any] ?? [:]
        var changed: [String: Any] = [:]
        for (slot, news) in reply["slots"] as? [String: [String: Any]] ?? [:] {
            guard let body = news["body"] as? String else { continue }
            have[slot] = news["version"]
            guard let plain = try? Sealing.open(body, with: SymmetricKey(data: keys.down), place: "down|\(id)|\(keys.phone)|\(slot)"),
                  let snapshot = try? JSONSerialization.jsonObject(with: plain) as? [String: Any], let v = snapshot["v"] as? NSNumber, let d = snapshot["d"] else { continue } // Not sealed by this PC for this phone.
            if v.int64Value <= (versions[slot] as? NSNumber)?.int64Value ?? 0 { continue } // An older one, sent again.
            versions[slot] = v
            data[slot] = d
            changed[slot] = d
        }
        pc["have"] = have
        pc["v"] = versions
        pc["data"] = data
        pcs[id] = pc
        if !changed.isEmpty { try save(id) }

        var answer: [String: Any] = ["changed": changed, "v": versions, "clock": clock, "seenAt": now - (reply["pcSeen"] as? Double ?? 0) * 1000, "lineWorks": reply["lineWorks"] as? Bool ?? false]
        if let address = reply["line"] as? String { answer["line"] = address }
        return answer
    }

    /// Sends one command, and returns the id its result comes back under.
    func send(_ id: String, _ command: [String: Any]) async throws -> String {
        var (pc, keys) = try known(id)
        let now = Date().timeIntervalSince1970 * 1000 + (pc["clock"] as? Double ?? 0)
        let n = max(((pc["n"] as? NSNumber)?.int64Value ?? 0) + 1, Int64(now.rounded()))
        pc["n"] = NSNumber(value: n)
        pcs[id] = pc
        try save(id) // First, so a number is never used twice.
        let commandId = Base64Url.encode(Base64Url.random(6))
        let plain = try JSONSerialization.data(withJSONObject: command.merging(["id": commandId, "n": NSNumber(value: n)]) { $1 })
        let body = try Sealing.seal(plain, with: SymmetricKey(data: keys.up), place: "up|\(id)|\(keys.phone)")
        _ = try await call("phone.send", login(id, keys).merging(["body": body, "rules": command["do"] as? String == "useRules"]) { $1 }) // Rules are longer than the rest, and kept for a PC that is off.
        return commandId
    }

    /// Tells the relay that this phone is going. The page then has it forgotten.
    func leave(_ id: String) async throws {
        let keys = try known(id).keys
        do { _ = try await call("phone.leave", login(id, keys)) }
        catch let failure as Failure where failure.code == "gone" {}
    }

    func forget(_ id: String) throws {
        guard pcs[id] != nil else { return }
        pcs[id] = nil
        secrets[id] = nil
        Keychain.delete("pc.\(id)")
        try FileManager.default.removeItem(at: folder.appendingPathComponent("\(id).json"))
        SavedAlert.forget(pc: id)
    }
}
