import Foundation
import GRDB

/// 工作佇列（AppDatabase 照功能分檔，2026-12-01）
extension AppDatabase {
    // MARK: 工作

    @discardableResult
    func enqueue(_ meetingId: Int64, kind: JobKind, payload: String? = nil) throws -> Job {
        #if DEBUG
        // 啟動參數 -debugFailEnqueue YES：排工作失敗，驗證失敗時不會刪掉錄音（design §20.6）
        if UserDefaults.standard.bool(forKey: "debugFailEnqueue") {
            throw DatabaseError(resultCode: .SQLITE_FULL, message: "debugFailEnqueue")
        }
        #endif
        return try pool.write { db in
            var job = Job(meetingId: meetingId, kind: kind, payload: payload)
            try job.insert(db)
            return job
        }
    }

    /// 這條線排隊中的工作，照拿的順序：priority 大的先，一樣的照 id（design §96.1）
    private static func queued(_ lane: JobLane) -> QueryInterfaceRequest<Job> {
        let kinds = JobKind.allCases.filter { $0.lane == lane }.map(\.rawValue)
        return Job.filter(Column("status") == JobStatus.queued.rawValue && kinds.contains(Column("kind")))
            .order(Column("priority").desc, Column("id"))
    }

    /// 取出下一個排隊的工作，改成 running。模型還沒下載好的語言也照樣轉錄（先用 macOS 內建辨識，design §21.17）
    func claimNext(lane: JobLane) throws -> Job? {
        // 先用讀的看有沒有排隊的（design §118.3）：閒著的時候每條線每 2 秒來問一次，不用每次都開寫入交易；
        // 背景有長的寫入（重建搜尋索引、存逐字稿）時讀不會被擋，主執行緒不會卡在這裡等它寫完
        guard try pool.read({ try Self.queued(lane).fetchCount($0) > 0 }) else { return nil }
        return try pool.write { db in
            guard var job = try Self.queued(lane).fetchOne(db) else { return nil }
            job.status = .running
            job.startedAt = Clock.now()
            try job.update(db)
            return job
        }
    }

    /// 轉錄線排隊中的工作（轉錄、壓縮、重新辨識說話者），照拿的順序（design §96.1）
    func transcriptionQueue() throws -> [Job] {
        try pool.read { db in try Self.queued(.transcribe).fetchAll(db) }
    }

    /// 先轉錄這場（design §96.1、R122）：這幾場會議排隊中的轉錄排到轉錄線最前面，彼此照原本的先後；
    /// 執行中的不動。回傳挑出的工作 id（新的順序），沒有排隊的轉錄時是空的
    @discardableResult
    func prioritizeTranscription(_ meetingIds: [Int64]) throws -> [Int64] {
        let wanted = Set(meetingIds)
        return try pool.write { db in
            let queue = try Self.queued(.transcribe).fetchAll(db)
            let picked = queue.filter { $0.kind == .transcribe && wanted.contains($0.meetingId) }.compactMap(\.id)
            guard !picked.isEmpty else { return [] }
            let top = queue.map(\.priority).max() ?? 0
            for (i, id) in picked.enumerated() {
                try db.execute(sql: "UPDATE jobs SET priority = ? WHERE id = ?", arguments: [top + picked.count - i, id])
            }
            return picked
        }
    }

    /// 執行中的工作改回排隊，排在所有排隊中的工作前面：下次打開先跑它（design §96.1、R122.4）
    private static func requeue(_ db: Database) throws {
        let top = try Int.fetchOne(db, sql: "SELECT COALESCE(MAX(priority), 0) FROM jobs WHERE status = 'queued'") ?? 0
        try db.execute(sql: "UPDATE jobs SET status = 'queued', started_at = NULL, priority = ? WHERE status = 'running'", arguments: [top + 1])
    }

    /// errorKind：錯誤的種類（Error.logSummary），回報問題時用，不含內容（design §21.9）
    func finish(_ jobId: Int64, status: JobStatus, error: String? = nil, errorKind: String? = nil) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE jobs SET status = ?, error = ?, error_kind = ?, finished_at = ? WHERE id = ?",
                           arguments: [status.rawValue, error, errorKind, Clock.now(), jobId])
        }
    }

    /// 工作的 payload 換掉（企業伺服器的工作 id，design §36.3）
    func setJobPayload(_ jobId: Int64, _ payload: String?) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE jobs SET payload = ? WHERE id = ?", arguments: [payload, jobId])
        }
    }

    /// app 啟動時：上次沒跑完的工作改回排隊
    /// 啟動時：還是 running 的工作表示上次執行時拾音意外結束（design §20.5、D26）。
    /// 意外結束累計 2 次就標成失敗，不再自動重跑；不到 2 次才改回排隊
    func requeueRunning() throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE jobs SET crashes = crashes + 1 WHERE status = 'running'")
            try db.execute(sql: "UPDATE jobs SET status = 'failed', error = ?, finished_at = ? WHERE status = 'running' AND crashes >= 2",
                           arguments: [String(localized: "執行這個工作時拾音意外結束了 2 次，已經停止自動重試。可以按「重試」再試一次。"), Clock.now()])
            try Self.requeue(db)
        }
    }

    /// 正常結束拾音時：執行中的工作改回排隊，下次開啟從頭重跑，不算意外結束（design §20.5）
    func releaseRunning() throws {
        try pool.write { db in try Self.requeue(db) }
    }

    /// 取消這場會議所有排隊中、執行中的工作，回傳原本執行中的工作 id
    func cancelJobs(_ meetingId: Int64) throws -> [Int64] {
        try pool.write { db in
            let running = try Int64.fetchAll(db, sql: "SELECT id FROM jobs WHERE meeting_id = ? AND status = 'running'",
                                              arguments: [meetingId])
            try db.execute(sql: """
                UPDATE jobs SET status = 'cancelled', finished_at = ?
                WHERE meeting_id = ? AND status IN ('queued', 'running')
                """, arguments: [Clock.now(), meetingId])
            return running
        }
    }

    /// 這台沒有逐字稿、別台轉好的剛同步過來（design §117.3）：這台的轉錄不用了，在跑、排著、沒轉成的都算做完，
    /// 不然逐字稿都在了，列表和會議頁還一直寫「轉錄失敗」「已取消轉錄」。其他排著、在跑的工作取消；
    /// 沒整理成的（沒有逐字稿時的草稿、整理）也是，不然會改寫「整理失敗」。
    /// 回傳原本執行中的工作 id、還留在伺服器上的（呼叫的人刪掉）
    func supersedeJobs(_ meetingId: Int64) throws -> (running: [Int64], serverJobs: [String]) {
        try pool.write { db in
            let serverJobs = try Self.forgetTranscriptions(db, meetingId)   // 標成做完就分不出哪些還留在伺服器上，先拿
            let running = try Int64.fetchAll(db, sql: "SELECT id FROM jobs WHERE meeting_id = ? AND status = 'running'", arguments: [meetingId])
            try db.execute(sql: """
                UPDATE jobs SET status = 'done', error = NULL, error_kind = NULL, payload = NULL, finished_at = ?
                WHERE meeting_id = ? AND kind = 'transcribe' AND status <> 'done'
                """, arguments: [Clock.now(), meetingId])
            try db.execute(sql: """
                UPDATE jobs SET status = 'cancelled', error = NULL, error_kind = NULL, finished_at = ?
                WHERE meeting_id = ? AND (status IN ('queued', 'running') OR (kind = 'summarize' AND status = 'failed'))
                """, arguments: [Clock.now(), meetingId])
            return (running, serverJobs)
        }
    }

    /// 這場會議有沒有排隊中或執行中的某種工作
    func hasActiveJob(_ meetingId: Int64, kind: JobKind) throws -> Bool {
        try pool.read { db in
            try Job.filter(Column("meeting_id") == meetingId && Column("kind") == kind.rawValue
                           && [JobStatus.queued.rawValue, JobStatus.running.rawValue].contains(Column("status"))).fetchCount(db) > 0
        }
    }

    /// 有沒有某個語言的會議在排隊等轉錄
    func hasQueuedTranscribe(language: MeetingLanguage) throws -> Bool {
        try pool.read { db in
            try Bool.fetchOne(db, sql: """
                SELECT EXISTS (SELECT 1 FROM jobs j JOIN meetings m ON m.id = j.meeting_id
                               WHERE j.status = 'queued' AND j.kind = 'transcribe' AND m.language = ?)
                """, arguments: [language.rawValue]) ?? false
        }
    }

    func jobStatus(_ jobId: Int64) throws -> JobStatus? {
        try pool.read { db in try Job.fetchOne(db, key: jobId)?.status }
    }

    func activeJobs() throws -> [Job] {
        try pool.read { db in
            try Job.filter(["queued", "running"].contains(Column("status"))).order(Column("id")).fetchAll(db)
        }
    }
}
