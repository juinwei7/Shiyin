import Foundation

/// 誰在用麥克風 → 什麼時候問要不要錄、說會議好像結束了（design §21.7、§153.2）。純邏輯：時間、誰在用、有沒有在錄都從外面給。
/// Windows 同一套（Shiyin.Services/MeetingCalls.cs），標準答案 util/meeting-calls.json
struct MeetingCalls {
    enum Event: Equatable {
        /// 開始開會、沒在錄。recorded：這次通話已經錄過一段（停掉的不能又自動開始），或拾音打開時就已經在開：只用問的（R184.7）
        case start(String, recorded: Bool)
        /// 自動開始這場錄音的 app 不到 1 分鐘就不用麥克風了（R184.4）。others：還在開會的別的 app
        case brief(String, others: [String])
        /// 錄音期間用過麥克風的都停了
        case stop(String)
    }

    /// 用滿幾秒算在開會、停滿幾秒算結束、自動開始的不到幾秒不留
    static let startsAfter: TimeInterval = 5
    static let endsAfter: TimeInterval = 10
    static let briefUnder: TimeInterval = 60

    private var activeSince: [String: Date] = [:]
    private var inactiveSince: [String: Date] = [:]
    /// 這次通話問過了的、錄過了的
    private var asked: Set<String> = []
    private var recorded: Set<String> = []
    private var usedDuringRecording: Set<String> = []
    private var stopReported = false
    /// 這場錄音是哪個 app 開會時自動開始的
    private var automatic: String?

    /// 有 app 在開會（停了還不到 10 秒的也算）
    var active: Bool { !activeSince.isEmpty }

    /// 現在正在用麥克風
    func isUsing(_ app: String) -> Bool { activeSince[app] != nil && inactiveSince[app] == nil }

    /// 因為這個 app 開會才開始錄的（按了提醒的「開始錄音」、自動開始）：算它用過，剛開始錄就掛掉也知道會議結束了
    mutating func startedRecording(for app: String, automatically: Bool) {
        if activeSince[app] != nil {
            usedDuringRecording.insert(app)
            recorded.insert(app)
        }
        automatic = automatically ? app : nil
    }

    /// 拾音剛打開、剛從「不用管」改回來時就已經在用的：不知道是不是自己停掉的，只用問的
    mutating func alreadyRunning(_ apps: Set<String>) { recorded.formUnion(apps) }

    /// 現在不能問（別的 app 正在倒數）：下一次看的時候再問
    mutating func askLater(_ app: String) { asked.remove(app) }

    /// 倒數到一半不用麥克風了：再用滿 5 秒要再問一次（很多會議 app 加入前的預覽畫面會先用一下）
    mutating func forget(_ app: String) {
        activeSince[app] = nil
        inactiveSince[app] = nil
        asked.remove(app)
        recorded.remove(app)
    }

    mutating func update(now: Date, using: Set<String>, recording: Bool, muted: Set<String>) -> [Event] {
        var events: [Event] = []
        if !recording { automatic = nil }
        for app in Set(activeSince.keys).union(using).sorted() {
            if using.contains(app) {
                inactiveSince[app] = nil
                let since = activeSince[app] ?? now
                activeSince[app] = since
                if recording {
                    usedDuringRecording.insert(app)
                    recorded.insert(app)
                    stopReported = false   // 斷線又連回來：之後真的結束時要再說一次（R184.8）
                } else if !asked.contains(app), !muted.contains(app), now.timeIntervalSince(since) >= Self.startsAfter {
                    asked.insert(app)
                    events.append(.start(app, recorded: recorded.contains(app)))
                }
            } else {
                let since = inactiveSince[app] ?? now
                inactiveSince[app] = since
                guard now.timeIntervalSince(since) >= Self.endsAfter else { continue }
                if app == automatic {
                    automatic = nil
                    if let start = activeSince[app], since.timeIntervalSince(start) < Self.briefUnder {
                        let others = activeSince.keys.filter { other in
                            other != app && inactiveSince[other].map { now.timeIntervalSince($0) < Self.endsAfter } ?? true
                        }
                        events.append(.brief(app, others: others.sorted()))
                    }
                }
                forget(app)
            }
        }
        if !recording {
            usedDuringRecording = []
            stopReported = false
        } else if !stopReported, let any = usedDuringRecording.min(), usedDuringRecording.allSatisfy({ activeSince[$0] == nil }) {
            stopReported = true
            events.append(.stop(any))
        }
        return events
    }
}
