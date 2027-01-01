import SwiftUI
import UserNotifications

@main
struct FocusCollieApp: App {
    @UIApplicationDelegateAdaptor private var events: AppEvents
    @Environment(\.scenePhase) private var phase

    var body: some Scene {
        WindowGroup {
            ZStack {
                PageView().ignoresSafeArea()
                // So the list of open apps doesn't show what is on the page.
                if phase != .active { Cover() }
            }
            .background(Color("Paper"))
            // The camera app opened a PC's code, which is an address on focusguard.uk. What matters comes after the #.
            .onOpenURL { url in if let code = url.fragment { Page.shared.go("#\(code)") } }
        }
        .onChange(of: phase) { phase in if phase == .active { Task { await Page.shared.shown() } } }
    }
}

private struct Cover: View {
    var body: some View {
        ZStack {
            Color("Paper").ignoresSafeArea()
            Image("Launch")
        }
    }
}

/// What iOS tells the app about alerts.
final class AppEvents: NSObject, UIApplicationDelegate, UNUserNotificationCenterDelegate {
    func application(_ application: UIApplication, didFinishLaunchingWithOptions options: [UIApplication.LaunchOptionsKey: Any]? = nil) -> Bool {
        UNUserNotificationCenter.current().delegate = self
        return true
    }

    func application(_ application: UIApplication, didRegisterForRemoteNotificationsWithDeviceToken token: Data) { Alerts.shared.got(.success(token)) }

    func application(_ application: UIApplication, didFailToRegisterForRemoteNotificationsWithError error: Error) { Alerts.shared.got(.failure(error)) }

    func userNotificationCenter(_ center: UNUserNotificationCenter, willPresent notification: UNNotification) async -> UNNotificationPresentationOptions { [.banner, .list, .sound] }

    @MainActor
    func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse) async {
        let info = response.notification.request.content.userInfo
        let page = info["page"] as? String ?? "requests"
        var go = "#\(page)"
        if let pc = info["pc"] as? String, !pc.isEmpty {
            go += "/\(pc)"
            if page == "alert", let at = info["at"] as? NSNumber { go += "/\(at.int64Value)" }
        }
        Page.shared.go(go)
    }
}
