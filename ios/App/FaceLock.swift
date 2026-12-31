import LocalAuthentication
import UIKit

/// Face ID or Touch ID for the app lock. Unlike in a browser, the iPhone's passcode doesn't count, because a child may know it.
/// Someone who knows it can also add their own face, so that turns this off until the phone PIN has been typed.
@MainActor
final class FaceLock {
    static let shared = FaceLock()
    private static let name = "face"
    private var asking: LAContext?

    /// Which faces and fingerprints are set up, as a hash that changes with them. Nil if there are none, they can't be used now, or iOS doesn't say which.
    private func enrolled(_ context: LAContext = LAContext()) -> Data? {
        guard context.canEvaluatePolicy(.deviceOwnerAuthenticationWithBiometrics, error: nil) else { return nil }
        return context.evaluatedPolicyDomainState
    }

    func state() throws -> [String: Bool] {
        let kept = try Keychain.get(Self.name), now = enrolled()
        return ["can": now != nil, "on": kept != nil && kept == now, "changed": kept != nil && now != nil && kept != now]
    }

    private func ask(_ reason: String) async -> Bool {
        stop()
        let context = LAContext()
        context.localizedFallbackTitle = "" // No "Enter Password".
        asking = context
        defer { if asking === context { asking = nil } }
        // The page asks as soon as it is on screen again, a little before iOS lets an app ask.
        for _ in 0..<20 where UIApplication.shared.applicationState != .active { try? await Task.sleep(nanoseconds: 100_000_000) }
        guard asking === context else { return false }
        return (try? await context.evaluatePolicy(.deviceOwnerAuthenticationWithBiometrics, localizedReason: reason)) ?? false
    }

    func turnOn() async -> Bool {
        guard await ask("Use this to open FocusCollie."), let now = enrolled() else { return false }
        return (try? Keychain.set(Self.name, now)) != nil
    }

    func turnOff() { Keychain.delete(Self.name) }

    func check() async -> Bool {
        guard (try? state())?["on"] == true else { return false }
        return await ask("Open FocusCollie.") && (try? state())?["on"] == true
    }

    func stop() {
        asking?.invalidate()
        asking = nil
    }
}
