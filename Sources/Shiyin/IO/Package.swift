import Foundation

/// 整場會議封包 .shiyin（design §10、R7.4、R3.3）：zip 裡有 manifest、會議、逐字稿、錄音
enum MeetingPackage {
    static let formatVersion = 1

    struct Manifest: Codable {
        var format: Int
        var app: String
        var exportedAt: String
        var audio: String?
    }

    struct MeetingJSON: Codable {
        var title: String
        var titleLocked: Bool
        var meetingDate: String
        var participants: String
        var sourceFilename: String
        var durationSeconds: Int?
        var templateId: String
        var userNotes: String
        var channels: String
        /// 資料夾名稱（R9.2）；舊封包沒有這個欄位。子資料夾照舊只寫自己的名稱（舊版看得懂）
        var folder: String?
        /// 資料夾的完整路徑（名稱陣列，第一層到這一層；R153.8、design §128.4）；舊封包沒有這個欄位
        var folderPath: [String]? = nil
        /// 會議語言（design §16.3）；舊封包沒有這個欄位，當成中文
        var language: String?
        var notes: MeetingNotes?
        var notesBy: String?
        var speakers: [SpeakerJSON]
        var bookmarks: [BookmarkJSON]
    }

    struct SpeakerJSON: Codable { var idx: Int; var name: String }
    struct BookmarkJSON: Codable { var time: Double; var label: String }
    struct SegmentJSON: Codable { var start: Double; var end: Double; var text: String; var lowConfidence: Bool; var speaker: Int? }
    /// 參考文件（design §39.5）：documents.json 的一項，file 是封包裡原始檔的位置。
    /// at：會議中的畫面的錄音時間（design §83.6）；一般的文件沒有這個鍵，舊版拾音讀到會忽略（畫面變成一般的文件）
    struct DocumentJSON: Codable { var name: String; var file: String; var kind: String; var pages: [String]; var ocr: Bool; var at: Double? }

    /// documents.json 的內容：原始檔放 documents/<序號>-<檔名>，序號從 1
    static func documentEntries(_ documents: [MeetingDocument]) -> [DocumentJSON] {
        documents.enumerated().map { i, d in
            DocumentJSON(name: d.name, file: "documents/\(i + 1)-\(d.name)", kind: d.kind, pages: d.pageTexts, ocr: d.ocr, at: d.at)
        }
    }

    /// 封包裡文件的位置只能是 documents/<一般的檔名>：封包可能來自別人，不能指到別的地方
    static func isSafeDocumentPath(_ file: String) -> Bool {
        let parts = file.split(separator: "/", omittingEmptySubsequences: false)
        guard parts.count == 2, parts[0] == "documents" else { return false }
        let name = parts[1]
        return !name.isEmpty && !name.hasPrefix(".") && !name.contains("\\")
    }

    enum PackageError: LocalizedError {
        case invalid(String), tooNew(Int)
        var errorDescription: String? {
            switch self {
            case .invalid(let reason): return String(localized: "這不是有效的拾音封包：\(reason)")
            case .tooNew(let v): return String(localized: "這個封包是新版拾音匯出的（格式 \(v)），請先更新拾音再匯入")
            }
        }
    }

    /// progress：完成的比例（R120、design §94）：複製錄音 0～10%，壓縮時照寫出來的大小估 10～99%；
    /// 在 Task 裡跑時每一步看取消，壓縮中取消就停掉 ditto、刪掉寫到一半的檔案
    /// includeAudio：雲端紀錄的內容封包不帶錄音（錄音另外傳，design §117）
    static func export(_ b: ExportBundle, to url: URL, includeAudio: Bool = true, progress: ((Double) -> Void)? = nil) throws {
        let dir = try Paths.makeTempDirectory()
        defer { try? FileManager.default.removeItem(at: dir) }
        let m = b.meeting
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]
        var audioName: String?
        if m.hasAudio && includeAudio {
            audioName = "audio.\(m.audioURL.pathExtension.lowercased())"
            try FileManager.default.copyItem(at: m.audioURL, to: dir.appendingPathComponent(audioName!))
        }
        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "dev"
        try encoder.encode(Manifest(format: formatVersion, app: version, exportedAt: Clock.now(), audio: audioName))
            .write(to: dir.appendingPathComponent("manifest.json"))
        try encoder.encode(MeetingJSON(
            title: m.title, titleLocked: m.titleLocked, meetingDate: m.meetingDate, participants: m.participants,
            sourceFilename: m.sourceFilename, durationSeconds: m.durationSeconds, templateId: m.templateId,
            userNotes: m.userNotes, channels: m.channels, folder: b.folderName, folderPath: b.folderPath.isEmpty ? nil : b.folderPath,
            language: m.language, notes: b.notes, notesBy: m.notesBy,
            speakers: b.speakers.map { SpeakerJSON(idx: $0.key, name: $0.value) }.sorted { $0.idx < $1.idx },
            bookmarks: b.bookmarks.map { BookmarkJSON(time: $0.time, label: $0.label) }))
            .write(to: dir.appendingPathComponent("meeting.json"))
        try encoder.encode(b.segments.map { SegmentJSON(start: $0.start, end: $0.end, text: $0.text, lowConfidence: $0.lowConfidence, speaker: $0.speaker) })
            .write(to: dir.appendingPathComponent("transcript.json"))
        // 參考文件、會議中的畫面（design §83.6）：原始檔不在了的那份不放（不然匯入時會被當成壞掉的封包）
        let documents = (b.documents + b.screens).filter { FileManager.default.fileExists(atPath: $0.fileURL.path) }
        if !documents.isEmpty {
            try FileManager.default.createDirectory(at: dir.appendingPathComponent("documents"), withIntermediateDirectories: true)
            let entries = documentEntries(documents)
            for (entry, document) in zip(entries, documents) {
                try FileManager.default.copyItem(at: document.fileURL, to: dir.appendingPathComponent(entry.file))
            }
            try encoder.encode(entries).write(to: dir.appendingPathComponent("documents.json"))
        }
        try Task.checkCancellation()
        progress?(0.1)
        let total = folderSize(dir)
        // 先寫暫存檔、成功才換掉（R120.2）：取消時存檔時選了取代的原本那份照樣在
        try ExportFile.replacing(url) { out in
            try ditto(["-c", "-k", "--norsrc", "--noextattr", "--noqtn", dir.path, out.path], watching: out) { written in
                progress?(0.1 + 0.89 * min(1, Double(written) / Double(max(1, total))))
            }
        }
        progress?(1)
    }

    /// folder：封包沒帶資料夾時放進的資料夾（目前正在看的那個）。封包帶的是名字（R118）：有完整路徑（folderPath）的照路徑一層一層找、
    /// 沒有就建（超過三層的放在第三層），只有名字的（舊封包）放第一層的同名資料夾（R153.8）。在背景執行（design §21.13）
    /// shared：從企業伺服器的分享匯入時，分享者和分享 id（design §99.4），跟會議一起寫進去
    /// 解開、檢查過的封包（匯入、雲端紀錄的套用共用）
    struct Unpacked {
        var dir: URL
        var info: MeetingJSON
        var segments: [SegmentJSON]
        var audioName: String?
        var documents: [DocumentJSON]
    }

    /// folderFromPackage：false 時不照封包裡的資料夾名字建資料夾（雲端紀錄用雲端的資料夾 id，名字可能是改名前的，design §117.3）
    /// inTransaction：整場的寫入包成一個交易，最後在同一個交易裡叫它（雲端紀錄記下資料夾、垃圾桶、雲端的版本，design §117.3）；
    /// 中途失敗、app 被結束都是整場沒進來，不會留下半場會議
    static func importPackage(_ url: URL, db: AppDatabase, folder: Int64? = nil, shared: (from: String, id: String)? = nil,
                              folderFromPackage: Bool = true, inTransaction: ((Int64) throws -> Void)? = nil) throws -> Meeting {
        let accessing = url.startAccessingSecurityScopedResource()
        defer { if accessing { url.stopAccessingSecurityScopedResource() } }
        let dir = try Paths.makeTempDirectory()
        defer { try? FileManager.default.removeItem(at: dir) }
        let unpacked = try unpack(url, into: dir)
        guard let inTransaction else { return try insert(unpacked, db: db, folder: folder, shared: shared, folderFromPackage: folderFromPackage) }
        // 交易退回時資料庫裡什麼都沒有，但複製好的文件原始檔要自己清
        var created: [String] = []
        do {
            return try db.transaction {
                let meeting = try insert(unpacked, db: db, folder: folder, shared: shared, folderFromPackage: folderFromPackage) { created.append($0) }
                try inTransaction(meeting.id!)
                return try db.meeting(meeting.id!) ?? meeting
            }
        } catch {
            created.forEach(db.removeDocumentFile)
            throw error
        }
    }

    /// 封包帶的資料夾（R153.8、design §128.4）：有 folderPath 照路徑放，只有 folder 的放第一層的同名資料夾；沒有是 nil。
    /// 同名的是共用資料夾時不放進去（createOwnFolder；放進共用資料夾要經過確認，design §126.2）
    static func packageFolder(_ info: MeetingJSON, db: AppDatabase) throws -> Int64? {
        if let path = info.folderPath, let id = try db.folderId(creatingPath: path) { return id }
        guard let name = info.folder?.trimmingCharacters(in: .whitespacesAndNewlines), !name.isEmpty else { return nil }
        return try db.createOwnFolder(name)
    }

    /// 解開的封包寫成新的一場。created：每放好一份文件的原始檔就回報它的位置（documents 底下）
    private static func insert(_ unpacked: Unpacked, db: AppDatabase, folder: Int64?, shared: (from: String, id: String)?, folderFromPackage: Bool,
                               created: (String) -> Void = { _ in }) throws -> Meeting {
        let dir = unpacked.dir
        let (info, segments, audioName, documents) = (unpacked.info, unpacked.segments, unpacked.audioName, unpacked.documents)

        let audioExt = audioName.map { Importer.safeExtension(URL(fileURLWithPath: $0)) }

        var meeting = try db.insertMeeting(Meeting(
            title: info.title, titleLocked: info.titleLocked, meetingDate: info.meetingDate, participants: info.participants,
            sourceFilename: info.sourceFilename, durationSeconds: info.durationSeconds, notesBy: info.notesBy,
            templateId: info.templateId, userNotes: info.userNotes, source: "package", channels: info.channels,
            folderId: try (folderFromPackage ? packageFolder(info, db: db) : nil) ?? folder,
            language: info.language ?? "zh",
            sharedFrom: shared?.from, sharedId: shared?.id),
            audioExtension: audioExt)
        do {
            if let audioName {
                try FileManager.default.copyItem(at: dir.appendingPathComponent(audioName), to: meeting.audioURL)
            }
            let id = meeting.id!
            try db.saveTranscript(id, segments: segments.enumerated().map { i, s in
                // 封包是別人給的：時間先限在合理的範圍（TimeFormat.sane）
                Segment(meetingId: id, seq: i, start: TimeFormat.sane(s.start), end: TimeFormat.sane(s.end), text: s.text,
                        lowConfidence: s.lowConfidence, speaker: s.speaker, kind: "final")
            }, duration: info.durationSeconds ?? 0, speakerCount: 0)
            for speaker in info.speakers { try db.renameSpeaker(id, idx: speaker.idx, name: speaker.name) }
            for bookmark in info.bookmarks { try db.addBookmark(id, time: TimeFormat.sane(bookmark.time), label: bookmark.label) }
            if let notes = info.notes { try db.saveNotes(id, notes: notes, by: info.notesBy, reason: String(localized: "匯入")) }
            try db.updateUserNotes(id, info.userNotes)
            for entry in documents { created(try addDocument(entry, from: dir, to: id, db: db)) }
            meeting = try db.meeting(id) ?? meeting
        } catch {
            try? db.deleteMeeting(meeting.id!)
            // 沒帶錄音的封包（只有文字的、雲端紀錄的內容封包）audioFile 是空的，audioURL 就是整個錄音資料夾：不能刪
            if audioName != nil { try? FileManager.default.removeItem(at: meeting.audioURL) }
            throw error
        }
        return meeting
    }

    /// 解開封包、檢查內容（design §20.10）：manifest、meeting、逐字稿、錄音檔的名字、參考文件都檢查過才回傳
    static func unpack(_ url: URL, into dir: URL) throws -> Unpacked {
        try ditto(["-x", "-k", url.path, dir.path])

        let decoder = JSONDecoder()
        guard let manifestData = try? Data(contentsOf: dir.appendingPathComponent("manifest.json")),
              let manifest = try? decoder.decode(Manifest.self, from: manifestData) else { throw PackageError.invalid(String(localized: "缺少 manifest.json")) }
        guard manifest.format <= formatVersion else { throw PackageError.tooNew(manifest.format) }
        guard let meetingData = try? Data(contentsOf: dir.appendingPathComponent("meeting.json")),
              let info = try? decoder.decode(MeetingJSON.self, from: meetingData) else { throw PackageError.invalid(String(localized: "缺少 meeting.json")) }
        // transcript.json 存在卻讀不出來就報錯，不要當成沒有逐字稿（design §20.10、R18.10）
        let transcriptURL = dir.appendingPathComponent("transcript.json")
        var segments: [SegmentJSON] = []
        if FileManager.default.fileExists(atPath: transcriptURL.path) {
            guard let data = try? Data(contentsOf: transcriptURL), let decoded = try? decoder.decode([SegmentJSON].self, from: data) else {
                throw PackageError.invalid(String(localized: "transcript.json 讀不出來"))
            }
            segments = decoded
        }
        // 錄音檔只接受封包裡的一般檔案：封包可能來自別人，路徑或符號連結可以指到這台電腦上的任何檔案
        var audioName: String?
        if let audio = manifest.audio {
            let name = (audio as NSString).lastPathComponent
            let values = try? dir.appendingPathComponent(name).resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey])
            guard name == audio, !name.isEmpty, !name.hasPrefix("."), values?.isRegularFile == true, values?.isSymbolicLink != true else {
                throw PackageError.invalid(String(localized: "封包裡的錄音檔不正確"))
            }
            audioName = name
        }
        // 參考文件（design §39.5）：先全部檢查過，再建立會議
        var documents: [DocumentJSON] = []
        let documentsURL = dir.appendingPathComponent("documents.json")
        if FileManager.default.fileExists(atPath: documentsURL.path) {
            guard let data = try? Data(contentsOf: documentsURL), let decoded = try? decoder.decode([DocumentJSON].self, from: data),
                  decoded.allSatisfy({ entry in
                      let values = try? dir.appendingPathComponent(entry.file).resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey])
                      return DocumentKind(rawValue: entry.kind) != nil && isSafeDocumentPath(entry.file)
                          && values?.isRegularFile == true && values?.isSymbolicLink != true
                  })
            else { throw PackageError.invalid(String(localized: "封包裡的文件不正確")) }
            documents = decoded
        }
        return Unpacked(dir: dir, info: info, segments: segments, audioName: audioName, documents: documents)
    }

    /// 封包裡的一份文件或畫面放進這場：寫資料庫、複製原始檔。回傳原始檔的位置（documents 底下）
    private static func addDocument(_ entry: DocumentJSON, from dir: URL, to id: Int64, db: AppDatabase) throws -> String {
        if let at = entry.at {
            // 會議中的畫面：照原本的時間和讀出來的文字放回去
            let screen = try db.addScreen(id, at: TimeFormat.sane(at))
            let destination = Paths.documentsDir.appendingPathComponent(screen.file)
            try? FileManager.default.removeItem(at: destination)   // 同 DocumentStore.save：退回的交易留下的
            try FileManager.default.createDirectory(at: destination.deletingLastPathComponent(), withIntermediateDirectories: true)
            try FileManager.default.copyItem(at: dir.appendingPathComponent(entry.file), to: destination)
            try db.setScreenText(screen.id!, text: entry.pages.joined(separator: "\n"))
            return screen.file
        }
        return try DocumentStore.save(dir.appendingPathComponent(entry.file), name: entry.name, kind: DocumentKind(rawValue: entry.kind)!,
                                      pages: entry.pages, ocr: entry.ocr, meetingId: id, db: db).file
    }

    /// 雲端紀錄（design §117.3）：把別台的版本套用到這台已經有的那場。會議的資訊、段落、說話者的名字、重點、筆記、會議紀錄、
    /// 參考文件和畫面換成封包的；這台才有的（說話者連到的認識的人、聲紋）照舊。錄音由呼叫的人處理。
    /// check 在交易的最前面叫：丟錯誤就整個不套用（下載、解壓縮的這段時間這台又改了）。
    /// 整個是一個交易，also 在同一個交易的最後叫（記下資料夾、垃圾桶、雲端的版本）：中途失敗、app 被結束，資料庫就是套用前的樣子，下一輪重來。
    /// 檔案：新的文件原始檔在交易裡複製（退回時清掉），舊的等交易成功才刪（documents 的 id 是 AUTOINCREMENT，新的不會用到舊的 id）。
    /// 封包沒有逐字稿、這台有，錄音是同一份（design §117.4）：那一台還沒拿到就改了別的，這台轉好的留著（說話者、語言、長度是一起的）。
    /// audioReplaced：套用之後這台的錄音要換成雲端那一份
    static func apply(_ url: URL, into id: Int64, db: AppDatabase, audioReplaced: Bool = false, check: (() throws -> Void)? = nil,
                      also: ((Applied) throws -> Void)? = nil) throws {
        let dir = try Paths.makeTempDirectory()
        defer { try? FileManager.default.removeItem(at: dir) }
        let unpacked = try unpack(url, into: dir)   // 解壓縮、檢查在交易外面（慢）
        let info = unpacked.info
        var created: [String] = [], removed: [String] = []
        do {
            try db.transaction {
                guard var meeting = try db.meeting(id) else { return }
                try check?()
                let had = try !db.segments(id).isEmpty
                let same = sameRecording(info, meeting, otherAudio: audioReplaced)
                let keep = had && same && unpacked.segments.isEmpty
                let applied = Applied(merged: keep || (same && info.notes == nil && meeting.decodedNotes != nil),
                                      jobsObsolete: (audioReplaced && !keep) || (!had && !unpacked.segments.isEmpty),
                                      transcribed: !had && !unpacked.segments.isEmpty)
                meeting.title = info.title
                meeting.titleLocked = info.titleLocked
                meeting.meetingDate = info.meetingDate
                meeting.participants = info.participants
                meeting.sourceFilename = info.sourceFilename
                if !keep { meeting.durationSeconds = info.durationSeconds }
                meeting.templateId = info.templateId
                meeting.userNotes = info.userNotes
                meeting.channels = info.channels
                if !keep { setLanguage(of: &meeting, to: info) }
                try db.updateMeeting(meeting)
                // 封包沒有逐字稿、錄音是同一份：這台的留著，還沒正式轉錄時的即時逐字稿也是
                if !unpacked.segments.isEmpty || !same { try replaceLines(of: id, with: unpacked, db: db) }
                for bookmark in try db.bookmarks(id) { try db.deleteBookmark(bookmark.id!) }
                for bookmark in info.bookmarks { try db.addBookmark(id, time: TimeFormat.sane(bookmark.time), label: bookmark.label) }
                // 會議紀錄一樣就不存（不多一個版本紀錄）
                if let notes = info.notes, notes != meeting.decodedNotes {
                    // 別台轉錄、整理好的換掉這台的草稿：不再是草稿（同 fill）
                    let settles = meeting.notesDraft != 0 && !unpacked.segments.isEmpty
                    try db.saveNotes(id, notes: notes, by: info.notesBy, reason: String(localized: "從其他裝置同步"),
                                     source: settles ? .generated : .edit, template: settles ? info.templateId : nil)
                }
                // 參考文件、畫面：整份換掉（舊的只先刪資料庫的列）
                for document in try db.documents(id) + db.screens(id) {
                    if let gone = try db.deleteDocumentRow(document.id!) { removed.append(gone.file) }
                }
                for entry in unpacked.documents { created.append(try addDocument(entry, from: dir, to: id, db: db)) }
                try also?(applied)
            }
        } catch {
            created.forEach(db.removeDocumentFile)
            throw error
        }
        removed.forEach(db.removeDocumentFile)
    }

    /// 這台改得比較晚、但還沒有逐字稿（design §117.4）：雲端那一份的拿過來（說話者、語言、長度是一起的），會議紀錄這台沒有、或只有草稿時也拿；
    /// 標題、日期、筆記這些照這台的。otherAudio：雲端的錄音跟這台的不是同一個檔，長度也不一樣（剪過）的話逐字稿對不上，不拿。
    /// also 在同一個交易的最後叫，帶有沒有拿到
    static func fill(_ url: URL, into id: Int64, db: AppDatabase, otherAudio: Bool, check: () throws -> Void, also: (Bool) throws -> Void) throws {
        let dir = try Paths.makeTempDirectory()
        defer { try? FileManager.default.removeItem(at: dir) }
        let unpacked = try unpack(url, into: dir)
        let info = unpacked.info
        try db.transaction {
            guard var meeting = try db.meeting(id) else { return }
            try check()
            let fills = try !unpacked.segments.isEmpty && db.segments(id).isEmpty && sameRecording(info, meeting, otherAudio: otherAudio)
            if fills {
                setLanguage(of: &meeting, to: info)
                try db.updateMeeting(meeting)
                try replaceLines(of: id, with: unpacked, db: db)
                if let notes = info.notes, meeting.notes == nil || meeting.notesDraft != 0 {
                    try db.saveNotes(id, notes: notes, by: info.notesBy, reason: String(localized: "從其他裝置同步"), source: .generated, template: info.templateId)
                }
            }
            try also(fills)
        }
    }

    /// 封包的逐字稿對不對得上這台的錄音：同一個檔，或不同的檔但長度一樣（只是壓縮過、重新轉檔）
    private static func sameRecording(_ info: MeetingJSON, _ meeting: Meeting, otherAudio: Bool) -> Bool {
        !otherAudio || abs((info.durationSeconds ?? 0) - (meeting.durationSeconds ?? 0)) <= 2
    }

    /// 別台改了語言（自己選的或偵測換的）：照它、當成選過的，「這場聽起來是…」的提示不留（design §138.3）
    private static func setLanguage(of meeting: inout Meeting, to info: MeetingJSON) {
        let language = info.language ?? "zh"
        guard meeting.language != language else { return }
        meeting.languageSource = LanguageSource.manual.rawValue
        meeting.detectedFrom = nil
        meeting.language = language
    }

    /// 段落換成封包的：說話者的名字、連到的人照編號保留，再換成封包的名字
    private static func replaceLines(of id: Int64, with unpacked: Unpacked, db: AppDatabase) throws {
        let info = unpacked.info
        let speakerCount = max(info.speakers.map(\.idx).max() ?? 0, unpacked.segments.compactMap(\.speaker).max() ?? 0)
        try db.saveTranscript(id, segments: unpacked.segments.enumerated().map { i, s in
            Segment(meetingId: id, seq: i, start: TimeFormat.sane(s.start), end: TimeFormat.sane(s.end), text: s.text,
                    lowConfidence: s.lowConfidence, speaker: s.speaker, kind: "final")
        }, duration: info.durationSeconds ?? 0, speakerCount: speakerCount)
        for speaker in info.speakers { try db.renameSpeaker(id, idx: speaker.idx, name: speaker.name) }
    }

    /// 套用別台的版本之後（在同一個交易裡交給 also）
    struct Applied: Equatable {
        /// 封包沒有的逐字稿、會議紀錄這台有、留著了：合起來的這一份要傳回雲端
        var merged = false
        /// 錄音換掉了，或別台已經轉錄好了：這台還在跑、排著的工作用的是舊的，做完會把剛套用的蓋掉
        var jobsObsolete = false
        /// 這台原本沒有逐字稿，拿到別台轉好的：這台的轉錄（沒轉成的也是）算做完
        var transcribed = false
    }

    private static func ditto(_ arguments: [String], watching output: URL? = nil, written: ((Int64) -> Void)? = nil) throws {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/ditto")
        process.arguments = arguments
        process.standardError = FileHandle.nullDevice
        try process.run()
        if let output {
            while process.isRunning {
                if Task.isCancelled {
                    process.terminate()
                    process.waitUntilExit()
                    try? FileManager.default.removeItem(at: output)
                    throw CancellationError()
                }
                written?(Int64((try? output.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0))
                Thread.sleep(forTimeInterval: 0.2)
            }
        }
        process.waitUntilExit()
        guard process.terminationStatus == 0 else { throw PackageError.invalid(String(localized: "壓縮檔讀寫失敗")) }
    }

    /// 資料夾裡所有檔案的大小（封包的進度用）
    private static func folderSize(_ dir: URL) -> Int64 {
        let files = FileManager.default.enumerator(at: dir, includingPropertiesForKeys: [.fileSizeKey])?.allObjects as? [URL] ?? []
        return files.reduce(0) { $0 + Int64((try? $1.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0) }
    }
}

/// 匯入逐字稿（srt、vtt、txt，R3.4）
enum TranscriptImporter {
    struct Parsed { var segments: [(start: Double, end: Double, text: String)] }

    static func parse(_ text: String, ext: String) -> Parsed {
        if ext == "txt" {
            let lines = text.components(separatedBy: .newlines).map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
            return Parsed(segments: lines.map { (0, 0, $0) })
        }
        // srt／vtt：時間碼行之後到空行之前是文字
        var segments: [(Double, Double, String)] = []
        let blocks = text.replacingOccurrences(of: "\r\n", with: "\n").components(separatedBy: "\n\n")
        for block in blocks {
            let lines = block.components(separatedBy: "\n")
            guard let index = lines.firstIndex(where: { $0.contains("-->") }) else { continue }
            let times = lines[index].components(separatedBy: "-->").map { $0.trimmingCharacters(in: .whitespaces) }
            guard times.count == 2, let start = seconds(times[0]), let end = seconds(times[1].components(separatedBy: " ")[0]) else { continue }
            let content = lines[(index + 1)...].joined(separator: " ").trimmingCharacters(in: .whitespaces)
            if !content.isEmpty { segments.append((start, end, content)) }
        }
        return Parsed(segments: segments)
    }

    /// 00:01:02,345 或 00:01:02.345 或 01:02.345
    static func seconds(_ text: String) -> Double? {
        let parts = text.replacingOccurrences(of: ",", with: ".").split(separator: ":").map { Double($0) }
        // Double("inf")、Double("nan") 也解得出來：不是有限的數字、負的都不算時間
        guard !parts.isEmpty, parts.allSatisfy({ $0?.isFinite == true && $0! >= 0 }) else { return nil }
        return TimeFormat.sane(parts.compactMap { $0 }.reduce(0) { $0 * 60 + $1 })
    }
}
