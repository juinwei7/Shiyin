import Foundation
import Security

/// 這個拾音是怎麼簽的（design §112.4、§112.5）
enum CodeSignature {
    /// Developer ID 簽的（符合 Updater.developerIDRequirement）：鑰匙圈用新的 service、換簽章的提示。啟動後問一次記住
    static let isDeveloperID: Bool = {
        var code: SecCode?
        var requirement: SecRequirement?
        guard SecCodeCopySelf([], &code) == errSecSuccess, let code,
              SecRequirementCreateWithString(Updater.developerIDRequirement() as CFString, [], &requirement) == errSecSuccess, let requirement
        else { return false }
        return SecCodeCheckValidity(code, [], requirement) == errSecSuccess
    }()
}
