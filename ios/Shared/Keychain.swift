import Foundation
import Security

/// Small secrets, in the iPhone's Keychain. They never leave this phone, not even in a backup, and the part that opens
/// alerts can read its own while the phone is locked, as long as it was unlocked once since it was turned on.
enum Keychain {
    static let group = "group.uk.focuscollie.app"

    private static func query(_ name: String?) -> [CFString: Any] {
        var query: [CFString: Any] = [kSecClass: kSecClassGenericPassword, kSecAttrService: "focuscollie", kSecAttrAccessGroup: group]
        if let name { query[kSecAttrAccount] = name }
        return query
    }

    struct Failure: Error { let status: OSStatus }

    /// Nil only when there is nothing under this name. Not being able to read it now, such as while the phone is locked, is an error,
    /// so nobody takes it for a new start.
    static func get(_ name: String) throws -> Data? {
        var found: CFTypeRef?
        let status = SecItemCopyMatching(query(name).merging([kSecReturnData: true, kSecMatchLimit: kSecMatchLimitOne]) { $1 } as CFDictionary, &found)
        if status == errSecItemNotFound { return nil }
        guard status == errSecSuccess, let data = found as? Data else { throw Failure(status: status) }
        return data
    }

    static func set(_ name: String, _ data: Data, whileLocked: Bool = false) throws {
        let values: [CFString: Any] = [kSecValueData: data, kSecAttrAccessible: whileLocked ? kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly : kSecAttrAccessibleWhenUnlockedThisDeviceOnly]
        var status = SecItemUpdate(query(name) as CFDictionary, values as CFDictionary)
        if status == errSecItemNotFound { status = SecItemAdd(query(name).merging(values) { $1 } as CFDictionary, nil) }
        guard status == errSecSuccess else { throw Failure(status: status) }
    }

    static func delete(_ name: String) { SecItemDelete(query(name) as CFDictionary) }

    static func deleteAll() { SecItemDelete(query(nil) as CFDictionary) }
}

/// Files that the app and the part that opens alerts share.
enum Shared {
    static func folder(_ name: String) -> URL {
        let base = FileManager.default.containerURL(forSecurityApplicationGroupIdentifier: Keychain.group) ?? FileManager.default.temporaryDirectory
        var folder = base.appendingPathComponent(name, isDirectory: true)
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        var values = URLResourceValues()
        values.isExcludedFromBackup = true
        try? folder.setResourceValues(values)
        return folder
    }

    static func write(_ data: Data, to file: URL) throws { try data.write(to: file, options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication]) }
}
