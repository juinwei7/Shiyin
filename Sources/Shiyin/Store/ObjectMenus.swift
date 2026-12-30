import AppKit

/// 「⋯」和右鍵選單的內容（R105、design §79）：每一種東西一份，自己畫的選單（FloatingMenu）用。
/// 工具列的「更多」照舊是系統選單（ObjectActions 的 SwiftUI 版本）
extension AppModel {
    /// 側欄的會議（一場或多選的好幾場）
    func meetingMenu(_ ids: [Int64]) -> [MenuEntry] {
        // 開著垃圾桶去搜尋時，找到的是還在的會議：照這幾場真的在不在垃圾桶裡決定，不然會出現「永久刪除…」
        if showTrash, ids.allSatisfy({ id in trash.contains { $0.id == id } }) {
            return [.action(String(localized: "還原"), icon: "arrow.uturn.backward") { self.restore(ids) },
                    .action(String(localized: "永久刪除…"), icon: "trash", destructive: true) { self.confirmPurge = ids }]
        }
        guard !ids.isEmpty else { return [] }
        var entries: [MenuEntry] = []
        // 先轉錄這場（R122、design §96.3）：有排隊等轉錄、還不在最前面時才有，放第一項
        if let title = prioritizeTitle(ids) {
            entries.append(.action(title, icon: "arrow.up.to.line") { self.prioritizeTranscription(ids, announce: true) })
            entries.append(.divider)
        }
        if ids.count == 1, let id = ids.first {
            entries.append(.action(String(localized: "重新命名…"), icon: "pencil", shortcut: "↩") { self.requestRenameMeeting(id) })
            // 編輯會議（R107.1）；編輯過的會議多一項還原，寫還剩幾天（R107.8）
            entries.append(.action(String(localized: "編輯會議…"), icon: "scissors") { self.requestEditMeeting(id) })
            // 分享（R125.1）
            entries.append(.action(String(localized: "分享…"), icon: "square.and.arrow.up") { self.shareTarget = ShareTarget(meetingId: id) })
            // 雲端紀錄（R144、design §117.5）：存到雲端／不再同步這場
            entries.append(contentsOf: cloudMenuEntries(id))
            if let record = try? db.editRecord(id) {
                entries.append(.action(String(localized: "還原成編輯前的樣子…"), icon: "arrow.uturn.backward",
                                       shortcut: String(localized: "還有 \(record.daysLeft()) 天")) { self.requestRestoreEdit(id) })
            }
            entries.append(.divider)
        }
        entries.append(.submenu(String(localized: "移到資料夾"), icon: "folder", folderMoveEntries(ids)))
        entries.append(.divider)
        if ids.count == 1 {
            entries.append(.action(String(localized: "移到垃圾桶"), icon: "trash", shortcut: "⌘⌫", destructive: true) { self.moveToTrash(ids) })
        } else {
            // 可以還原的不確認（R160.3、D252）：不加「…」
            entries.append(.action(String(localized: "把 \(ids.count) 場會議移到垃圾桶"), icon: "trash", shortcut: "⌘⌫", destructive: true) { self.moveToTrash(ids) })
        }
        return entries
    }

    /// 「移到資料夾 ›」：所有資料夾照路徑順序、子資料夾縮排（R153.6；現在的那個打勾停用）、新資料夾、移出
    private func folderMoveEntries(_ ids: [Int64]) -> [MenuEntry] {
        let current = commonFolder(ids)
        var entries: [MenuEntry] = folders.map { f in
            let here = current == .same(f.id)
            return .action(f.name, icon: here ? "checkmark" : "folder", enabled: !here, indent: folderIndent(f.id),
                           accessibilityName: folderPathText(f.id)) { self.moveToFolder(ids, folderId: f.id) }
        }
        if !entries.isEmpty { entries.append(.divider) }
        entries.append(.action(String(localized: "新資料夾…"), icon: "folder.badge.plus") { self.renameTarget = .newFolder(ids) })
        switch current {
        case .mixed:
            entries.append(.action(String(localized: "移出資料夾"), icon: "minus.circle") { self.moveToFolder(ids, folderId: nil) })
        case .same(let id?):
            entries.append(.action(String(localized: "移出「\(folderName(id))」"), icon: "minus.circle") { self.moveToFolder(ids, folderId: nil) })
        case .same(nil): break
        }
        return entries
    }

    /// 資料夾的「⋯」、右鍵、「資料夾」選單（R100）。共用資料夾（R151、design §126.2）：一般的多「共用…」（帳號有共用資料夾時），
    /// 我建立的「共用設定…」「在網頁上看」「停止共用…」，我加入的不能改名、刪除，換成「共用設定…」「在網頁上看」「離開…」。
    /// 子資料夾（R153、design §128.3）：一般的多「新增子資料夾…」（第三層沒有）、「移到…」；子資料夾、有子資料夾的「共用…」停用
    func folderMenu(_ folder: Int64) -> [MenuEntry] {
        let sharing = folderSharing(folder)
        var entries: [MenuEntry] = []
        if sharing != 2 { entries.append(.action(String(localized: "重新命名…"), icon: "pencil", shortcut: "↩") { self.renameTarget = .folder(folder) }) }
        if sharing == 0 {
            if canAddSubfolder(folder) {
                entries.append(.action(String(localized: "新增子資料夾…"), icon: "folder.badge.plus") { self.renameTarget = .newSubfolder(folder) })
            }
            entries.append(.submenu(String(localized: "移到"), icon: "arrow.right.to.line", folderMoveTargets(folder).map { target in
                .action(target.parent.map { self.folderName($0) } ?? String(localized: "第一層"),
                        icon: target.current ? "checkmark" : target.parent == nil ? "arrow.up.to.line" : "folder",
                        enabled: !target.current && target.problem == nil, indent: target.indent,
                        help: target.problem.map { AppDatabase.FolderError($0).localizedDescription },
                        accessibilityName: target.parent.map { self.folderPathText($0) }) { self.moveFolder(folder, parent: target.parent) }
            }))
        }
        if sharing != 0 {
            entries.append(.action(String(localized: "共用設定…"), icon: "person.2", shortcut: sharing == 2 ? "↩" : nil) { self.openSharing(folder) })
            if let web = sharedFolderWebURL(folder) {
                entries.append(.action(String(localized: "在網頁上看"), icon: "safari") { NSWorkspace.shared.open(web) })
            }
        } else if canShareFolders {
            let can = canShareFolder(folder)
            entries.append(.action(String(localized: "共用…"), icon: "person.2", enabled: can, help: can ? nil : Self.cannotShareSubfolderText) {
                self.openSharing(folder)
            })
        }
        entries.append(.action(folderRule(folder) == nil ? String(localized: "自動加入的條件…") : String(localized: "編輯自動加入的條件…"), icon: "gearshape") {
            self.editingFolderRule = folder
        })
        entries.append(.divider)
        switch sharing {
        case 1:
            entries.append(.action(String(localized: "停止共用…"), icon: "person.2.slash", destructive: true) { self.confirmation = .stopSharingFolder(folder) })
            entries.append(.action(String(localized: "刪除資料夾…"), icon: "trash", shortcut: "⌫", destructive: true) { self.confirmDeleteFolder = folder })
        case 2:
            entries.append(.action(String(localized: "離開…"), icon: "rectangle.portrait.and.arrow.right", shortcut: "⌫", destructive: true) {
                self.confirmation = .leaveFolder(folder)
            })
        default:
            entries.append(.action(String(localized: "刪除資料夾…"), icon: "trash", shortcut: "⌫", destructive: true) { self.confirmDeleteFolder = folder })
        }
        return entries
    }

    func personMenu(_ person: PersonOverview) -> [MenuEntry] {
        let others = peopleOverview.filter { $0.id != person.id }
        var entries: [MenuEntry] = [.action(String(localized: "重新命名…"), icon: "pencil", shortcut: "↩") {
            self.selectedPerson = person.id
            self.renameTarget = .person(person.id)
        }]
        if !others.isEmpty {
            entries.append(.submenu(String(localized: "合併到"), icon: "person.2", others.map { other in
                .action(other.name) {
                    self.confirmMergePerson(person.id, into: other)
                }
            }))
        }
        entries += [.divider,
                    // 同人物頁的圖示，標 ⌫（R160.8，同資料夾、會議的選單）
                    .action(String(localized: "移除這個人…"), icon: "person.badge.minus", shortcut: "⌫", destructive: true) { self.confirmRemovePerson = person.id }]
        return entries
    }

    /// 人物頁裡的一場會議：打開
    func meetingLinkMenu(_ meeting: Meeting) -> [MenuEntry] {
        guard let id = meeting.id else { return [] }
        return [.action(String(localized: "打開這場會議"), icon: "arrow.up.forward.app") { self.openFromPersonPage(id) }]
    }

    /// 會議紀錄的一條：拷貝、從這裡播放、編輯、刪除
    func noteItemMenu(_ ref: NoteItemRef, text: String, time: String, card: Int? = nil) -> [MenuEntry] {
        var entries: [MenuEntry] = [copyEntry(text)]
        if let seconds = TimeFormat.seconds(time), player.isLoaded {
            entries.append(.action(String(localized: "從這裡播放"), icon: "play") { self.player.seek(to: seconds) })
        }
        // 刪除照原文找（design §74）。不能用 text：人物檢視的待辦是「事項（期限…）」
        let original = detail?.notes?.text(at: ref)
        entries += [.divider,
                    // 停用時寫原因（R160.7）
                    .action(String(localized: "編輯這一條"), icon: "pencil", enabled: canEditNotes, help: noteEditBlockedReason) {
                        self.beginNoteItemEdit(ref, card: card)
                    },
                    .action(String(localized: "刪除這一條"), icon: "trash", destructive: true, enabled: canEditNotes, help: noteEditBlockedReason) { self.deleteNoteItem(ref, original: original) }]
        return entries
    }

    /// 人物頁的一條待辦（R85.9，同會議頁的紀錄條目）：拷貝、打開這場會議、編輯這一條、刪除這一條（停用時寫原因）。edit 打開就地編輯
    func personItemMenu(_ entry: PersonActionItem, edit: @escaping () -> Void) -> [MenuEntry] {
        let reason = personItemBlockedReason(entry.meeting)
        return [
            copyEntry(entry.item.task),
            .action(String(localized: "打開這場會議"), icon: "arrow.up.forward.app") {
                self.openFromPersonPage(entry.meeting.id ?? 0, seconds: TimeFormat.seconds(entry.item.time))
            },
            .divider,
            .action(String(localized: "編輯這一條"), icon: "pencil", enabled: reason == nil, help: reason, edit),
            .action(String(localized: "刪除這一條"), icon: "trash", destructive: true, enabled: reason == nil, help: reason) {
                self.deletePersonActionItem(entry)
            },
        ]
    }

    /// 提示條的「拷貝」：拷貝了就收起來
    func copyLostNoteDraft() {
        guard let text = lostNoteDraft?.text else { return }
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
        dismissLostNoteText()
        noticeMessage = String(localized: "已拷貝")
    }

    /// 「拷貝」：一般文字放到剪貼簿
    private func copyEntry(_ text: String) -> MenuEntry {
        .action(String(localized: "拷貝"), icon: "doc.on.doc") {
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(text, forType: .string)
        }
    }
}
