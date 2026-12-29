import Foundation
import os

/// `codex exec` 失敗的原因（R180、design §149.2）：它的錯誤只有訊息、沒有代號，所以失敗之後問 `codex app-server`
///（JSON-RPC 走標準輸入輸出，Codex 自己的桌面版、編輯器外掛用的介面）登入、額度、模型。不花額度，約半秒
enum CodexStatus {
    private static let hello = [
        #"{"id":1,"method":"initialize","params":{"clientInfo":{"name":"shiyin","title":"Shiyin","version":"1.0"}}}"#,
        #"{"method":"initialized"}"#,
    ]
    /// 失敗之後一次問完：額度、模型清單（含隱藏的）、設定
    private static let questions = [
        #"{"id":2,"method":"account/rateLimits/read"}"#,
        #"{"id":3,"method":"model/list","params":{"includeHidden":true}}"#,
        #"{"id":4,"method":"config/read","params":{"includeLayers":false}}"#,
    ]
    /// 登入了沒有。refresh：換發 token 才知道登入是不是被取消了，額度查不到時才這樣問。不能每次都換發：
    /// 換發的 token 只能用一次，會跟使用者正在用的 Codex 搶
    private static func account(refresh: Bool) -> String { #"{"id":5,"method":"account/read","params":{"refreshToken":\#(refresh)}}"# }

    /// app-server 的回答：id → result；回錯誤的那一題 result 是 nil。沒等到的題目也算說不出來，其他題照樣看
    struct Answers {
        private(set) var results: [Int: [String: Any]?] = [:]

        /// 一行回答；通知、看不懂的行不管
        mutating func add(_ line: String) {
            guard let object = try? JSONSerialization.jsonObject(with: Data(line.utf8)) as? [String: Any],
                  let id = object["id"] as? Int, object["result"] != nil || object["error"] != nil else { return }
            results.updateValue(object["result"] as? [String: Any], forKey: id)
        }

        func answered(_ id: Int) -> Bool { results[id] != nil }
        func result(_ id: Int) -> [String: Any]? { results[id] ?? nil }
        /// 額度查不到：可能沒登入，要再問帳號
        var needsAccount: Bool { answered(2) && result(2) == nil }
        var complete: Bool { [2, 3, 4].allSatisfy(answered) && (!needsAccount || answered(5)) }

        /// 要登入才能用、又沒有登入。自訂的服務不用登入（requiresOpenaiAuth 是 false）；設定檔壞掉時這一題回的是錯誤，看不出來
        var needsLogin: Bool {
            guard let account = result(5) else { return false }
            return !(account["account"] is [String: Any]) && account["requiresOpenaiAuth"] as? Bool == true
        }

        /// 回答裡的代號說得出來的原因；model 是使用者在設定裡填的，沒填是空字串
        func reason(model: String, message: String) -> LLMError? {
            if needsLogin { return .notLoggedIn("codex") }
            // 自訂的服務（model_provider；舊版可以寫在 profile 裡）有自己的額度、模型，ChatGPT 帳號的額度和這份模型清單都跟它無關
            let config = result(4)?["config"] as? [String: Any]
            guard answered(4), ["", "openai"].contains(config?["model_provider"] as? String ?? ""), !(config?["profile"] is String) else { return nil }
            // 額度查得到：ChatGPT 帳號、連得到伺服器
            guard let usage = result(2), let limits = usage["rateLimits"] as? [String: Any] else { return nil }
            if usage["ordinaryUsageAllowed"] as? Bool == false || Self.usedUp(limits) {
                return .cliLimited(.codex, resetsAt: Self.resetsAt(limits), message: message)
            }
            let used = model.isEmpty ? config?["model"] as? String ?? "" : model
            // 清單沒有完整給時不判斷
            guard !used.isEmpty, let list = result(3), !(list["nextCursor"] is String), let models = list["data"] as? [[String: Any]], !models.isEmpty,
                  !models.contains(where: { $0["model"] as? String == used || $0["id"] as? String == used }) else { return nil }
            return .modelUnavailable(.codex, model: used, chosen: !model.isEmpty, message: message)
        }

        private static func windows(_ limits: [String: Any]) -> [[String: Any]] {
            ["primary", "secondary"].compactMap { limits[$0] as? [String: Any] }
        }

        private static func full(_ window: [String: Any]) -> Bool { (window["usedPercent"] as? Double ?? 0) >= 100 }

        private static func usedUp(_ limits: [String: Any]) -> Bool {
            if limits["rateLimitReachedType"] is String || limits["spendControlReached"] as? Bool == true { return true }
            // 加購的點數還有時，額度滿了照樣能用
            let credits = limits["credits"] as? [String: Any]
            return windows(limits).contains(where: full) && credits?["hasCredits"] as? Bool != true && credits?["unlimited"] as? Bool != true
        }

        /// 用滿的那一段幾點恢復；兩段都滿時取晚的
        private static func resetsAt(_ limits: [String: Any]) -> Date? {
            windows(limits).filter(full).compactMap { $0["resetsAt"] as? Double }.max().map(Date.init(timeIntervalSince1970:))
        }
    }

    /// 問這次失敗的原因；代號說不出來、app-server 跑不起來（舊版）是 nil
    static func reason(_ tool: Paths.ToolLocation, model: String, message: String) async -> LLMError? {
        await ask(tool, questions) { $0.complete }.reason(model: model, message: message)
    }

    /// 確定是沒登入（要登入才能用）。`codex login status` 的結束代碼 1 分不出來：設定檔壞掉、用自訂的服務也是 1（`CLILogin.status`）
    static func needsLogin(_ tool: Paths.ToolLocation) async -> Bool {
        await ask(tool, [account(refresh: false)]) { $0.answered(5) }.needsLogin
    }

    /// 送出問題，等到 done 或 15 秒。標準輸入要開著等回答：收到檔案結尾它就結束、不回答
    private static func ask(_ tool: Paths.ToolLocation, _ questions: [String], done: @escaping @Sendable (Answers) -> Bool) async -> Answers {
        let process = Subprocess(tool.url, ["app-server"], environment: tool.environment, directory: FileManager.default.temporaryDirectory)
        let state = OSAllocatedUnfairLock(uncheckedState: (answers: Answers(), askedAccount: false))
        let input = Data(((hello + questions).joined(separator: "\n") + "\n").utf8)
        _ = try? await process.run(input: input, keepsInputOpen: true, timeout: 15) { line in
            let (finished, askAccount) = state.withLockUnchecked { state -> (Bool, Bool) in
                state.answers.add(line)
                let ask = state.answers.needsAccount && !state.askedAccount
                if ask { state.askedAccount = true }
                return (done(state.answers), ask)
            }
            if askAccount { process.write(Data((account(refresh: true) + "\n").utf8)) }
            guard finished else { return }
            // 問完了：關掉輸入它就會結束；3 秒還在就結束它
            process.closeInput()
            DispatchQueue.global().asyncAfter(deadline: .now() + 3) { process.terminate() }
        }
        return state.withLockUnchecked { $0.answers }
    }
}
