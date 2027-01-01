import CryptoKit
import UIKit
import UserNotifications

/// Apple's alerts for this phone. The PC is given an address and a key, as it is by a browser, and seals each alert for them.
@MainActor
final class Alerts {
    static let shared = Alerts()

    #if DEBUG
    private static let apple = "https://api.sandbox.push.apple.com/3/device/"
    #else
    private static let apple = "https://api.push.apple.com/3/device/"
    #endif

    private var token: Data?
    private var asking: [CheckedContinuation<Data, Error>] = []

    func permission() async -> String {
        switch await UNUserNotificationCenter.current().notificationSettings().authorizationStatus {
        case .notDetermined: return "default"
        case .denied: return "denied"
        default: return "granted"
        }
    }

    func ask() async -> String {
        _ = try? await UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .badge, .sound])
        return await permission()
    }

    /// Nil when there isn't one yet and it isn't to be made.
    func address(make: Bool) async throws -> [String: String]? {
        guard try make || (token != nil && AlertKeys.load() != nil) else { return nil }
        let token = try await appleToken()
        let keys = try AlertKeys.load() ?? AlertKeys.make()
        return ["endpoint": Self.apple + token.map { String(format: "%02x", $0) }.joined(),
                "p256dh": Base64Url.encode(try keys.privateKey().publicKey.x963Representation), "auth": Base64Url.encode(keys.auth)]
    }

    /// New keys are made next time.
    func stop() { AlertKeys.delete() }

    private func appleToken() async throws -> Data {
        if let token { return token }
        return try await withCheckedThrowingContinuation { answer in
            asking.append(answer)
            guard asking.count == 1 else { return }
            UIApplication.shared.registerForRemoteNotifications()
            // Without a connection iOS says nothing.
            Task { try? await Task.sleep(nanoseconds: 15_000_000_000); got(.failure(Link.Failure(code: "timeout"))) }
        }
    }

    func got(_ result: Result<Data, Error>) {
        if case .success(let new) = result { token = new }
        let waiting = asking
        asking = []
        for answer in waiting { answer.resume(with: result) }
    }
}
