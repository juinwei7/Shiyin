import Foundation

/// CLI（claude、codex、agy、grok）跑完沒有給結果（R180、design §149.1）。原因只照固定的代號認；工具自己的訊息只附給使用者看，不拿來判斷
struct CLIAttemptFailure: Error {
    /// 輸出裡的代號說得出來的原因：沒登入、額度用完、模型不能用
    var reason: LLMError?
    /// 有代號，但可能只是暫時的（grok 2.x 的 401，design §154.4）：先再試一次，又是它才這麼說
    var unsure: LLMError?
    /// 工具給了代號，只是不是上面那幾種（伺服器忙、請求太長…）：不用再問登入了沒有
    var coded = false
    /// 工具自己的訊息；沒有是空字串
    var message = ""
    /// 結束代碼（統計、回報問題用，design §61.1）
    var cause: FailureCause
    /// 有沒有印出看得懂的 JSON。一行都沒有：可能是舊版不認得參數
    var answered = true
    /// 說明最後的附註（桌面版附的 codex，R55.4）
    var note: String?
}

/// CLI 的整理工具共用：失敗時照代號說原因，代號說不出來就自動再試一次（R180.2）
@MainActor
enum CLIRun {
    /// 再試之前等幾秒：使用者在等的（提問、測試整理工具）、背景的。測試改成 0
    static var retryDelays: (waiting: Double, background: Double) = (2, 15)

    /// attempt 沒有結果時丟 `CLIAttemptFailure`；再試的那一次不帶圖片，bare 是第一次什麼都沒回（舊版不認得參數時少帶一點）。
    /// ask 是輸出裡沒有原因時再問工具（登入、額度、模型），不花額度。逾時、執行不起來照原本的錯誤丟，不再試
    static func retrying(_ provider: LLMProvider, images: [LLMImage], ask: (CLIAttemptFailure) async -> LLMError?,
                         attempt: (_ images: [LLMImage], _ bare: Bool) async throws -> Data) async throws -> Data {
        do {
            return try await attempt(images, false)
        } catch let first as CLIAttemptFailure {
            switch try await explain(first, ask) {
            case nil: break
            case _ where first.unsure != nil: break
            // 問來的「模型不在清單裡」只是旁證，不是這次失敗的代號：先照樣再試一次，又失敗才這麼說。
            // 只是伺服器忙的話，不會被當成設定問題、暫停整理
            case .notConfigured? where first.reason == nil: break
            case let known?: throw known
            }
            let wait = LLMUse.current?.userWaiting == true ? retryDelays.waiting : retryDelays.background
            log.info("\(provider.rawValue, privacy: .public) gave no result (\(first.cause.rawValue, privacy: .public)), retry in \(Int(wait))s")
            try await Task.sleep(for: .seconds(wait))
            do {
                return try await attempt([], !first.answered)
            } catch let second as CLIAttemptFailure {
                if let known = try await explain(second, ask) { throw known }
                throw LLMError.cliGaveUp(provider, second)
            }
        }
    }

    private static func explain(_ failure: CLIAttemptFailure, _ ask: (CLIAttemptFailure) async -> LLMError?) async throws -> LLMError? {
        // 按了取消時子程序也是失敗
        try Task.checkCancellation()
        if let reason = failure.reason ?? failure.unsure { return reason }
        if NetworkStatus.isOffline { return .unreachable(String(localized: "目前沒有網路，請連上網路後再試")) }
        let reason = await ask(failure)
        try Task.checkCancellation()
        return reason
    }
}

extension LLMError {
    /// 額度用完（R62.2、R180.3、design §40.2）：哪個工具、怎麼辦；下一行是幾點恢復，工具沒給時間就附它自己的訊息
    static func cliLimited(_ provider: LLMProvider, resetsAt: Date?, message: String) -> LLMError {
        let advice = switch provider {
        case .codex: String(localized: "Codex 的用量額度用完了，等恢復後再試，或到設定 → 整理工具先換成 Claude Code 或 API。")
        case .antigravity: String(localized: "Antigravity 的用量額度用完了，等恢復後再試，或到設定 → 整理工具先換成 Gemini API 或其他整理工具。")
        case .grok: String(localized: "Grok 的用量額度用完了，等恢復後再試，或到設定 → 整理工具先換成 API 或其他整理工具。")
        default: String(localized: "Claude Code 的用量額度用完了，等恢復後再試，或到設定 → 整理工具先換成 Codex 或 API。")
        }
        return .limited(lines(advice, resetsAt.flatMap { resetText($0) } ?? toolMessage(provider, message)))
    }

    /// 模型不能用（R180.4）：設定問題。model 空的是不知道工具預設用哪一個；chosen 是使用者在設定裡填的
    static func modelUnavailable(_ provider: LLMProvider, model: String, chosen: Bool, message: String) -> LLMError {
        let name = provider.cliProductName
        let advice = chosen
            ? String(localized: "\(name) 現在不能用模型 \(model)。請到設定 → 整理工具換一個模型，或留空用預設。")
            : model.isEmpty ? String(localized: "\(name) 預設的模型現在不能用。請到設定 → 整理工具的「模型」選一個能用的。")
            : String(localized: "\(name) 預設的模型 \(model) 現在不能用。請到設定 → 整理工具的「模型」選一個能用的。")
        return .notConfigured(lines(advice, toolMessage(provider, message)))
    }

    /// 自動再試過還是沒有結果，代號也說不出原因（R180.2）
    static func cliGaveUp(_ provider: LLMProvider, _ failure: CLIAttemptFailure) -> LLMError {
        let advice = String(localized: "\(provider.cliProductName) 沒有完成，已經自動再試過一次。請稍後再試，或到設定 → 整理工具換一種。")
        return .failed(lines(advice, toolMessage(provider, failure.message), failure.note), cause: failure.cause)
    }

    private static func lines(_ parts: String?...) -> String { parts.compactMap { $0 }.joined(separator: "\n") }

    /// 說明的第一段：原因和怎麼辦，不含後面附的工具訊息、恢復時間。後面還要再接一句話時（引導、設定頁）用這個
    static func reason(_ message: String) -> String { String(message.prefix { $0 != "\n" }) }

    /// 「Codex 的訊息：…」：工具自己的訊息併成一行，最多 300 字
    private static func toolMessage(_ provider: LLMProvider, _ message: String) -> String? {
        let text = message.split(whereSeparator: \.isNewline).map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }.joined(separator: " ")
        guard !text.isEmpty else { return nil }
        let shown = text.count > 300 ? String(text.prefix(300)) + "…" : text
        return String(localized: "\(provider.cliProductName) 的訊息：\(shown)")
    }

    /// 「預計 12月30日 21:00 恢復。」：這台電腦的時區，今天的只寫幾點；已經過了的時間不寫
    static func resetText(_ date: Date, now: Date = Date()) -> String? {
        guard date > now else { return nil }
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: MeetingLanguage.interfaceCode)
        formatter.setLocalizedDateFormatFromTemplate(Calendar.current.isDate(date, inSameDayAs: now) ? "HHmm" : "MMMdHHmm")
        return String(localized: "預計 \(formatter.string(from: date)) 恢復。")
    }
}
