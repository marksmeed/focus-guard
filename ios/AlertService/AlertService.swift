import UserNotifications

/// Runs when an alert arrives, even when the app is closed. Apple only ever sees a sealed message, which is opened here.
final class AlertService: UNNotificationServiceExtension {
    private var give: ((UNNotificationContent) -> Void)?
    private var general: UNNotificationContent?

    override func didReceive(_ request: UNNotificationRequest, withContentHandler contentHandler: @escaping (UNNotificationContent) -> Void) {
        give = contentHandler
        general = request.content // "Open the app to see what's new", if it can't be opened.
        guard let content = request.content.mutableCopy() as? UNMutableNotificationContent, let alert = Self.open(request.content.userInfo) else { finish(request.content); return }

        let at = Int64(Date().timeIntervalSince1970 * 1000)
        content.title = alert.title ?? "FocusCollie"
        if let body = alert.body { content.body = body }
        content.badge = NSNumber(value: max(alert.waiting ?? 1, 1))
        content.threadIdentifier = alert.pc ?? ""
        content.userInfo = ["page": alert.page, "pc": alert.pc ?? "", "tag": alert.tag ?? "", "at": at]
        try? SavedAlert.save(SavedAlert(title: alert.title, body: alert.body, pc: alert.pc, tag: alert.tag, at: at))

        guard let tag = alert.tag else { finish(content); return }
        // A newer alert about the same thing takes the place of the old one.
        let center = UNUserNotificationCenter.current()
        center.getDeliveredNotifications { shown in
            center.removeDeliveredNotifications(withIdentifiers: shown.filter { $0.request.content.userInfo["tag"] as? String == tag }.map(\.request.identifier))
            self.finish(content)
        }
    }

    override func serviceExtensionTimeWillExpire() { if let general { finish(general) } }

    private func finish(_ content: UNNotificationContent) {
        give?(content)
        give = nil
    }

    static func open(_ info: [AnyHashable: Any]) -> Alert? {
        guard let text = info["sealed"] as? String, let sealed = Base64Url.decode(text), let keys = try? AlertKeys.load(), let own = try? keys.privateKey(),
              let plain = try? Sealing.openAlert(sealed, with: own, auth: keys.auth) else { return nil }
        return try? JSONDecoder().decode(Alert.self, from: plain)
    }
}
