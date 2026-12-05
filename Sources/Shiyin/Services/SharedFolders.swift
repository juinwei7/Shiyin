import Foundation

/// 共用資料夾的 API（R151、design §126.1）：`/api/v1/records/shared`。建在雲端紀錄上，只有公司的伺服器有
/// （info 的 `sharedFolders`）；會議照樣是放的人自己的那一份，共用只是讓成員也讀得到。
/// 403 的 `not_member`、`not_owner` 不是登入失效（EnterpriseServer.failure 照種類處理），寫出伺服器的訊息
enum SharedFolders {
    /// GET shared 的一筆：我建立的（owner）或我加入的
    struct Remote: Equatable {
        var id: String
        var name: String
        var isOwner: Bool
        var owner: EnterpriseShares.Person
        /// 不含建立的人、不列停用的帳號
        var members: [EnterpriseShares.Person]
        var mine: Int
        var others: Int
        /// 網頁版的位置（相對路徑，接在伺服器網址後面）
        var webPath: String
    }

    // MARK: 解析（純函式，測試用）

    nonisolated static func parseList(_ value: Any?) -> [Remote] {
        ((value as? [String: Any])?["folders"] as? [Any] ?? []).compactMap(parseFolder)
    }

    nonisolated static func parseFolder(_ value: Any?) -> Remote? {
        guard let json = value as? [String: Any], let id = json["id"] as? String, !id.isEmpty, let name = json["name"] as? String else { return nil }
        let meetings = json["meetings"] as? [String: Any] ?? [:]
        return Remote(id: id.lowercased(), name: name, isOwner: json["role"] as? String == "owner",
                      owner: EnterpriseShares.parsePerson(json["owner"]) ?? EnterpriseShares.Person(email: "", name: nil),
                      members: (json["members"] as? [Any] ?? []).compactMap(EnterpriseShares.parsePerson),
                      mine: meetings["mine"] as? Int ?? 0, others: meetings["others"] as? Int ?? 0,
                      webPath: json["webUrl"] as? String ?? "/records/shared/\(id.lowercased())")
    }

    /// 400 unknown_member：不在員工名單、帳號停用的是哪幾個信箱
    nonisolated static func unknownEmails(_ data: Data) -> [String] {
        let error = (try? JSONSerialization.jsonObject(with: data) as? [String: Any])?["error"] as? [String: Any]
        guard error?["kind"] as? String == "unknown_member" else { return [] }
        return error?["emails"] as? [String] ?? []
    }

    /// 網頁版：伺服器網址＋webUrl（相對路徑）
    nonisolated static func webURL(base: URL, path: String) -> URL {
        let trimmed = path.hasPrefix("/") ? String(path.dropFirst()) : path
        return EnterpriseServer.url(base, trimmed)
    }

    // MARK: 呼叫

    /// 不在員工名單的信箱（unknown_member）：訊息是伺服器寫的，另外帶是哪幾個（彈窗裡留在輸入框）
    struct UnknownMembers: LocalizedError {
        var emails: [String]
        var message: String
        var errorDescription: String? { message }
    }

    @MainActor private static var server: EnterpriseServer { .shared }

    @MainActor private static func call(_ method: String, _ path: String, json: Any? = nil) async throws -> (Any?, Int) {
        let (data, response) = try await server.call(method, path, json: json, timeout: 30, expireOnForbidden: false)
        guard (200..<300).contains(response.statusCode) else {
            let unknown = unknownEmails(data)
            if !unknown.isEmpty { throw UnknownMembers(emails: unknown, message: EnterpriseServer.failure(data, response).errorDescription ?? "") }
            throw EnterpriseServer.failure(data, response)
        }
        return (data.isEmpty ? nil : try? JSONSerialization.jsonObject(with: data), response.statusCode)
    }

    /// 我建立的和我加入的；公司關掉了這個模組（404 module_off）回 nil
    @MainActor static func list() async throws -> [Remote]? {
        do {
            let (json, _) = try await call("GET", "api/v1/records/shared")
            return parseList(json)
        } catch let failure as EnterpriseServer.Failure {
            if case .server(let kind, _) = failure, kind == "module_off" { return nil }
            throw failure
        }
    }

    /// 共用（id 用本機資料夾的 cloud_id）；同一個 id 重送是把名稱、成員換成這次的
    @MainActor static func create(id: String, name: String, members: [String]) async throws -> Remote {
        let (json, _) = try await call("POST", "api/v1/records/shared", json: ["id": id, "name": name, "members": members])
        guard let folder = parseFolder(json) else { throw EnterpriseServer.Failure.badResponse }
        return folder
    }

    /// 改名、加人、移除人（只有建立的人）
    @MainActor static func update(id: String, name: String? = nil, add: [String] = [], remove: [String] = []) async throws -> Remote {
        var body: [String: Any] = [:]
        if let name { body["name"] = name }
        if !add.isEmpty { body["add"] = add }
        if !remove.isEmpty { body["remove"] = remove }
        let (json, _) = try await call("PATCH", "api/v1/records/shared/\(id)", json: body)
        guard let folder = parseFolder(json) else { throw EnterpriseServer.Failure.badResponse }
        return folder
    }

    /// 停止共用（建立的人）；已經不在了（404）也算停了
    @MainActor static func stop(id: String) async throws {
        do { _ = try await call("DELETE", "api/v1/records/shared/\(id)") } catch let failure as EnterpriseServer.Failure where failure.isNotFound {}
    }

    /// 離開（成員）；已經不是成員（404）也算離開了
    @MainActor static func leave(id: String) async throws {
        do { _ = try await call("POST", "api/v1/records/shared/\(id)/leave") } catch let failure as EnterpriseServer.Failure where failure.isNotFound {}
    }
}

extension EnterpriseServer.Failure {
    /// 404 not_found（共用資料夾不是成員、已經停止共用）
    var isNotFound: Bool {
        if case .server(let kind, _) = self { return kind == "not_found" }
        return false
    }

    /// 409 exists（建共用資料夾時，這個 id 已經是別人的共用資料夾）
    var isTaken: Bool {
        if case .server(let kind, _) = self { return kind == "exists" }
        return false
    }
}
