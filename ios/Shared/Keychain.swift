import Foundation
import Security

/// Small secrets, in the iPhone's Keychain. They never leave this phone, not even in a backup, and the part that opens
/// alerts can read them while the phone is locked, as long as it was unlocked once since it was turned on.
enum Keychain {
    static let group = "group.uk.focuscollie.app"

    private static func query(_ name: String?) -> [CFString: Any] {
        var query: [CFString: Any] = [kSecClass: kSecClassGenericPassword, kSecAttrService: "focuscollie", kSecAttrAccessGroup: group]
        if let name { query[kSecAttrAccount] = name }
        return query
    }

    struct Failure: Error { let status: OSStatus }

    static func get(_ name: String) -> Data? {
        var found: CFTypeRef?
        let status = SecItemCopyMatching(query(name).merging([kSecReturnData: true, kSecMatchLimit: kSecMatchLimitOne]) { $1 } as CFDictionary, &found)
        return status == errSecSuccess ? found as? Data : nil
    }

    static func set(_ name: String, _ data: Data) throws {
        let values: [CFString: Any] = [kSecValueData: data, kSecAttrAccessible: kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly]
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
