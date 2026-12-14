import Foundation

/// 拾音雲端（R136、design §109.1）：app 內建的網址。登入、轉錄、整理、分享都照企業伺服器的做法（同一個 EnterpriseServer，D220）；
/// 還沒開放時介面上不出現雲端（R136.8）
enum CloudService {
    /// 雲端開放了沒：2026-12-14 起開放（6.1.0，R136.12）
    static let released = true
    /// 伺服器專案的網址還沒定（Q8），先放這個
    static let defaultURL = URL(string: "https://shiyin-api.weibuilds.com")!  // l10n-skip

    /// DEBUG 的 -cloudServerURL <網址>：打開雲端、接本機的假伺服器（design §109.6）
    nonisolated static var debugURL: URL? {
        #if DEBUG
        return UserDefaults.standard.string(forKey: "cloudServerURL").flatMap { EnterpriseServer.normalized($0) }
        #else
        return nil
        #endif
    }

    nonisolated static var isAvailable: Bool { released || debugURL != nil }
    nonisolated static var url: URL { debugURL ?? defaultURL }

    /// 這台電腦的雲端服務算在哪個工作區（個人、團隊；伺服器 SR18.5）：送給雲端的請求帶 X-Shiyin-Workspace
    static let workspaceKey = "cloudWorkspace"
}

/// 雲端的帳號、方案、用量（GET /api/v1/account，design §109.2）：只放記憶體
struct CloudAccount: Equatable {
    struct Workspace: Equatable, Identifiable {
        var id: String
        var kind: String
        var name: String
        var role: String
    }

    /// 這個月用了多少；limit 是 nil 表示不限
    struct Meter: Equatable {
        var used: Int
        var limit: Int?
    }

    var email: String
    var name: String
    var workspaces: [Workspace]
    var workspace: String?
    var planId: String
    var planName: String
    var resetsAt: String?
    var transcribeMinutes: Meter?
    var summaries: Meter?
    /// 雲端紀錄的空間（位元組，R144.10）：limit 是 0 表示這個方案沒有雲端紀錄；伺服器沒給是 nil
    var records: Meter?
    /// 方案沒有空間、雲端上還留著紀錄時，哪一天清掉
    var recordsExpiresAt: String?
    var pricingURL: URL?
    var accountURL: URL?
    /// 雲端紀錄的網頁版（官網的頁面）
    var recordsURL: URL?

    /// email 是空的、不是物件就是 nil；工作區少了 id 的略過；數字是負的、不是整數的不算；連結不是 http(s) 的不用
    nonisolated static func parse(_ value: Any?) -> CloudAccount? {
        guard let json = value as? [String: Any], let email = json["email"] as? String, !email.isEmpty else { return nil }
        func text(_ value: Any?) -> String? {
            if let string = value as? String { return string }
            if let number = value as? NSNumber, CFGetTypeID(number) != CFBooleanGetTypeID() { return number.stringValue }
            return nil
        }
        func count(_ value: Any?) -> Int? {
            guard let number = value as? NSNumber, CFGetTypeID(number) != CFBooleanGetTypeID(), number.doubleValue >= 0,
                  number.doubleValue == number.doubleValue.rounded(), number.doubleValue < 1e12 else { return nil }
            return number.intValue
        }
        func meter(_ value: Any?) -> Meter? {
            guard let object = value as? [String: Any], let used = count(object["used"]) else { return nil }
            return Meter(used: used, limit: count(object["limit"]))
        }
        func link(_ value: Any?) -> URL? {
            guard let string = value as? String, let url = URL(string: string), ["http", "https"].contains(url.scheme?.lowercased() ?? ""),
                  url.host() != nil else { return nil }
            return url
        }
        let workspaces = (json["workspaces"] as? [Any] ?? []).compactMap { item -> Workspace? in
            guard let object = item as? [String: Any], let id = text(object["id"]), !id.isEmpty else { return nil }
            return Workspace(id: id, kind: object["kind"] as? String ?? "personal", name: object["name"] as? String ?? "", role: object["role"] as? String ?? "member")
        }
        let plan = json["plan"] as? [String: Any] ?? [:]
        let planId = plan["id"] as? String ?? ""
        let usage = json["usage"] as? [String: Any] ?? [:]
        let links = json["links"] as? [String: Any] ?? [:]
        return CloudAccount(email: email, name: json["name"] as? String ?? "", workspaces: workspaces, workspace: text(json["workspace"]),
                            planId: planId, planName: (plan["name"] as? String).flatMap { $0.isEmpty ? nil : $0 } ?? planId,
                            resetsAt: usage["resetsAt"] as? String, transcribeMinutes: meter(usage["transcribeMinutes"]), summaries: meter(usage["summaries"]),
                            records: meter(usage["records"]), recordsExpiresAt: (usage["records"] as? [String: Any])?["expiresAt"] as? String,
                            pricingURL: link(links["pricing"]), accountURL: link(links["account"]), recordsURL: link(links["records"]))
    }

    /// 這個方案沒有雲端紀錄的空間（R144.10）：不給打開，已經打開的不再上傳
    var planHasNoRecords: Bool { records?.limit == 0 }

    /// 現在算在哪個工作區的名字（個人的是「個人」）
    var workspaceName: String? {
        guard let workspace, let found = workspaces.first(where: { $0.id == workspace }) else { return nil }
        return found.kind == "personal" ? String(localized: "個人") : found.name
    }
}
