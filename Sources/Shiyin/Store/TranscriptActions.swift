import AppKit
import Foundation
import GRDB
import os

/// 逐字稿的操作：改一段、校正的建議（design §17.4；AppModel 照功能分檔，2026-12-01）
extension AppModel {
    func updateSegment(_ segmentId: Int64, text: String) {
        perform(.segments([segmentId])) { try db.updateSegmentText(segmentId, text: text) }
    }

    // MARK: 逐字稿校正（design §17.4）

    /// 手動檢查可能聽錯的字（「更多」選單）
    func checkTranscript() {
        guard let id = selection, readyForAction(id) else { return }
        if detail?.segments.isEmpty != false {
            noticeMessage = String(localized: "還沒有逐字稿可以檢查")
            return
        }
        guard AppSettings.provider != .none else {
            errorMessage = AppSettings.needsProviderSetup
                ? String(localized: "還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : String(localized: "整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API")
            return
        }
        if let problem = AppSettings.summarizerProblem { errorMessage = problem.message; return }
        if helperResult?.meetingId == id { helperResult = nil }
        manualChecks.insert(id)
        perform { try db.enqueue(id, kind: .correct) }
        runner.wake()
    }

    /// 這幾則校正改到的段落（只重讀這幾段，design §21.12）
    private func segmentIds(ofCorrections ids: [Int64]) -> [Int64] {
        let wanted = Set(ids)
        return Array(Set(detail?.corrections.filter { $0.id.map(wanted.contains) ?? false }.map(\.segmentId) ?? []))
    }

    func acceptCorrection(_ id: Int64) {
        perform(.segments(segmentIds(ofCorrections: [id]), [.corrections])) {
            if try !db.acceptCorrection(id) {
                noticeMessage = String(localized: "這一段已經改過，找不到建議要改的文字")
            }
        }
    }

    func rejectCorrection(_ id: Int64) {
        perform(.detail([.corrections])) { try db.rejectCorrection(id) }
    }

    func revertCorrection(_ id: Int64) {
        perform(.segments(segmentIds(ofCorrections: [id]), [.corrections])) {
            if try !db.revertCorrection(id) {
                noticeMessage = String(localized: "這一段已經改過，沒辦法還原")
            }
        }
    }

    func acceptAllCorrections() {
        guard let pending = detail?.corrections.filter({ $0.status == "pending" }) else { return }
        acceptCorrections(pending.compactMap(\.id))
    }

    func rejectAllCorrections() {
        guard let pending = detail?.corrections.filter({ $0.status == "pending" }) else { return }
        rejectCorrections(pending.compactMap(\.id))
    }

    /// 同一個詞的每一處一起接受或忽略（design §21.11、R20.2）
    func acceptCorrections(_ ids: [Int64]) {
        perform(.segments(segmentIds(ofCorrections: ids), [.corrections])) {
            let failed = try db.acceptCorrections(ids)
            if failed > 0 { noticeMessage = String(localized: "有 \(failed) 則建議的段落已經改過，沒有套用") }
        }
    }

    func rejectCorrections(_ ids: [Int64]) {
        perform(.detail([.corrections])) { try db.rejectCorrections(ids) }
    }
}
