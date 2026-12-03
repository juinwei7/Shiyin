import Foundation
import os
import Security

/// API key 存在 macOS 鑰匙圈（design §8.4、N6），不寫進檔案或 log
enum Keychain {
    /// 自簽、ad-hoc 的拾音存的地方
    static let legacyService = "com.weiwei.shiyin.apikey"
    /// Developer ID 版存的地方（design §112.4）：舊的項目只信任自簽憑證，換了簽章可能取代、刪不掉，所以另開一個
    static let newService = "com.weiwei.shiyin.keys"
    /// 只有 Developer ID 簽的拾音用新的；自簽版不能先搬（自簽版建的新項目，Developer ID 版一樣可能取代不了）
    static let usesNewService = CodeSignature.isDeveloperID
    /// 這一版讀寫的地方
    static var service: String { usesNewService ? newService : legacyService }
    /// 不再讀舊項目的帳號（design §112.4）：搬過、存過、刪過之後，舊的刪不掉也不能又讀回來
    static let legacyRetiredKey = "keychainLegacyRetired"

    /// 讀不到、存不進去的原因（design §22.1、R21.2、R21.4）
    enum AccessError: LocalizedError {
        /// macOS 沒有允許：使用者按「拒絕」、關掉確認視窗
        case denied
        /// 鑰匙圈裡有舊的 key，macOS 不讓這一版取代
        case duplicate(String)
        case readFailed(OSStatus)
        case writeFailed(OSStatus)

        var errorDescription: String? {
            switch self {
            case .denied:
                return String(localized: "macOS 沒有讓拾音讀取鑰匙圈裡的 API key。再試一次時，系統詢問就輸入這台 Mac 的登入密碼（不是 API key），按「永遠允許」；或到設定 → 整理工具重新貼上 key。")
            case .duplicate(let account):
                return String(localized: "鑰匙圈裡已經有舊的 key，macOS 沒有讓拾音取代它。請打開「鑰匙圈存取」，刪除「拾音 API key（\(account)）」後再存一次。")
            case .readFailed(let status):
                return String(localized: "讀取鑰匙圈裡的 API key 失敗（錯誤 \(Int(status))）")
            case .writeFailed(let status):
                return String(localized: "沒辦法把 API key 存進鑰匙圈（錯誤 \(Int(status))）")
            }
        }
    }

    /// 讀到的 key 記在記憶體，拾音開著時同一個 key 只問鑰匙圈一次（design §22.1、D36）
    private static let cache = OSAllocatedUnfairLock(initialState: [String: String]())

    #if DEBUG
    /// shiyinctl llmkey：測試用的 key 只放記憶體，不寫進鑰匙圈（design §19.5）
    nonisolated(unsafe) static var debugKeys: [String: String] = [:]
    /// shiyinctl keychainsim：模擬鑰匙圈回「拒絕」或「已經有舊的」（design §22.1）
    nonisolated(unsafe) static var debugSimulated: [String: String] = [:]
    /// 實際查鑰匙圈的次數（驗證快取用）
    nonisolated(unsafe) static var debugReads = 0
    /// llmkey、keychainsim 改了之後，記在記憶體的 key 要清掉
    static func debugForget(_ account: String) { cache.withLock { $0[account] = nil } }
    /// DEBUG 版預設不讀真的鑰匙圈：每次重建簽章都不同，讀使用者存的 key 會跳出系統的存取確認（design §20.7）。
    /// 要測鑰匙圈時用啟動參數 -debugRealKeychain YES
    static var usesRealKeychain: Bool { UserDefaults.standard.bool(forKey: "debugRealKeychain") }

    /// shiyinctl keychainprobe：這個帳號在新、舊的地方有沒有、記成不再讀了沒、讀不讀得到（不含 key 本身，design §112.4 的驗證）
    static func debugProbe(_ account: String) -> [String: Any] {
        var result: [String: Any] = ["usesNewService": usesNewService, "new": has(newService, account),
                                     "legacy": has(legacyService, account), "retired": isRetired(account)]
        do { result["read"] = try read(account) != nil ? "found" : "none" } catch { result["read"] = "\(error)" }
        return result
    }
    #endif

    /// 讀出 key：沒存回傳 nil；macOS 沒允許或其他錯誤丟出 AccessError
    static func read(_ account: String) throws -> String? {
        if let key = cache.withLock({ $0[account] }) { return key }
        #if DEBUG
        debugReads += 1
        if !usesRealKeychain || debugSimulated[account] != nil || debugKeys[account] != nil {
            if debugSimulated[account] == "denied" { throw AccessError.denied }
            guard let key = debugKeys[account] else { return nil }
            cache.withLock { $0[account] = key }
            return key
        }
        #endif
        if let key = try copy(service, account) {
            cache.withLock { $0[account] = key }
            return key
        }
        // Developer ID 版：新的沒有就讀舊的（macOS 會問一次），讀到就搬進新的、試著刪舊的，之後不再讀舊的
        guard usesNewService, !isRetired(account), let key = try copy(legacyService, account) else { return nil }
        let status = add(newService, account, key)
        if status == errSecSuccess {
            retire(account)
            remove(legacyService, account)
        } else {
            // 搬不進去：這次照樣用讀到的，下次打開再搬（帳號名稱、狀態碼，不含 key）
            log.error("keychain move to new service failed: \(account, privacy: .public) \(Int(status))")
        }
        cache.withLock { $0[account] = key }
        return key
    }

    private static func copy(_ service: String, _ account: String) throws -> String? {
        var item: CFTypeRef?
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
            kSecReturnData as String: true,
            kSecMatchLimit as String: kSecMatchLimitOne,
        ]
        let status = SecItemCopyMatching(query as CFDictionary, &item)
        switch status {
        case errSecSuccess:
            guard let data = item as? Data else { return nil }
            return String(data: data, encoding: .utf8)
        case errSecItemNotFound:
            return nil
        case errSecAuthFailed, errSecUserCanceled, errSecInteractionNotAllowed, errSecNoAccessForItem:
            throw AccessError.denied
        default:
            throw AccessError.readFailed(status)
        }
    }

    private static func isRetired(_ account: String) -> Bool {
        UserDefaults.standard.stringArray(forKey: legacyRetiredKey)?.contains(account) == true
    }

    private static func retire(_ account: String) {
        let retired = UserDefaults.standard.stringArray(forKey: legacyRetiredKey) ?? []
        if !retired.contains(account) { UserDefaults.standard.set(retired + [account], forKey: legacyRetiredKey) }
    }

    /// 不需要分辨原因的地方用：讀不到就是 nil
    /// 存或刪 key 的次數（只在記憶體）：整理工具設定的指紋用，換了 key 就解除暫停（design §34.4）
    nonisolated(unsafe) static var generation = 0 {
        didSet { NotificationCenter.default.post(name: .summarizerStateChanged, object: nil) }
    }

    static func get(_ account: String) -> String? {
        try? read(account)
    }

    /// 有沒有存這個 key：只讀屬性、不讀內容。讀內容要解密，換了簽章會跳出系統的存取確認；只讀屬性不會（design §20.7、R18.7）
    static func exists(_ account: String) -> Bool {
        #if DEBUG
        if debugKeys[account] != nil || debugSimulated[account] != nil { return true }
        guard usesRealKeychain else { return false }
        #endif
        return has(service, account) || (usesNewService && !isRetired(account) && has(legacyService, account))
    }

    private static func has(_ service: String, _ account: String) -> Bool {
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
            kSecReturnAttributes as String: true,
            kSecMatchLimit as String: kSecMatchLimitOne,
        ]
        var item: CFTypeRef?
        return SecItemCopyMatching(query as CFDictionary, &item) == errSecSuccess
    }

    /// 存 key（空字串等於刪除）；存不進去丟出 AccessError
    static func set(_ account: String, _ value: String) throws {
        let trimmed = value.trimmingCharacters(in: .whitespacesAndNewlines)
        defer { generation += 1 }   // 存好之後才通知（通知裡會查 exists）
        #if DEBUG
        if debugSimulated[account] == "duplicate" { throw AccessError.duplicate(account) }
        // 沒加 -debugRealKeychain 時只存在記憶體：不能寫進、刪掉使用者真的鑰匙圈（design §20.7）
        if !usesRealKeychain {
            debugKeys[account] = trimmed.isEmpty ? nil : trimmed
            cache.withLock { $0[account] = trimmed.isEmpty ? nil : trimmed }
            return
        }
        #endif
        delete(account)
        guard !trimmed.isEmpty else { return }
        let status = add(service, account, trimmed)
        switch status {
        case errSecSuccess: cache.withLock { $0[account] = trimmed }
        case errSecDuplicateItem: throw AccessError.duplicate(account)
        default: throw AccessError.writeFailed(status)
        }
    }

    static func delete(_ account: String) {
        defer { generation += 1 }
        cache.withLock { $0[account] = nil }
        #if DEBUG
        if !usesRealKeychain { debugKeys[account] = nil; return }
        #endif
        remove(service, account)
        // Developer ID 版：舊的也試著刪（別的簽章存的不一定刪得掉），刪不掉也不再讀回來
        if usesNewService {
            retire(account)
            remove(legacyService, account)
        }
    }

    private static func add(_ service: String, _ account: String, _ value: String) -> OSStatus {
        let attributes: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
            kSecAttrLabel as String: String(localized: "拾音 API key（\(account)）"),
            kSecAttrAccessible as String: kSecAttrAccessibleAfterFirstUnlock,
            kSecValueData as String: Data(value.utf8),
        ]
        return SecItemAdd(attributes as CFDictionary, nil)
    }

    private static func remove(_ service: String, _ account: String) {
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
        ]
        SecItemDelete(query as CFDictionary)
    }
}
