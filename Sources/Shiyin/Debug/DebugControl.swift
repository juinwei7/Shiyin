#if DEBUG
import FluidAudio
import AuthenticationServices
import AVFoundation
import CoreAudio
import AppKit
import os
import SwiftUI
import UserNotifications

/// 只在 DEBUG 建置存在的控制通道：讓驗證腳本在不操作畫面（例如螢幕鎖定）時也能觸發功能。
/// 用 scripts/dev/shiyinctl 送指令；結果寫到指令指定的檔案。正式版（release）不會編進這段程式。
@MainActor
enum DebugControl {
    /// 啟動時帶 SHIYIN_DEBUG_CHANNEL 就只收同一個值的 shiyinctl（好幾個測試版同時開著時分開）；
    /// 沒帶環境變數時看 Info.plist 的 ShiyinDebugChannel（更新測試替換完重新打開的那一份，同 Paths.home 的 ShiyinDebugHome）
    static let notificationName = Notification.Name((ProcessInfo.processInfo.environment["SHIYIN_DEBUG_CHANNEL"]
        ?? Bundle.main.object(forInfoDictionaryKey: "ShiyinDebugChannel") as? String)
        .map { "com.weiwei.shiyin.debug." + $0 } ?? "com.weiwei.shiyin.debug")
    static let separator: Character = "\u{1F}"
    /// quit 指令：結束時不跳確認對話框，直接當成按了「結束」
    static var confirmQuit = false
    /// DEBUG 的 export 指令進行中的匯出（exportcancel 取消，design §94）
    static var debugExport: Task<Void, Never>?
    /// exportcancel next：下一個 export 一開始就取消（很快做完的項目也驗得到取消後的清理）
    static var cancelNextExport = false

    static func install() {
        DistributedNotificationCenter.default().addObserver(forName: notificationName, object: nil, queue: .main) { note in
            guard let command = note.object as? String else { return }
            MainActor.assumeIsolated { handle(command.split(separator: separator, omittingEmptySubsequences: false).map(String.init)) }
        }
        DebugMetrics.startMainThreadWatch()
        // -debugWindowsBehind YES：每個視窗一出現就放到桌面層（同 windowlevel … desktop），測試時不會閃過使用者的畫面
        if UserDefaults.standard.bool(forKey: "debugWindowsBehind") {
            NotificationCenter.default.addObserver(forName: NSApplication.didUpdateNotification, object: nil, queue: nil) { _ in
                MainActor.assumeIsolated {
                    for window in NSApp.windows where window.level == .normal { window.level = NSWindow.Level(Int(CGWindowLevelForKey(.desktopWindow))) }
                }
            }
        }
        log.info("debug control installed")
    }

    private static func handle(_ args: [String]) {
        let model = AppModel.shared
        guard let name = args.first else { return }
        let id = args.count > 1 ? Int64(args[1]) : nil
        // 指令照舊收資料夾的名字（R118、design §92.4），進來就換成 id；named 找不到是 nil，creating 找不到就建（第一層）。
        // 子資料夾（R153）：同名的有好幾個時用 #<id> 或完整路徑「A / B」
        func named(_ folder: String) -> Int64? {
            if folder.hasPrefix("#"), let id = Int64(folder.dropFirst()) { return model.folderTree.folder(id) != nil ? id : nil }
            return model.folders.first { $0.name == folder }?.id ?? model.folders.first { model.folderPathText($0.id) == folder }?.id
        }
        func creating(_ folder: String) -> Int64? { named(folder) ?? (try? model.db.createFolder(folder)) }
        switch name {
        case "select": model.showTrash = false; model.selection = id
        // notesview list|mindmap|people：紀錄分頁切換成條列、心智圖或人物（design §42.5；寫進共用設定，測完 defaults delete com.weiwei.shiyin notesView）
        case "importlink":   // importlink [文字]：打開「從網址匯入」，有文字就先填好（design §99.6）
            model.showLinkImport(args.dropFirst().joined(separator: " "))
        // dragurl <網址> <輸出.json>、dragfile <路徑> <輸出.json>：假的拖放交給主視窗收拖放的 view（剪貼簿同瀏覽器拖連結、Finder 拖檔案），
        // 走 SwiftUI 的 dropDestination（design §131.8）；輸出每一步的結果
        case "dragurl", "dragfile":
            guard args.count > 2, let window = NSApp.windows.first(where: { $0.identifier?.rawValue.hasPrefix("main") == true }) else { break }
            let item = name == "dragurl" ? DebugDrag.urlItem(args[1], title: "影片") : DebugDrag.fileItem(args[1])   // l10n-skip
            write(DebugDrag.drop([item], into: window), to: args[2])
        case "dropurl":   // dropurl <網址>…：同拖進主視窗（design §131.8）；網址是 http、https 時打開「從網址匯入」
            model.handleDrop(args.dropFirst().compactMap { $0.hasPrefix("/") ? URL(fileURLWithPath: $0) : URL(string: $0) })
        case "importlinkpassword":   // importlinkpassword <密碼>：在「從網址匯入」輸入密碼、按確定（R137.1）
            model.linkImport?.password = args.dropFirst().joined(separator: " ")
            model.linkImport?.submitPassword()
        case "importlinkstate":   // importlinkstate <輸出.json>：彈窗的狀態
            guard let state = model.linkImport else { write(["open": false], to: args[1]); break }
            var out: [String: Any] = ["open": true, "text": state.text]
            switch state.status {
            case .empty: out["status"] = "empty"
            case .waiting: out["status"] = "waiting"
            case .invalid: out["status"] = "invalid"
            case .loading(let host): out["status"] = "loading"; out["host"] = host
            case .failed(let message): out["status"] = "failed"; out["message"] = message
            case .needsPassword(let host, let wrong): out["status"] = wrong ? "wrongPassword" : "needsPassword"; out["host"] = host
            case .ready(let link, let summary):
                out["status"] = "ready"
                out["link"] = ["server": link.server.absoluteString, "id": link.id, "token": link.token ?? ""]
                out["title"] = summary.title
                out["from"] = summary.from.display
                out["viewOnly"] = summary.viewOnly
            // 從網址匯入（design §131.7）
            case .needsConsent(let link): out["status"] = "needsConsent"; out["direct"] = link.isDirect
            case .installingTool(let received, let total): out["status"] = "installingTool"; out["received"] = received; out["total"] = total
            case .loadingMedia(let host): out["status"] = "loadingMedia"; out["host"] = host
            case .media(let link, let info):
                out["status"] = "media"
                out["direct"] = link.isDirect
                out["media"] = ["title": info.title, "site": info.site, "uploader": info.uploader ?? "", "duration": info.duration ?? -1,
                                "uploadDate": info.uploadDate ?? ""]
            }
            out["consentChecked"] = state.consentChecked
            out["consented"] = AppSettings.mediaImportConsented
            out["templateId"] = state.templateId
            out["language"] = state.language.rawValue
            write(out, to: args[1])
        case "importlinkgo":   // importlinkgo：等於勾「我了解並同意」再按「同意並繼續」，或在預覽按「匯入」（design §131.7）
            guard let state = model.linkImport else { break }
            if case .needsConsent = state.status {
                state.consentChecked = true
                state.acceptConsent()
            } else if let media = state.media {
                model.linkImport = nil
                if let id = state.retrying {
                    model.retryDownload(id, link: media.link, templateId: state.templateId, language: state.language)
                } else {
                    model.importMedia(media.link, info: media.info, templateId: state.templateId, language: state.language)
                }
            }
        case "mediaconsent":   // mediaconsent on|off：同意、撤回從網址匯入的使用說明（R156.3；off 同設定的「撤回同意」，排著的、下載中的也取消）
            if args.count > 1 && args[1] == "on" { AppSettings.setMediaImportConsent(true) } else { model.withdrawMediaImportConsent() }
        case "importlinkcheck":   // importlinkcheck：只勾「我了解並同意」（驗網址欄按 Return 就是「同意並繼續」）
            model.linkImport?.consentChecked = true
        case "mediatool":   // mediatool install|delete|check <輸出.json>：yt-dlp 裝、刪、看版本（design §131.3）
            let action = args.count > 1 ? args[1] : "check"
            let output = args.count > 2 ? args[2] : nil
            Task {
                var out: [String: Any] = [:]
                switch action {
                case "install":
                    do { try await MediaTool.ensureReady(force: true); out["ok"] = true } catch { out["error"] = error.localizedDescription }
                case "delete": MediaTool.remove()
                default: break
                }
                out["installed"] = MediaTool.isInstalled
                out["version"] = await MediaTool.installedVersion() ?? ""
                out["size"] = MediaTool.installedSize
                if let output { write(out, to: output) }
            }
        case "account":   // account <輸出.json>：帳號的種類、名稱、雲端的方案和用量（design §109.6）
            let server = EnterpriseServer.shared
            var out: [String: Any] = ["kind": "\(server.kind)", "displayName": server.displayName, "email": server.account?.email ?? "",
                                      "status": "\(server.status)", "engine": UserDefaults.standard.string(forKey: AppSettings.transcriptionEngineKey) ?? "",
                                      "provider": UserDefaults.standard.string(forKey: AppSettings.providerKey) ?? "",
                                      "promptShown": UserDefaults.standard.bool(forKey: AppSettings.accountPromptShownKey), "sheet": model.showAccountSheet,
                                      "promptCloud": UserDefaults.standard.bool(forKey: AppSettings.accountPromptCloudKey),
                                      "workspaceSetting": EnterpriseServer.loginDefaults.string(forKey: CloudService.workspaceKey) ?? ""]
            if let cloud = server.cloudAccount {
                out["cloud"] = ["plan": cloud.planName, "workspace": cloud.workspace ?? "", "workspaces": cloud.workspaces.map(\.id),
                                "transcribe": cloud.transcribeMinutes.map { ["used": $0.used, "limit": $0.limit ?? -1] } ?? [:],
                                "summaries": cloud.summaries.map { ["used": $0.used, "limit": $0.limit ?? -1] } ?? [:]]
            }
            write(out, to: args[1])
        case "accountprompt":   // accountprompt [reset]：reset 清掉「跳過了」再照規則判斷；沒參數直接打開舊用戶的彈窗
            if args.count > 1 && args[1] == "reset" {
                UserDefaults.standard.removeObject(forKey: AppSettings.accountPromptShownKey)
                UserDefaults.standard.removeObject(forKey: AppSettings.accountPromptCloudKey)
                model.promptAccountIfNeeded()
            } else {
                model.showAccountSheet = true
            }
        case "cloudaccount": Task { await EnterpriseServer.shared.refreshCloudAccount(force: true) }   // 重拿雲端的帳號資料
        case "workspace": if args.count > 1 { Task { await EnterpriseServer.shared.selectWorkspace(args[1]) } }   // workspace <id>：換工作區
        case "sharetext":   // sharetext <notes|mindMap|transcript|audio|package> <輸出.json>：郵件預先填好的標題、內文（design §108）
            if let meeting = model.detail?.meeting, let item = ExportItem(rawValue: args[1]) {
                write(["subject": ShareMailText.subject(meeting: meeting), "body": ShareMailText.body(item: item, meeting: meeting)], to: args[2])
            }
        case "mindmapzoom":   // mindmapzoom <倍數|off>：心智圖的縮放（官網截圖用，等於按縮放；切一次顯示方式才會重畫）
            MindMapView.debugZoom = args.count > 1 ? Double(args[1]) : nil
        case "notesview":
            let view = args.count > 1 ? args[1].lowercased() : "list"
            UserDefaults.standard.set(view == "mindmap" ? "mindMap" : view == "people" ? "people" : "list", forKey: AppSettings.notesViewKey)
        case "tab":   // tab <summary|transcript|ask>；舊名稱 topics、review、notes 當別名（review 順便展開待確認、notes 展開我的筆記，design §33.1）
            if let r = DetailTab.resolve(args[1]) {
                model.tab = r.tab
                if r.expandReview { model.reviewExpanded = true }
                if r.expandNotes { model.userNotesExpanded = true }
            }
        case "cancel": model.selection = id; model.cancelJobs()
        case "prioritize": model.prioritizeTranscription(args[1].split(separator: ",").compactMap { Int64($0) }, announce: true)   // prioritize <會議 id>[,…]：等於選單的「先轉錄這場」（design §96.4）
        case "glossaryorder":   // glossaryorder <會議 id> <輸出.json>：轉錄這場時詞彙的順序（design §98.5）
            let started = Date()
            if let id, let meeting = try? model.db.meeting(id), let context = try? model.db.glossaryContext(id) {
                let terms = CompanyGlossary.merged((try? model.db.glossary().map(\.term)) ?? [])
                let ranked = GlossaryOrder.rank(terms, context, groups: (try? model.db.glossaryGroups(of: terms)) ?? [])
                write(["terms": ranked.terms, "related": ranked.related, "folderMeetings": context.folder.count, "recentMeetings": context.recent.count,
                       "prompt": WhisperEngine.prompt(glossary: ranked.terms, language: meeting.meetingLanguage),
                       "ms": Int(Date().timeIntervalSince(started) * 1000)], to: args[2])
            }
        case "retry": model.selection = id; model.retry()
        case "retranscribe": model.selection = id; model.retranscribe()
        case "resummarize": model.selection = id; model.resummarize()
        case "devidnotice":   // devidnotice reset：清掉「換簽章的提示看過了」（design §112.5；配 -debugDeveloperIDNotice YES）
            if args.count > 1, args[1] == "reset" { UserDefaults.standard.removeObject(forKey: AppSettings.developerIDNoticeShownKey) }
        case "cloudoffer":   // cloudoffer <會議 id> [信箱]：會議頁「用拾音雲端整理」的確認（design §125.1）；有信箱時這次登入用開發用的登入
            AccountSignIn.debugDevEmail = args.count > 2 ? args[2] : nil
            model.showTrash = false
            model.selection = id
            model.cloudOfferRequest = id
        case "peoplenotes": model.selection = id; model.generatePeopleNotes()   // 「人物」的「產生每個人的重點」（design §66）
        case "cleantranscript": model.selection = id; model.generateCleanTranscript()   // 逐字稿「精簡」的「產生精簡版」（design §70）
        case "transcriptview": UserDefaults.standard.set(args[1] == "clean" ? "clean" : "original", forKey: AppSettings.transcriptViewKey)
        case "cleaneval":
            // cleaneval <會議 id> <輸出.json>：用目前的整理工具跑精簡，不存；寫出模型回的每一句、加了幾個原文沒有的字、驗證過不過
            // （量 maxAdded 會退回多少句，design §70）
            guard let id, args.count > 2, let meeting = try? model.db.meeting(id), let segments = try? model.db.segments(id) else { break }
            let output = args[2]
            let context = TranscriptCleanup.Context(language: meeting.meetingLanguage, segments: segments.map(\.text))
            Task {
                var rows: [[String: Any]] = [], failure = ""
                var start = 0
                while start < segments.count, failure.isEmpty {
                    let range = start..<min(start + TranscriptCleanup.chunkSize, segments.count)
                    do {
                        let data = try await LLMClient.generateJSON(provider: AppSettings.provider, model: AppSettings.model, system: TranscriptCleanup.system(context.language),
                                                                    prompt: TranscriptCleanup.prompt(context, range: range), format: TranscriptCleanup.format, onStart: { _ in })
                        struct Output: Decodable { var lines: [TranscriptCleanup.Line] }
                        let raw = try JSONDecoder().decode(Output.self, from: data).lines
                        let kept = Set(TranscriptCleanup.validate(raw, context: context, range: range).map(\.segment))
                        for line in raw where range.contains(line.segment) {
                            let original = context.segments[line.segment]
                            let text = TranscriptCleanup.stripEcho(line.text.trimmingCharacters(in: .whitespacesAndNewlines), speaker: nil, original: original)
                            rows.append(["segment": line.segment, "original": original, "raw": line.text, "added": TranscriptCleanup.addedCount(text, original: original),
                                         "kept": kept.contains(line.segment)])
                        }
                    } catch { failure = error.localizedDescription }
                    start = range.upperBound
                }
                write(["segments": segments.count, "lines": rows, "error": failure], to: output)
            }
        case "reload": model.reloadPeopleOverview(); model.reload()   // 直接改資料庫之後重讀
        // 資料夾自動歸類（design §72）
        case "folderrule":   // folderrule <資料夾> <JSON|-> [apply]：JSON 是 {"keywords":[…],"people":[id…],"templateId":…}
            guard let folderId = creating(args[1]) else { break }
            var rule = FolderRule(folderId: folderId)
            if args[2] != "-", let data = args[2].data(using: .utf8),
               let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any] {
                rule.keywords = object["keywords"] as? [String] ?? []
                rule.people = (object["people"] as? [NSNumber] ?? []).map(\.int64Value)
                rule.templateId = object["templateId"] as? String
            }
            model.saveFolderRule(rule, applyNow: args.count > 3 && args[3] == "apply")
        case "editfolderrule": model.editingFolderRule = named(args[1])   // 打開條件的編輯
        case "autofile":
            if let id, let folder = try? model.db.autoFile(id) { model.organized(id, folderId: folder) }
        case "foldersuggest":   // foldersuggest <會議 id> <輸出.json>
            if let id, let meeting = try? model.db.meeting(id) {
                let s = model.folderSuggestion(for: meeting)
                var reason: [String: Any] = [:]
                switch s?.reason {
                case .people(let ids)?: reason = ["people": ids]
                case .title(let word)?: reason = ["title": word]
                case nil: break
                }
                write(["folder": s?.folder ?? "", "count": s?.count ?? 0, "reason": reason,
                       "text": s.map { model.folderSuggestionText($0) } ?? ""], to: args[2])
            }
        case "foldersuggestion":   // foldersuggestion accept|dismiss <會議 id>
            if let mid = Int64(args[2]), let meeting = try? model.db.meeting(mid) {
                if args[1] == "accept", let s = model.folderSuggestion(for: meeting) {
                    model.acceptFolderSuggestion(mid, folderId: s.folderId)
                } else if args[1] == "dismiss" {
                    model.dismissFolderSuggestion(mid)
                }
            }
        // 每一種東西都能直接改、刪（R100、design §74）
        case "renamemeetingui": if let id { model.requestRenameMeeting(id) }   // 等於側欄右鍵「重新命名…」、Return
        case "folderdeleteui": model.confirmDeleteFolder = named(args[1])              // 等於資料夾的「刪除資料夾…」、Delete，打開確認
        // 側欄的收合（R101、design §75）
        case "sidebarsection": if args.count > 2 { model.setSection(args[1], expanded: args[2] == "on") }   // sidebarsection <folders|meetings|people|group:…> on|off
        case "sidebarexpand": if args.count > 2 { model.setRow(args[1], expanded: args[2] == "on") }     // sidebarexpand <folder:名稱> on|off
        case "sidebarkey":   // sidebarkey return|delete：等於在側欄按 Return、Delete（照現在選到的）
            if args[1] == "return" { _ = model.sidebarReturn() } else { model.sidebarDelete() }
        // 在紀錄、標題改字後建議一起改逐字稿（design §137）：termfix <輸出.json>（目前的建議、帶好字的用詞修正）；termfixopen（＝按「一起改…」）
        case "termfix":
            let fix = model.termFix
            write(["meetingId": fix?.meetingId ?? -1, "from": fix?.offer.from ?? "", "to": fix?.offer.to ?? "", "segments": fix?.offer.segments ?? 0,
                   "prefill": model.replacePrefill.map { ["find": $0.find, "replacement": $0.replacement] } ?? [:]], to: args[1])
        case "termfixopen": model.openTermFix()
        // detectedlang revert|dismiss：整場確認語言換了語言的提示，等於按「改回…」、✕（design §138.3）
        case "detectedlang" where args.count > 1:
            if args[1] == "revert" { model.revertDetectedLanguage() } else { model.dismissDetectedLanguage() }
        case "noteitem":   // noteitem <editui|edit|delete> <summary|decisions|actionItems|openQuestions|topic|custom|person> <位置> [第二個位置] [文字]
            let a = Int(args.count > 3 ? args[3] : "") ?? 0
            let twoLevel = ["topic", "custom", "person"].contains(args[2])
            let b = twoLevel ? Int(args.count > 4 ? args[4] : "") ?? 0 : 0
            let ref: NoteItemRef? = switch args[2] {
            case "summary": .summary(a)
            case "decisions": .decisions(a)
            case "actionItems": .actionItems(a)
            case "openQuestions": .openQuestions(a)
            case "topic": .topicPoint(a, b)
            case "custom": .custom(a, b)
            case "person": .person(a, b)
            default: nil
            }
            let textIndex = twoLevel ? 5 : 4
            if let ref {
                switch args[1] {
                case "editui": model.beginNoteItemEdit(ref, card: args.count > textIndex ? Int(args[textIndex]) : nil)   // 最後可以給「人物」檢視的第幾張卡片
                case "edit": model.editNoteItem(ref, text: args.count > textIndex ? args[textIndex] : "")
                // 走真的選單的「刪除這一條」，字給畫面上顯示的（人物檢視的待辦帶期限）：拿顯示的字去比對原文會刪不掉（2026-12-22）
                case "delete":
                    var shown = model.detail?.notes?.text(at: ref) ?? ""
                    if case .actionItems(let i) = ref, let due = model.detail?.notes?.actionItems[i].due, !due.isEmpty { shown += "（期限 \(due)）" }   // l10n-skip
                    if let entry = model.noteItemMenu(ref, text: shown, time: "").last, entry.enabled, case .action(let run) = entry.kind { run() }
                // draft <段落> <位置> <文字>：當成在編輯框裡打了這些字
                case "draft": model.noteItemTyped(args.count > textIndex ? args[textIndex] : "")
                // save <段落> <位置> <文字>：按編輯框的「儲存」（存到正在改的那一條，位置只是照格式給）
                case "save": if let edit = model.noteItemEdit { model.editNoteItem(edit.ref, text: args.count > textIndex ? args[textIndex] : "", original: edit.original) }
                default: model.cancelNoteItemEdit()
                }
            }
        // personitem <edit|draft|save|cancel|delete> <第幾條> [文字]：開著的人物頁的待辦（R85.9），照那一頁的順序、從 0 開始；
        // draft 當成在編輯框裡打字、save 按「儲存」、delete 走真的選單
        case "personitem":
            guard args.count > 1, let person = model.peopleOverview.first(where: { $0.id == model.openPersonPage }) else { break }
            let items = (try? model.db.personActionItems(person.name)) ?? []
            let at = (args.count > 2 ? Int(args[2]) : nil) ?? 0
            let text = args.count > 3 ? args[3] : ""
            switch args[1] {
            case "edit": if items.indices.contains(at) { model.beginPersonItemEdit(items[at], among: items) }
            case "draft": model.noteItemTyped(text)
            case "save": model.savePersonItemEdit(text)
            case "delete":
                if items.indices.contains(at), let entry = model.personItemMenu(items[at], edit: {}).last, entry.enabled, case .action(let run) = entry.kind { run() }
            default: model.cancelNoteItemEdit()
            }
        case "bookmarkrename": if let id { model.renameBookmark(id, label: args[2]) }
        case "bookmarkrenameui": if let id { model.renameTarget = .bookmark(id) }
        case "menupick": if args.count > 1 { pickNextMenu(args.dropFirst().joined(separator: " ")) }   // menupick <項目>：接下來打開的選單選這一項
        // 自己畫的選單（R105）：floatpick <項目>（子選單「移到資料夾 ▸ 客戶」）選開著的那一項；floatclose 關掉
        case "floatpick": if args.count > 1 { FloatingMenuController.shared.debugPick(args.dropFirst().joined(separator: " ")) }
        case "floatclose": FloatingMenuController.shared.close()
        case "floatothers": FloatingMenuController.shared.ignoreOtherApps = args.count > 1 && args[1] == "off"   // floatothers off：點別的 app 不關選單
        // foldernew <名稱> [上層 id]：等於按「資料夾」標題的「+」建立（R104）；帶上層是資料夾的「新增子資料夾…」（R153.1）
        case "foldernew": if args.count > 1 { model.createFolder(args[1], parent: args.count > 2 ? Int64(args[2]) : nil) }
        // 子資料夾（R153、design §128）：foldermove <id> <上層 id|top>＝「移到…」；folderdrop <id> <目標 id> <into|before|after>＝
        // 把資料夾拖到另一個上面放開（跟真的拖曳同一個判斷、同一個動作，不經過拖曳本身）；folderstate <輸出.json>：層次、選單、側欄的行
        case "foldermove": if let id, args.count > 2 { model.moveFolder(id, parent: args[2] == "top" ? nil : Int64(args[2])) }
        case "folderdrop":
            guard let id, args.count > 3, let target = Int64(args[2]) else { break }
            let key = AppModel.folderKey(id), on = AppModel.folderKey(target)
            let state: SidebarDropState = args[3] == "into" ? .into : args[3] == "before" ? .before : .after
            guard model.canDropSidebarItem(key, on: on, state) else { note("folderdrop: refused"); break }
            if state == .into { model.moveFolder(id, parent: target) } else { model.moveSidebarItem(key, to: on, before: state == .before) }
        case "folderstate": if args.count > 1 { write(folderState(model), to: args[1]) }
        case "importinto": if args.count > 2, let folder = creating(args[1]) { model.reload(); model.importDropped([URL(fileURLWithPath: args[2])], into: folder) }   // 等於從 Finder 把檔案拖到資料夾（R103.3）
        // 重新命名的彈窗（R102、design §76）：renameui <meeting|folder|person|bookmark|speaker|newfolder> <id、名稱或會議 id,…>
        case "renameui":
            guard args.count > 2 else { break }
            switch args[1] {
            case "meeting": if let i = Int64(args[2]) { model.renameTarget = .meeting(i) }
            case "folder": if let folder = named(args[2]) { model.renameTarget = .folder(folder) }
            case "person": if let i = Int64(args[2]) { model.renameTarget = .person(i) }
            case "bookmark": if let i = Int64(args[2]) { model.renameTarget = .bookmark(i) }
            case "speaker": if let i = Int(args[2]) { model.renamingSpeaker = i }   // renameui speaker <編號>：目前會議的說話者（R160.2）
            case "newfolder": model.renameTarget = .newFolder(args[2].split(separator: ",").compactMap { Int64($0) })
            case "subfolder": if let i = Int64(args[2]) { model.renameTarget = .newSubfolder(i) }   // renameui subfolder <上層 id>（R153.1）
            default: break
            }
        case "termrename": if let id { model.renameTerm(id, to: args[2]) }
        // 會議列表的排序、分組、篩選（design §71）
        case "listsort": if let sort = MeetingSort(rawValue: args[1]) { model.meetingSort = sort }
        case "listgroup": if let grouping = MeetingGrouping(rawValue: args[1]) { model.meetingGrouping = grouping }
        case "listfilter":
            switch args[1] {
            case "review": model.meetingFilter.needsReview.toggle()
            case "mine": model.meetingFilter.myActionItems.toggle()
            case "person": model.meetingFilter.personId = args.count > 2 ? Int64(args[2]) : nil
            case "template": model.meetingFilter.templateId = args.count > 2 ? args[2] : nil
            default: model.meetingFilter = MeetingFilter()
            }
        case "undo": model.selection = id; model.undoNotes()
        case "trash": if let id { model.moveToTrash(id) }
        case "restore": if let id { model.restore(id) }
        case "purge": if let id { model.deletePermanently(id) }
        case "confirmpurge": model.confirmPurge = id.map { [$0] }   // 等於在垃圾桶按右鍵「永久刪除…」
        // 多選（R88、design §62）：selectmany <id,id,…>（等於 ⌘ 點選）；trashmany、restoremany、purgemany <id,id,…>；
        // showtrash 0|1；confirmemptytrash（跳出確認）；emptytrash（不經過確認）
        case "selectmany": model.listSelection = Set(args[1].split(separator: ",").compactMap { Int64($0) })
        case "trashmany": model.moveToTrash(args[1].split(separator: ",").compactMap { Int64($0) })
        case "restoremany": model.restore(args[1].split(separator: ",").compactMap { Int64($0) })
        case "purgemany": model.deletePermanently(args[1].split(separator: ",").compactMap { Int64($0) })
        case "showtrash": model.showTrash = args.count > 1 && args[1] == "1"
        case "confirmemptytrash": model.confirmEmptyTrash = true
        case "emptytrash": model.emptyTrash()
        // 刪除一句（R89、design §63）：deletesegment <會議 id> <段落 id>；分割會議（R90、§64）：splitmeeting <會議 id> <段落 id>（不經過確認），
        // splitconfirm <會議 id> <段落 id>（跳出確認對話框，等於右鍵「從這裡分成兩場…」）
        case "deletesegment": model.selection = id; model.deleteSegment(Int64(args[2]) ?? 0)
        // 刪除一位說話者的所有句子（R171、design §144）：deletespeaker <會議 id> <說話者編號或名字>（跳出確認，等於選單的「刪除「X」說的所有句子…」）；
        // 最後加 confirm 不經過確認直接刪
        case "deletespeaker":
            model.selection = id
            guard args.count > 2, let detail = model.detail else { break }
            let speaker = Int(args[2]) ?? detail.speakers.first { $0.value == args[2] }?.key
            guard let speaker else { break }
            if args.count > 3, args[3] == "confirm" { model.deleteSpeakerSegments(speaker) } else { model.requestDeleteSpeakerSegments(speaker) }
        case "splitmeeting": model.selection = id; model.splitMeeting(at: Int64(args[2]) ?? 0)
        case "splitconfirm": model.selection = id; model.tab = .transcript; model.splitMeetingRequest = Int64(args[2])
        // 編輯會議（R107、design §81.6）：editmeeting <會議 id> keep=<開始>-<結束>[,…] [split=<秒>] [merge=<會議 id>[:<開始>-<結束>,…]]
        // （不經過畫面和確認；merge 沒給範圍是整場，照會議開始的先後接）；restoreedit <會議 id>（不經過確認）、confirmrestoreedit <會議 id>；
        // editage <會議 id> <天數>（把最後編輯的時間改早，接著清一次過期的）；openedit <會議 id>（打開編輯畫面）
        case "editmeeting":
            guard let id, let meeting = try? model.db.meeting(id) else { break }
            func ranges(_ text: Substring) -> [(Double, Double)] {
                text.split(separator: ",").compactMap { r in
                    let p = r.split(separator: "-").compactMap { Double($0) }
                    return p.count == 2 ? (p[0], p[1]) : nil
                }
            }
            func whole(_ m: Meeting) -> [(Double, Double)] {
                [(0, max(Double(m.durationSeconds ?? 0), ((try? model.db.segments(m.id!)) ?? []).map(\.end).max() ?? 0))]
            }
            var mine = whole(meeting)
            var cut: Double?
            var merged: (meeting: Meeting, ranges: [(Double, Double)])?
            for arg in args.dropFirst(2) {
                let value = arg.split(separator: "=", maxSplits: 1).last ?? ""
                if arg.hasPrefix("keep=") { mine = ranges(value) }
                else if arg.hasPrefix("split=") { cut = Double(value) }
                else if arg.hasPrefix("merge="), let other = Int64(value.split(separator: ":")[0]), let m = try? model.db.meeting(other) {
                    let parts = value.split(separator: ":", maxSplits: 1)
                    merged = (m, parts.count > 1 ? ranges(parts[1]) : whole(m))
                }
            }
            var pieces = mine.map { EditPlan.Piece(meetingId: id, start: $0.0, end: $0.1) }
            if let merged {
                let theirs = merged.ranges.map { EditPlan.Piece(meetingId: merged.meeting.id!, start: $0.0, end: $0.1) }
                pieces = merged.meeting.createdAt < meeting.createdAt ? theirs + pieces : pieces + theirs
            }
            model.applyMeetingEdit(id, plan: EditPlan(pieces: pieces), cut: cut)
        case "restoreedit": if let id { model.restoreMeetingEdit(id) }
        case "confirmrestoreedit": if let id { model.requestRestoreEdit(id) }
        case "editage": if let id { try? model.db.ageEdit(id, days: Double(args[2]) ?? 31); model.purgeExpiredEdits() }
        case "meetingdate":   // meetingdate <id> <yyyy-MM-dd>：改會議日期（測公司規定的資料保留，R142.2）
            if let id, args.count > 2 { try? model.db.debugSetMeetingDate(id, args[2]); model.reload() }
        case "retention":   // retention <輸出.json> [往後幾天]：馬上套用公司規定的資料保留（可以假裝是幾天後）
            let now = Date().addingTimeInterval((Double(args.count > 2 ? args[2] : "0") ?? 0) * 86_400)
            let result = model.applyDeviceRetention(now: now)
            write(["ok": result != nil, "audioRemoved": result?.audioRemoved ?? [], "trashed": result?.trashed ?? []], to: args[1])
        // 本機只留最近的錄音（R152、design §127）：localaudio <天數>（只改記憶體裡的預設值，共用設定有值時以它為準）；
        // offloadnow <輸出.json> [往後幾天]：馬上跑一輪（可以假裝是幾天後）；requestaudio <會議 id>：等於按會議頁的「下載」
        case "localaudio": UserDefaults.standard.register(defaults: [AppSettings.localAudioDaysKey: Int(args[1]) ?? 0])
        case "offloadnow":
            let now = Date().addingTimeInterval((Double(args.count > 2 ? args[2] : "0") ?? 0) * 86_400)
            write(["ok": true, "removed": model.offloadLocalAudio(now: now)], to: args[1])
        case "requestaudio": if let id { model.downloadCloudAudio([id]) }
        case "openedit": if let id { model.requestEditMeeting(id) }
        // editorstate start=<秒> end=<秒> del=<a-b,…> sel=<a-b|none> cut=<秒|none> playhead=<秒> zoom=<倍> merge=<會議 id|none> play lines=<id,…>：
        // 直接改打開的編輯畫面（背景的視窗收不到點擊，截圖、驗畫面用）
        case "editorstate":
            guard let editor = MeetingEditor.debugCurrent else { break }
            func range(_ text: Substring) -> ClosedRange<Double>? {
                let p = text.split(separator: "-").compactMap { Double($0) }
                return p.count == 2 ? min(p[0], p[1])...max(p[0], p[1]) : nil
            }
            for arg in args.dropFirst() {
                let parts = arg.split(separator: "=", maxSplits: 1)
                let key = parts[0], value = parts.count > 1 ? parts[1] : ""
                switch key {
                case "start": editor.debugSet(start: Double(value), end: nil, deleted: nil, selection: nil, cut: nil)
                case "end": editor.debugSet(start: nil, end: Double(value), deleted: nil, selection: nil, cut: nil)
                case "del": editor.debugSet(start: nil, end: nil, deleted: value.split(separator: ",").compactMap(range), selection: nil, cut: nil)
                case "sel": editor.debugSet(start: nil, end: nil, deleted: nil, selection: .some(range(value)), cut: nil)
                case "cut": editor.debugSet(start: nil, end: nil, deleted: nil, selection: nil, cut: .some(Double(value)))
                case "playhead": editor.playhead = Double(value) ?? 0
                case "zoom": editor.zoom = Double(value) ?? 1
                case "lines": editor.selectedLines = Set(value.split(separator: ",").compactMap { Int64($0) })
                case "merge":
                    if let other = Int64(value), let m = try? model.db.meeting(other) { Task { await editor.merge(with: m, db: model.db) } }
                    else { editor.unmerge(db: model.db) }
                case "swap": editor.swapMergeOrder(db: model.db)   // 合併時對調先後（R107.11）
                case "play": editor.togglePlay()
                default: break
                }
            }
        case "reviewexpand":
            // reviewexpand <會議 id> <summary|decisions|actionItems|openQuestions|topic|custom|person> <位置> [第二個位置]：
            // 等於點那一條紀錄旁的待確認標記（R41.2）；位置給 - 就收合。視窗不在目前的桌面時 press 按不到標記，用這個
            model.selection = id
            let a = Int(args.count > 3 ? args[3] : "") ?? 0, b = Int(args.count > 4 ? args[4] : "") ?? 0
            let ref: NoteItemRef? = switch args[2] {
            case "summary": .summary(a)
            case "decisions": .decisions(a)
            case "actionItems": .actionItems(a)
            case "openQuestions": .openQuestions(a)
            case "topic": .topicPoint(a, b)
            case "custom": .custom(a, b)
            case "person": .person(a, b)
            default: nil
            }
            model.reviewDraft?.expand(ref)
        case "reviewanswer":   // reviewanswer <會議 id> <題號> <回答>：等於在待確認的那一題打字，還沒送出（GitHub #41）
            model.selection = id
            if let index = Int(args[2]) { model.reviewDraft?.answers[index] = args.count > 3 ? args[3] : "" }
        case "reviewsubmit":   // reviewsubmit <會議 id> [段落 位置 [第二個位置]]：等於按待確認分頁的「送出」；給了段落就是按那一條卡片的「送出」（只送那幾題）
            model.selection = id
            if args.count > 3 {
                let a = Int(args[3]) ?? 0, b = Int(args.count > 4 ? args[4] : "") ?? 0
                let ref: NoteItemRef? = switch args[2] {
                case "summary": .summary(a)
                case "decisions": .decisions(a)
                case "actionItems": .actionItems(a)
                case "openQuestions": .openQuestions(a)
                case "topic": .topicPoint(a, b)
                case "custom": .custom(a, b)
                case "person": .person(a, b)
                default: nil
                }
                model.submitReviewDraft(only: Set(ref.flatMap { model.detail?.reviewLinks[$0] } ?? []))
            } else {
                model.submitReviewDraft()
            }
        case "reviewskipall":   // reviewskipall <會議 id>：等於按待確認分頁的「全部略過」（R41.5）
            model.selection = id
            let questions = model.detail.map { detail in (detail.notes?.reviewItems.indices ?? 0..<0).filter { !detail.revisingReviewItems.contains($0) } } ?? []
            model.reviewDraft?.skipAllUnanswered(questions: questions,
                                                 speakers: model.detail.map { Array($0.speakerSuggestions.keys) } ?? [])
        case "review":
            // review <id> <答案 JSON：{"0":"答案"}> <略過的題號，逗號分隔>
            model.selection = id
            let answers = (try? JSONDecoder().decode([String: String].self, from: Data(args[2].utf8))) ?? [:]
            let dismissed = Set(args[3].split(separator: ",").compactMap { Int($0) })
            model.submitReview(answers: Dictionary(uniqueKeysWithValues: answers.compactMap { k, v in Int(k).map { ($0, v) } }),
                               dismissed: dismissed)
        // notesversion <會議 id> <版本 id|current>：等於在「版本紀錄」選那一版；usenotesversion：等於按「改用這一版」（design §89）
        case "notesversion":
            model.selection = id
            let versionId = args.count > 2 ? Int64(args[2]) : nil
            model.viewingNotes = versionId.flatMap { v in ((try? model.db.notesHistory(id ?? 0)) ?? []).first { $0.versionId == v } }
        case "usenotesversion": model.useViewedNotesVersion()
        case "morereview": model.selection = id; model.findMoreReview()   // morereview <會議 id>：等於按「再找不確定的地方」（design §88）
        case "replace":
            model.selection = id
            let result = model.replace(find: args[2], with: args[3], addToGlossary: args[4] == "1")
            write(["segmentsChanged": result?.segmentsChanged ?? -1, "notesChanged": result?.notesChanged ?? false], to: args[5])
        case "segment": model.updateSegment(id ?? 0, text: args[2])
        case "speaker":   // speaker <會議 id> <說話者> <名字> [learn=0|1]：learn 是「用這段聲音認得他」（design §104.4）
            model.selection = id
            let learn = args.first { $0.hasPrefix("learn=") }.map { $0 == "learn=1" }
            model.renameSpeaker(Int(args[2]) ?? 1, to: args[3], learnVoice: learn)
        case "meetingvoice":   // meetingvoice <人的 id> <會議 id> on|off：人物頁的「用／不要用這場的聲音認他」（design §104.4）
            if let person = Int64(args[1]), let meeting = Int64(args[2]).flatMap({ try? model.db.meeting($0) }) {
                model.setMeetingVoice(personId: person, meeting: meeting, on: args[3] == "on")
            }
        case "personmeetings":   // personmeetings <人的 id> <輸出.json>：人物頁的會議，含 usesVoice、canUseVoice、voiceMeetings
            let person = Int64(args[1]) ?? 0
            let overview = (try? model.db.peopleOverview())?.first { $0.id == person }
            write(["voiceMeetings": overview?.voiceMeetings ?? -1,
                   "meetings": ((try? model.db.personMeetings(person)) ?? []).map {
                       ["meetingId": $0.id, "usesVoice": $0.usesVoice, "canUseVoice": $0.canUseVoice] as [String: Any] }], to: args[2])
        // 聲紋（design §21.4）：notthis <會議 id> <說話者>（不是他）；people <輸出.json>；personrename <id> <名字>；
        // persondelete <id>；peopledeleteall
        case "notthis": model.selection = id; model.rejectVoiceprintMatch(Int(args[2]) ?? 1)
        // speakerreview <會議 id> <回答 JSON：{"說話者編號":"是"|"不是，名字"}> <略過的說話者，逐號分隔>：等於在待確認送出說話者的題目（R33.2）
        case "speakerreview":
            model.selection = id
            let answers = (try? JSONDecoder().decode([String: String].self, from: Data(args[2].utf8))) ?? [:]
            model.answerSpeakerQuestions(Dictionary(uniqueKeysWithValues: answers.compactMap { k, v in Int(k).map { ($0, v) } }),
                                         skipped: Set(args[3].split(separator: ",").compactMap { Int($0) }))
        // 猜說話者（design §21.5）：namespeakers <會議 id>（排工作）；applysuggestion、dismisssuggestion <會議 id> <說話者>；
        // applyallsuggestions <會議 id>
        // 對會議提問（design §21.8）：ask <會議 id> <問題>；askall <all|folder|recent> <問題>；
        // questions <會議 id|all> <輸出.json>；cancelask
        case "ask": model.selection = id; model.loadMeetingQuestions(id ?? 0); model.askMeeting(args[2])
        case "askall": model.loadAllQuestions(); model.askAll(args[2], scope: AskScope(rawValue: args[1]) ?? .all)
        case "questions":
            let list = args[1] == "all" ? ((try? model.db.questions(meetingId: nil)) ?? []) : ((try? model.db.questions(meetingId: Int64(args[1]))) ?? [])
            let phase: String = switch model.askPhase {
            case .keywords: "keywords"
            case .answering(_, let count): "answering:\(count)"
            case nil: ""
            }
            // 正在回答的一半的回答、失敗的那一題、放回輸入框的問題（design §136.7）
            let draft = model.askStream.draft
            let stream: [String: Any] = model.askStream.request.map { request in
                ["question": request.question, "replacing": request.replacing ?? -1, "answer": draft?.answer ?? "",
                 "points": draft?.points?.count ?? 0, "suggestions": draft?.suggestions?.count ?? 0, "citations": draft?.citations.count ?? 0]
            } ?? [:]
            let failure: [String: Any] = model.askFailure.map { ["question": $0.request.question, "message": $0.message, "replacing": $0.request.replacing ?? -1] } ?? [:]
            write(["asking": model.asking != nil, "askPhase": phase, "stream": stream, "failure": failure,
                   "restore": model.askRestore?.question ?? "",
                   "questions": list.map { ["id": $0.id ?? -1, "question": $0.question, "scope": $0.scope, "provider": $0.provider,
                                            "answer": (try? JSONSerialization.jsonObject(with: Data($0.answer.utf8))) ?? [:]] }],
                  to: args[2])
        case "cancelask": model.cancelAsk()
        // 停止、重試、重新回答、刪除一題、拷貝回答（design §136.7）：askstop；askretry；reanswer <問答 id>；askdelete <問答 id>；
        // askcopy <問答 id> <輸出.json>（要用 -debugCaptureClipboard YES 開，不碰使用者的剪貼簿）；livequick <1～4>（錄音中的常用問題）
        case "askstop": model.stopAsk()
        case "askretry": model.retryAsk()
        case "reanswer", "askdelete", "askcopy":
            guard args.count > 1, let qid = Int64(args[1]), let record = try? model.db.question(id: qid) else { break }
            switch args[0] {
            case "reanswer": model.reanswer(record)
            case "askdelete": model.deleteQuestion(record)
            default:
                model.debugClipboard = nil
                model.copyAnswer(record)
                if args.count > 2 { write(["text": model.debugClipboard ?? ""], to: args[2]) }
            }
        case "livequick":
            if args.count > 1, let n = Int(args[1]), LiveAsk.quickQuestions.indices.contains(n - 1) { model.askLive(LiveAsk.quickQuestions[n - 1].question) }
        // 錄音中提問（design §129.3）：liveask <問題>（等於在錄音畫面的提問按送出）；livejump <時間>（等於點回答裡出處的時間點）；
        // recordingtab notes|ask（等於按右欄的分頁）
        case "liveask": model.askLive(args.dropFirst().joined(separator: " "))
        case "livejump": if args.count > 1 { model.jumpLive(to: args[1]) }
        case "recordingtab": if args.count > 1, let tab = RecordingSideTab(rawValue: args[1]) { model.recordingSideTab = tab }
        // recordingside standard|wide|<點數>：等於按右欄標題列的按鈕、把分隔線拖到那個寬度（R154.7）；會寫共用設定的 recordingSideWidth，測完刪掉
        case "recordingside":
            guard args.count > 1 else { break }
            let available = RecordingSideWidth.lastAvailable
            // 還沒顯示過錄音畫面（量不到寬度）：數字只夾最窄、wide 不做（不然會被夾成一般寬）
            let width: Double? = switch args[1] {
            case "standard": RecordingSideWidth.standard
            case "wide": available > 0 ? RecordingSideWidth.wide(available: available) : nil
            default: Double(args[1]).map { available > 0 ? RecordingSideWidth.clamped($0, available: available) : max($0, RecordingSideWidth.minimum) }
            }
            if let width { UserDefaults.standard.set(width, forKey: AppSettings.recordingSideWidthKey) }
        // 偵測會議（design §21.7）：meetingapp <bundleID> start|stop；meetingprompts <輸出.json>；meetingaction <按鈕>
        case "meetingapp": model.meetingDetector.simulated[args[1]] = args[2] == "start"
        case "meetingprompts":
            let current = RecordingIsland.isEnabled ? RecordingIsland.shared.state.prompt?.prompt : MeetingPromptPanel.shared.current
            let text: String
            switch current {
            case .start(let app): text = "start:\(app.bundleID)"
            case .autoStart(let app): text = "auto:\(app.bundleID)"
            case .stop(let app): text = "stop:\(app.bundleID)"
            case nil:
                // 會議的提醒以外，開著的是定時停止的倒數（R110.3）
                let stopTimer = RecordingIsland.isEnabled ? RecordingIsland.shared.state.prompt != nil : MeetingPromptPanel.shared.showsStopTimer
                text = stopTimer ? "stoptimer" : ""
            }
            let actions = RecordingIsland.isEnabled ? (RecordingIsland.shared.state.prompt?.actions.map(\.id) ?? []).sorted()
                : MeetingPromptPanel.shared.actions.keys.sorted()
            write(["prompt": text, "actions": actions, "muted": MeetingDetector.muted,
                   "countdown": (model.meetingStartDeadline ?? model.meetingEndDeadline).map { max(0, $0.timeIntervalSinceNow) } ?? -1,
                   "recording": model.recorder.isRecording], to: args[1])
        case "meetingaction": RecordingIsland.isEnabled ? RecordingIsland.shared.perform(args[1]) : MeetingPromptPanel.shared.perform(args[1])
        // 即時翻譯、字幕視窗（design §106.8）
        case "subtitle":   // subtitle on|off|toggle|hotkey|wheel <點>|drag <x> <y> <dx> <dy>
            switch args.count > 1 ? args[1] : "toggle" {
            case "on": model.setSubtitles(true)
            case "off": model.setSubtitles(false)
            case "hotkey": GlobalHotKey.shared.fire(.subtitle)   // 等於在別的 app 按 ⌃⌥⌘T
            case "wheel": if args.count > 2, let points = Int32(args[2]) { SubtitlePanel.shared.wheel(points) }   // 在字幕上捲滾輪幾點，正的往上
            case "drag":   // 在字幕視窗的 (x, y) 按下、拖 (dx, dy)
                let n = args.dropFirst(2).compactMap(Double.init)
                if n.count == 4 { Task { await SubtitlePanel.shared.drag(from: NSPoint(x: n[0], y: n[1]), by: CGSize(width: n[2], height: n[3])) } }
            default: model.toggleSubtitles()
            }
        case "translationdisplay":   // translationdisplay translationFirst|originalFirst|translationOnly
            if args.count > 1, TranslationDisplay(rawValue: args[1]) != nil { UserDefaults.standard.set(args[1], forKey: AppSettings.translationDisplayKey) }
        case "dropdown":   // dropdown <名字>：打開畫面上的下拉按鈕（自己畫的選單，design §79.5）；dropdown list <輸出.json>：列出畫面上有哪些
            if args.count > 2, args[1] == "list" { write(["names": FloatingMenuDropdownRegistry.shared.names], to: args[2]) }
            else if args.count > 1 { _ = FloatingMenuDropdownRegistry.shared.open(args.dropFirst().joined(separator: " ")) }
        case "translationoffer":   // translationoffer yes|no：按第一次問的提示列的「翻譯」「不用」
            model.setTranslation(args.count > 1 && args[1] == "yes")
        case "liveactivity":   // liveactivity press <pause|resume|bookmark|open|stop>：等於按了系統即時動態的按鈕；systemend：活動從系統那邊結束（design §57.5）
            #if SHIYIN_LIVE_ACTIVITY
            if #available(macOS 27.3, *), args.count > 2, args[1] == "press" { LiveActivityController.shared.debugPress(args[2]) }
            if #available(macOS 27.3, *), args.count > 1, args[1] == "systemend" { LiveActivityController.shared.debugSystemEnd() }
            #endif
        case "island":   // island hover on|off：等於滑鼠移到錄音島上、移開（design §57.3）
            // island setting on|off：等於設定頁的「在螢幕上方顯示錄音島」（寫 UserDefaults；共用設定，只在改過 bundle id 的複本用）
            if args.count > 2, args[1] == "setting" {
                UserDefaults.standard.set(args[2] == "on", forKey: AppSettings.recordingIslandKey)
                RecordingIsland.shared.update()
            }
            // island hover on|off：等於滑鼠移上去、移開（on 同真的滑過：視窗先放大再展開，RecordingIsland.expand）
            if args.count > 2, args[1] == "hover" {
                if args[2] == "on" {
                    RecordingIsland.shared.expand { RecordingIsland.shared.state.hover = true; RecordingIsland.shared.update() }
                } else {
                    RecordingIsland.shared.state.hover = false
                    RecordingIsland.shared.update()
                }
            }
        // reportinfo <輸出.json>：回報問題會附上的內容和網址（不打開瀏覽器、不動剪貼簿，design §21.9）
        case "reportinfo":
            let text = ProblemReport.text(db: model.db)
            write(["text": text, "url": ProblemReport.url(body: text)?.absoluteString ?? "", "issuesURL": ProblemReport.issuesURL], to: args[1])
        // rediarize <會議 id> <人數|auto>：等於在選人數的視窗按「開始」；rediarizerequest <會議 id>：等於按「更多 → 重新辨識說話者…」
        case "rediarize": if let id { model.rediarize(meetingId: id, minSpeakers: args[2] == "auto" ? nil : Int(args[2])) }
        case "rediarizerequest": model.selection = id; model.requestRediarize()
        // 說話者的修正（design §24.6）：mergespeaker <會議 id> <來源> <目標>；reassign <會議 id> <說話者|new> <段落 id…>；undospeaker <會議 id>；
        // speakerhint <會議 id> dismiss：等於按「不用了」
        case "mergespeaker": model.selection = id; model.mergeSpeaker(Int(args[2]) ?? 0, into: Int(args[3]) ?? 0)
        case "reassign":
            model.selection = id
            model.reassignSegments(args.dropFirst(3).compactMap { Int64($0) }, to: args[2] == "new" ? nil : Int(args[2]))
        case "undospeaker": model.selection = id; model.undoSpeakerEdit()
        case "splitmode":   // splitmode <會議 id> <段落 id>：逐字稿進入拆成兩句的模式（等於右鍵「拆成兩句…」）
            model.selection = id
            model.tab = .transcript
            model.splitRequest = Int64(args[2])
        case "splitcaret":   // splitcaret <UTF-16 位置>：拆開模式的文字框把游標放到這裡（背景的視窗點不到文字框，design §46.2）
            func find(_ view: NSView) -> NSTextView? {
                if let text = view as? NSTextView, text.accessibilityLabel() == String(localized: "要拆開的句子") { return text }
                return view.subviews.lazy.compactMap(find).first
            }
            if let content = NSApp.windows.first(where: { $0.identifier?.rawValue == "main" })?.contentView, let text = find(content) {
                text.setSelectedRange(NSRange(location: Int(args[1]) ?? 0, length: 0))
            }
        case "splitsegment":   // splitsegment <會議 id> <段落 id> <UTF-16 位置> <說話者|new> [前半句的說話者|new]：拆成兩句（design §46.2）
            model.selection = id
            let head: Int?? = args.count > 5 ? .some(args[5] == "new" ? nil : Int(args[5])) : nil
            model.splitSegment(Int64(args[2]) ?? 0, at: Int(args[3]) ?? 0, to: args[4] == "new" ? nil : Int(args[4]), headTo: head)
        case "speakerhint": model.selection = id; if args.count > 2, args[2] == "dismiss" { model.dismissSpeakerHint() }
        case "minspeakers": model.selection = id; model.setMinSpeakers(args[2] == "auto" ? nil : Int(args[2]))   // 錄音中的「人數」選單（design §26.2）
        case "levelhint": if args.count > 1, args[1] == "dismiss" { model.recorder.dismissLevelHint() }   // 收音提醒按「知道了」
        // 麥克風（design §38.7）：fakemic <名稱> <bluetooth 0|1> [內建麥克風的名稱]｜off：加假的麥克風（只在記憶體），
        // 第一支當成系統預設；micswitch <uid|default>：等於在錄音畫面選一支；michint dismiss：藍牙提示按「知道了」
        case "fakemic":
            let monitor = MicrophoneMonitor.shared
            if args.count < 3 || args[1] == "off" {
                monitor.fakeDefault = nil
                monitor.fakes = []
            } else {
                var fakes = [AudioDevices.Device(uid: "fake-mic-1", name: args[1],
                                                 transport: args[2] == "1" ? kAudioDeviceTransportTypeBluetooth : kAudioDeviceTransportTypeUSB)]
                if args.count > 3 { fakes.append(AudioDevices.Device(uid: "fake-mic-builtin", name: args[3], transport: kAudioDeviceTransportTypeBuiltIn)) }
                monitor.fakes = fakes
                monitor.fakeDefault = "fake-mic-1"
            }
        case "micswitch": model.switchMicrophone(args[1] == "default" ? "" : args[1])
        case "michint": if args.count > 1, args[1] == "dismiss" { model.recorder.dismissMicHint() }
        // textsize <−1～5|bigger|smaller|actual>：會議內容的文字大小（design §38.7；寫共用設定，測完 defaults delete contentTextSize）
        case "textsize":
            switch args[1] {
            case "bigger": TextSize.change(1)
            case "smaller": TextSize.change(-1)
            case "actual": TextSize.change(nil)
            default: UserDefaults.standard.set(Int(args[1]) ?? 0, forKey: AppSettings.textSizeKey)
            }
        case "namespeakers": if let id { try? model.db.enqueue(id, kind: .nameSpeakers); model.runner.wake() }
        case "applysuggestion": model.selection = id; model.applySpeakerSuggestion(Int(args[2]) ?? 1)
        case "dismisssuggestion": model.selection = id; model.dismissSpeakerSuggestion(Int(args[2]) ?? 1)
        case "applyallsuggestions": model.selection = id; model.applyAllSpeakerSuggestions()
        case "people":
            model.reloadPeople()
            write(["people": model.people.map { ["id": $0.id, "name": $0.name, "voiceprints": $0.voiceprintCount,
                                                 "lastTitle": $0.lastMeetingTitle ?? "", "lastDate": $0.lastMeetingDate ?? ""] }], to: args[1])
        case "personrename": if let id { model.renamePerson(id, to: args[2]) }
        case "persondelete": if let id { model.deletePerson(id) }
        case "personremove": model.confirmRemovePerson = id   // 等於選了「移除這個人…」（R85.7），打開確認
        case "personrenameui":   // 等於選了「改名…」（更多、側欄右鍵，R85.7）：選那個人、打開鉛筆下面的輸入框
            model.sidebarMode = .people
            model.selectedPerson = id
            if let id { model.renameTarget = .person(id) }
        case "peopledeleteall": model.deleteAllPeople()
        case "template": model.selection = id; model.setTemplate(args[2])
        case "language": model.selection = id; model.setMeetingLanguage(MeetingLanguage(rawValue: args[2]) ?? .zh)
        case "transcribe-eval": transcribeEval(audio: args[1], options: args[2], output: args[3])   // design §17.1
        case "echo-eval": echoEval(audio: args[1], output: args[2], report: args[3])   // design §97.5
        case "dump-golden": GoldenDump.run(fixtures: args[1], output: args[2])   // design-windows §4.1
        case "seedfixtures": GoldenDump.seed(fixtures: args[1], keys: Array(args.dropFirst(2)), into: model)   // 本地 MCP 的示範會議（design §44.6）
        case "mcpsetup", "mcpremove":   // mcpsetup|mcpremove <工具 id（claudeCode、cursor…；舊的 claudecode、desktop 也認得）> [輸出.json]：等於按設定頁那一列的「加入」、「從 X 移除」（design §143.4）
            let output = args.count > 2 ? args[2] : nil
            let name = args.count > 1 ? args[1] : ""
            guard let client = MCPClient(rawValue: ["claudecode": "claudeCode", "desktop": "claudeDesktop"][name] ?? name) else {
                if let output { write(["ok": false, "message": "unknown client \(name)"], to: output) }   // l10n-skip
                break
            }
            Task {
                let r = args[0] == "mcpsetup" ? await MCPSetup.add(client) : await MCPSetup.remove(client)
                if let output { write(["ok": r.ok, "message": r.message], to: output) }
            }
        case "mcpstatus":   // mcpstatus <輸出.json>：工具表每一列有沒有裝、狀態（設定頁那一列顯示的，design §143.4）
            Task {
                var rows: [[String: Any]] = []
                for client in MCPClient.allCases {
                    let installed = client.installed
                    var row: [String: Any] = ["id": client.id, "name": client.name, "installed": installed,
                                              "config": client.configURL()?.path ?? NSNull()]
                    if installed {
                        switch await MCPSetup.status(client) {
                        case .added: row["status"] = "added"
                        case .notAdded: row["status"] = "notAdded"
                        case .checking: row["status"] = "checking"
                        case .unknown: row["status"] = "unknown"
                        case .unreadable(let reason): row["status"] = "unreadable"; row["reason"] = reason
                        }
                    }
                    rows.append(row)
                }
                write(["clients": rows], to: args[1])
            }
        case "mcpcopy":   // mcpcopy command|json：等於按設定頁「複製」選單的「複製 Claude Code 指令」「複製設定（JSON）」（design §44.6）
            MCPSetup.copy(args.count > 1 && args[1] == "json" ? .configJSON : .claudeCodeCommand)
        case "unquarantine":   // unquarantine <app 的路徑> <輸出.json>：對那個 bundle 跑拿掉隔離屬性（D150）
            write(["removed": MCPSetup.removeQuarantine(in: URL(fileURLWithPath: args[1]))], to: args[2])
        case "openlink":   // openlink <shiyin://open?…>：等於點了 AI 工具給的會議連結（design §44.5），不拉到前面
            if let url = URL(string: args[1]), let target = MeetingLink.parse(url) {
                model.openMeetingLink(target.meetingId, seconds: target.seconds, activate: false)
            }
        case "segment-embed": segmentEmbed(audio: args[1], spans: args[2], output: args[3], batched: args.count > 4 ? Int(args[4]) : nil)   // design §6.3.2
        case "correct-eval": correctEval(input: args[1], options: args[2], output: args[3])          // design §17.4
        case "detect-eval": detectEval(audio: args[1], start: Double(args[2]) ?? 0, output: args[3], extra: Array(args.dropFirst(4)))  // design §18.8、§138
        case "checktranscript": model.selection = id; model.checkTranscript()
        case "correction":   // correction accept|reject|revert <校正 id>
            if let cid = Int64(args[2]) {
                switch args[1] {
                case "accept": model.acceptCorrection(cid)
                case "reject": model.rejectCorrection(cid)
                default: model.revertCorrection(cid)
                }
            }
        // correctiongroups <會議 id> <輸出.json>：校正列「依詞處理」看到的組；
        // correctiongroup <會議 id> accept|reject <第幾組>：等於按那一組的「接受 N 處」「忽略」（design §21.11）
        case "correctiongroups":
            model.selection = id
            let groups = model.detail?.correctionGroups ?? []
            write(["groups": groups.map { ["original": $0[0].original, "suggestion": $0[0].suggestion, "count": $0.count,
                                           "segments": $0.map(\.segmentId)] }], to: args[2])
        case "correctiongroup":
            model.selection = id
            let groups = model.detail?.correctionGroups ?? []
            if let index = Int(args[3]), groups.indices.contains(index) {
                let ids = groups[index].compactMap(\.id)
                args[2] == "accept" ? model.acceptCorrections(ids) : model.rejectCorrections(ids)
            }
        case "corrections":  // corrections <會議 id> accept|reject：全部接受或全部忽略
            model.selection = id
            if args[2] == "accept" { model.acceptAllCorrections() } else { model.rejectAllCorrections() }
        case "editnotes":
            // editnotes <id> <會議紀錄 JSON>
            model.selection = id
            if let notes = try? JSONDecoder().decode(MeetingNotes.self, from: Data(args[2].utf8)) { model.saveEditedNotes(notes, meetingId: id ?? 0) }
        case "usernotes": model.selection = id; model.updateUserNotes(args[2])
        case "notesexpand": withAnimation(.easeInOut(duration: 0.15)) { model.userNotesExpanded.toggle() }   // 等於按逐字稿上面的「寫筆記」（同一段動畫，GitHub #66）
        // notestype <文字>：在畫面上的筆記輸入框（TextEditor 背後的 NSTextView）結尾打字，跟鍵盤打字走同一條路，
        // 螢幕上鎖、視窗在別的桌面時也能用；notesvalue <輸出.json>：輸入框目前顯示的內容（design §20.4）
        case "notestype":
            guard let textView = notesTextView() else { break }
            textView.setSelectedRange(NSRange(location: (textView.string as NSString).length, length: 0))
            textView.insertText(args[1], replacementRange: textView.selectedRange())
        case "topichover": model.debugTopicHover = args.count > 1 ? Int(args[1]) : nil   // topichover <第幾段|off>：當成滑過議題帶的那一段（design §87）
        case "notesvalue": write(["found": notesTextView() != nil, "text": notesTextView()?.string ?? ""], to: args[1])
        // fieldtype <提示字> <文字>：提示字相符的單行輸入框（例如「搜尋逐字稿」）換成這段文字。走欄位編輯器的 insertText，
        // 不經過輸入法（逐字稿搜尋的上一個、下一個，design §85）
        case "fieldtype":
            func find(_ view: NSView) -> NSTextField? {
                if let field = view as? NSTextField, field.isEditable, field.placeholderString == args[1] { return field }
                return view.subviews.lazy.compactMap(find).first
            }
            guard args.count > 2, let field = NSApp.windows.lazy.filter(\.isVisible).compactMap({ $0.contentView.flatMap(find) }).first,
                  field.window?.makeFirstResponder(field) == true, let editor = field.currentEditor() as? NSTextView else { break }
            editor.selectAll(nil)
            editor.insertText(args[2], replacementRange: editor.selectedRange())
        // press <標籤> [第幾個，從 0 開始] [結果.json]：在 app 內走輔助使用的元件樹，按下標籤相符的按鈕。
        // 跟從外面用 AX 按的是同一條路，螢幕上鎖、視窗在別的桌面時也能用
        case "metrics":   // metrics <輸出.json> [reset]：效能計數（design §21.12）；加 reset 讀完歸零
            write(DebugMetrics.snapshot, to: args[1])
            if args.count > 2 && args[2] == "reset" { DebugMetrics.reset() }
        // 輸入框（design §21.15 驗證用，螢幕上鎖、視窗在別的桌面時也能用）：用提示文字找 SwiftUI TextField 背後的 NSTextField
        // typefield <提示文字> <文字> [第幾個]：在結尾打字；fieldvalue <提示文字> <輸出.json> [第幾個]；submitfield <提示文字> [第幾個]：按 Return。
        // markfield 同 typefield，但停在輸入法組字到一半（還沒選字）；fieldvalue 的 marking 是有沒有在組字
        case "typefield", "markfield":
            guard let field = textField(placeholder: args[1], index: args.count > 3 ? Int(args[3]) ?? 0 : 0) else { break }
            // 已經在打字的話不重新交焦點：每個字都 makeFirstResponder 會讓整個視窗的焦點跟著更新，量打字速度時不準（GitHub #66）
            if field.currentEditor() == nil { field.window?.makeFirstResponder(field) }
            if let editor = field.currentEditor() as? NSTextView {
                editor.setSelectedRange(NSRange(location: (editor.string as NSString).length, length: 0))
                if args[0] == "markfield" {
                    editor.setMarkedText(args[2], selectedRange: NSRange(location: (args[2] as NSString).length, length: 0), replacementRange: editor.selectedRange())
                } else {
                    editor.insertText(args[2], replacementRange: editor.selectedRange())
                }
            }
        case "fieldvalue":
            let field = textField(placeholder: args[1], index: args.count > 3 ? Int(args[3]) ?? 0 : 0)
            write(["found": field != nil, "text": field?.stringValue ?? "", "marking": (field?.currentEditor() as? NSTextView)?.hasMarkedText() == true], to: args[2])
        case "submitfield":
            guard let field = textField(placeholder: args[1], index: args.count > 2 ? Int(args[2]) ?? 0 : 0) else { break }
            field.window?.makeFirstResponder(field)
            field.currentEditor()?.insertNewline(nil)
        case "editsegment": model.debugEditSegment = id   // editsegment <段落 id>：等於點那一段開始編輯
        case "settingsaction": model.debugSettingsAction = Array(args.dropFirst())   // settingsaction pickmodel | savekey <key>（設定頁要開著）
        // voiceprint-eval <設定.json> <輸出.json>：設定是 [{"file": 音檔, "name": 名稱}]；每個檔案跑說話者辨識，
        // 輸出每位說話者的聲紋、說話秒數、說話的時段，用來跟 AMI 標註比對、決定門檻（design §21.4.1）
        // 設定的每一項可以加 threshold、minSpeakers、numSpeakers（字串）換分群設定，比較分出幾個人；dump（路徑）倒出每個片段的聲紋
        // model：standard、nemotron（R87，design §61.2；沒寫時用標準的）
        case "voiceprint-eval":
            let config = (try? JSONSerialization.jsonObject(with: Data(contentsOf: URL(fileURLWithPath: args[1])))) as? [[String: String]] ?? []
            let output = args[2]
            Task {
                var results: [[String: Any]] = []
                for item in config {
                    guard let file = item["file"] else { continue }
                    let started = Date()
                    do {
                        let samples = try await AudioDecoder.decode(URL(fileURLWithPath: file))
                        var clustering: OfflineDiarizerConfig.Clustering?
                        if item["threshold"] != nil || item["minSpeakers"] != nil || item["numSpeakers"] != nil {
                            var c = OfflineDiarizerConfig.Clustering.community
                            if let t = item["threshold"].flatMap(Double.init) { c.threshold = t }
                            c.minSpeakers = item["minSpeakers"].flatMap(Int.init)
                            c.numSpeakers = item["numSpeakers"].flatMap(Int.init)
                            clustering = c
                        }
                        // 短句的實驗：zeroVote（重新嵌入沒人認領的片段，最短秒數）、minSegment（算聲紋的最短秒數）、step（視窗步距比例）
                        var config: OfflineDiarizerConfig?
                        if item["zeroVote"] != nil || item["minSegment"] != nil || item["step"] != nil || item["legacy"] != nil {
                            // legacy：改之前的設定（FluidAudio 的預設），跟現在比
                            var c = item["legacy"] != nil ? OfflineDiarizerConfig(clustering: clustering ?? .community, exposeChunkEmbeddings: true)
                                : Diarizer.config(clustering: clustering ?? .community)
                            if let v = item["zeroVote"].flatMap(Double.init) { c.zeroVoteReembed = .init(enabled: true, minDurationSeconds: v) }
                            if let v = item["minSegment"].flatMap(Double.init) { c.embedding.minSegmentDurationSeconds = v }
                            if let v = item["step"].flatMap(Double.init) { c.segmentation.stepRatio = v }
                            config = c
                        }
                        let diarization = try await Diarizer.diarize(samples: samples, minSpeakers: item["minSpeakers"].flatMap(Int.init),
                                                                     clustering: clustering, config: config,
                                                                     model: Diarizer.Model(rawValue: item["model"] ?? "") ?? .standard) { _ in }
                        // dump：<路徑>.f32 是每個片段的聲紋（256 個 Float32 一筆），<路徑>.json 是對應的群、片段、片段裡的說話者
                        if let dump = item["dump"] {
                            var floats: [Float] = []
                            for chunk in diarization.chunks { floats += chunk.embedding256 }
                            try floats.withUnsafeBytes { Data($0) }.write(to: URL(fileURLWithPath: dump + ".f32"))
                            write(["cluster": diarization.chunks.map(\.speakerId), "chunk": diarization.chunks.map(\.chunkIndex),
                                   "local": diarization.chunks.map(\.speakerIndex), "start": diarization.chunks.map(\.startTimeSeconds),
                                   "end": diarization.chunks.map(\.endTimeSeconds)], to: dump + ".json")
                        }
                        // Nemotron-3 的說話者不一定有聲紋（§61.2）：說過話的都列
                        let numbers = Set(diarization.turns.map(\.speaker)).union(diarization.voiceprints.keys).sorted()
                        let speakers: [[String: Any]] = numbers.map { number in
                            ["number": number, "seconds": diarization.speechSeconds[number] ?? 0,
                             "embedding": diarization.voiceprints[number] ?? [],
                             "turns": diarization.turns.filter { $0.speaker == number }.map { [$0.start, $0.end] }]
                        }
                        results.append(["name": item["name"] ?? file, "seconds": Double(samples.count) / AudioDecoder.sampleRate,
                                        "model": diarization.model.rawValue,
                                        "elapsed": Date().timeIntervalSince(started), "speakers": speakers,
                                        "collisionRate": diarization.quality?.collisionRate ?? -1,
                                        "multiSpeakerChunks": diarization.quality?.multiSpeakerChunks ?? -1,
                                        "cohesion": diarization.quality?.cohesion ?? -1,
                                        "mergeRisk": diarization.quality?.mergeRisk ?? -1])
                    } catch {
                        results.append(["name": item["name"] ?? file, "error": error.localizedDescription])
                    }
                    write(["done": results.count, "total": config.count, "results": results], to: output)
                }
            }
        case "windowsize":   // windowsize <寬> <高>：把主視窗的內容區設成這個大小（點）。官網截圖用（website.md §16）：視窗在別的桌面時 AX 改不了大小，screencapture -l 照樣截得到
            if let w = Double(args[1]), let h = Double(args[2]),
               let window = NSApp.windows.first(where: { $0.isVisible && $0.identifier?.rawValue == "main" }) ?? NSApp.windows.first(where: { $0.isVisible && $0.frame.width > 400 }) {
                window.setContentSize(NSSize(width: w, height: h))
            }
        case "windoworigin":   // windoworigin <x> <y>：把主視窗的左下角搬到螢幕上這一點（左下原點）。驗證選單在螢幕邊緣的位置用（GitHub #44）
            if args.count > 2, let x = Double(args[1]), let y = Double(args[2]),
               let window = NSApp.windows.first(where: { $0.isVisible && $0.identifier?.rawValue == "main" }) ?? NSApp.windows.first(where: { $0.isVisible && $0.frame.width > 400 }) {
                window.setFrameOrigin(NSPoint(x: x, y: y))
            }
        case "summon":   // summon：把拾音的視窗移到目前的桌面、放到最前面（真的畫面上用輔助使用測試時，視窗在別的桌面會按不到）
            for window in NSApp.windows where window.isVisible && window.frame.width > 400 {
                // preview 的視窗本來就在每個桌面：再加 moveToActiveSpace 會被 AppKit 丟例外、整個 app 當掉（2026-10-29）
                if window.collectionBehavior.contains(.canJoinAllSpaces) {
                    window.makeKeyAndOrderFront(nil)
                    continue
                }
                window.collectionBehavior.insert(.moveToActiveSpace)
                window.makeKeyAndOrderFront(nil)
                window.collectionBehavior.remove(.moveToActiveSpace)
            }
            NSApp.activate()
        case "livescroll":   // livescroll <0～1>：把錄音畫面的即時逐字稿捲到這個位置（0 是最上面），等於拖捲軸（design §25）
            let fraction = CGFloat(Double(args[1]) ?? 0)
            func scrollViews(_ view: NSView) -> [NSScrollView] {
                (view as? NSScrollView).map { [$0] } ?? view.subviews.flatMap(scrollViews)
            }
            for window in NSApp.windows where window.isVisible {
                for scroll in scrollViews(window.contentView ?? NSView())
                where !(scroll.documentView is NSTextView) && !(scroll.documentView is NSTableView) {
                    guard let document = scroll.documentView else { continue }
                    let range = max(0, document.frame.height - scroll.contentView.bounds.height)
                    let y = document.isFlipped ? range * fraction : range * (1 - fraction)
                    scroll.contentView.scroll(to: NSPoint(x: 0, y: y))
                    scroll.reflectScrolledClipView(scroll.contentView)
                }
            }
        case "scrollbench":   // scrollbench <起點 0～1> <每步幾點> <幾步> <輸出.json>：主視窗最高的捲動區每次捲幾點，量每步主執行緒的 CPU 毫秒數、整個程式的指令數（design §141）；最後加 mouse：視窗移到游標底下（滑鼠停在內容上捲），加 hoveronly：同樣但不當成滾輪在捲（滑過的效果一直換列）
            guard args.count > 4 else { return }
            let from = Double(args[1]) ?? 0, step = CGFloat(Double(args[2]) ?? 60), count = Int(args[3]) ?? 100, output = args[4], underMouse = args.count > 5, wheel = args.count > 5 && args[5] == "mouse"
            Task { @MainActor in write(await scrollBench(from: from, step: step, count: count, underMouse: underMouse, wheel: wheel), to: output) }
        case "offline":   // offline on|off|system：當成沒有網路、有網路、照這台電腦真的狀態（R164；執行中切換，不寫共用設定）
            NetworkStatus.testOverride = args.count > 1 ? (args[1] == "on" ? true : args[1] == "off" ? false : nil) : nil
        case "micpause": model.recorder.setMicPaused(args.count > 1 && args[1] == "on")   // micpause on|off：等於按錄音畫面的麥克風圖示（design §90）
        case "livestress":   // livestress <秒> <每秒幾行>：錄音中一直塞長短不一（4～300 字）的假即時文字、偶爾一次好幾行，未定稿的字每秒變 20 次，偶爾往上捲再回到底部（design §25）
            let seconds = Double(args[1]) ?? 60, perSecond = max(Double(args.count > 2 ? args[2] : "") ?? 3, 0.5)
            let recorder = model.recorder
            Task { @MainActor in
                let words = Array("今天的會議先確認上週的進度然後討論下一季的預算分配和人力安排還有新產品的上市時間表")
                func sentence() -> String {
                    let length = Bool.random() ? Int.random(in: 4...30) : Int.random(in: 30...300)
                    return String((0..<length).map { _ in words.randomElement()! })
                }
                let start = Date()
                var nextLine = Date(), nextScroll = Date().addingTimeInterval(7), volatile = ""
                while Date().timeIntervalSince(start) < seconds && recorder.isRecording {
                    try? await Task.sleep(for: .milliseconds(50))
                    if Date() >= nextLine {
                        for _ in 0..<(Int.random(in: 0..<6) == 0 ? Int.random(in: 2...5) : 1) {
                            recorder.injectLive(final: volatile + sentence(), volatile: "")
                        }
                        volatile = ""
                        nextLine = Date().addingTimeInterval(1 / perSecond)
                    } else {
                        volatile += String((0..<Int.random(in: 1...8)).map { _ in words.randomElement()! })
                        recorder.injectLive(final: nil, volatile: volatile)
                    }
                    if Date() >= nextScroll {   // 往上捲一點，2 秒後回到底部（同「回到最新」前使用者自己捲回去）
                        Self.handle(["livescroll", String(Double.random(in: 0.3...0.95))])
                        try? await Task.sleep(for: .seconds(2))
                        Self.handle(["livescroll", "1"])
                        nextScroll = Date().addingTimeInterval(Double.random(in: 3...9))
                    }
                }
            }
        case "axdump":   // axdump <輸出.txt>：倒出輔助使用的元件樹（角色、標籤），找 press 要用的標籤
            var lines: [String] = []
            func dump(_ element: NSAccessibilityProtocol, depth: Int) {
                guard depth < 80 else { return }
                lines.append(String(repeating: "  ", count: depth) + "\(element.accessibilityRole()?.rawValue ?? "?") label=\(element.accessibilityLabel() ?? "") title=\(element.accessibilityTitle() ?? "")")
                for child in element.accessibilityChildren() ?? [] {
                    if let child = child as? NSAccessibilityProtocol { dump(child, depth: depth + 1) }
                }
            }
            for window in NSApp.windows where window.isVisible { dump(window, depth: 0) }
            try? lines.joined(separator: "\n").write(toFile: args[1], atomically: true, encoding: .utf8)
        case "press":
            let matches = accessibilityButtons(label: args[1])
            let index = args.count > 2 ? Int(args[2]) ?? 0 : 0
            let pressed = matches.indices.contains(index) && matches[index].accessibilityPerformPress()
            if args.count > 3 { write(["found": matches.count, "pressed": pressed], to: args[3]) }
        // clickat <x> <y> [視窗 id]：在視窗裡點一下（點，左上原點，含標題列；預設主視窗）。直接交給 NSWindow.sendEvent，
        // 走 AppKit、SwiftUI 正常的點擊判斷，視窗在別的桌面（例如使用者在全螢幕的 app）也點得到，不碰使用者的滑鼠
        case "clickat":
            // 視窗 id 或視窗編號（確認對話框的 sheet 沒有 id，用 screencapture 看到的編號）
            let target = args.count > 3 ? args[3] : "main"
            guard let x = Double(args[1]), let y = Double(args[2]),
                  let window = NSApp.windows.first(where: { $0.isVisible && ($0.identifier?.rawValue == target || "\($0.windowNumber)" == target) })
            else { break }
            let point = NSPoint(x: x, y: window.frame.height - y)
            for type in [NSEvent.EventType.leftMouseDown, .leftMouseUp] {
                if let event = NSEvent.mouseEvent(with: type, location: point, modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime,
                                                  windowNumber: window.windowNumber, context: nil, eventNumber: 0, clickCount: 1, pressure: 1) {
                    window.sendEvent(event)
                }
            }
        // mouseat <left|right|double|move> <x> <y> <視窗 id 或編號> [選單輸出.json]：同 clickat，直接交給 NSWindow.sendEvent，
        // 不碰使用者的滑鼠、不用切到那個桌面（R100 自己驗收）。給了輸出檔時，接下來打開的選單（右鍵、「⋯」）把項目寫出來再關掉
        case "mouseat":
            guard args.count > 4, let x = Double(args[2]), let y = Double(args[3]),
                  let window = NSApp.windows.first(where: { $0.isVisible && ($0.identifier?.rawValue == args[4] || "\($0.windowNumber)" == args[4]) })
            else { break }
            // 最後一個參數 app：走 NSApp.sendEvent（經過 app 的事件監看、NSApp.currentEvent 是這一下；自己畫的選單的右鍵靠它）
            let viaApp = args.last == "app"
            if args.count > 5, args[5] != "app" { captureNextMenu(to: args[5], keep: args.count > 6 ? Double(args[6]) ?? 0 : 0) }
            let point = NSPoint(x: x, y: window.frame.height - y)
            func deliver(_ event: NSEvent) { if viaApp { NSApp.sendEvent(event) } else { window.sendEvent(event) } }
            func send(_ type: NSEvent.EventType, clicks: Int) {
                if let event = NSEvent.mouseEvent(with: type, location: point, modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime,
                                                  windowNumber: window.windowNumber, context: nil, eventNumber: 0, clickCount: clicks, pressure: 1) {
                    deliver(event)
                }
            }
            // 從 CGEvent 產生：帶按鍵編號（右鍵是 1；NSEvent.mouseEvent 做的右鍵按鍵編號是 0，SwiftUI 會當成左鍵點擊）。
            // NSEvent(cgEvent:) 沒有視窗時 locationInWindow 是螢幕座標，所以把位置放成「數值等於視窗座標」，交給 sendEvent 時落在同一點
            func sendCG(_ type: CGEventType, _ button: CGMouseButton, clicks: Int64) {
                let height = NSScreen.screens.first?.frame.height ?? 0
                guard let cg = CGEvent(mouseEventSource: nil, mouseType: type, mouseCursorPosition: CGPoint(x: point.x, y: height - point.y),
                                       mouseButton: button) else { return }
                cg.setIntegerValueField(.mouseEventClickState, value: clicks)
                if let event = NSEvent(cgEvent: cg) { deliver(event) }
            }
            switch args[1] {
            case "rightq":
                // 右鍵的按下、放開排進事件佇列（經過 app 的事件監看，自己畫的選單的右鍵靠它）
                for type in [NSEvent.EventType.rightMouseDown, .rightMouseUp] {
                    if let event = NSEvent.mouseEvent(with: type, location: point, modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime,
                                                      windowNumber: window.windowNumber, context: nil, eventNumber: 0, clickCount: 1, pressure: 1) {
                        NSApp.postEvent(event, atStart: false)
                    }
                }
            case "doubleq":
                // 雙擊排進事件佇列（clickCount 1、2）：經過 app 的事件監看（逐字稿雙擊進編輯，design §79）
                for clicks in [1, 2] {
                    for (type, pressure) in [(NSEvent.EventType.leftMouseDown, Float(1)), (.leftMouseUp, 0)] {
                        if let event = NSEvent.mouseEvent(with: type, location: point, modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime,
                                                          windowNumber: window.windowNumber, context: nil, eventNumber: 0, clickCount: clicks, pressure: pressure) {
                            NSApp.postEvent(event, atStart: false)
                        }
                    }
                }
            case "clickq", "clickqcmd", "clickqshift", "clickqopt", "clickqctrl":   // clickqctrl：⌃點一下排進佇列，經過 app 的事件監看（驗自己畫的右鍵選單，R160.16）
                // 按下、放開都排進事件佇列，同真的點一下：經過手勢辨識、NSApp.currentEvent 是這一下，
                // 表格按下後自己從佇列拿放開（直接 sendEvent 的話這些都不一樣，2026-11-17 驗側欄點擊卡住時發現）
                let flags: NSEvent.ModifierFlags = args[1] == "clickqcmd" ? .command : args[1] == "clickqshift" ? .shift : args[1] == "clickqopt" ? .option : args[1] == "clickqctrl" ? .control : []
                for (type, pressure) in [(NSEvent.EventType.leftMouseDown, Float(1)), (.leftMouseUp, 0)] {
                    if let event = NSEvent.mouseEvent(with: type, location: point, modifierFlags: flags, timestamp: ProcessInfo.processInfo.systemUptime,
                                                      windowNumber: window.windowNumber, context: nil, eventNumber: 0, clickCount: 1, pressure: pressure) {
                        NSApp.postEvent(event, atStart: false)
                    }
                }
            case "doubleq":
                // 雙擊排進事件佇列（clickCount 1、2）：SwiftUI 的 onTapGesture(count: 2) 要經過手勢辨識，cgdouble 直接交給視窗收不到
                for (type, clicks, pressure) in [(NSEvent.EventType.leftMouseDown, 1, Float(1)), (.leftMouseUp, 1, 0), (.leftMouseDown, 2, 1), (.leftMouseUp, 2, 0)] {
                    if let event = NSEvent.mouseEvent(with: type, location: point, modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime,
                                                      windowNumber: window.windowNumber, context: nil, eventNumber: 0, clickCount: clicks, pressure: pressure) {
                        NSApp.postEvent(event, atStart: false)
                    }
                }
            case "dragq":
                // mouseat dragq <x> <y> <視窗> <x2> <y2>：按下、分 12 步拖到 (x2, y2)、放開，都排進事件佇列（SwiftUI 的拖曳手勢；
                // 不是拖放：beginDraggingSession 讀真的游標，拖放只能用真的滑鼠）
                guard args.count > 6, let x2 = Double(args[5]), let y2 = Double(args[6]) else { break }
                let end = NSPoint(x: x2, y: window.frame.height - y2)
                let steps = 12
                var events: [(NSEvent.EventType, NSPoint, Float)] = [(.leftMouseDown, point, 1)]
                for i in 1...steps {
                    let f = CGFloat(i) / CGFloat(steps)
                    events.append((.leftMouseDragged, NSPoint(x: point.x + (end.x - point.x) * f, y: point.y + (end.y - point.y) * f), 1))
                }
                events.append((.leftMouseUp, end, 0))
                for (type, location, pressure) in events {
                    if let event = NSEvent.mouseEvent(with: type, location: location, modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime,
                                                      windowNumber: window.windowNumber, context: nil, eventNumber: 0, clickCount: 1, pressure: pressure) {
                        NSApp.postEvent(event, atStart: false)
                    }
                }
            case "right": send(.rightMouseDown, clicks: 1); send(.rightMouseUp, clicks: 1)
            case "cgright": sendCG(.rightMouseDown, .right, clicks: 1); sendCG(.rightMouseUp, .right, clicks: 1)
            case "cgleft": sendCG(.leftMouseDown, .left, clicks: 1); sendCG(.leftMouseUp, .left, clicks: 1)
            case "cgdouble":
                sendCG(.leftMouseDown, .left, clicks: 1); sendCG(.leftMouseUp, .left, clicks: 1)
                sendCG(.leftMouseDown, .left, clicks: 2); sendCG(.leftMouseUp, .left, clicks: 2)
            case "double": send(.leftMouseDown, clicks: 1); send(.leftMouseUp, clicks: 1); send(.leftMouseDown, clicks: 2); send(.leftMouseUp, clicks: 2)
            case "move": send(.mouseMoved, clicks: 0)
            default: send(.leftMouseDown, clicks: 1); send(.leftMouseUp, clicks: 1)
            }
        case "eventlog":   // eventlog <輸出檔|off>：把收到的滑鼠、按鍵事件寫下來（查外面送的事件有沒有進來；三指拖移的事件、拖曳開始了沒）
            if let eventMonitor { NSEvent.removeMonitor(eventMonitor); self.eventMonitor = nil }
            eventLogPath = nil
            if args[1] != "off" {
                let path = args[1]
                FileManager.default.createFile(atPath: path, contents: nil)
                eventLogPath = path
                eventMonitor = NSEvent.addLocalMonitorForEvents(matching: [.leftMouseDown, .leftMouseUp, .leftMouseDragged, .rightMouseDown, .mouseMoved, .keyDown, .pressure]) { event in
                    let mouse = event.type != .keyDown
                    note("\(event.type.rawValue) win=\(event.windowNumber) loc=\(Int(event.locationInWindow.x)),\(Int(event.locationInWindow.y)) clicks=\(mouse && event.type != .pressure ? event.clickCount : 0) key=\(mouse ? -1 : Int(event.keyCode)) subtype=\(mouse ? Int(event.subtype.rawValue) : -1) pressure=\(mouse ? event.pressure : 0) buttons=\(NSEvent.pressedMouseButtons)")
                    return event
                }
            }
        case "appearance":   // appearance light|dark|system：只改這個 app 的外觀（巡檢淺色、深色用，不動系統設定）
            NSApp.appearance = args[1] == "light" ? NSAppearance(named: .aqua) : args[1] == "dark" ? NSAppearance(named: .darkAqua) : nil
        case "capturemenu": captureNextMenu(to: args[1])   // capturemenu <輸出.json>：接下來打開的選單寫出項目後關掉（配合外面送的真的滑鼠事件）
        // keyat [shift+|cmd+…]<return|delete|escape|f2|…|g> <視窗 id 或編號>：按鍵直接交給那個視窗（給第一回應者，同真的按鍵）
        case "keyat":
            guard args.count > 2, let window = NSApp.windows.first(where: { $0.isVisible && ($0.identifier?.rawValue == args[2] || "\($0.windowNumber)" == args[2]) })
            else { break }
            // 修飾鍵寫在前面：shift+return、cmd+g、cmd+shift+g（逐字稿搜尋的上一個、下一個，design §85）
            var keyName = Substring(args[1])
            var flags: NSEvent.ModifierFlags = []
            var held = false   // hold+delete：按住不放時一直來的那種
            while let plus = keyName.firstIndex(of: "+"), plus != keyName.startIndex {
                switch keyName[..<plus] {
                case "shift": flags.insert(.shift)
                case "cmd": flags.insert(.command)
                case "option": flags.insert(.option)
                case "ctrl": flags.insert(.control)
                case "hold": held = true
                default: break
                }
                keyName = keyName[keyName.index(after: plus)...]
            }
            let (code, chars): (UInt16, String) = switch keyName {
            case "g": (5, flags.contains(.shift) ? "G" : "g")   // 真的 ⇧⌘G 送的字元是大寫
            case "a": (0, "a")
            case "c": (8, "c")
            case "delete": (51, "\u{7f}")
            case "space": (49, " ")
            case "escape": (53, "\u{1b}")
            case "f2": (120, String(UnicodeScalar(NSF2FunctionKey)!))
            case "down": (125, String(UnicodeScalar(NSDownArrowFunctionKey)!))
            case "up": (126, String(UnicodeScalar(NSUpArrowFunctionKey)!))
            case "right": (124, String(UnicodeScalar(NSRightArrowFunctionKey)!))
            case "left": (123, String(UnicodeScalar(NSLeftArrowFunctionKey)!))
            default: (36, "\r")
            }
            // 第四個參數 app：走 NSApp.sendEvent（會經過 app 的事件監看，自己畫的選單的鍵盤靠它）；
            // queue：排進事件佇列，NSApp.currentEvent 是這一下（同 mouseat clickq；onSubmit 看 ⇧ 要這個）；
            // equiv：當成快捷鍵交給視窗（performKeyEquivalent，⌘G 這類；背景的 app 沒有 key window，排進佇列也收不到）
            let throughApp = args.count > 3 && args[3] == "app"
            let queued = args.count > 3 && args[3] == "queue"
            let equivalent = args.count > 3 && args[3] == "equiv"
            // equivcg：同 equiv，但事件由 CGEvent 做（字元照目前的鍵盤配置和修飾鍵轉出來，同實體按鍵）
            if args.count > 3, args[3] == "equivcg" {
                if let cg = CGEvent(keyboardEventSource: nil, virtualKey: CGKeyCode(code), keyDown: true) {
                    var cgFlags: CGEventFlags = []
                    if flags.contains(.command) { cgFlags.insert(.maskCommand) }
                    if flags.contains(.shift) { cgFlags.insert(.maskShift) }
                    if flags.contains(.option) { cgFlags.insert(.maskAlternate) }
                    if flags.contains(.control) { cgFlags.insert(.maskControl) }
                    cg.flags = cgFlags
                    if let event = NSEvent(cgEvent: cg) {
                        log.info("keyat equivcg chars=\(event.characters ?? "", privacy: .public) ignoring=\(event.charactersIgnoringModifiers ?? "", privacy: .public)")
                        _ = window.performKeyEquivalent(with: event)
                    }
                }
                break
            }
            for type in [NSEvent.EventType.keyDown, .keyUp] {
                if let event = NSEvent.keyEvent(with: type, location: .zero, modifierFlags: flags, timestamp: ProcessInfo.processInfo.systemUptime,
                                                windowNumber: window.windowNumber, context: nil, characters: chars, charactersIgnoringModifiers: chars,
                                                isARepeat: held && type == .keyDown, keyCode: code) {
                    if equivalent { if type == .keyDown { _ = window.performKeyEquivalent(with: event) } }
                    else if queued { NSApp.postEvent(event, atStart: false) } else if throughApp { NSApp.sendEvent(event) } else { window.sendEvent(event) }
                }
            }
        // pressbutton <按鈕的字> [視窗編號]：按 AppKit 的按鈕（確認對話框的 NSAlert 在桌面層時 AX 看不到、clickat 點不到）
        // 側欄按 Delete、⌘⌫／選單列的「移到垃圾桶」背後的函式（背景的測試版收不到選單的快捷鍵，R160.3 的驗證）
        case "sidebardelete": model.sidebarDelete()
        case "requestdelete": model.requestDelete()
        case "errormessage":   // errormessage <文字>：等於出錯，驗證拾音樣式的錯誤彈窗、疊在別的彈窗上（R160.1、design §135.6）
            model.errorMessage = args.dropFirst().joined(separator: " ")
        case "pressbutton":
            func find(_ view: NSView) -> NSButton? {
                if let button = view as? NSButton, button.title == args[1], button.isEnabled { return button }
                return view.subviews.lazy.compactMap(find).first
            }
            let windows = NSApp.windows.filter { $0.isVisible && (args.count < 3 || "\($0.windowNumber)" == args[2]) }
            windows.lazy.compactMap { $0.contentView.flatMap(find) }.first?.performClick(nil)
        case "bookmark": model.addBookmark(at: Double(args[2]) ?? 0, meetingId: id)
        // 一次好幾個（R94.1）：「\n」當換行；第二個參數是群組 id 時放進那一組（看著那一組時新增，design §100.4）
        case "addterm": model.addTerms(args[1].replacingOccurrences(of: "\\n", with: "\n"), group: args.count > 2 ? Int64(args[2]) : nil)
        // 詞彙表的群組（design §100.4）：glossarygroup add <名稱> | rename <id> <名稱> | delete <id> | set <群組 id> <詞 id,…> on|off
        case "glossarygroup":
            switch args[1] {
            case "add": model.createGlossaryGroup(args[2])
            case "rename": if let id = Int64(args[2]) { model.renameGlossaryGroup(id, to: args[3]) }
            case "delete": if let id = Int64(args[2]) { model.deleteGlossaryGroup(id) }
            case "set": if let id = Int64(args[2]) { model.setGroup(id, terms: args[3].split(separator: ",").compactMap { Int64($0) }, on: args[4] == "on") }
            default: break
            }
        // 詞彙頁（design §110）：選幾個詞、在框裡打字、按 Return
        case "glossaryselect":   // glossaryselect <詞,…>（空的是取消選取）
            let wanted = Set((args.count > 1 ? args[1] : "").split(separator: ",").map { $0.lowercased() })
            model.glossarySelection = Set(model.glossary.filter { wanted.contains($0.term.lowercased()) }.compactMap(\.id))
        case "glossaryfind": model.glossaryQuery = args.dropFirst().joined(separator: " ")   // glossaryfind <字>（\n 寫成換行）
            .replacingOccurrences(of: "\\n", with: "\n")
        case "glossaryfindsubmit":
            if case .group(let id) = model.glossaryFilter { model.submitGlossaryFind(group: id) } else { model.submitGlossaryFind(group: nil) }
        case "glossaryfilter":   // glossaryfilter all|none|<群組 id>：設定頁的詞彙表看哪一組
            model.glossaryFilter = args[1] == "all" ? .all : args[1] == "none" ? .ungrouped : Int64(args[1]).map { .group($0) } ?? .all
        case "glossarysort": UserDefaults.standard.set(args[1], forKey: AppSettings.glossarySortKey)   // added|recent|alpha（寫進共用設定，測完 defaults delete）
        case "dismissterm": model.dismissGlossarySuggestion(args[1])
        // 詞彙表匯出、匯入（R117），不開面板；第二個參數是群組 id 時只匯出那一組、匯入到那一組（design §100.4）
        case "glossaryexport":
            let group = args.count > 2 ? Int64(args[2]) : nil
            model.exportGlossary(to: URL(fileURLWithPath: args[1]), terms: group.map { id in model.glossary.filter { model.glossaryMemberships[$0.id ?? -1]?.contains(id) == true } })
        case "glossaryimport": model.importGlossary(from: URL(fileURLWithPath: args[1]), group: args.count > 2 ? Int64(args[2]) : nil)
        case "record":
            switch args[1] {
            case "start": model.startRecording()
            case "pause": model.recorder.pause()
            case "resume": model.recorder.resume()
            default: model.recorder.stop()
            }
        case "importsheet": model.requestImport(args.dropFirst().map { URL(fileURLWithPath: $0) })   // 只打開匯入對話框
        case "recordstall":   // recordstall <秒數|off> [聲道]：模擬錄音的音源停止送資料（design §20.2）
            model.recorder.simulateStall(channel: args.count > 2 ? Int(args[2]) ?? 0 : 0, seconds: args[1] == "off" ? nil : Double(args[1]) ?? 5)
        case "recordzero":   // recordzero：麥克風那一聲道照常送資料但全是 0，重新連接才恢復（看門狗看不到，靠全是 0 的重新連接）
            model.recorder.simulateZeros()
        case "recordinterrupt":   // recordinterrupt [聲道]：等於音源發現裝置變了，Recorder 會重新開始這個音源
            model.recorder.simulateInterruption(channel: args.count > 1 ? Int(args[1]) ?? 0 : 0)
        case "recordflap":   // recordflap <次數> [秒數]：麥克風接下來幾次開始收音後都說裝置變了，每次重新開始花幾秒（design §50.4）
            model.recorder.simulateFlapping(times: Int(args[1]) ?? 0, seconds: args.count > 2 ? Double(args[2]) ?? 0 : 0)
        case "recordlang":   // recordlang <語言代碼>：錄音中換會議語言（等於按「改回」；zh、en、ja、yue、ko…）
            if let language = MeetingLanguage(rawValue: args[1]) { model.recorder.switchLanguage(to: language, source: .manual) }
        case "stoptimer":   // stoptimer <秒數|off>：從現在起幾秒後定時停止（design §84）
            model.setStopTimer(args.count > 1 && args[1] != "off" ? Date().addingTimeInterval(Double(args[1]) ?? 0) : nil)
        case "record-sim":
            // record-sim <音檔> <倍速> <both: 1/0/2/3>：2 是雙聲道、電腦聲音那一聲道全是 0（design §51.1）；
            // 3 是雙聲道的音檔左邊送麥克風、右邊送電腦聲音（喇叭的回音，design §97.5）；4 是只錄電腦聲音（一個聲道，design §35.1）
            let channels = args.count > 3 ? args[3] : "0"
            model.startSimulatedRecording(file: URL(fileURLWithPath: args[1]), speed: Double(args[2]) ?? 1,
                                          both: ["1", "2", "3"].contains(channels), systemSilent: channels == "2", stereo: channels == "3",
                                          systemOnly: channels == "4")
        case "reminders": model.selection = id; model.addActionItemsToReminders()   // reminders <會議 id>：等於按「加到提醒事項」（design §52.2）
        case "reminderdone":   // reminderdone <會議 id> <第幾項，0 開始>：假的提醒事項裡把那場會議的第幾項設成完成
            let matching = FakeReminders.shared.entries.indices.filter { Reminders.meetingAndKey(FakeReminders.shared.entries[$0].item.url)?.meetingId == id }
            if let n = Int(args[2]), n < matching.count { FakeReminders.shared.entries[matching[n]].completed = true }
            model.refreshReminderStatus()
        case "enrollvoice":   // enrollvoice <音檔> <名字>：用音檔代替麥克風錄「我的聲音」（design §56.3）
            Task {
                do {
                    let samples = try await AudioDecoder.decode(URL(fileURLWithPath: args[1]))
                    try await model.enrollVoice(name: args[2], samples: samples)
                } catch {
                    model.errorMessage = error.localizedDescription
                }
            }
        // requestui retranscribe <會議 id> | clearquestions <會議 id，0 是所有會議> | mergeperson <人 id> <併到的人 id>：等於按選單，跳出確認（design §140）
        case "requestui":
            let target = args.count > 2 ? Int64(args[2]) : nil
            switch args.count > 1 ? args[1] : "" {
            case "retranscribe": model.selection = target; model.requestRetranscribe()
            case "clearquestions": model.confirmClearQuestions(meetingId: target == 0 ? nil : target, count: 1)
            case "mergeperson":
                if let target, args.count > 3, let other = model.peopleOverview.first(where: { $0.id == Int64(args[3]) }) { model.confirmMergePerson(target, into: other) }
            default: break
            }
        case "enrollsim":   // enrollsim <音檔>：「錄一段我的聲音」的「開始」用音檔，不開麥克風
            Task { VoiceEnrollment.debugSamples = try? await AudioDecoder.decode(URL(fileURLWithPath: args[1])) }
        case "enrolldelete": model.deleteEnrollment()
        case "sidebar":   // sidebar people|meetings|glossary：側欄的「所有會議／人物／詞彙」（design §60.2、§103）
            model.sidebarMode = args.count > 1 ? SidebarMode(rawValue: args[1]) ?? .meetings : .meetings
            model.reloadPeopleOverview()
        case "openglossary": model.showGlossary()   // 主視窗切到「詞彙」（design §103）
        case "person":   // person <人的 id>：側欄切到人物、選這個人
            model.sidebarMode = .people
            model.reloadPeopleOverview()
            model.selectedPerson = id
        case "hidesharing":   // hidesharing on|off：改預設值（只在記憶體，不寫進共用設定；共用設定裡有值時以它為準），套用到所有視窗（design §53）
            UserDefaults.standard.register(defaults: [AppSettings.hideFromScreenSharingKey: args[1] == "on"])
            WindowSharing.applyAll()
        case "dockicon":   // dockicon on|off：改「在 Dock 顯示拾音」的預設值（只在記憶體，共用設定裡有值時以它為準），馬上重算（design §113）
            UserDefaults.standard.register(defaults: [AppSettings.showDockIconKey: args[1] == "on"])
            DockIcon.update()
        case "systempermission":   // systempermission <denied|granted|notDetermined|real>：蓋掉查到的「錄製系統音訊」權限（design §51.1）
            SystemAudioPermission.debugOverride = SystemAudioPermission(rawValue: args[1])
        case "seek": model.player.seek(to: Double(args[1]) ?? 0, play: args.count > 2 && args[2] == "play")
        case "seekitem":   // seekitem <秒> <anchor>：等於按了紀錄某一條的時間點（anchor 是 summary:0、topicPoint:1:2、topic:0 這類，design §101.3）
            model.player.seek(to: Double(args[1]) ?? 0, play: false, anchor: args.count > 2 ? args[2] : nil)
        case "rate": model.player.setRate(Float(args[1]) ?? 1)
        case "playvolume": model.player.setVolume(Float(args[1]) ?? 1)   // playvolume <0～1>（design §49.3）
        case "toggle": model.player.toggle()
        case "export":
            // export <項目> <格式> <路徑> [times 1/0] [speakers 1/0] [會議 id，預設目前選取的]
            let item = ExportItem(rawValue: args[1]) ?? .notes
            let url = URL(fileURLWithPath: args[3])
            let meetingId = args.count > 6 ? Int64(args[6]) : model.selection
            // 收到的每一次進度寫進 <路徑>.progress.json（R120、design §94）；exportcancel 取消進行中的這一個
            let values = OSAllocatedUnfairLock(initialState: [Double]())
            debugExport = Task {
                var result = "ok"
                do {
                    guard let meetingId else { throw AppModel.ExportError.meetingGone }
                    try await model.export(item, format: args[2], times: args.count <= 4 || args[4] == "1",
                                           speakers: args.count <= 5 || args[5] == "1", meetingId: meetingId, to: url,
                                           progress: { p in values.withLock { $0.append(p) } })
                } catch is CancellationError {
                    result = "cancelled"
                } catch {
                    result = "error"
                    try? "ERROR \(error.localizedDescription)".write(to: url.appendingPathExtension("error"), atomically: true, encoding: .utf8)
                }
                write(["result": result, "values": values.withLock { $0 }, "exists": FileManager.default.fileExists(atPath: url.path)],
                      to: url.path + ".progress.json")
            }
            if cancelNextExport {
                cancelNextExport = false
                debugExport?.cancel()
            }
        case "exportcancel": if args.count > 1 && args[1] == "next" { cancelNextExport = true } else { debugExport?.cancel() }
        case "exporttranscript":
            // exporttranscript <會議 id> <格式> <輸出> [translate]：匯出逐字稿（時間點、說話者都含），translate 時附上翻譯（R132.10、design §106.8）；
            // 結果寫進 <輸出>.result.json（result、error）
            guard args.count > 3, let meetingId = Int64(args[1]) else { break }
            let url = URL(fileURLWithPath: args[3])
            let translate = args.count > 4 && args[4] == "translate"
            Task {
                var info: [String: Any] = ["result": "ok"]
                do {
                    let translations = translate ? try await model.exportTranslations(meetingId: meetingId, progress: { _ in }) : nil
                    try await model.export(.transcript, format: args[2], times: true, speakers: true, meetingId: meetingId, to: url,
                                           translations: translations)
                } catch {
                    info = ["result": "error", "error": error.localizedDescription]
                }
                write(info, to: url.path + ".result.json")
            }
        case "import":   // import [lang=ja] [minSpeakers=6] <檔案>…（minSpeakers：匯入對話框的「大約幾個人」，design §26.2）
            var files = Array(args.dropFirst()), options = ImportOptions()
            while let first = files.first, first.hasPrefix("lang=") || first.hasPrefix("minSpeakers=") {
                if first.hasPrefix("lang=") { options.language = MeetingLanguage(rawValue: String(first.dropFirst(5))) ?? .zh }
                else { options.minSpeakers = Int(first.dropFirst(12)) }
                files.removeFirst()
            }
            model.requestImport(files.map { URL(fileURLWithPath: $0) })
            if model.showImportSheet { model.confirmImport(options) }
        // 會議的參考文件（design §39.7）：adddoc <會議 id> <檔案>…（加到這場，同「加入文件…」選了這些檔）；
        // drop <檔案>…（等於拖進主視窗：文件加到選取中的會議，其他照舊匯入）；removedoc <文件 id>；
        // docread <檔案> <zh|en|ja> <輸出.json>（只讀出文字，不寫資料庫）；docbanner <會議 id> dismiss|resummarize（文件有變動的提示條）
        case "adddoc": if let id { model.addDocuments(args.dropFirst(2).map { URL(fileURLWithPath: $0) }, to: id) }
        case "drop": model.requestImport(args.dropFirst().map { URL(fileURLWithPath: $0) })
        // 會議中的畫面（design §83.8）：screenadd <圖檔> [秒數]：同貼上（錄音中用當下時間；給秒數時加到選取的會議的那個時間）
        case "screenadd":
            guard args.count > 1, let image = ScreenImages.load(URL(fileURLWithPath: args[1])) else { break }
            if args.count > 2, let seconds = Double(args[2]), let id = model.selection { model.addScreens([image], at: seconds, to: id) }
            else { model.addScreensHere([image]) }
        case "screenshot": GlobalHotKey.shared.fire(.screenshot)   // 同按 ⌃⌥⌘S
        case "screenmove": if args.count > 2, let screen = Int64(args[1]), let seconds = Double(args[2]) { model.moveScreen(screen, to: seconds) }
        case "screendelete": if args.count > 1, let screen = Int64(args[1]) { model.deleteScreen(screen) }
        case "screenpreview":   // screenpreview <id>：放大（Quick Look）；screenpreview off 關掉
            if args.count > 1, args[1] == "off" { model.screenPreview = nil }
            else if args.count > 1, let screen = Int64(args[1]), let document = model.detail?.screens.first(where: { $0.id == screen }) {
                model.previewScreen(document)
            }
        case "screenmenu":   // screenmenu <id> <項目>：選單的某一項（改時間…、刪除…會開彈窗）
            if args.count > 2, let screen = Int64(args[1]), let document = model.detail?.screens.first(where: { $0.id == screen }),
               let entry = model.screenMenu(document).first(where: { $0.title == args[2] }), case .action(let action) = entry.kind { action() }
        case "removedoc":
            if let docId = Int64(args[1]), let document = try? model.db.document(docId) { model.removeDocument(document) }
        case "docread":
            let url = URL(fileURLWithPath: args[1]), language = MeetingLanguage(rawValue: args[2]) ?? .zh, output = args[3]
            Task {
                let started = Date()
                let result = await Task.detached { Result { try DocumentReader.read(url, language: language) } }.value
                switch result {
                case .success(let r):
                    write(["kind": r.kind.rawValue, "pages": r.pages, "ocr": r.ocr, "seconds": Date().timeIntervalSince(started)], to: output)
                case .failure(let error):
                    write(["error": error.localizedDescription], to: output)
                }
            }
        case "docbanner":
            model.selection = id
            if args.count > 2, args[2] == "dismiss" { model.dismissDocumentsChanged() } else { model.resummarize() }
        case "copy":   // copy [plain|md|mindmap]
            if args.count > 1 && args[1] == "mindmap" { model.copyMindMap() }
            else { model.copyNotes(args.count > 1 && args[1] == "plain" ? .plain : args.count > 1 && args[1] == "md" ? .markdown : .rich) }
        case "search": model.searchQuery = args.count > 1 ? args[1] : ""
        case "rebuildsearch": model.rebuildSearchIndex()   // 等於設定「一般」的「重建搜尋索引」（在背景做，design §118.3）
        case "openhit": if let index = Int(args[1]), model.searchResults.indices.contains(index) { model.openSearchHit(model.searchResults[index]) }
        case "model" where args.count > 2 && args[2] == "nemotron":   // model start|delete nemotron（R87，FluidAudio 下載）
            args[1] == "start" ? model.models.prepareNemotron() : args[1] == "delete" ? model.models.deleteNemotron() : ()
        case "model":   // model start|pause|delete [breeze|japanese|languageDetection|qwen]（qwen 是兩個檔一起）
            let which = ModelStore.Model(rawValue: args.count > 2 ? args[2] : "") ?? .breeze
            args[1] == "start" ? model.models.startAll(which) : args[1] == "pause" ? model.models.pauseAll(which) : model.models.deleteAll(which)
        case "qwenchunks":   // qwenchunks <錄音> <輸出.json> [最長秒數] [any] [mixed]：先辨識說話者再照 §32.4 分段，倒出片段、切點、能量中位數（驗證分段規則）
            qwenChunks(audio: args[1], output: args[2], maxSeconds: args.count > 3 ? Double(args[3]) ?? QwenEngine.maxChunkSeconds : QwenEngine.maxChunkSeconds,
                       anyChange: args.contains("any"), splitMixed: args.contains("mixed"))
        case "s2tw":    // s2tw <輸入.txt> <輸出.txt>：簡體轉台灣繁體（design §32.5），驗證跟原型工具的結果相同
            if let text = try? String(contentsOfFile: args[1], encoding: .utf8) {
                try? ChineseScript.toTaiwan(text).write(toFile: args[2], atomically: true, encoding: .utf8)
            }
        case "diarizer": model.models.prepareDiarizer()
        case "modelurl":   // modelurl <模型> <網址>：改從別的網址下載；網址給 - 就改回原本的
            if let which = ModelStore.Model(rawValue: args[1]) { model.models.debugURLs[which] = args[2] == "-" ? nil : URL(string: args[2]) }
        case "llmurl":     // llmurl <anthropic|openai|gemini|openaiCompatible> <網址>：API 改送到本機的假伺服器；網址給 - 就改回原本的
            if let provider = LLMProvider(rawValue: args[1]) { LLMClient.debugBaseURLs[provider] = args[2] == "-" ? nil : args[2] }
        // 分享會議（design §99.6）：share <會議 id> <JSON 選項> <輸出.json>（JSON：emails、link、days、contents；同按「分享」）、
        // shareinfo <會議 id> <輸出.json>、sharedwithme <輸出.json>、shareimport <分享 id>、shareopen <shiyin://share?…>（會跳確認）、
        // shareupdate <會議 id>、sharecancel（同分享視窗進度旁的「取消」）、sharestop <會議 id>、shareselect <分享 id>（側欄點那一場）、
        // shareopensheet <會議 id> [email]（email：直接打開「用 email 寄出」那一頁）
        case "share":
            guard let id, args.count > 3, let data = args[2].data(using: .utf8), let options = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { break }
            let c = options["contents"] as? [String: Bool] ?? [:]
            let contents = EnterpriseShares.Contents(audio: c["audio"] ?? true, userNotes: c["userNotes"] ?? true, documents: c["documents"] ?? true)
            model.errorMessage = nil
            model.shareTask = Task {
                let back = await model.shareMeeting(id, emails: options["emails"] as? [String] ?? [], link: options["link"] as? String, password: options["password"] as? String,
                                                    days: options["days"] as? Int, contents: contents, viewOnly: options["viewOnly"] as? Bool ?? false)
                write(["ok": model.shareId(id) != nil, "error": model.errorMessage ?? "", "shareId": model.shareId(id) ?? "", "notAdded": back], to: args[3])
            }
        case "sharecancel": model.shareTask?.cancel()
        case "shareinfo":
            guard let id, args.count > 2 else { break }
            Task {
                await model.loadShareDetail(id)
                let d = model.shareDetails[id]
                write(["shareId": model.shareId(id) ?? "", "version": d?.version ?? 0, "recipients": d?.recipients.map { ["email": $0.email, "opened": $0.openedAt != nil, "imported": $0.importedAt != nil] } ?? [],
                       "link": d?.link?.url ?? "", "access": d?.link?.access ?? "", "expiresAt": d?.expiresAt ?? "", "uploading": d?.uploading ?? false,
                       "viewOnly": d?.viewOnly ?? false,
                       "contents": ["audio": d?.contents.audio ?? false, "userNotes": d?.contents.userNotes ?? false, "documents": d?.contents.documents ?? false]], to: args[2])
            }
        case "sharedwithme":
            Task {
                await model.refreshSharedWithMe()
                write(["items": model.sharedWithMe.map { ["id": $0.id, "title": $0.title, "from": $0.from.email, "version": $0.version, "importedVersion": $0.importedVersion ?? 0, "isNew": $0.isNew] }], to: args[1])
            }
        // shareimport <分享 id> [replace|copy]：之前匯入過時，replace 取代、copy 另存一份（沒給就跳出問的視窗）
        case "shareimport":
            if let item = model.sharedWithMe.first(where: { $0.id == args[1] }) {
                let replace: Bool? = args.count > 2 ? args[2] == "replace" : nil
                Task { await model.importShared(item, replace: replace) }
            }
        case "shareopen": if let url = URL(string: args[1]) { Task { await model.openShareLink(url) } }
        case "shareupdate": if let id { model.shareTask = Task { await model.updateShareContents(id) } }
        case "sharestop": if let id { Task { await model.stopSharing(id) } }
        // sharelink <會議 id> <company|team|password|public|none> [密碼]：同分享視窗改連結的權限、改密碼（R137.1）
        case "sharelink": if let id, args.count > 2 { Task { await model.setShareLink(id, access: args[2] == "none" ? nil : args[2], password: args.count > 3 ? args[3] : nil) } }
        case "shareviewonly": if let id, args.count > 2 { Task { await model.setShareViewOnly(id, args[2] == "on") } }   // shareviewonly <會議 id> on|off（R137.2）
        case "shareselect": model.selectShared(args[1])
        case "shareopensheet": if let id { model.shareTarget = ShareTarget(meetingId: id, email: args.count > 2 && args[2] == "email") }
        // shareemail <會議 id> <pdf,docx,shiyin> <輸出.json>：做好「用 email 寄出」的附件、不開郵件 app（R125.11）
        case "shareemail":
            guard let id, args.count > 3, let meeting = try? model.db.meeting(id) else { break }
            let items = Set(args[2].split(separator: ",").compactMap { EmailAttachment(rawValue: String($0)) })
            Task {
                do {
                    let files = try await model.emailAttachments(id, items: items)
                    write(["subject": EmailDraft.subject(meeting), "body": EmailDraft.body(meeting, package: items.contains(.shiyin)),
                           "files": files.map { ["name": $0.lastPathComponent,
                                                 "bytes": ((try? FileManager.default.attributesOfItem(atPath: $0.path))?[.size] as? NSNumber)?.intValue ?? 0] }],
                          to: args[3])
                } catch {
                    write(["error": error.localizedDescription], to: args[3])
                }
            }
        case "activity":
            // 動態（design §123.5）：activity <輸出.json>（內容、紅點）、activity open|close（打開、關掉鈴鐺的 popover）
            switch args[1] {
            case "open": model.showActivity = true
            case "close": model.showActivity = false
            default:
                let activity = ActivityLog.shared
                write(["hasUnseen": activity.hasUnseen, "showActivity": model.showActivity,
                       "lastSeen": activity.lastSeen == .distantPast ? "" : ISO8601DateFormatter().string(from: activity.lastSeen),
                       "items": activity.items.map { item -> [String: Any] in
                           let meeting = item.meetingId.flatMap { try? model.db.meeting($0) }
                           let text = item.display(meeting: meeting)
                           return ["id": item.id, "kind": item.kind.rawValue, "title": text.title, "detail": text.detail,
                                   "meetingId": item.meetingId ?? 0, "unseen": item.date > activity.lastSeen,
                                   "level": item.announcement?.level.rawValue ?? "", "url": item.announcement?.url?.absoluteString ?? ""]
                       }], to: args[1])
            }
        case "announcements":
            // announcements fetch：馬上跟伺服器拿一次公告（不管 60 秒）
            Task { await ActivityLog.shared.refreshAnnouncements(force: true) }
        case "icloud":
            // iCloud 同步（design §124.6）：on（記下來，接著用 cloud enable [all] 打開同步）、off、refresh、state <輸出.json>、
            // resetzone <輸出.json>（刪掉整個 zone：測試用的 zone 測完清掉；用 SHIYIN_ICLOUD_ZONE 換 zone）
            let icloud = ICloudSync.shared
            switch args[1] {
            case "on": icloud.setOn(true); CloudRecords.icloud.refreshCounts()
            case "off": CloudRecords.icloud.disable(); icloud.setOn(false)
            case "refresh": Task { await icloud.refresh() }
            case "resetzone":
                let output = args[2]
                Task {
                    var result: [String: Any] = ["zone": ICloudSync.zoneName]
                    do { try await icloud.store?.deleteZone(); result["ok"] = true } catch { result["error"] = error.localizedDescription }
                    write(result, to: output)
                }
            default:
                let status = switch icloud.status {
                case .available: "available"
                case .checking: "checking"
                case .noAccount: "noAccount"
                case .restricted: "restricted"
                case .temporarilyUnavailable: "temporarilyUnavailable"
                case .unsupportedBuild: "unsupportedBuild"
                case .failed(let message): "failed: \(message)"
                }
                write(["on": icloud.isOn, "status": status, "supported": ICloudSync.supported, "zone": ICloudSync.zoneName,
                       "account": icloud.account ?? "", "cloudAccount": CloudRecords.icloud.account ?? ""], to: args[2])
            }
        case "cloud", "cloudsrv":
            // 雲端紀錄（design §117）：enable [all]、disable、sync <輸出.json>（跑一輪再寫狀態）、state <輸出.json>、
            // add <會議 id>、exclude <會議 id>、wipe（刪掉雲端上的全部）。
            // cloud 是 iCloud 同步打開時的 iCloud、不然是雲端紀錄；cloudsrv 一定是雲端紀錄（兩個一起開時，design §124.7）
            let cloud = args[0] == "cloud" && ICloudSync.shared.isOn ? CloudRecords.icloud : CloudRecords.server
            switch args[1] {
            case "enable": cloud.enable(all: args.count > 2 && args[2] == "all")
            case "disable": cloud.disable()
            case "sync": let output = args[2]; Task { await cloud.sync(); write(cloud.debugState(model), to: output) }
            case "state": write(cloud.debugState(model), to: args[2])
            case "add": cloud.add(Int64(args[2]) ?? -1)
            case "exclude": Task { try? await CloudRecords.exclude(Int64(args[2]) ?? -1) }
            case "wipe": Task { try? await cloud.deleteRemote() }
            // 模擬編輯：title <會議 id> <標題>、segment <會議 id> <第幾段，從 0> <文字>
            case "title":
                if var meeting = try? model.db.meeting(Int64(args[2]) ?? -1) {
                    meeting.title = args[3]
                    meeting.titleLocked = true
                    model.perform { try model.db.updateMeeting(meeting) }
                }
            case "folder":   // folder <會議 id> <資料夾名稱>：放進資料夾（沒有就建）
                model.perform {
                    let folder = try model.db.createFolder(args[3])
                    try model.db.setFolder([Int64(args[2]) ?? -1], folderId: folder)
                }
            case "segment":
                if let segment = try? model.db.segments(Int64(args[2]) ?? -1).dropFirst(Int(args[3]) ?? 0).first {
                    model.perform { try model.db.updateSegmentText(segment.id!, text: args[4]) }
                }
            default: break
            }
        case "mainmenu":
            // mainmenu <選單標題> <輸出.json>：選單列那個選單現在的項目（標題、能不能按）；mainmenu <選單標題> pick <項目>：按那一項（同從選單列選）
            guard args.count > 2, let menu = NSApp.mainMenu?.items.first(where: { $0.title == args[1] })?.submenu else { break }
            // 同打開選單：SwiftUI 的選單內容在要打開時才更新
            menu.delegate?.menuNeedsUpdate?(menu)
            menu.delegate?.menuWillOpen?(menu)
            menu.update()
            if args[2] == "pick", args.count > 3 {
                if let index = menu.items.firstIndex(where: { $0.title == args[3] }), menu.items[index].isEnabled { menu.performActionForItem(at: index) }
            } else {
                // 子選單（資料夾的「移到…」，R153）寫成「移到… ▸ 項目」
                func lines(_ menu: NSMenu, _ prefix: String) -> [String] {
                    menu.items.flatMap { item -> [String] in
                        let line = prefix + (item.isSeparatorItem ? "——" : item.title + (item.isEnabled ? "" : "（停用）") + (item.state == .on ? "（✓）" : ""))
                        guard let sub = item.submenu else { return [line] }
                        sub.delegate?.menuNeedsUpdate?(sub)
                        sub.update()
                        return [line] + lines(sub, prefix + item.title + " ▸ ")
                    }
                }
                write(["items": lines(menu, "")], to: args[2])
            }
            menu.delegate?.menuDidClose?(menu)
        case "sharedfolder":
            // 共用資料夾（R151、design §126.4）：資料夾用名稱，信箱用逗號分開。
            // state <輸出.json>、ui <資料夾>（共用的視窗）、share <資料夾> <信箱,…> <輸出.json>、add <資料夾> <信箱,…> <輸出.json>、
            // remove <資料夾> <信箱>、stop|leave <資料夾>（直接做）、stopui|leaveui <資料夾>（打開確認）、move <會議 id> <資料夾>（同拖進去，會跳說明）、
            // sync <輸出.json>（雲端紀錄跑一輪再寫 state）、rawput <會議的雲端 id> <共用資料夾 id> <輸出.json>（直接 PUT 一場帶 sharedFolder，看 403 的處理）、
            // rawpatch <共用資料夾 id> <名稱> <輸出.json>（直接改名，成員送是 not_owner）
            let emails = { (text: String) in text.split(separator: ",").map { String($0).trimmingCharacters(in: .whitespaces) } }
            let result = { (path: String, error: Error?) in
                write(["ok": error == nil, "error": error?.localizedDescription ?? "", "status": "\(EnterpriseServer.shared.status)"], to: path)
            }
            switch args[1] {
            case "state": write(sharedFolderState(model), to: args[2])
            case "sync": let output = args[2]; Task { await CloudRecords.server.sync(); write(sharedFolderState(model), to: output) }
            case "ui": if let folder = named(args[2]) { model.openSharing(folder) }
            case "share":
                guard let folder = named(args[2]) else { break }
                let output = args[4]
                Task { do { try await model.shareFolder(folder, emails: emails(args[3])); result(output, nil) } catch { result(output, error) } }
            case "add":
                guard let folder = named(args[2]) else { break }
                let output = args[4]
                Task { do { try await model.addSharedFolderMembers(folder, emails: emails(args[3])); result(output, nil) } catch { result(output, error) } }
            case "remove": if let folder = named(args[2]) { Task { await model.removeSharedFolderMember(folder, email: args[3]) } }
            case "stop": if let folder = named(args[2]) { Task { await model.stopSharingFolder(folder) } }
            case "leave": if let folder = named(args[2]) { Task { await model.leaveSharedFolder(folder) } }
            case "stopui": if let folder = named(args[2]) { model.confirmation = .stopSharingFolder(folder) }
            case "leaveui": if let folder = named(args[2]) { model.confirmation = .leaveFolder(folder) }
            case "move": if let meeting = Int64(args[2]), let folder = named(args[3]) { model.moveToFolder([meeting], folderId: folder) }
            case "rawput":
                let output = args[4]
                Task {
                    do {
                        let file = FileManager.default.temporaryDirectory.appendingPathComponent("shiyin-debug-\(UUID().uuidString).shiyin")
                        try Data("x".utf8).write(to: file)
                        defer { try? FileManager.default.removeItem(at: file) }
                        _ = try await ServerRecordsRemote().put(args[2], base: 0, meta: ["title": "debug"], content: file, audio: .none, sharedFolder: args[3])
                        result(output, nil)
                    } catch { result(output, error) }
                }
            case "rawpatch":
                let output = args[4]
                Task { do { _ = try await SharedFolders.update(id: args[2], name: args[3]); result(output, nil) } catch { result(output, error) } }
            default: break
            }
        case "enterprise":
            // 企業伺服器（design §36.7）：login <網址> <信箱> <輸出.json>（伺服器開發用的登入，不經過瀏覽器）、logout、expire（access token 立刻過期）、
            // local <會議 id>（等於按「改在這台電腦轉錄」）。登入會寫進共用的設定（網址、帳號），測完用 defaults delete 清掉
            switch args[1] {
            case "login":
                let output = args[4]
                Task {
                    do {
                        try await EnterpriseServer.shared.debugDevSignIn(args[2], email: args[3])
                        write(["ok": true, "state": EnterpriseServer.shared.debugState], to: output)
                    } catch {
                        write(["ok": false, "error": error.localizedDescription], to: output)
                    }
                    model.refreshEnvironment()
                }
            case "signup":   // signup <網址> <信箱> <密碼> <輸出.json>：雲端版的建立帳號（不經過瀏覽器）
                let output = args[5]
                Task {
                    do {
                        try await EnterpriseServer.shared.debugSignUp(args[2], email: args[3], password: args[4])
                        write(["ok": true, "state": EnterpriseServer.shared.debugState], to: output)
                    } catch {
                        write(["ok": false, "error": error.localizedDescription], to: output)
                    }
                    model.refreshEnvironment()
                }
            case "logout": Task { await EnterpriseServer.shared.signOut(); model.refreshEnvironment() }
            case "devemail": AccountSignIn.debugDevEmail = args.count > 2 ? args[2] : nil   // devemail <信箱>：下一次按畫面上的「登入或註冊」「重新登入」改用開發用的登入（不開瀏覽器）
            // -debugHoldSignIn YES 時不開瀏覽器：pending <輸出.json> 拿登入頁的網址（沒有在等是空的）、callback <shiyin://auth?…> 交回、
            // closepage 等於關掉登入的網頁（design §109.6）
            case "pending": write(["url": AccountSignIn.debugHeld?.url.absoluteString ?? ""], to: args[2])
            case "callback": if let url = URL(string: args[2]) { AccountSignIn.debugRelease(.success(url)) }
            case "closepage": AccountSignIn.debugRelease(.failure(ASWebAuthenticationSessionError(.canceledLogin)))
            case "expire": EnterpriseServer.shared.debugExpireAccess()
            case "glossary": Task { await EnterpriseServer.shared.refreshGlossary() }   // 重新拿公司詞彙表（R53）
            case "refresh": Task { await EnterpriseServer.shared.refreshInfo(); model.refreshEnvironment() }   // 重新讀伺服器的資訊（R51.5、R50.9）
            case "join":   // join <shiyin://join?server=…>：等於點了加入連結（會跳出確認，出現在使用者畫面上）
                if let url = URL(string: args[2]) { Task { await EnterpriseJoin.handle(url) } }
            case "local": model.runner.transcribeLocally(meetingId: Int64(args[2]) ?? -1)
            case "info":   // info <網址> <輸出.json>：只讀伺服器的 /api/v1/info、寫出解析結果，不改帳號和設定（本地 MCP 的 mcp 欄位，design §44.6）
                let output = args[3]
                Task {
                    guard let url = EnterpriseServer.normalized(args[2]) else { write(["ok": false, "error": "bad url"], to: output); return }
                    do {
                        let info = try await EnterpriseServer.shared.fetchInfo(url)
                        write(["ok": true, "name": info.name, "llm": info.llm, "mcp": info.mcp.map { $0 as Any } ?? NSNull()], to: output)
                    } catch {
                        write(["ok": false, "error": error.localizedDescription], to: output)
                    }
                }
            default: break
            }
        case "llmkey":   // llmkey <account> <key>：只放記憶體
            Keychain.debugKeys[args[1]] = args[2] == "-" ? nil : args[2]
            Keychain.debugForget(args[1])
            Keychain.generation += 1   // 等於存了新的 key：解除暫停（design §34.4）
            model.refreshSummarizerProblem()
        case "keychainsim":   // keychainsim <account> denied|duplicate|-：模擬鑰匙圈回「拒絕」「已經有舊的」（design §22.1）
            Keychain.debugSimulated[args[1]] = args[2] == "-" ? nil : args[2]
            Keychain.debugForget(args[1])
        case "keychainprobe": write(Keychain.debugProbe(args[1]), to: args[2])   // keychainprobe <account> <輸出.json>：新舊位置、讀不讀得到（不含 key，design §112.4）
        case "keychainreads": write(["reads": Keychain.debugReads], to: args[1])   // keychainreads <輸出.json>：查鑰匙圈的次數
        case "llmprovider":   // llmprovider <整理工具> [模型]：只放記憶體，不改共用的設定；給 - 改回設定
            AppSettings.debugProvider = args[1] == "-" ? nil : LLMProvider(rawValue: args[1])
            AppSettings.debugModel = args.count > 2 ? args[2] : nil
            model.refreshSummarizerProblem()
        case "summarizer":   // summarizer <輸出.json>：整理工具準備好了沒、登入快取、暫停（design §34.6）
            let problem = AppSettings.summarizerProblem
            write(["provider": AppSettings.provider.rawValue,
                   "ready": problem == nil,
                   "problem": problem.map { String(describing: $0) } ?? "",
                   "message": problem?.message ?? "",
                   "action": problem?.actionTitle ?? "",
                   "shown": model.summarizerProblem.map { String(describing: $0) } ?? "",
                   "loggedIn": ["claude": CLILoginCache.loggedIn(.claude).map { $0 ? "yes" : "no" } ?? "unknown",
                                "codex": CLILoginCache.loggedIn(.codex).map { $0 ? "yes" : "no" } ?? "unknown",
                                "antigravity": CLILoginCache.loggedIn(.antigravity).map { $0 ? "yes" : "no" } ?? "unknown",
                                "grok": CLILoginCache.loggedIn(.grok).map { $0 ? "yes" : "no" } ?? "unknown"]], to: args[1])
        case "loginrefresh":   // loginrefresh：重新查 claude、codex、agy、grok 的登入狀態
            Task {
                await CLILogin.refresh(.claude)
                await CLILogin.refresh(.codex)
                await CLILogin.refresh(.antigravity)
                await CLILogin.refresh(.grok)
            }
        case "listmodels":  // listmodels <整理工具> <結果.json>：設定頁「選擇」用的模型清單
            if let provider = LLMProvider(rawValue: args[1]) {
                Task { write(["models": await LLMClient.listModels(provider)], to: args[2]) }
            }
        case "refreshmodels": model.refreshEnvironment()
        case "verifymodel":
            // verifymodel <檔案> <結果.json>：用下載完成時同一個函式驗證 SHA-256
            let ok = (try? ModelStore.verify(URL(fileURLWithPath: args[1]))) ?? false
            write(["valid": ok], to: args[2])
        case "state": write(state(), to: args[1])
        case "snapshot": snapshot(to: args[1], scheme: args.count > 2 ? args[2] : "light", target: args.count > 3 ? args[3] : "detail")
        case "filter": model.filter = args.count > 1 ? args[1] : ""
        // 資料夾（R9.2）：名稱用「-」表示空的
        case "folder":   // folder <會議 id> <資料夾名稱|->：沒有這個資料夾就建一個（同以前）
            if let id {
                if args[2] == "-" { model.moveToFolder(id, folderId: nil) }
                else if let folder = named(args[2]) { model.moveToFolder(id, folderId: folder) }
                else { model.moveToNewFolder([id], name: args[2]) }
            }
        case "folderfilter": model.folderFilter = args.count > 1 && args[1] != "-" ? named(args[1]) : nil
        case "renamefolder": if let folder = named(args[1]) { model.renameFolder(folder, to: args[2]) }
        case "deletefolder": if let folder = named(args[1]) { model.deleteFolder(folder) }
        // 更新（R10.6）
        case "setupdateurl": UserDefaults.standard.set(args.count > 1 && args[1] != "-" ? args[1] : nil, forKey: Updater.urlKey)
        case "checkupdate": Task { await model.updater.check(userInitiated: true) }
        case "autocheck": Task { await model.updater.checkAutomatically() }   // 等於自動檢查（R169.1：背景下載、準備好才問）
        case "metered": Updater.debugMetered = args.count > 1 ? (args[1] == "on" ? true : args[1] == "off" ? false : nil) : nil   // metered on|off|auto：假裝是行動網路（R169.4）
        case "updateoffline": Updater.debugOffline = args.count > 1 ? (args[1] == "on" ? true : args[1] == "off" ? false : nil) : nil   // updateoffline on|off|auto：假裝沒有網路（R169.11）
        case "restartupdate": model.updater.restartNow()   // 等於按「重新開啟並更新」
        case "poweroff":   // 只送「要關機、登出了」的通知（不真的結束）：更新的詢問要收起來（design §142.4）
            NSWorkspace.shared.notificationCenter.post(name: NSWorkspace.willPowerOffNotification, object: NSWorkspace.shared)
        case "checksignature":   // checksignature <app> <輸出.json> [Team ID]：新版的簽章過不過（design §112.3）；Team ID 換成別的可以確認真的有比
            do {
                try Updater.checkSignature(URL(fileURLWithPath: args[1]), team: args.count > 3 ? args[3] : Updater.developerTeamID)
                write(["ok": true], to: args[2])
            } catch { write(["ok": false, "error": error.localizedDescription], to: args[2]) }
        case "quitprompt":   // quitprompt <輸出.json>：現在結束拾音的話會問什麼（不真的結束；design §12 的下載中提醒）
            let prompt = AppDelegate.terminationPrompt()
            write(["prompt": prompt != nil, "title": prompt?.title ?? "", "info": prompt?.info ?? ""], to: args[1])
        case "installupdate":   // 等於在設定頁按「下載並更新到」：install 自己會收起主視窗的詢問（開著時 app 結束不了，替換會被取消）
            // 主視窗的「可以更新了」開著、背景已經開始下載時，按鈕用的是詢問裡的那一版
            if case .available(let manifest) = model.updater.state {
                Task { await model.updater.install(manifest, model: model) }
            } else if case .available(let manifest)? = model.updater.prompt {
                Task { await model.updater.install(manifest, model: model) }
            }
        case "dismissupdate": model.updater.prompt = nil
        // 匿名使用統計（design §30.7）：DEBUG 版只在這裡設了網址才累計、送出
        case "usageurl":   // usageurl <網址|off>：只在記憶體設統計網址
            UsageStats.debugURL = args.count > 1 && args[1] != "off" ? args[1] : nil
            UsageStats.shared.touch()
        case "usage": write(UsageStats.shared.debugSnapshot(), to: args[1])   // usage <輸出.json>：目前的檔案和下一份要送的
        case "usageage": UsageStats.shared.debugAge(days: Int(args[1]) ?? 1)   // usageage <天數>：把今天的匯總改成幾天前
        case "usagesend": Task { await UsageStats.shared.sendPending() }
        // 全域快捷鍵（R11.3）：不能送按鍵，用這個模擬按下
        case "hotkey":   // hotkey [bookmark|mic]：模擬按下 ⌃⌥⌘R（或 ⌃⌥⌘B、⌃⌥⌘M）
            switch args.count > 1 ? args[1] : "" {
            case "bookmark": GlobalHotKey.shared.fire(.bookmark)
            case "mic": GlobalHotKey.shared.fire(.mic)
            default: GlobalHotKey.shared.fire(.record)
            }
        // 點通知後的動作（系統的點擊沒辦法模擬，直接呼叫同一個處理函式）
        case "opennotification": if let id { model.notifier.onOpen?(id) }
        // exportsheet 1 [<項目> <格式> [<存檔路徑>]]：打開匯出對話框、選好項目和格式；給了存檔路徑時「存檔…」不開存檔面板、
        // 直接寫到那裡（截匯出中的對話框、驗 ✕ 和 Esc 取消，design §94）。exportsheet 0：關掉（同按 ✕）
        case "exportsheet":
            if args.count < 2 || args[1] == "1" {
                ExportSheet.debugChoice = args.count > 3 ? (ExportItem(rawValue: args[2]) ?? .notes, args[3]) : nil
                ExportSheet.debugSaveURL = args.count > 4 ? URL(fileURLWithPath: args[4]) : nil
                model.openExportSheet()
            } else { model.showExportSheet = false }
        // quit：照正常流程結束拾音（錄音中、有工作時等於在確認對話框按「結束」）
        // livefail：即時逐字稿當成系統的辨識出錯（重新開始、超過次數只錄音）
        case "livefail":
            AppModel.shared.recorder.debugFailLive()
        case "quit":
            confirmQuit = true
            NSApp.terminate(nil)
        // benchsave <會議 id> <段數> <輸出.json>：存一份假的逐字稿，量 saveTranscript 花多久（design §20.11）
        case "benchsave":
            guard let meetingId = id, let count = Int(args[2]) else { return }
            let segments = (0..<count).map { i in
                Segment(meetingId: meetingId, seq: i, start: Double(i), end: Double(i + 1), text: "測試段落 \(i) Kubernetes 部署",
                        lowConfidence: false, speaker: nil, kind: "final")
            }
            let start = Date()
            do {
                try model.db.saveTranscript(meetingId, segments: segments, duration: count, speakerCount: 0)
                write(["seconds": Date().timeIntervalSince(start)], to: args[3])
            } catch {
                write(["error": "\(error)"], to: args[3])
            }
        // epipe <輸出.json>：子程序沒讀完輸入就結束（design §20.1）。拾音不能被 SIGPIPE 結束
        case "epipe":
            let path = args[1]
            var current = sigaction()
            sigaction(SIGPIPE, nil, &current)
            let ignored = unsafeBitCast(current.__sigaction_u.__sa_handler, to: Int.self) == 1   // SIG_IGN
            Task {
                do {
                    let result = try await Subprocess(URL(fileURLWithPath: "/usr/bin/true"), []).run(input: Data(count: 1 << 20))
                    write(["status": Int(result.status), "survived": true, "sigpipeIgnored": ignored], to: path)
                } catch {
                    write(["error": error.localizedDescription, "survived": true, "sigpipeIgnored": ignored], to: path)
                }
            }
        // 麥克風權限被拒時的提醒（R1.8）：真的拒絕要使用者操作，這裡只看畫面
        case "permdenied": model.recorder.permissionDenied = args.count < 2 || args[1] == "1"
        case "info": model.selection = id; model.updateInfo(title: args[2], date: args[3], participants: args[4])
        case "closewindow":
            let prefix = args.count > 1 ? args[1] : "main"
            NSApp.windows.filter { $0.identifier?.rawValue.hasPrefix(prefix) == true }.forEach { $0.close() }
        case "openwindow": model.openWindowById?(args[1])
        case "orderwindow":   // orderwindow <視窗 id 開頭> out|front：藏起來、拿回來（不關掉；放在桌面層的拿回來照樣在桌面層，不會出現在使用者畫面上）
            let windows = NSApp.windows.filter { $0.identifier?.rawValue.hasPrefix(args[1]) == true }
            if args.count > 2, args[2] == "out" { windows.forEach { $0.orderOut(nil) } } else { windows.forEach { $0.orderFront(nil) } }
        case "windowlevel":   // windowlevel <視窗 id 開頭> desktop|normal：放到桌面層（被所有視窗蓋住，screencapture -l 照樣截得到），不出現在使用者的畫面上
            let level = args.count > 2 && args[2] == "desktop" ? NSWindow.Level(Int(CGWindowLevelForKey(.desktopWindow))) : .normal
            NSApp.windows.filter { $0.identifier?.rawValue.hasPrefix(args[1]) == true }.forEach { $0.level = level }
        // windowshot <視窗 id 或編號> <輸出.png>：app 自己把視窗的內容畫成圖（螢幕上鎖、視窗在桌面層或別的桌面也畫得出來，
        // 輸入框這些 AppKit 元件照樣畫；snapshot 的 ImageRenderer 畫不出來）
        case "windowshot":
            guard args.count > 2, let window = NSApp.windows.first(where: { $0.identifier?.rawValue == args[1] || "\($0.windowNumber)" == args[1] }),
                  let view = window.contentView, let rep = view.bitmapImageRepForCachingDisplay(in: view.bounds) else { break }
            view.cacheDisplay(in: view.bounds, to: rep)
            // 畫出來的內容沒有視窗的底色（材質、背景是視窗伺服器畫的），先鋪上視窗的底色再疊上去
            let output = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: rep.pixelsWide, pixelsHigh: rep.pixelsHigh,
                                          bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
                                          colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
            output.size = view.bounds.size
            NSGraphicsContext.saveGraphicsState()
            NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: output)
            window.effectiveAppearance.performAsCurrentDrawingAppearance {
                NSColor.windowBackgroundColor.setFill()
                view.bounds.fill()
            }
            rep.draw(in: view.bounds, from: .zero, operation: .sourceOver, fraction: 1, respectFlipped: true, hints: nil)
            NSGraphicsContext.restoreGraphicsState()
            try? output.representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: args[2]))
        case "exportui": model.openExportSheet()   // 等於按工具列的「匯出」
        case "togglesidebar":   // togglesidebar [show|hide]：等於按工具列的側欄按鈕（不用座標點，工具列的按鈕位置會跟著畫面變）
            guard let window = NSApp.windows.first(where: { $0.identifier?.rawValue == "main" }) else { break }
            func split(_ view: NSView) -> NSSplitView? { (view as? NSSplitView) ?? view.subviews.lazy.compactMap(split).first }
            guard let controller = window.contentView.flatMap(split)?.delegate as? NSSplitViewController,
                  let sidebar = controller.splitViewItems.first else { break }
            let want = args.count > 1 ? args[1] == "show" : sidebar.isCollapsed
            if want == sidebar.isCollapsed { controller.toggleSidebar(nil) }
        case "mousehold": model.debugMouseHeld = args.count > 1 && args[1] == "on"   // mousehold on|off：當成左鍵按著（選取會議時先不換會議頁，design §77）
        case "setkey": try? Keychain.set(args[1], args[2])          // setkey anthropic|openai <key>
        case "delkey": Keychain.delete(args[1])
        case "settings": model.openWindowById?(SettingsPage.windowID)
        case "preview":   // preview <settings|onboarding [步驟]|import|rename|stoptimer|menubar|askall|activity> [front] [height=<點>]（import：匯入對話框；rename：說話者的改名小視窗，design §26.2、§24.2）
            // 設定視窗要 app 在前景才打得開；這裡把畫面放進桌面層的無邊框視窗（被所有視窗蓋住；
            // 螢幕外的視窗截不到），不搶前景，再用 screencapture -l 截（closewindow <settings|onboarding>-preview 關掉）。
            // preview detail：目前選取的會議頁（量長會議的效能用，design §21.12：不在畫面上的視窗 SwiftUI 不更新）
            let onboarding = args.count > 1 && args[1] == "onboarding"
            let detailPage = args.count > 1 && args[1] == "detail"
            // preview settings <頁面代號或 0～7>：預覽視窗一開始停在那一頁（provider、templates、recording、transcription、models、
            // general、ai、enterprise；以前的代號照 SettingsPage(stored:)，R181.7）
            let settingsPreview = args.count > 1 && args[1] == "settings"
            let pageArg = args.count > 2 && !args[2].contains("=") && args[2] != "front" ? args[2] : ""
            SettingsView.previewPage = settingsPreview
                ? Int(pageArg).flatMap { SettingsPage.allCases.indices.contains($0) ? SettingsPage.allCases[$0] : nil } ?? SettingsPage(stored: pageArg)
                : nil
            // height=<點>：設定頁要看下面的段落時拉高（桌面層的視窗捲不了）；width=<點>：看最窄的視窗（720）
            let height = args.first { $0.hasPrefix("height=") }.flatMap { Double($0.dropFirst(7)) }
            let width = args.first { $0.hasPrefix("width=") }.flatMap { Double($0.dropFirst(6)) }
            SettingsView.previewHeight = height.map { CGFloat($0) }
            let size = detailPage ? NSSize(width: 1100, height: 760)
                : settingsPreview ? NSSize(width: width ?? 820, height: height ?? 620) : NSSize(width: 640, height: height ?? 600)
            let window = NSWindow(contentRect: NSRect(origin: .zero, size: size), styleMask: [.borderless],
                                  backing: .buffered, defer: false)
            // 加 front：放在一般視窗層（會出現在使用者畫面上），輔助使用才看得到、按得到裡面的按鈕
            let front = args.contains("front")
            window.level = front ? .normal : NSWindow.Level(rawValue: Int(CGWindowLevelForKey(.desktopWindow)))
            window.collectionBehavior = front ? [.canJoinAllSpaces] : [.canJoinAllSpaces, .stationary]
            window.identifier = NSUserInterfaceItemIdentifier(onboarding ? "onboarding-preview" : detailPage ? "detail-preview" : "settings-preview")
            window.title = window.identifier!.rawValue
            window.isReleasedWhenClosed = false
            // editinfo、replace：會議頁裡自己打開的彈窗（編輯會議資訊、用詞修正，design §80），用目前選取的會議
            if args.count > 1, ["import", "rename", "editinfo", "replace", "rediarize", "noteseditor", "stoptimer", "menubar", "askall", "account", "cloudenable", "activity",
                                "sharedfolder", "sharedmove", "floatmenu"].contains(args[1]) {
                window.identifier = NSUserInterfaceItemIdentifier("\(args[1])-preview")
                window.title = window.identifier!.rawValue
                let view: AnyView = switch args[1] {
                case "import": AnyView(ImportSheet(urls: [URL(fileURLWithPath: "/tmp/週會 0827.m4a")]).environment(model))   // l10n-skip
                case "cloudenable": AnyView(CloudEnableSheet(cloud: ICloudSync.shared.isOn ? .icloud : .server).environment(model))   // 第一次打開的說明（design §117.5）
                // 共用資料夾（design §126.4）：preview sharedfolder <資料夾>、preview sharedmove <資料夾>（目前選取的會議移進去的說明）
                case "sharedfolder":
                    if args.count > 2, let folder = named(args[2]) { AnyView(SharedFolderSheet(folderId: folder).environment(model)) } else { AnyView(EmptyView()) }
                case "sharedmove":
                    if args.count > 2, let folder = named(args[2]), let id = model.selection {
                        AnyView(SharedFolderMoveSheet(prompt: SharedMovePrompt(ids: [id], folderId: folder)).environment(model))
                    } else { AnyView(EmptyView()) }
                case "activity": AnyView(ActivityPanel().environment(model))   // 鈴鐺的動態（design §123.4；真的是 popover，截不到）
                // 自己畫的選單（R153、design §128.5）：preview floatmenu folder <資料夾>（「⋯」）、move <資料夾>（「移到…」的子選單）、
                // meeting（選到的會議的「移到資料夾」子選單）。真的選單開在使用者的畫面上，截圖用這個
                case "floatmenu":
                    {
                        let kind = args.count > 2 ? args[2] : "folder"
                        let folder = args.count > 3 ? named(args[3]) : nil
                        func submenu(_ entries: [MenuEntry], _ title: String) -> [MenuEntry] {
                            for entry in entries where entry.title == title { if case .submenu(let items) = entry.kind { return items } }
                            return []
                        }
                        let entries: [MenuEntry] = switch kind {
                        case "move": folder.map { submenu(model.folderMenu($0), String(localized: "移到")) } ?? []
                        case "meeting": model.selection.map { submenu(model.meetingMenu([$0]), String(localized: "移到資料夾")) } ?? []
                        default: folder.map { model.folderMenu($0) } ?? []
                        }
                        return AnyView(FloatingMenuView(state: FloatingMenuState(entries: entries) {}).environment(model))
                    }()
                case "editinfo":
                    if let meeting = model.detail?.meeting { AnyView(EditInfoForm(meeting: meeting) {}.environment(model)) } else { AnyView(EmptyView()) }
                case "replace": AnyView(ReplaceSheet(initialFind: "Lumeo").environment(model))
                case "stoptimer": AnyView(StopTimerSheet().environment(model))   // 定時停止的「指定時間…」（design §84）
                case "menubar": AnyView(MenuBarContent().environment(model).tint(.celadon))   // 選單列的小視窗（snapshot 畫不出裡面的 Menu）
                case "noteseditor":   // 編輯會議紀錄（紀錄分頁的「編輯」，R6.6）
                    if let notes = model.detail?.notes {
                        AnyView(NotesEditor(notes: .constant(notes)) { _ in }.frame(width: 900, height: 560).environment(model))
                    } else { AnyView(EmptyView()) }
                case "askall": AnyView(AskAllView().frame(width: 640, height: 560).environment(model))   // 問所有會議的視窗（design §107）
                case "account": AnyView(AccountSheet().environment(model).tint(.celadon))   // 舊用戶的帳號彈窗（design §109.3）
                case "rediarize":   // 重新辨識說話者（示範會議沒有錄音，requestRediarize 打不開）
                    { model.rediarizeMeetingId = model.selection; return AnyView(RediarizeSheet().environment(model)) }()
                // rename [說話者編號]：重新命名說話者的彈窗（R160.2），用目前選取的會議
                default: AnyView(RenameSpeakerSheet(idx: args.count > 2 ? Int(args[2]) ?? 2 : 2).environment(model))
                }
                window.contentView = NSHostingView(rootView: view.background(Color(nsColor: .windowBackgroundColor)))
                window.setContentSize(window.contentView!.fittingSize)
            } else if detailPage {
                window.contentView = NSHostingView(rootView: AnyView(DetailPreview().environment(model)))
            } else {
                window.contentView = onboarding
                    ? NSHostingView(rootView: AnyView(OnboardingView(startStep: args.count > 2 ? Int(args[2]) ?? 0 : 0).environment(model)))
                    : NSHostingView(rootView: AnyView(SettingsView().environment(model)))
            }
            window.orderFrontRegardless()
        case "notifystatus":
            Task {
                let settings = await UNUserNotificationCenter.current().notificationSettings()
                write(["authorization": settings.authorizationStatus.rawValue], to: args[1])
            }
        default: log.error("unknown debug command \(name)")
        }
    }

    private static func state() -> [String: Any] {
        let model = AppModel.shared
        var out: [String: Any] = [
            "selection": model.selection ?? -1,
            // 多選、清空垃圾桶、分割會議（design §62、§64）
            "multiSelected": model.multiSelected, "showTrash": model.showTrash, "trashCount": model.trash.count,
            "confirmPurge": model.confirmPurge ?? [],
            "confirmEmptyTrash": model.confirmEmptyTrash, "splitMeetingRequest": model.splitMeetingRequest ?? -1,
            "splittingMeeting": model.applyingEdit ?? -1,
            "tab": model.tab.rawValue, "reviewExpanded": model.reviewExpanded, "reviewInline": model.reviewDraft?.expanded?.anchor ?? "", "userNotesExpanded": model.userNotesExpanded,
            "notesView": UserDefaults.standard.string(forKey: AppSettings.notesViewKey) ?? "list",
            "folderRules": model.folderRules.map { ["folder": model.folderName($0.folderId), "folderId": $0.folderId, "keywords": $0.keywords, "people": $0.people,
                                                    "templateId": $0.templateId ?? ""] as [String: Any] },
            "confirmRemovePerson": model.confirmRemovePerson ?? -1,
            "confirmDeleteFolder": model.folderName(model.confirmDeleteFolder),
            "renameTarget": model.renameTarget?.id ?? "",
            "editingNoteItem": model.editingNoteItem.map { "\($0)" } ?? "",
            "noteItemEdit": model.noteItemEdit.map { "\($0.meetingId) \($0.ref)" } ?? "",   // 不管現在看的是哪一頁
            "noteItemDraft": model.noteItemEdit == nil ? "" : model.noteItemDraft,
            "noteItemBox": ["shown": model.noteItemBoxes.isShown, "focused": model.noteItemBoxes.isFocused],
            "lostNoteDraft": model.lostNoteDraft?.text ?? "", "lostNotePersonPage": model.lostNoteDraft?.personPage ?? -1,
            "askDraft": model.askDraft(model.selection ?? 0), "askAllDraft": model.askDraft(0),
            "sidebarCollapsed": model.sidebarCollapsed.sorted(), "sidebarExpanded": model.sidebarExpanded.sorted(),
            "sidebarOrder": model.sidebarFolderItems.map(\.key), "showImportSheet": model.showImportSheet,
            "floatingMenu": FloatingMenuController.shared.debugTitles, "floatingMenuState": FloatingMenuController.shared.debugState,
            "floatingMenuWindow": FloatingMenuController.shared.debugWindowNumber, "floatingMenuLayout": FloatingMenuController.shared.debugLayout,
            "list": ["sort": model.meetingSort.rawValue, "group": model.effectiveGrouping.rawValue,
                     "filter": ["review": model.meetingFilter.needsReview, "mine": model.meetingFilter.myActionItems,
                                "person": model.meetingFilter.personId ?? -1, "template": model.meetingFilter.templateId ?? ""] as [String: Any],
                     "filterSummary": model.filterSummary, "myName": model.myName ?? "",
                     "ids": model.filteredMeetings.map(\.id),
                     "groups": model.meetingGroups.map { ["title": $0.title, "count": $0.rows.count] as [String: Any] }] as [String: Any],
            // 本地 MCP（design §44.6）：開關、啟動檔
            "mcp": ["enabled": AppSettings.mcpEnabled, "launcher": MCPSetup.launcherURL.path,
                    "launcherExists": FileManager.default.fileExists(atPath: MCPSetup.launcherURL.path)] as [String: Any],
            // 播放條上的議題帶（design §43.3）：選取中的會議，長度同播放條
            "topicRanges": model.detail.flatMap { d in
                d.notes.map { MindMap.topicRanges(notes: $0, duration: max(model.player.duration, Double(d.meeting.durationSeconds ?? 0)),
                                                  untitled: MindMap.topicLabel(.interface)) }
            }.map { $0.map { ["branch": $0.branch, "title": $0.title, "start": $0.start, "end": $0.end] } } ?? [],
            "topicHover": model.debugTopicHover ?? -1,   // 當成滑過的議題帶那一段（design §87），沒有是 -1
            // 會議的參考文件（design §39.7）：選取中的會議
            "documents": (model.detail?.documents ?? []).map { d -> [String: Any] in
                let use = model.detail?.documentUse[d.id ?? 0]
                return ["id": d.id ?? 0, "name": d.name, "kind": d.kind, "file": d.file, "pages": d.pageTexts.count, "ocr": d.ocr,
                        "chars": d.pageTexts.reduce(0) { $0 + $1.count },
                        "includedPages": use?.includedPages ?? 0, "truncated": use?.truncated ?? false]
            },
            "readingDocuments": Dictionary(uniqueKeysWithValues: model.readingDocuments.map { (String($0.key), $0.value) }),
            "documentsChanged": model.documentsChanged.sorted(),
            // 會議中的畫面（design §83.8）：選取中的會議
            "screens": (model.detail?.screens ?? []).map { s -> [String: Any] in
                ["id": s.id ?? 0, "at": s.at ?? 0, "file": s.file, "reading": model.readingScreens.contains(s.id ?? 0),
                 "chars": s.screenText.count, "text": String(s.screenText.prefix(80)),
                 "exists": FileManager.default.fileExists(atPath: s.fileURL.path)]
            },
            "screensChanged": model.screensChanged.sorted(),
            "screenshotProblem": model.screenshotProblem.map { "\($0)" } ?? "",
            "screenPreview": model.screenPreview?.lastPathComponent ?? "",
            "movingScreen": model.movingScreen ?? 0,
            "screenshotHotKey": GlobalHotKey.shared.isRegistered(.screenshot),
            // 選中的會議：說話者的名字、來源、建議、最像的幾位認識的人（R33，「自動」名字的選單）
            "speakers": (model.detail?.speakers ?? [:]).keys.sorted().map { idx -> [String: Any] in
                ["idx": idx, "name": model.detail?.speakers[idx] ?? "", "source": model.detail?.speakerSources[idx] ?? "",
                 "suggestion": model.detail?.speakerSuggestions[idx]?.name ?? "", "candidates": model.detail?.speakerCandidates[idx] ?? []]
            },
            "glossary": model.glossary.map(\.term),
            "glossarySuggestions": model.glossarySuggestions.map { ["term": $0.term, "source": $0.sourceLabel] },
            "glossarySelection": model.glossary.filter { model.glossarySelection.contains($0.id ?? -1) }.map(\.term),
            "glossaryFind": model.glossaryQuery,
            "glossaryFindHint": model.glossaryFindHint(model.glossaryQuery) ?? "",
            "environment": model.environment.items.map { ["id": $0.id, "name": $0.name, "ok": $0.ok, "detail": $0.detail] },
            "meetings": model.meetings.map { ["id": $0.id, "title": $0.meeting.displayTitle, "date": $0.meeting.meetingDate,
                                               "status": model.status($0).label, "audio": $0.meeting.audioFile,
                                               "template": $0.meeting.templateId, "folder": model.folderName($0.meeting.folderId), "folderId": $0.meeting.folderId.map { $0 as Any } ?? NSNull()] },
            "queuedCount": model.queuedCount,
            "transcribeQueue": model.transcribeQueue,
            "glossaryGroups": model.glossaryGroups.map { group in
                ["id": group.id ?? 0, "name": group.name, "terms": model.glossaryMemberships.values.count { $0.contains(group.id ?? 0) }] as [String: Any]
            },
            "filteredCount": model.filteredMeetings.count,
            "menuBarSymbol": model.menuBarSymbol,
            "micStatus": AVCaptureDevice.authorizationStatus(for: .audio).rawValue,
            "openMainWindowReady": model.openMainWindow != nil,
            "detailMeeting": model.detail?.meeting.id ?? -1,
            "applyingEdit": model.applyingEdit ?? -1,
            "editingMeeting": model.editingMeeting ?? -1,
            "editor": MeetingEditor.debugCurrent.map { e -> [String: Any] in
                ["start": e.start, "end": e.end, "deleted": e.deleted.map { [$0.lowerBound, $0.upperBound] }, "cut": e.cut ?? -1,
                 "playhead": e.playhead, "zoom": e.zoom, "total": e.total, "isPlaying": e.isPlaying, "hasChanges": e.hasChanges,
                 "planDuration": e.plan.duration, "preview": e.debugPreview, "pieces": e.plan.pieces.map { [$0.meetingId, $0.start, $0.end] as [Any] }]
            } ?? [:],
            "meetingEdit": model.detail.flatMap { try? model.db.editRecord($0.meeting.id!) }.map { r -> [String: Any] in
                ["audioFile": r.audioFile, "daysLeft": r.daysLeft(), "splitInto": r.splitIds, "mergedFrom": r.mergedIds, "editedAt": r.editedAt]
            } ?? [:],
            // 側欄的表格（拖曳，design §77）：直直往上下拖會不會開始拖曳
            "sidebarTables": NSApp.windows.filter { $0.identifier?.rawValue == "main" }.flatMap { window -> [[String: Any]] in
                func tables(_ view: NSView) -> [NSTableView] { (view as? NSTableView).map { [$0] } ?? view.subviews.flatMap(tables) }
                return window.contentView.map(tables)?.map {
                    ["class": String(describing: type(of: $0)), "verticalMotionCanBeginDrag": $0.verticalMotionCanBeginDrag,
                     "allowsMultipleSelection": $0.allowsMultipleSelection, "rows": $0.numberOfRows]
                } ?? []
            },
            "running": model.runner.running.map { lane, r in
                ["lane": lane.rawValue, "job": r.job.id ?? 0, "kind": r.job.kind.rawValue, "stage": r.stage, "progress": r.progress ?? -1,
                 "remaining": r.remaining ?? -1, "server": r.server.map { ["text": $0.text, "waiting": $0.waiting, "queued": $0.queued] } as Any] },
            "enterprise": EnterpriseServer.shared.debugState,
            // 找到的 claude、codex、agy：使用者自己裝的，或桌面版附的（design §37.4）
            "tools": ["claude": Paths.locateTool("claude").map { ["path": $0.url.path, "desktopApp": $0.desktopApp ?? ""] } as Any,
                      "codex": Paths.locateTool("codex").map { ["path": $0.url.path, "desktopApp": $0.desktopApp ?? "",
                                                                "extraPath": $0.extraPath] } as Any,
                      "agy": Paths.findTool("agy")?.path as Any,
                      "grok": Paths.findTool("grok")?.path as Any,
                      "claudeDesktop": DesktopApps.hasClaude],
            "transcriptionEngine": AppSettings.transcriptionEngine,
            "textSize": TextSize.level,   // 會議內容的文字大小（design §38.5）
            // 即時逐字稿翻譯（design §106.4）
            "liveTranslation": { () -> [String: Any] in
                let t = model.liveTranslator
                let status: String = switch t.status {
                case .unavailable: "unavailable"
                case .needsDownload: "needsDownload"
                case .ready: "ready"
                case .failed(let reason): "failed: \(reason)"
                }
                return ["enabled": AppSettings.liveTranslation, "status": status, "translated": t.translations.count, "pending": t.pendingCount,
                        "available": LiveTranslator.pair(for: model.recorder.language) != nil, "volatile": t.volatile?.text ?? "",
                        "asked": AppSettings.liveTranslationAsked, "display": AppSettings.translationDisplay.rawValue,
                        "offer": !AppSettings.liveTranslationAsked && model.recorder.isRecording && LiveTranslator.pair(for: model.recorder.language) != nil && t.status != .unavailable]
            }(),
            // 麥克風暫停的時段、⌃⌥⌘M（design §90.2）：end 是 -1 表示還沒繼續
            "micPauses": { () -> [String: Any] in
                let live: [[Double]] = model.recorder.micPauses.map { [$0.start, $0.end ?? -1] }
                let detail: [[Double]] = (model.detail?.micPauses ?? []).map { [$0.start, $0.end ?? -1] }
                return ["live": live, "detail": detail, "hotkey": GlobalHotKey.shared.isRegistered(.mic)]
            }(),
            // 字幕視窗（design §106.5、§106.8）
            "subtitle": ["visible": SubtitlePanel.shared.isVisible, "modelVisible": model.subtitlesVisible,
                         "frame": SubtitlePanel.shared.frame.map { [$0.minX, $0.minY, $0.width, $0.height] } ?? [],
                         "lines": SubtitleLine.lines(model).map { ["primary": $0.primary, "secondary": $0.secondary ?? "", "volatile": $0.volatile] as [String: Any] },
                         "hotkey": GlobalHotKey.shared.isRegistered(.subtitle)],
            // 會議頁逐字稿的翻譯（design §106.8）
            "transcriptTranslation": { () -> [String: Any] in
                let t = model.transcriptTranslation
                let status: String = switch t.status {
                case .unavailable: "unavailable"
                case .needsDownload: "needsDownload"
                case .ready: "ready"
                case .failed(let reason): "failed: \(reason)"
                }
                return ["meetingId": t.meetingId ?? -1, "done": t.done, "total": t.total, "status": status, "cached": t.texts.count,
                        "downloading": t.downloadConfiguration != nil]
            }(),
            // 提醒事項（design §52.2）：假的列表裡的每一項、目前這場會議的狀態
            "reminders": FakeReminders.shared.entries.map { entry -> [String: Any] in
                ["title": entry.item.title, "notes": entry.item.notes, "url": entry.item.url.absoluteString, "completed": entry.completed,
                 "due": entry.item.due.map { "\($0.year ?? 0)-\($0.month ?? 0)-\($0.day ?? 0)" } ?? ""]
            },
            "reminderStatus": model.reminderStatus,
            "island": RecordingIsland.shared.debugInfo,   // 錄音島（design §57.3）
            "liveActivity": Self.liveActivityInfo,   // 系統的即時動態（design §57.5）
            // 人物頁（design §60.2）
            "sidebarMode": model.sidebarMode.rawValue, "selectedPerson": model.selectedPerson ?? -1,
            "peopleOverview": model.peopleOverview.map { ["id": $0.id, "name": $0.name, "meetings": $0.meetingCount,
                                                          "last": $0.lastMeetingDate ?? "", "me": $0.isMe] },
            // 我的聲音（design §56.3）
            "selfPerson": ((try? model.db.enrollment()) ?? nil).map { ["id": $0.personId, "name": $0.name, "createdAt": $0.createdAt] } as Any,
            "remindersAccess": Reminders.store.access.rawValue,
            "player": ["loaded": model.player.isLoaded, "playing": model.player.isPlaying, "anchor": model.player.anchor ?? "",
                       "time": model.player.currentTime, "duration": model.player.duration, "rate": model.player.rate,
                       "mixing": model.player.isMixing,
                       "mix": ChannelMix.stats.withLock { ["frames": $0.frames, "sourcePeaks": $0.sourcePeaks, "mixedPeak": $0.mixedPeak] }],
            "recorder": ["recording": model.recorder.isRecording, "paused": model.recorder.isPaused, "micPaused": model.recorder.micPaused,
                         "meetingId": model.recorder.meetingId ?? -1, "elapsed": model.recorder.elapsed,
                         "micLevel": model.recorder.micLevel, "systemLevel": model.recorder.systemLevel,
                         "liveLines": model.recorder.liveLines.count, "volatile": model.recorder.volatileText,
                         "liveStatus": model.recorder.liveStatus, "permissionDenied": model.recorder.permissionDenied,
                         "levelCheck": model.recorder.levelCheck,   // 收音提醒（design §26.1）
                         "permissionRestarts": model.recorder.permissionRestarts,   // 允許了權限而重新接上電腦聲音（design §51.1）
                         "systemSilent": model.recorder.systemSilent,
                         "idle": model.recorder.idleInfo,   // 忘了停止錄音（design §35）
                         "stopTimer": model.recorder.stopTimerInfo,   // 定時停止（design §84）
                         "failure": model.recorder.failureMessage ?? "", "language": model.recorder.language.rawValue,
                         "languageSwitch": model.recorder.languageSwitch.map { "\($0.from.rawValue)→\($0.to.rawValue)" } ?? "",
                         "deviceWarning": model.recorder.deviceWarning ?? "",
                         "restarts": model.recorder.restartInfo,   // 重新連接的節奏（design §50.4）
                         "capture": model.recorder.captureInfo,   // 各聲道實際的取樣速度、電腦聲音的格式（design §50.4）
                         // 麥克風（design §38.7）
                         "micDevice": model.recorder.micDevice.map { ["name": $0.name, "uid": $0.uid, "bluetooth": $0.isBluetooth] } as Any,
                         "micHint": model.recorder.micHint.map { ["text": $0.text, "builtIn": $0.builtIn?.name ?? ""] } as Any,
                         // 錄音中提問（design §129.3）：右欄的分頁、問答、捲到哪一句、不能問的原因
                         "sideTab": model.recordingSideTab.rawValue,
                         "sideWidth": RecordingSideWidth.clamped(UserDefaults.standard.object(forKey: AppSettings.recordingSideWidthKey) as? Double ?? RecordingSideWidth.standard,
                                                                 available: RecordingSideWidth.lastAvailable),
                         "columnsWidth": RecordingSideWidth.lastAvailable,
                         "liveQuestions": liveQuestionsInfo(model),
                         "liveJump": model.liveJump.flatMap { jump in model.recorder.liveLines.first { $0.id == jump.line }?.start } ?? -1,
                         "liveAskReason": model.liveAskUnavailableReason ?? ""],
            "microphones": ["inputs": MicrophoneMonitor.shared.inputs.map { ["name": $0.name, "uid": $0.uid, "bluetooth": $0.isBluetooth,
                                                                            "builtIn": $0.isBuiltIn] },
                            "default": MicrophoneMonitor.shared.defaultInput?.uid ?? "", "setting": AppSettings.inputDeviceUID],
            "languages": ["defaultMeeting": AppSettings.defaultMeetingLanguage.rawValue, "interface": MeetingLanguage.interface.rawValue,
                          "interfaceScript": MeetingLanguage.interfaceCode, "chineseScript": AppSettings.chineseScript,
                          "preferred": Locale.preferredLanguages.first ?? ""],
            "models": ["breeze": "\(model.models.state)", "japanese": "\(model.models.state(.japanese))",
                       "qwen": "\(model.models.combinedState(.qwen))",
                       "languageDetection": "\(model.models.state(.languageDetection))", "diarizer": "\(model.models.diarizerState)",
                       "nemotron": "\(model.models.nemotronState)",
                       "source": AppSettings.modelSource.rawValue, "connectivityFailed": model.models.connectivityFailed,
                       "diarizerFilesComplete": DiarizerFiles.isComplete()],
            "exportMeeting": model.exportMeetingId as Any,
            "search": ["query": model.searchQuery, "searched": model.searchedQuery, "rebuilding": model.rebuildingSearch, "results": model.searchResults.map { ["meeting": $0.meetingId, "kind": $0.kind.rawValue, "ref": $0.ref, "snippet": $0.snippet] }],
            "trash": model.trash.map { $0.id },
            "dialogs": AppDialog.openIds,   // 開著的拾音樣式彈窗（R160.1）
            "pendingDialogs": AppDialog.pendingIds,   // 等主視窗出現才打開的
            "renamingSpeaker": model.renamingSpeaker ?? -1,
            "templates": model.templates.map { $0.id },
            "folders": model.folders.map { ["name": $0.name, "count": $0.count, "id": $0.id, "shared": model.folderSharing($0.id),
                                             "sharedOthers": model.folderRecord($0.id)?.sharedOthers ?? 0,
                                             "parent": model.folderTree.parent($0.id) ?? NSNull(), "path": model.folderPathText($0.id)] },
            "folderFilter": model.folderName(model.folderFilter),
            "update": ["state": model.updater.state.label, "prompt": model.updater.prompt?.manifest.version ?? "",
                       "promptKind": { switch model.updater.prompt { case .available: "available"; case .ready: "ready"; case nil: "" } }(),
                       "ready": { if case .ready = model.updater.state { true } else { false } }(),
                       "foreground": model.updater.download?.foreground ?? false,
                       "received": model.updater.progress?.received ?? -1, "total": model.updater.progress?.total ?? -1,
                       "progressText": model.updater.progress?.text ?? "",
                       "version": Updater.currentVersion, "feed": Updater.feedURLString],
            "hotkey": ["registered": GlobalHotKey.shared.isRegistered(.record), "bookmarkRegistered": GlobalHotKey.shared.isRegistered(.bookmark),
                       "conflicts": GlobalHotKey.shared.conflicts(recording: model.recorder.isRecording).map(\.display)],
            "notifications": model.notifier.recent,
            "notificationSounds": model.notifier.sounds,
            "filteredIds": model.filteredMeetings.map(\.id),
            "highlightSegment": model.highlightSegment ?? -1,
            // 逐字稿選了哪幾句（design §151）、測試版攔下來的拷貝（-debugCaptureClipboard YES）
            "sentences": ["on": SentencePicker.debugCurrent?.selection.isOn ?? false, "ids": SentencePicker.debugCurrent?.selection.ids.sorted() ?? []],
            "copied": model.debugClipboard ?? "", "wordPlay": model.debugWordPlay,
            "errorMessage": model.errorMessage ?? "",
            "noticeMessage": model.noticeMessage ?? "",
            "helperResult": model.helperResult.map { ["meetingId": $0.meetingId, "text": $0.text] } as Any,
            "reviewFinished": model.reviewFinished.sorted(),
            // 版本紀錄（design §89）：選取中的會議，目前的在最前面；viewingNotesVersion 是正在看的那一版（-1 是目前的）
            "notesHistory": model.selection.flatMap { try? model.db.notesHistory($0) }.map { $0.map { e -> [String: Any] in
                ["versionId": e.versionId ?? -1, "templateId": e.templateId ?? "", "label": model.notesVersionLabel(e),
                 "time": e.time ?? "", "title": e.notes.title]
            } } ?? [],
            "viewingNotesVersion": model.viewingNotes?.versionId ?? -1,   // 紀錄頂部可以顯示「待確認都處理完了」的會議（design §88）
            // 在 Dock 顯示拾音（design §113）：policy 0 是 regular（Dock 有圖示）、1 是 accessory
            "dockIcon": ["policy": NSApp.activationPolicy().rawValue, "openWindow": DockIcon.hasOpenWindow, "setting": AppSettings.showDockIcon],
            // 正在用麥克風的別的 app（design §45.2；MeetingDetector 讀 Core Audio 的程序物件）
            "microphoneUser": model.meetingDetector.microphoneUser()?.name ?? "",
            // 提問分頁上列著的問答是哪幾場的（整個 app 只有一份，換會議時不能被別場的回答蓋掉）
            "meetingQuestions": model.meetingQuestions.map { ["meeting": $0.meetingId ?? -1, "question": $0.question] },
            // 視窗的最小尺寸（SwiftUI 依內容算的）：錄音中卡住的調查用；sharing 是分享畫面時藏不藏（0 none、1 readOnly，design §53）
            "windows": NSApp.windows.map { ["id": $0.identifier?.rawValue ?? "", "title": $0.title, "visible": $0.isVisible,
                                            "minWidth": $0.contentMinSize.width, "minHeight": $0.contentMinSize.height,
                                            "minSizeW": $0.minSize.width, "minSizeH": $0.minSize.height,
                                            "width": $0.frame.width, "height": $0.frame.height,
                                            "number": $0.windowNumber, "sharing": $0.sharingType.rawValue,
                                            "class": String(describing: type(of: $0)), "panel": $0 is NSPanel, "titled": $0.styleMask.contains(.titled),
                                            "miniaturized": $0.isMiniaturized,
                                            // 最大尺寸可能是無限大（錄音島），JSON 寫不進去會當掉：寫 -1
                                            "resizable": $0.styleMask.contains(.resizable), "maxW": finite($0.maxSize.width), "maxH": finite($0.maxSize.height),
                                            "contentMaxW": finite($0.contentMaxSize.width), "contentMaxH": finite($0.contentMaxSize.height)] },
        ]
        if let status = model.detailStatus { out["detailStatus"] = status.label }
        if let detail = model.detail {
            out["transcribedWith"] = detail.meeting.transcribedWith
            out["canUpgradeTranscript"] = model.canUpgradeTranscript(detail.meeting)   // design §21.17
            out["minSpeakers"] = detail.meeting.minSpeakers ?? 0   // design §23
            out["showRediarizeSheet"] = model.showRediarizeSheet
            out["speakerCheck"] = detail.meeting.speakerCheck ?? -1   // design §24.6
            out["showsSpeakerHint"] = detail.showsSpeakerHint
            out["speakerUndo"] = (try? model.db.speakerUndoLabel(detail.meeting.id!)) ?? ""
            out["manualSegments"] = detail.segments.filter(\.speakerManual).count
        }
        return out
    }

    /// 提示文字是 placeholder 的輸入框（依畫面上的順序）
    private static func textField(placeholder: String, index: Int) -> NSTextField? {
        var found: [NSTextField] = []
        func walk(_ view: NSView) {
            if let field = view as? NSTextField, field.isEditable,
               field.placeholderString == placeholder || field.placeholderAttributedString?.string == placeholder {
                found.append(field)
            }
            view.subviews.forEach(walk)
        }
        for window in NSApp.windows where window.isVisible { window.contentView.map(walk) }
        return found.indices.contains(index) ? found[index] : nil
    }

    /// state 的 liveActivity（design §57.5）：舊的 SDK 建的、27.3 以前的系統是 supported false
    private static var liveActivityInfo: [String: Any] {
        #if SHIYIN_LIVE_ACTIVITY
        if #available(macOS 27.3, *) { return LiveActivityController.shared.debugInfo.merging(["supported": true]) { a, _ in a } }
        #endif
        return ["supported": false]
    }

    /// 所有看得到的視窗裡，標籤或標題等於 label 的按鈕（依元件樹的順序）
    private static func accessibilityButtons(label: String) -> [NSAccessibilityProtocol] {
        var found: [NSAccessibilityProtocol] = []
        func walk(_ element: NSAccessibilityProtocol, depth: Int) {
            guard depth < 80 else { return }
            if element.accessibilityRole() == .button,
               element.accessibilityLabel() == label || element.accessibilityTitle() == label {
                found.append(element)
            }
            for child in element.accessibilityChildren() ?? [] {
                if let child = child as? NSAccessibilityProtocol { walk(child, depth: depth + 1) }
            }
        }
        for window in NSApp.windows where window.isVisible { walk(window, depth: 0) }
        return found
    }

    /// 主視窗裡可以編輯的 NSTextView（筆記分頁、錄音畫面的筆記輸入框）
    private static func notesTextView() -> NSTextView? {
        func find(_ view: NSView) -> NSTextView? {
            if let textView = view as? NSTextView, textView.isEditable, !textView.isFieldEditor { return textView }
            for subview in view.subviews { if let found = find(subview) { return found } }
            return nil
        }
        return NSApp.windows.lazy.filter(\.isVisible).compactMap { $0.contentView.flatMap(find) }.first
    }

    /// 下一個開始追蹤的選單（右鍵選單、「⋯」）：項目寫到 path（子選單展開成「父 ▸ 子」），然後關掉，不留在使用者畫面上
    private static var menuObserver: NSObjectProtocol?
    private static var eventMonitor: Any?
    private static var eventLogPath: String?
    private static let eventLogStart = ProcessInfo.processInfo.systemUptime

    /// eventlog 開著時寫一行（拖曳開始了沒這類，事件以外的東西也寫進同一份）
    static func note(_ text: String) {
        guard let path = eventLogPath else { return }
        let line = String(format: "%.3f ", ProcessInfo.processInfo.systemUptime - eventLogStart) + text + "\n"
        if let handle = FileHandle(forWritingAtPath: path) { handle.seekToEndOfFile(); handle.write(Data(line.utf8)); try? handle.close() }
    }
    /// keep：選單留著幾秒再關（給外面截圖）
    /// 接下來打開的選單（右鍵、「⋯」）直接選標題是 title 的那一項（子選單用「移到資料夾 ▸ 客戶」），等於使用者點了它
    private static func pickNextMenu(_ title: String) {
        if let menuObserver { NotificationCenter.default.removeObserver(menuObserver) }
        menuObserver = NotificationCenter.default.addObserver(forName: NSMenu.didBeginTrackingNotification, object: nil, queue: nil) { note in
            guard let menu = note.object as? NSMenu, menu.supermenu == nil, menu != NSApp.mainMenu else { return }
            if let observer = menuObserver { NotificationCenter.default.removeObserver(observer); menuObserver = nil }
            nonisolated(unsafe) let tracked = menu
            RunLoop.main.perform(inModes: [.common]) {
                MainActor.assumeIsolated {
                    tracked.update()
                    var current: NSMenu? = tracked
                    let path = title.components(separatedBy: " ▸ ")
                    for (i, part) in path.enumerated() {
                        guard let m = current, let index = m.items.firstIndex(where: { $0.title == part }) else { break }
                        if i == path.count - 1 {
                            tracked.cancelTracking()
                            m.performActionForItem(at: index)
                        } else {
                            m.items[index].submenu?.update()
                            current = m.items[index].submenu
                        }
                    }
                    tracked.cancelTracking()
                }
            }
        }
    }

    private static func captureNextMenu(to path: String, keep: Double = 0) {
        if let menuObserver { NotificationCenter.default.removeObserver(menuObserver) }
        menuObserver = NotificationCenter.default.addObserver(forName: NSMenu.didBeginTrackingNotification, object: nil, queue: nil) { note in
            guard let menu = note.object as? NSMenu, menu.supermenu == nil, menu != NSApp.mainMenu else { return }
            if let observer = menuObserver { NotificationCenter.default.removeObserver(observer); menuObserver = nil }
            func titles(_ m: NSMenu, _ prefix: String) -> [String] {
                m.items.flatMap { item -> [String] in
                    let hidden = item.isHidden ? "（隱藏）" : ""
                    if item.isSeparatorItem { return [prefix + "——" + hidden] }
                    let header = item.isSectionHeader ? "【段落】" : ""
                    let line = prefix + header + item.title + (item.isEnabled ? "" : "（停用）") + (item.state == .on ? "（✓）" : "") + hidden
                    return [line] + (item.submenu.map { titles($0, prefix + item.title + " ▸ ") } ?? [])
                }
            }
            // SwiftUI 的選單內容在開始追蹤時才補齊，等一下再讀（選單追蹤時主執行緒在 event tracking 模式，要排在 common）
            nonisolated(unsafe) let tracked = menu
            RunLoop.main.perform(inModes: [.common]) {
                MainActor.assumeIsolated {
                    tracked.update()
                    write(["items": titles(tracked, "")], to: path)
                    if keep > 0 {
                        let timer = Timer(timeInterval: keep, repeats: false) { _ in MainActor.assumeIsolated { tracked.cancelTracking() } }
                        RunLoop.main.add(timer, forMode: .common)
                    } else {
                        tracked.cancelTracking()
                    }
                }
            }
        }
    }

    /// 無限大、NaN 寫成 -1（JSONSerialization 遇到會丟 Objective-C 例外，整個 app 當掉）
    private static func finite(_ x: CGFloat) -> CGFloat { x.isFinite ? x : -1 }

    /// state 的 recorder.liveQuestions（design §129.3）：題數、狀態（none／answering／answered）、最後一題
    private static func liveQuestionsInfo(_ model: AppModel) -> [String: Any] {
        let list = model.liveQuestions
        let answering = if case .live = model.asking { true } else { false }
        var info: [String: Any] = ["count": list.count, "status": answering ? "answering" : list.isEmpty ? "none" : "answered"]
        if let last = list.last {
            let answer = last.decoded
            info["last"] = ["question": last.question, "found": answer?.found ?? false, "answer": answer?.answer ?? "",
                            "citations": answer?.citations.map(\.time) ?? []] as [String: Any]
        }
        return info
    }

    /// sharedfolder state：資料夾（共用的狀態、同事放的場數）、上一次 GET shared、開著的視窗和說明、通知
    /// folderstate（R153、design §128.5）：每個資料夾的 id、名稱、上層、完整路徑、層、子樹高度、場數（直接放的、含子資料夾的）、
    /// 展開了沒、「⋯」選單的項目；側欄「資料夾」那一段看得到的行（全形空白縮排）、選到的會議的選單、依資料夾分組的組、
    /// 只看資料夾時列表的會議、開著的確認、說明
    private static func folderState(_ model: AppModel) -> [String: Any] {
        let tree = model.folderTree
        func total(_ id: Int64) -> Int {
            let scope = tree.subtree(id)
            return model.meetings.filter { $0.meeting.folderId.map(scope.contains) == true }.count
        }
        let lines = model.sidebarFolderLines.flatMap { line -> [String] in
            switch line {
            case .folder(let item):
                let expanded = model.isRowExpanded(item.key)
                return [MenuEntry.indented((expanded ? "▾ " : "▸ ") + item.name, item.depth)]
            case .peek(let folderId, let depth):
                let rows = model.peekRows(folderId: folderId), total = model.folderTotal(folderId)
                let showAll = total > min(rows.count, 5) ? [MenuEntry.indented("顯示全部 \(total) 場", depth + 1)] : []   // l10n-skip
                if rows.isEmpty { return tree.hasChildren(folderId) ? showAll : [MenuEntry.indented("（沒有會議）", depth + 1)] }   // l10n-skip
                return rows.prefix(5).map { MenuEntry.indented("· " + $0.meeting.displayTitle, depth + 1) } + showAll
            }
        }
        return [
            "folders": tree.sortedByPath().compactMap { id -> [String: Any]? in
                guard let f = tree.folder(id) else { return nil }
                return ["id": id, "name": f.name, "parent": tree.parent(id) ?? NSNull(), "path": tree.pathText(id), "depth": tree.depth(id),
                        "height": tree.height(id), "shared": f.shared, "cloudId": f.cloudId ?? "",
                        "count": model.meetings.filter { $0.meeting.folderId == id }.count, "total": total(id),
                        "expanded": model.isRowExpanded(AppModel.folderKey(id)), "canAddSubfolder": model.canAddSubfolder(id),
                        "canShare": model.canShareFolder(id), "menu": MenuEntry.debugTitles(model.folderMenu(id))]
            },
            "sidebar": lines,
            "sidebarOrder": model.sidebarFolderItems.map(\.key),
            "selection": model.selection ?? NSNull(),
            "meetingMenu": model.selection.map { MenuEntry.debugTitles(model.meetingMenu([$0])) } ?? [],
            "grouping": model.effectiveGrouping.rawValue,
            "groups": model.meetingGroups.map { ["id": $0.id, "title": $0.title, "rows": $0.rows.map(\.id)] as [String: Any] },
            "folderFilter": model.folderFilter ?? NSNull(),
            "folderFilterPath": model.folderPathText(model.folderFilter),
            "filtered": model.filteredMeetings.map(\.id),
            "meetings": model.meetings.map { ["id": $0.id, "title": $0.meeting.displayTitle, "folderId": $0.meeting.folderId ?? NSNull(),
                                              "folderPath": model.folderPathText($0.meeting.folderId)] as [String: Any] },
            "rename": model.renameTarget.map { "\($0)" } ?? "",
            "confirmation": model.activeConfirmation.map { ["title": $0.title, "message": $0.message] } ?? [:],
            "noticeMessage": model.noticeMessage ?? "",
            "errorMessage": model.errorMessage ?? "",
        ]
    }

    private static func sharedFolderState(_ model: AppModel) -> [String: Any] {
        let cloud = CloudRecords.server
        return [
            "canShare": model.canShareFolders,
            "cloudEnabled": cloud.enabled,
            "folders": model.folderList.map { f -> [String: Any] in
                ["id": f.id ?? -1, "name": f.name, "cloudId": f.cloudId ?? "", "shared": f.shared, "sharedOthers": f.sharedOthers,
                 "meetings": model.meetings.filter { $0.meeting.folderId == f.id }.map(\.meeting.displayTitle),
                 "web": model.sharedFolderWebURL(f.id)?.absoluteString ?? ""]
            },
            "remote": cloud.sharedFolders.values.map { r -> [String: Any] in
                ["id": r.id, "name": r.name, "owner": r.isOwner, "ownerEmail": r.owner.email, "members": r.members.map(\.email),
                 "mine": r.mine, "others": r.others, "webUrl": r.webPath]
            },
            "sharing": model.sharingFolder.map { model.folderName($0.id) } ?? "",
            "movePrompt": model.sharedMovePrompt.map { ["ids": $0.ids, "folder": model.folderName($0.folderId)] } ?? [:],
            "cloudEnablePrompt": model.cloudEnablePrompt != nil,
            "confirmation": model.activeConfirmation.map { ["title": $0.title, "message": $0.message] } ?? [:],
            "phase": "\(cloud.phase)",
            "status": "\(EnterpriseServer.shared.status)",
            "notifications": model.notifier.recent,
            "notificationSounds": model.notifier.sounds,
            "noticeMessage": model.noticeMessage ?? "",
            "errorMessage": model.errorMessage ?? "",
        ]
    }

    static func write(_ object: [String: Any], to path: String) {
        guard JSONSerialization.isValidJSONObject(object),
              let data = try? JSONSerialization.data(withJSONObject: object, options: [.prettyPrinted, .sortedKeys]) else { return }
        try? data.write(to: URL(fileURLWithPath: path))
    }

    /// correct-eval <transcribe-eval 的輸出.json> <設定.json> <輸出.json>：用目前的整理工具跑逐字稿校正，
    /// 輸出「全部接受」之後的逐字稿和所有建議（design §17.4），格式跟 transcribe-eval 一樣，可以直接評分。
    /// 設定：{"language": "zh", "glossary": [...], "title": "…", "participants": [...]}
    private static func correctEval(input: String, options: String, output: String) {
        Task { @MainActor in
            let started = Date()
            var result: [String: Any] = ["input": input]
            do {
                guard let source = try JSONSerialization.jsonObject(with: Data(contentsOf: URL(fileURLWithPath: input))) as? [String: Any],
                      var segments = source["segments"] as? [[String: Any]],
                      let settings = try JSONSerialization.jsonObject(with: Data(contentsOf: URL(fileURLWithPath: options))) as? [String: Any]
                else { throw LLMError.badOutput("bad input") }
                let language = MeetingLanguage(rawValue: settings["language"] as? String ?? "zh") ?? .zh
                let speakerName = { (s: [String: Any]) -> String? in
                    (s["speaker"] as? Int).map { language.defaultSpeaker($0) }
                }
                let context = TranscriptCorrection.Context(
                    language: language,
                    title: settings["title"] as? String ?? "", participants: settings["participants"] as? [String] ?? [],
                    speakerNames: [], glossary: settings["glossary"] as? [String] ?? [],
                    segments: segments.map { ($0["text"] as? String ?? "", speakerName($0)) })
                let suggestions = try await TranscriptCorrection.suggest(context, provider: AppSettings.provider, model: AppSettings.model,
                                                                         onStart: { _ in }, onProgress: { _ in })
                for s in suggestions {
                    if let text = segments[s.segment]["text"] as? String, let fixed = TranscriptCorrection.apply(s, to: text) {
                        segments[s.segment]["text"] = fixed
                    }
                }
                result["segments"] = segments
                result["duration"] = source["duration"]
                result["options"] = source["options"]
                result["suggestions"] = suggestions.map { ["segment": $0.segment, "original": $0.original,
                                                           "suggestion": $0.suggestion, "reason": $0.reason] }
            } catch {
                result["error"] = error.localizedDescription
            }
            result["elapsed"] = Date().timeIntervalSince(started)
            write(result, to: output + ".tmp")
            try? FileManager.default.removeItem(atPath: output)
            try? FileManager.default.moveItem(atPath: output + ".tmp", toPath: output)
        }
    }

    /// segment-embed <錄音> <時段.json：[[開始, 結束], …]> <輸出.json>：每一段帶著前後文（10 秒的窗、遮罩只標這一段）
    /// 用 FluidAudio 的 wespeaker_v2 算聲紋，給短句的實驗離線比對（design §6.3.2）。模型放在快取資料夾，不放進拾音的模型資料夾
    private static func segmentEmbed(audio: String, spans: String, output: String, batched: Int? = nil) {
        Task { @MainActor in
            let started = Date()
            var result: [String: Any] = ["audio": audio]
            do {
                let samples = try await AudioDecoder.decode(URL(fileURLWithPath: audio))
                let list = (try JSONSerialization.jsonObject(with: Data(contentsOf: URL(fileURLWithPath: spans))) as? [[Double]]) ?? []
                // batched：用 app 的做法（SpeakerRecheck，一次三句），跟 FluidAudio 的 extractor 比
                if let batched {
                    let model = try await SpeakerRecheck.prepare()
                    result["embeddings"] = try SpeakerRecheck.embed(list.map { ($0[0], $0[1]) }, samples: samples, model: model, perCall: batched)
                    result["elapsed"] = Date().timeIntervalSince(started)
                    write(result, to: output + ".tmp")
                    try? FileManager.default.removeItem(atPath: output)
                    try? FileManager.default.moveItem(atPath: output + ".tmp", toPath: output)
                    return
                }
                let dir = URL.cachesDirectory.appending(path: "ShiyinEval/wespeaker", directoryHint: .isDirectory)
                let models = try await DiarizerModels.downloadIfNeeded(to: dir)
                let extractor = EmbeddingExtractor(embeddingModel: models.embeddingModel)
                let shape = models.segmentationModel.modelDescription.outputDescriptionsByName["segments"]?.multiArrayConstraint?.shape
                let frames = shape.map { $0[1].intValue } ?? 589
                let window = 160_000, rate = AudioDecoder.sampleRate
                var embeddings: [Any] = []
                for span in list where span.count == 2 {
                    let center = (span[0] + span[1]) / 2
                    let start = max(0, min(Int((center - 5) * rate), samples.count - window))
                    var clip = Array(samples[start..<min(samples.count, start + window)])
                    if clip.count < window { clip += [Float](repeating: 0, count: window - clip.count) }
                    let from = Double(start) / rate
                    let mask = (0..<frames).map { i -> Float in
                        let t = from + (Double(i) + 0.5) * 10 / Double(frames)
                        return t >= span[0] && t <= span[1] ? 1 : 0
                    }
                    guard mask.reduce(0, +) >= 1 else { embeddings.append(NSNull()); continue }
                    embeddings.append(try extractor.getEmbeddings(audio: clip, masks: [mask], minActivityThreshold: 0).first ?? [])
                }
                result["embeddings"] = embeddings
            } catch {
                result["error"] = "\(error)"
            }
            result["elapsed"] = Date().timeIntervalSince(started)
            write(result, to: output + ".tmp")
            try? FileManager.default.removeItem(atPath: output)
            try? FileManager.default.moveItem(atPath: output + ".tmp", toPath: output)
        }
    }

    /// transcribe-eval <錄音> <設定.json> <輸出.json>：用跟 app 一樣的轉錄流程跑一次，不建立會議、不寫資料庫（design §17.1）。
    /// 輸出寫完才出現（先寫暫存檔再改名），評估腳本等這個檔案出現就能讀
    private static func transcribeEval(audio: String, options: String, output: String) {
        Task { @MainActor in
            let started = Date()
            var result: [String: Any] = ["audio": audio]
            let meter = MemoryMeter()
            do {
                let options = try JSONDecoder().decode(TranscriptionOptions.self, from: Data(contentsOf: URL(fileURLWithPath: options)))
                result["options"] = try JSONSerialization.jsonObject(with: JSONEncoder().encode(options))
                result["whisperDefaults"] = WhisperEngine.defaultParameters()   // whisper.cpp 的預設值（實驗時對照用，design §17.1）
                var pipeline = TranscriptionPipeline(options: options)
                pipeline.stage = { meter.set(stage: $0) }
                if let run = try await pipeline.run(URL(fileURLWithPath: audio)) {
                    result["duration"] = run.duration
                    result["seams"] = run.seams
                    result["segments"] = run.segments.enumerated().map { i, segment -> [String: Any] in
                        ["start": segment.start, "end": segment.end, "text": segment.text,
                         "speaker": run.speakers[i] ?? NSNull(), "channel": run.channels[i] ?? NSNull(),
                         "lowConfidence": segment.lowConfidence]
                    }
                }
            } catch {
                result["error"] = error.localizedDescription
            }
            result["elapsed"] = Date().timeIntervalSince(started)
            result["memory"] = meter.stop()
            write(result, to: output + ".tmp")
            try? FileManager.default.removeItem(atPath: output)
            try? FileManager.default.moveItem(atPath: output + ".tmp", toPath: output)
        }
    }

    /// echo-eval <雙聲道錄音> <輸出.wav> <報告.json>：只跑回音消除（design §97.5）。沒有回音時不寫輸出的音檔；
    /// 報告寫完才出現（先寫暫存檔再改名）
    private static func echoEval(audio: String, output: String, report: String) {
        Task { @MainActor in
            var result: [String: Any] = ["audio": audio]
            do {
                try? FileManager.default.removeItem(atPath: output)
                let value = try await EchoCanceller.process(URL(fileURLWithPath: audio), to: URL(fileURLWithPath: output))
                result["report"] = try JSONSerialization.jsonObject(with: JSONEncoder().encode(value))
                result["echoFound"] = value.echoFound
            } catch {
                result["error"] = error.localizedDescription
            }
            write(result, to: report + ".tmp")
            try? FileManager.default.removeItem(atPath: report)
            try? FileManager.default.moveItem(atPath: report + ".tmp", toPath: report)
        }
    }

    private static func qwenChunks(audio: String, output: String, maxSeconds: Double, anyChange: Bool, splitMixed: Bool) {
        Task { @MainActor in
            var result: [String: Any] = ["audio": audio, "maxSeconds": maxSeconds]
            do {
                let samples = try await AudioDecoder.decode(URL(fileURLWithPath: audio))
                let diarization = try await Diarizer.diarize(samples: samples, minSpeakers: nil) { _ in }
                let chunks = QwenEngine.chunks(samples, turns: diarization.turns, maxSeconds: maxSeconds, anyChange: anyChange, splitMixed: splitMixed)
                let rate = AudioDecoder.sampleRate
                result["turns"] = diarization.turns.map { ["speaker": $0.speaker, "start": $0.start, "end": $0.end] }
                result["chunks"] = chunks.map { ["start": Double($0.range.lowerBound) / rate, "end": Double($0.range.upperBound) / rate] }
                result["median"] = samples.withUnsafeBufferPointer { QwenEngine.medianFrameEnergy($0) }
            } catch {
                result["error"] = error.localizedDescription
            }
            write(result, to: output)
        }
    }

    /// detect-eval <音檔> <開始秒數> <輸出.json> [model=<模型路徑>] [codes=zh,yue,…] [whole=1]：從開始秒數起，跟錄音時一樣收集
    /// 10 秒有聲音的片段做語言偵測（design §18.8）。評估用（design §138）：model 換偵測的模型；codes 改看這些 whisper 語言代碼
    /// （加總成 1，例如粵語 yue）；whole=1 不看開始秒數，把整段平均分成 5 段、每段取第一個湊滿的片段，平均各段的機率
    private static func detectEval(audio: String, start: Double, output: String, extra: [String]) {
        let options = Dictionary(extra.compactMap { arg -> (String, String)? in
            guard let equals = arg.firstIndex(of: "=") else { return nil }
            return (String(arg[..<equals]), String(arg[arg.index(after: equals)...]))
        }, uniquingKeysWith: { $1 })
        Task { @MainActor in
            var result: [String: Any] = ["audio": audio, "start": start]
            do {
                let samples = try await AudioDecoder.decode(URL(fileURLWithPath: audio))
                let path = options["model"] ?? ModelStore.path(.languageDetection).path
                let codes = options["codes"].map { $0.split(separator: ",").map(String.init) }
                result["model"] = (path as NSString).lastPathComponent
                let detect: ([Float]) async throws -> [String: Double] = { voiced in
                    try await Task.detached {
                        if let codes { return try LanguageDetector.probabilities(voiced, modelPath: path, codes: codes) }
                        let probabilities = try LanguageDetector.detect(voiced, modelPath: path)
                        return Dictionary(uniqueKeysWithValues: probabilities.map { ($0.key.rawValue, $0.value) })
                    }.value
                }
                let rate = AudioDecoder.sampleRate
                if options["whole"] == "1" {
                    let part = samples.count / 5
                    var windows: [[String: Any]] = []
                    var sums: [String: Double] = [:]
                    for index in 0..<5 {
                        let from = index * part
                        // 同 LanguageDetector.wholeFile：每段最多看開頭 60 秒
                        guard let found = collectVoiced(samples, from: from, to: from + min(part, 60 * Int(rate))) else { continue }
                        let began = Date()
                        let probabilities = try await detect(found.voiced)
                        windows.append(["start": Double(from) / rate, "used": found.used, "probabilities": probabilities,
                                        "seconds": Date().timeIntervalSince(began)])
                        for (code, value) in probabilities { sums[code, default: 0] += value }
                    }
                    result["windows"] = windows
                    guard windows.count >= 3 else { throw WhisperError.empty }
                    let average = sums.mapValues { $0 / Double(windows.count) }
                    result["probabilities"] = average
                    result["detected"] = average.max { $0.value < $1.value }?.key ?? ""
                } else {
                    let from = min(samples.count, Int(start * rate))
                    guard let found = collectVoiced(samples, from: from, to: samples.count) else { throw WhisperError.empty }
                    result["used"] = found.used
                    let probabilities = try await detect(found.voiced)
                    result["probabilities"] = probabilities
                    result["detected"] = probabilities.max { $0.value < $1.value }?.key ?? ""
                }
            } catch {
                result["error"] = error.localizedDescription
            }
            write(result, to: output)
        }
    }

    /// 跟錄音時一樣（`LanguageDetector.Collector`）從 from 開始收集有聲音的片段，到 to 還湊不滿就是 nil；回傳片段和用掉幾秒
    private static func collectVoiced(_ samples: [Float], from: Int, to: Int) -> (voiced: [Float], used: Double)? {
        let box = DetectBox()
        let collector = LanguageDetector.Collector { box.samples = $0 }
        var position = from
        let end = min(samples.count, to)
        while box.samples == nil && position < end {
            let next = min(end, position + 1600)
            collector.feed(Array(samples[position..<next]))
            position = next
        }
        guard let voiced = box.samples else { return nil }
        return (voiced, Double(position - from) / AudioDecoder.sampleRate)
    }

    private final class DetectBox: @unchecked Sendable { var samples: [Float]? }

    /// 螢幕鎖定時沒辦法截視窗，改用 ImageRenderer 把畫面畫成圖片（AppKit 元件會變成黃色佔位框）
    private static func snapshot(to path: String, scheme: String, target: String) {
        let model = AppModel.shared
        let content: AnyView
        switch target {
        case "guide":
            content = AnyView(GuideView().frame(width: 680))
        case "menubar":
            content = AnyView(MenuBarContent().frame(width: 290))
        case "setup":
            content = AnyView(OnboardingView())
        case "import":
            content = AnyView(ImportSheet(urls: [URL(fileURLWithPath: "/tmp/週會 0827.m4a")]))
        case "onboarding":
            content = AnyView(OnboardingView())
        case "export":
            content = AnyView(ExportSheet())
        case "glossary":
            content = AnyView(GlossaryPage().frame(width: 760, height: 620))
        case "recording":
            guard let detail = model.detail else { return }
            content = AnyView(RecordingPanel(detail: detail).frame(width: 900, height: 520))
        case "replace":
            content = AnyView(ReplaceSheet(initialFind: "Lumeo"))
        case "folders":
            // 側欄的資料夾區塊（List 畫不出來，用同樣的列重組；子資料夾、展開的會議用側欄同一份 SidebarFolderRows，R153）
            content = AnyView(VStack(alignment: .leading, spacing: 8) {
                Text("資料夾").font(.caption.weight(.semibold)).foregroundStyle(.secondary)
                FolderRow(name: "所有會議", count: model.meetings.count, symbol: "tray.full", selected: model.folderFilter == nil) {}
                SidebarFolderRows()
                Text(model.folderFilter.map { model.folderPathText($0) } ?? "所有會議").font(.caption.weight(.semibold)).foregroundStyle(.secondary).padding(.top, 8)
                ForEach(model.filteredMeetings) { row in MeetingRowView(row: row, status: model.status(row)) }
            }
            .padding(14).frame(width: 280))
        case "sidebar":
            content = AnyView(VStack(alignment: .leading, spacing: 0) {
                ForEach(model.filteredMeetings) { row in
                    MeetingRowView(row: row, status: model.status(row)).padding(.horizontal, 12)
                    Divider()
                }
            }.frame(width: 260))
        case let t where t.hasPrefix("speaker-"):
            // speaker-2：逐字稿只看說話者 2
            guard let detail = model.detail else { return }
            content = AnyView(SnapshotView(detail: detail, tab: .transcript, speakerFilter: Int(t.dropFirst(8))).frame(width: 900))
        default:
            guard let detail = model.detail else { return }
            content = AnyView(SnapshotView(detail: detail, tab: model.tab).frame(width: 900))
        }
        let view = content
            .environment(model)
            .environment(\.snapshotMode, true)
            .environment(\.colorScheme, scheme == "dark" ? .dark : .light)
            .fixedSize(horizontal: false, vertical: true)
            .background(Color(nsColor: scheme == "dark" ? NSColor(white: 0.13, alpha: 1) : .white))
        let renderer = ImageRenderer(content: view)
        renderer.scale = 2
        guard let image = renderer.nsImage, let tiff = image.tiffRepresentation,
              let png = NSBitmapImageRep(data: tiff)?.representation(using: .png, properties: [:]) else { return }
        try? png.write(to: URL(fileURLWithPath: path))
    }
}

/// preview detail：跟主視窗一樣的會議頁，跟著 selection 換
private struct DetailPreview: View {
    @Environment(AppModel.self) private var model
    var body: some View {
        if let detail = model.detail { MeetingDetailView(detail: detail) } else { Text("沒有選取會議") }  // l10n-skip
    }
}

/// 截圖用：標題、狀態列、分頁內容、播放列（不含 NavigationSplitView 與工具列）
private struct SnapshotView: View {
    let detail: MeetingDetail
    let tab: DetailTab
    var speakerFilter: Int? = nil

    var body: some View {
        VStack(spacing: 0) {
            MeetingTop(detail: detail)
            Divider()
            Group {
                switch tab {
                case .summary: NotesPage(detail: detail)
                case .transcript: TranscriptTab(detail: detail, speakerFilter: speakerFilter)
                case .ask: AskTab(detail: detail)
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            PlayerBar(detail: detail)
        }
        .tint(.celadon)
    }
}
#endif
