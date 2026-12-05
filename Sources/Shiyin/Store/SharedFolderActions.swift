import AppKit
import Foundation

/// 共用的視窗開著的資料夾（sheet(item:) 要 Identifiable）
struct SharingFolder: Identifiable, Equatable {
    let id: Int64
}

/// 移進共用資料夾、同事還看不到時的說明（design §126.2）：雲端紀錄沒打開、這幾場不同步
struct SharedMovePrompt: Identifiable, Equatable {
    let ids: [Int64]
    let folderId: Int64
    var id: String { "\(folderId):\(ids)" }
}

/// 打開雲端紀錄（R144.1 的說明），打開後接著做的事：回到共用的視窗、把移進共用資料夾的幾場存上去
struct CloudEnablePrompt: Identifiable, Equatable {
    var add: [Int64] = []
    var reopenSharing: Int64?
    let id = UUID()
}

/// 子資料夾、有子資料夾的資料夾不能共用（R153.7）
struct FolderShareBlocked: LocalizedError {
    var errorDescription: String? { AppModel.cannotShareSubfolderText }
}

/// 共用資料夾的操作（R151、design §126.2）：共用、加人、移除、改名、停止共用、離開；移進共用資料夾的說明
extension AppModel {
    /// 這個帳號有共用資料夾（公司的伺服器、公司打開了這個模組）：沒有時看不到「共用…」（R151.7）
    var canShareFolders: Bool {
        let server = EnterpriseServer.shared
        return server.kind == .company && server.account?.sharedFolders == true && server.account?.records == true
    }

    func folderRecord(_ id: Int64?) -> Folder? {
        guard let id else { return nil }
        return folderList.first { $0.id == id }
    }

    /// 0 一般、1 我建立的、2 我加入的
    func folderSharing(_ id: Int64?) -> Int { folderRecord(id)?.shared ?? 0 }

    /// 上一次同步拿到的成員、場數、網頁版
    func sharedFolderInfo(_ id: Int64?) -> SharedFolders.Remote? {
        folderRecord(id)?.cloudId.flatMap { CloudRecords.server.sharedFolders[$0] }
    }

    /// 網頁版的這個資料夾（同雲端紀錄的「在網頁上看」）
    func sharedFolderWebURL(_ id: Int64?) -> URL? {
        guard let folder = folderRecord(id), folder.shared != 0, let cloudId = folder.cloudId, let base = EnterpriseServer.shared.savedURL else { return nil }
        return SharedFolders.webURL(base: base, path: sharedFolderInfo(id)?.webPath ?? "/records/shared/\(cloudId)")
    }

    /// 側欄滑過去看的：「共用資料夾・王小明建立的・3 位成員」
    func sharedFolderHelp(_ id: Int64) -> String {
        guard let info = sharedFolderInfo(id) else { return String(localized: "共用資料夾") }
        let owner = info.isOwner ? String(localized: "你建立的") : String(localized: "\(info.owner.display) 建立的")
        return String(localized: "共用資料夾・\(owner)・\(info.members.count + 1) 位成員")
    }

    /// 打開共用的視窗（「共用…」「共用設定…」）；子資料夾、有子資料夾的不能共用（R153.7，選單已經停用，這裡也擋）
    func openSharing(_ folderId: Int64) {
        if folderSharing(folderId) == 0, !canShareFolder(folderId) {
            errorMessage = Self.cannotShareSubfolderText
            return
        }
        sharingFolder = SharingFolder(id: folderId)
    }

    // MARK: 對伺服器做的事

    /// 共用（R151.1）：用資料夾的雲端 id 建共用資料夾、成員是選的人；裡面已經同步過的會議重新推一次（帶 sharedFolder）
    func shareFolder(_ id: Int64, emails: [String]) async throws {
        guard let folder = folderRecord(id) else { return }
        // 共用資料夾只能在第一層、裡面沒有子資料夾（R153.7）
        guard canShareFolder(id) else { throw FolderShareBlocked() }
        let cloud = CloudRecords.server
        var cloudId = try db.ensureFolderCloudId(id)
        cloud.sharedEdits += 1
        let remote: SharedFolders.Remote
        do {
            remote = try await SharedFolders.create(id: cloudId, name: folder.name, members: emails)
        } catch let failure as EnterpriseServer.Failure where failure.isTaken {
            // 這個 id 是以前加入的共用資料夾留下的（離開、被移除之後留在這台的同名資料夾）：換一個自己的再建
            cloudId = try db.renewFolderCloudId(id)
            remote = try await SharedFolders.create(id: cloudId, name: folder.name, members: emails)
        }
        try db.markFolderShared(id, account: cloud.account)
        cloud.sharedEdits += 1
        cloud.sharedFolders[cloudId] = remote
        reload()
        noticeMessage = String(localized: "已共用「\(folder.name)」給 \(remote.members.count) 位同事")
        Task { await cloud.sync() }
    }

    /// 加人（建立的人）
    func addSharedFolderMembers(_ id: Int64, emails: [String]) async throws {
        guard let cloudId = folderRecord(id)?.cloudId else { return }
        let remote = try await SharedFolders.update(id: cloudId, add: emails)
        CloudRecords.server.sharedFolders[cloudId] = remote
    }

    /// 移除一個人（建立的人）：他放的會議回到他自己的雲端紀錄（伺服器處理）
    func removeSharedFolderMember(_ id: Int64, email: String) async {
        guard let cloudId = folderRecord(id)?.cloudId else { return }
        do {
            CloudRecords.server.sharedFolders[cloudId] = try await SharedFolders.update(id: cloudId, remove: [email])
        } catch {
            errorMessage = error.localizedDescription
        }
    }

    /// 停止共用（建立的人，確認過）：成員看不到了，大家自己的會議留在自己的拾音裡。成功才把這台的資料夾變回一般的
    @discardableResult
    func stopSharingFolder(_ id: Int64, quiet: Bool = false) async -> Bool {
        guard let folder = folderRecord(id), let cloudId = folder.cloudId else { return false }
        let cloud = CloudRecords.server
        cloud.sharedEdits += 1
        do {
            try await SharedFolders.stop(id: cloudId)
        } catch {
            errorMessage = error.localizedDescription
            return false
        }
        try? db.markFolderNotShared(id)
        cloud.sharedEdits += 1
        cloud.sharedFolders[cloudId] = nil
        reload()
        if !quiet { noticeMessage = String(localized: "已停止共用「\(folder.name)」") }
        return true
    }

    /// 離開（成員，確認過）：這台的資料夾變回一般的，自己放的會議留著（伺服器把它們移出共用）
    func leaveSharedFolder(_ id: Int64) async {
        guard let folder = folderRecord(id), let cloudId = folder.cloudId else { return }
        let cloud = CloudRecords.server
        cloud.sharedEdits += 1
        do {
            try await SharedFolders.leave(id: cloudId)
        } catch {
            errorMessage = error.localizedDescription
            return
        }
        try? db.markFolderNotShared(id)
        cloud.sharedEdits += 1
        cloud.sharedFolders[cloudId] = nil
        reload()
        noticeMessage = String(localized: "已離開「\(folder.name)」，你放的會議留在這台電腦的同名資料夾")
    }

    /// 我建立的共用資料夾改名：先送到伺服器，成功才改這台（伺服器的名稱就是最新的，design §126.2）
    func renameSharedFolder(_ id: Int64, to name: String) {
        guard let folder = folderRecord(id), folder.shared == 1, let cloudId = folder.cloudId else { return }
        let cloud = CloudRecords.server
        Task {
            do {
                cloud.sharedEdits += 1
                let remote = try await SharedFolders.update(id: cloudId, name: name)
                try db.setFolderName(id, name)
                cloud.sharedEdits += 1
                cloud.sharedFolders[cloudId] = remote
                reload()
            } catch {
                errorMessage = String(localized: "沒有改名：\(error.localizedDescription)")
            }
        }
    }

    /// 被移除、建立的人停止共用（同步時發現的）：通知一次
    func sharedFolderStopped(_ name: String) {
        noticeMessage = String(localized: "「\(name)」已經停止共用，你放的會議留在這台電腦的同名資料夾")
        notifier.sharedFolderStopped(name)
    }

    // MARK: 移進共用資料夾（design §126.2）

    /// 這幾場移進共用資料夾，同事還看不到：雲端紀錄沒打開，或有一場不同步（只存之後的、不再同步這場）
    func sharedMoveNeedsCloud(_ ids: [Int64], folderId: Int64?) -> Bool {
        guard folderSharing(folderId) != 0, CloudRecords.server.account != nil else { return false }
        let cloud = CloudRecords.server
        guard cloud.enabled else { return true }
        return ids.contains { id in cloud.status(id).map { !($0.synced || $0.dirty != 0) } ?? true }
    }

    /// 說明的「打開雲端紀錄」／「存到雲端」：先移過去，再打開雲端紀錄（接著存這幾場）或直接存上去
    func moveToSharedFolderWithCloud(_ prompt: SharedMovePrompt) {
        moveToFolder(prompt.ids, folderId: prompt.folderId, checkShared: false)
        let cloud = CloudRecords.server
        if cloud.enabled {
            prompt.ids.forEach { cloud.add($0) }
        } else {
            cloudEnablePrompt = CloudEnablePrompt(add: prompt.ids)
        }
    }

    /// 打開雲端紀錄之後（R144.1 的流程）：把要存的幾場存上去、回到共用的視窗
    func cloudEnabled(after prompt: CloudEnablePrompt) {
        let cloud = CloudRecords.server
        prompt.add.forEach { cloud.add($0) }
        if let folder = prompt.reopenSharing { openSharing(folder) }
    }

    /// 自動放進共用資料夾（條件、建議）時：同事還看不到的話提示一下（不跳彈窗，design §126.2）
    func sharedFolderHint(_ ids: [Int64], folderId: Int64?) -> String? {
        guard sharedMoveNeedsCloud(ids, folderId: folderId) else { return nil }
        // 接在「已放進「X」」後面
        return CloudRecords.server.enabled ? String(localized: "。這場不同步，要存到雲端同事才看得到")
                                           : String(localized: "。要打開雲端紀錄（這場也要同步）同事才看得到")
    }
}
