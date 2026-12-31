import XCTest

/// The app in the simulator. Pictures go in the folder SHOTS, if it is given.
final class UITests: XCTestCase {
    private var app: XCUIApplication!

    override func setUp() {
        continueAfterFailure = false
        app = XCUIApplication()
        app.launchArguments = ["-installed", "NO"] // Link.swift then clears what an earlier test left, as for a new install.
    }

    private func openAgain() {
        app.terminate()
        app.launchArguments = []
        app.launch()
    }

    private func setting(_ name: String) -> String? { ProcessInfo.processInfo.environment[name].flatMap { $0.isEmpty ? nil : $0 } }

    private func picture(_ name: String) {
        guard let folder = setting("SHOTS") else { return }
        Thread.sleep(forTimeInterval: 0.6) // Once anything sliding in has stopped.
        try? XCUIScreen.main.screenshot().pngRepresentation.write(to: URL(fileURLWithPath: folder).appendingPathComponent("\(name).png"))
    }

    private func words(_ text: String) -> XCUIElement { app.webViews.descendants(matching: .any).matching(NSPredicate(format: "label CONTAINS %@", text)).firstMatch }

    private func sees(_ text: String, within seconds: TimeInterval = 15, file: StaticString = #filePath, line: UInt = #line) {
        if !words(text).waitForExistence(timeout: seconds) {
            picture("failed")
            XCTFail("\(text) isn't on screen:\n\(app.debugDescription.prefix(6000))", file: file, line: line)
        }
    }

    /// iOS calls a button that stays pressed a switch.
    private func press(_ label: String, exactly: Bool = false, file: StaticString = #filePath, line: UInt = #line) {
        let kinds = [XCUIElement.ElementType.button, .switch, .toggle].map { NSNumber(value: $0.rawValue) }
        let button = app.webViews.descendants(matching: .any).matching(NSPredicate(format: "elementType IN %@ AND label \(exactly ? "==" : "BEGINSWITH") %@", kinds, label)).firstMatch
        if !button.waitForExistence(timeout: 15) { picture("failed"); XCTFail("No button \(label):\n\(app.debugDescription.prefix(6000))", file: file, line: line) }
        reach(button)
        button.tap()
    }

    /// Scrolls until something isn't behind the bar at the bottom, the keyboard or the clock. Drags above the keyboard, which would type.
    private func reach(_ thing: XCUIElement) {
        let middle = app.frame.midY
        for _ in 0..<8 where !thing.isHittable {
            let up = thing.frame.midY > middle
            let from = app.coordinate(withNormalizedOffset: CGVector(dx: 0.03, dy: up ? 0.5 : 0.25))
            from.press(forDuration: 0.05, thenDragTo: app.coordinate(withNormalizedOffset: CGVector(dx: 0.03, dy: up ? 0.25 : 0.5)))
            Thread.sleep(forTimeInterval: 1) // Asking while it still scrolls can fail the test.
        }
    }

    private func type(_ text: String, into label: String, file: StaticString = #filePath, line: UInt = #line) {
        let field = app.webViews.descendants(matching: .any).matching(NSPredicate(format: "(elementType == %d OR elementType == %d) AND label BEGINSWITH %@", XCUIElement.ElementType.textField.rawValue, XCUIElement.ElementType.secureTextField.rawValue, label)).firstMatch
        if !field.waitForExistence(timeout: 15) { picture("failed"); XCTFail("No box \(label):\n\(app.debugDescription.prefix(6000))", file: file, line: line) }
        reach(field)
        field.tap()
        field.typeText(text)
    }

    /// Without a PC: every page, with the made-up one.
    func test1LookRound() {
        app.launch()
        sees("Connect to your child")
        picture("1-welcome")
        press("Look round")
        type("1234", into: "Phone PIN (4")
        type("1234", into: "Type it again")
        picture("2-pin")
        press("Save PIN")
        if app.webViews.buttons["Just use the PIN"].waitForExistence(timeout: 3) { press("Just use the PIN") }
        sees("This PC is made up")
        picture("3-home")
        press("Homework mode")
        sees("Homework mode until")
        press("End now")
        press("Requests")
        sees("Sam asked for 30 min of Minecraft")
        picture("4-request")
        press("Allow 30 min")
        sees("No requests right now")
        press("Apps")
        sees("Audacity")
        picture("5-apps")
        press("Websites")
        sees("Wikipedia")
        picture("6-websites")
        press("Settings")
        sees("Alerts on this phone")
        picture("7-settings")

        openAgain()
        sees("FocusCollie is locked")
        picture("8-locked")
        type("1234", into: "Phone PIN")
        press("Unlock")
        sees("This PC is made up")
        press("Stop looking round")
        sees("Connect to your child")
    }

    /// With the PC's own code (tools/FakePc) behind a real relay. pc.sh starts them and gives RELAY and CODE.
    func test2ConnectToAPc() throws {
        guard let relay = setting("RELAY"), let code = setting("CODE") else { throw XCTSkip("No PC to connect to") }
        app.launchEnvironment = ["RELAY": relay, "SCAN_RESULT": code]
        app.launch()
        press("Scan the code")
        sees("Name this phone")
        type("2468", into: "Phone PIN (4")
        type("2468", into: "Type it again")
        picture("9-name")
        press("Connect")
        if app.webViews.buttons["Just use the PIN"].waitForExistence(timeout: 5) { press("Just use the PIN") }
        sees("Connected to Sam", within: 30)
        picture("10-connected")
        press("Not now")
        if !words("online").waitForExistence(timeout: 8) {
            print("Error to look into: the first press of Not now did nothing. \(app.webViews.firstMatch.debugDescription.prefix(1500))")
            press("Not now")
        }
        sees("online")
        press("Homework mode")
        sees("Homework mode until", within: 30)
        picture("11-real-pc")
        press("Apps")
        sees("Audacity", within: 30)

        // Its keys and what the PC sent are still there.
        openAgain()
        type("2468", into: "Phone PIN")
        press("Unlock")
        sees("Homework mode")
        press("End now")
        sees("Normal rules", within: 30)

        // Out of sight for a moment, and back.
        XCUIDevice.shared.press(.home)
        app.activate()
        sees("Normal rules")

        press("Settings")
        sees("My iPhone")
        press("Disconnect from")
        press("Disconnect", exactly: true)
        sees("Connect to your child", within: 30)
    }
}
