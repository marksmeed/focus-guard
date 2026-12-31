import UIKit
import UserNotifications
import WebKit

/// Answers what the page asks the app (Web/native.js). Every answer is { ok } or { error }.
@MainActor
final class Bridge: NSObject, WKScriptMessageHandlerWithReply {
    private var made: Link?

    /// Made when the page first asks, which is after the phone was unlocked (Page.open).
    private func link() throws -> Link {
        if let made { return made }
        let link = try Link()
        made = link
        return link
    }

    func userContentController(_ controller: WKUserContentController, didReceive message: WKScriptMessage) async -> (Any?, String?) {
        guard message.frameInfo.isMainFrame, message.frameInfo.securityOrigin.protocol == Page.scheme, let asked = message.body as? [String: Any], let op = asked["op"] as? String
        else { return (nil, "Not allowed") }
        do { return (["ok": try await answer(op, asked) ?? NSNull()], nil) }
        catch let failure as Link.Failure { return (["error": failure.code], nil) }
        catch let failure as Keychain.Failure {
            NSLog("FocusCollie: %@: the Keychain said %d", op, failure.status)
            return (["error": "slow"], nil) // The page then says to open the app again, and changes nothing.
        }
        catch {
            NSLog("FocusCollie: %@ failed: %@", op, String(describing: error))
            return (["error": "failed"], nil)
        }
    }

    private func answer(_ op: String, _ asked: [String: Any]) async throws -> Any? {
        func text(_ name: String) throws -> String {
            guard let value = asked[name] as? String else { throw Link.Failure(code: "bad \(name)") }
            return value
        }
        switch op {
        case "started": Page.shared.hasStarted()

        case "pcs": return try link().all()
        case "pair": return try await link().pair(pc: text("pc"), secret: text("secret"), pcPublic: text("pcPublic"), name: text("name"))
        case "poll": return try await link().poll(text("pc"), line: asked["line"] as? Bool ?? true)
        case "keep": try link().keep(text("pc"), queued: asked["queued"] as? [String: Any])
        case "send": return try await link().send(text("pc"), asked["command"] as? [String: Any] ?? [:])
        case "leave": try await link().leave(text("pc"))
        case "forget": try link().forget(text("pc"))

        // The app lock (phone/lock.js). Beside the keys, so one can't be cleared without the other.
        case "get": return try Keychain.get("app.\(try text("id"))").flatMap { try? JSONSerialization.jsonObject(with: $0) }
        case "put":
            guard let item = asked["item"] as? [String: Any], let id = item["id"] as? String else { throw Link.Failure(code: "bad item") }
            try Keychain.set("app.\(id)", JSONSerialization.data(withJSONObject: item))
        case "delete": Keychain.delete("app.\(try text("id"))")

        case "alerts": return SavedAlert.all().map { saved in
            ["title": saved.alert.title, "body": saved.alert.body, "pc": saved.alert.pc, "tag": saved.alert.tag, "at": NSNumber(value: saved.alert.at)].compactMapValues { $0 as Any? }
        }
        case "askAlerts": return await Alerts.shared.ask()
        case "alertAddress": return try await Alerts.shared.address(make: asked["make"] as? Bool ?? false)
        case "stopAlerts": Alerts.shared.stop(); return true
        case "badge": try await UNUserNotificationCenter.current().setBadgeCount(max(0, (asked["count"] as? NSNumber)?.intValue ?? 0))

        case "face": return try FaceLock.shared.state()
        case "faceOn": return await FaceLock.shared.turnOn()
        case "faceOff": FaceLock.shared.turnOff()
        case "faceCheck": return await FaceLock.shared.check()
        case "faceStop": FaceLock.shared.stop()

        case "scan": return await Scanner.scan()
        default: throw Link.Failure(code: "bad op")
        }
        return nil
    }
}
