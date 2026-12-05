import Foundation

/// 正在等使用者確認的事（R106、design §80、§120.1）。原本是十個各自的旗標，可以同時設好幾個、照寫死的順序挑一個顯示；
/// 現在是一個值，同時只有一件，新的蓋掉舊的
enum Confirmation: Equatable {
    /// 刪除資料夾（R100、design §74）
    case deleteFolder(Int64)
    /// 移除一個人（R85.7、design §60.2）
    case removePerson(Int64)
    /// 垃圾桶裡「永久刪除」（多選時是好幾場，R88）
    case purge([Int64])
    /// 「清空垃圾桶…」（R88.3）
    case emptyTrash
    /// 詞彙頁刪除好幾個詞、刪除群組（R138、design §110）
    case deleteTerms([Int64])
    case deleteGlossaryGroup(Int64)
    /// 「從這裡分成兩場…」的段落（R90、design §64）
    case splitMeeting(Int64)
    /// 「還原成編輯前的樣子…」的那場（R107.8）
    case restoreEdit(Int64)
    /// 刪除會議中的畫面
    case deleteScreen(Int64)
    /// 移到垃圾桶：哪幾場在 AppModel.deleteTargets（按下的時候就決定）
    case trash
    /// 「不再同步這場…」（雲端紀錄，R144、design §117.5）
    case cloudExclude(Int64)
    /// 共用資料夾（R151.2、design §126.2）：建立的人「停止共用…」、成員「離開…」
    case stopSharingFolder(Int64)
    case leaveFolder(Int64)
}

/// 主視窗依 `confirmation` 顯示同一種確認彈窗
extension AppModel {
    var activeConfirmation: ConfirmRequest? {
        switch confirmation {
        case nil: return nil
        case .deleteFolder(let folder):
            // 子資料夾一起刪，會議算所有層的（R153.5）
            let scope = folderScope(folder)
            let count = meetings.filter { $0.meeting.folderId.map(scope.contains) == true }.count
            let subfolders = scope.count - 1
            // 我建立的共用資料夾：一起停止共用（停成功才刪，design §126.2）
            let shared = folderSharing(folder) == 1
            let stop = shared ? String(localized: "也會停止共用，成員看不到了。") : ""
            let children = subfolders > 0 ? String(localized: "裡面的 \(subfolders) 個子資料夾也會刪掉。") : ""
            return ConfirmRequest(id: "folder:\(folder)", title: String(localized: "刪除資料夾「\(folderName(folder))」？"),
                                  message: stop + children + (count > 0 ? String(localized: "裡面的 \(count) 場會議會留著，移到「不在資料夾」。自動加入的條件也會刪掉。")
                                                                        : String(localized: "自動加入的條件也會刪掉。")),
                                  confirmTitle: String(localized: "刪除資料夾")) {
                guard shared else { return self.deleteFolder(folder) }
                Task { if await self.stopSharingFolder(folder, quiet: true) { self.deleteFolder(folder) } }
            }
        case .stopSharingFolder(let folder):
            return ConfirmRequest(id: "stopSharing:\(folder)", title: String(localized: "停止共用「\(folderName(folder))」？"),
                                  message: String(localized: "成員看不到這個資料夾了，大家自己的會議留在自己的拾音裡。資料夾和你的會議留在這台電腦。"),
                                  confirmTitle: String(localized: "停止共用")) { Task { await self.stopSharingFolder(folder) } }
        case .leaveFolder(let folder):
            let owner = sharedFolderInfo(folder)?.owner.display ?? ""
            return ConfirmRequest(id: "leaveFolder:\(folder)", title: String(localized: "離開「\(folderName(folder))」？"),
                                  message: owner.isEmpty ? String(localized: "你看不到同事放的會議了；你放的會議留在這台電腦的同名資料夾，同事看不到。")
                                                         : String(localized: "你看不到同事放的會議了；你放的會議留在這台電腦的同名資料夾，同事看不到。要再加入請 \(owner) 加你。"),
                                  confirmTitle: String(localized: "離開")) { Task { await self.leaveSharedFolder(folder) } }
        case .removePerson(let id):
            let name = peopleOverview.first { $0.id == id }?.name ?? ""
            return ConfirmRequest(id: "person:\(id)", title: String(localized: "移除「\(name)」？"),
                                  message: String(localized: "會從「人物」拿掉，也會刪掉他的聲音特徵。會議裡已經帶入的名字會留著，之後的會議不會再自動認出他。"),
                                  confirmTitle: String(localized: "移除")) {
                if self.selectedPerson == id { self.selectedPerson = nil }
                self.deletePerson(id)
            }
        case .purge(let ids):
            return ConfirmRequest(id: "purge:\(ids)", title: ids.count > 1 ? String(localized: "永久刪除 \(ids.count) 場會議？")
                                                                         : String(localized: "永久刪除這場會議？"),
                                  message: cloudDeleteMessage(ids),
                                  confirmTitle: String(localized: "永久刪除")) { self.deletePermanently(ids) }
        case .emptyTrash:
            return ConfirmRequest(id: "emptyTrash", title: String(localized: "永久刪除垃圾桶裡的 \(trash.count) 場會議？"),
                                  message: cloudDeleteMessage(trash.map(\.id)),
                                  confirmTitle: String(localized: "清空垃圾桶")) { self.emptyTrash() }
        case .deleteTerms(let ids):
            return ConfirmRequest(id: "terms:\(ids)", title: String(localized: "刪除 \(ids.count) 個詞彙？"),
                                  message: String(localized: "刪掉的詞不能復原，之後的轉錄、整理不會再用到它們。"),
                                  confirmTitle: String(localized: "刪除")) {
                self.deleteTerms(ids)
                self.glossarySelection.subtract(ids)
            }
        case .deleteGlossaryGroup(let id):
            let count = glossaryMemberships.values.count { $0.contains(id) }
            return ConfirmRequest(id: "glossaryGroup:\(id)", title: String(localized: "刪除群組「\(glossaryGroupName(id) ?? "")」？"),
                                  message: String(localized: "裡面的 \(count) 個詞彙不會被刪除。"),
                                  confirmTitle: String(localized: "刪除群組")) {
                if self.glossaryFilter == .group(id) { self.glossaryFilter = .all }
                self.deleteGlossaryGroup(id)
            }
        case .splitMeeting(let segment):
            let time = detail?.segments.first { $0.id == segment }.map { TimeFormat.string($0.start) } ?? ""
            return ConfirmRequest(id: "split:\(segment)", title: String(localized: "從 \(time) 這句開始分成另一場會議？"),
                                  message: String(localized: "這句和之後的逐字稿、錄音、標記重點、畫面變成新的一場，前面的留在這場；我的筆記、參考文件、提問留在這場。兩場都要重新整理會議紀錄。30 天內可以從「更多」還原。"),
                                  confirmTitle: String(localized: "分成兩場"), destructive: false) { self.splitMeeting(at: segment) }
        case .restoreEdit(let id):
            return ConfirmRequest(id: "restoreEdit:\(id)", title: String(localized: "還原成編輯前的樣子？"), message: restoreEditMessage(id),
                                  confirmTitle: String(localized: "還原"), destructive: false) { self.restoreMeetingEdit(id) }
        case .cloudExclude(let id):
            return ConfirmRequest(id: "cloudExclude:\(id)", title: String(localized: "不再同步這場？"),
                                  message: String(localized: "雲端上的這場會刪掉，其他裝置和網頁上看不到；這台電腦的會留著，之後也不會自動存上去。"),
                                  confirmTitle: String(localized: "不再同步")) {
                Task {
                    do { try await CloudRecords.exclude(id) } catch { self.errorMessage = error.localizedDescription }
                }
            }
        case .deleteScreen(let id):
            // 那張畫面已經不在了（換了會議、被刪了）：不顯示
            guard let at = detail?.screens.first(where: { $0.id == id })?.at else { return nil }
            return ConfirmRequest(id: "screen:\(id)", title: String(localized: "刪除 \(TimeFormat.string(at)) 的畫面？"),
                                  message: String(localized: "圖片和辨識出的文字都會刪掉。已經整理好的會議紀錄要重新整理才會拿掉這張的內容。"),
                                  confirmTitle: String(localized: "刪除")) { self.deleteScreen(id) }
        case .trash:
            let ids = deleteTargets
            return ConfirmRequest(id: "trash:\(ids)", title: ids.count > 1 ? String(localized: "把 \(ids.count) 場會議移到垃圾桶？")
                                                                         : String(localized: "把這場會議移到垃圾桶？"),
                                  message: String(localized: "30 天內都可以從垃圾桶還原。"),
                                  confirmTitle: String(localized: "移到垃圾桶")) { self.moveToTrash(ids) }
        }
    }

    /// 確認彈窗關掉（取消或做完）
    func clearConfirmations() {
        if confirmation != nil { confirmation = nil }
    }

    // MARK: 各種確認的別名（畫面、選單、DEBUG 的指令照原本的名字讀寫）

    /// 設成有值：換成這件確認；設成 nil：目前是這一種才清掉
    private func setConfirmation(_ new: Confirmation?, isCurrent: Bool) {
        if let new { confirmation = new } else if isCurrent { confirmation = nil }
    }

    var confirmDeleteFolder: Int64? {
        get { if case .deleteFolder(let id) = confirmation { id } else { nil } }
        set { setConfirmation(newValue.map { .deleteFolder($0) }, isCurrent: confirmDeleteFolder != nil) }
    }
    var confirmRemovePerson: Int64? {
        get { if case .removePerson(let id) = confirmation { id } else { nil } }
        set { setConfirmation(newValue.map { .removePerson($0) }, isCurrent: confirmRemovePerson != nil) }
    }
    var confirmPurge: [Int64]? {
        get { if case .purge(let ids) = confirmation { ids } else { nil } }
        set { setConfirmation(newValue.map { .purge($0) }, isCurrent: confirmPurge != nil) }
    }
    var confirmEmptyTrash: Bool {
        get { confirmation == .emptyTrash }
        set { setConfirmation(newValue ? .emptyTrash : nil, isCurrent: confirmEmptyTrash) }
    }
    var confirmDeleteTerms: [Int64]? {
        get { if case .deleteTerms(let ids) = confirmation { ids } else { nil } }
        set { setConfirmation(newValue.map { .deleteTerms($0) }, isCurrent: confirmDeleteTerms != nil) }
    }
    var confirmDeleteGlossaryGroup: Int64? {
        get { if case .deleteGlossaryGroup(let id) = confirmation { id } else { nil } }
        set { setConfirmation(newValue.map { .deleteGlossaryGroup($0) }, isCurrent: confirmDeleteGlossaryGroup != nil) }
    }
    var splitMeetingRequest: Int64? {
        get { if case .splitMeeting(let id) = confirmation { id } else { nil } }
        set { setConfirmation(newValue.map { .splitMeeting($0) }, isCurrent: splitMeetingRequest != nil) }
    }
    var confirmRestoreEdit: Int64? {
        get { if case .restoreEdit(let id) = confirmation { id } else { nil } }
        set { setConfirmation(newValue.map { .restoreEdit($0) }, isCurrent: confirmRestoreEdit != nil) }
    }
    var confirmDeleteScreen: Int64? {
        get { if case .deleteScreen(let id) = confirmation { id } else { nil } }
        set { setConfirmation(newValue.map { .deleteScreen($0) }, isCurrent: confirmDeleteScreen != nil) }
    }
    var confirmDelete: Bool {
        get { confirmation == .trash }
        set { setConfirmation(newValue ? .trash : nil, isCurrent: confirmDelete) }
    }
}

extension AppModel {
    /// 永久刪除的說明：有存到雲端的多一句（R144.3：其他裝置、網頁上也會刪掉）
    func cloudDeleteMessage(_ ids: [Int64]) -> String {
        let base = String(localized: "會議紀錄、逐字稿和錄音都會刪掉，沒辦法還原。")
        let synced = ids.contains { id in CloudRecords.anyStatus(id).contains { $0.synced } }
        return synced ? CloudRecordsText.sentences(base, String(localized: "存到雲端的也會從其他裝置和網頁上刪掉。")) : base
    }
}
