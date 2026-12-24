import Foundation

/// 工作的 payload（jobs.payload 的 JSON）
struct RevisePayload: Codable {
    var answers: [ReviewAnswer]
}

/// 整理工作的 payload：draft 是用即時逐字稿整理草稿（design §21.3）；people 是只補上每個人的重點，其他段落不動（design §66）；
/// review 是再找不確定的地方，只加待確認（design §88）
struct SummarizePayload: Codable {
    var draft = false
    var people = false
    var review = false

    init(draft: Bool = false, people: Bool = false, review: Bool = false) { (self.draft, self.people, self.review) = (draft, people, review) }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        draft = (try? c.decode(Bool.self, forKey: .draft)) ?? false
        people = (try? c.decode(Bool.self, forKey: .people)) ?? false
        review = (try? c.decode(Bool.self, forKey: .review)) ?? false
    }

    /// 「重試」要排的 payload：草稿改排正式整理。草稿算進狀態時正式逐字稿已經好了，再排草稿會直接跳過、還是沒有紀錄（design §21.3）
    static func retrying(_ payload: String?) -> String? {
        let old = try? JSONDecoder().decode(SummarizePayload.self, from: Data((payload ?? "{}").utf8))
        return old?.draft == true ? nil : payload
    }

    /// people、review 是 false 時不寫：草稿的 payload 跟以前一字不差
    func encode(to encoder: Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(draft, forKey: .draft)
        if people { try c.encode(true, forKey: .people) }
        if review { try c.encode(true, forKey: .review) }
    }

    private enum CodingKeys: String, CodingKey { case draft, people, review }
}

/// 轉錄工作的 payload（design §35.3）：until 是只轉錄到第幾秒（沒人說話太久而自動停止的錄音）；
/// remoteId 是企業伺服器上還沒拿到結果的工作（design §36.3），app 重開時接著傳、接著等；
/// detected、detectedFrom 是送上去時整場確認換的語言、換掉之前的（design §138.3）：接著等的不再偵測，轉好了才寫進會議
struct TranscribePayload: Codable {
    var until: Double?
    var remoteId: String?
    var detected: String?
    var detectedFrom: String?

    /// 失敗、取消之後再轉一次的 payload（design §138.3）。取消的、使用者自己選過語言的當成重新送：伺服器上那份是之前的語言
    /// （取消時刪了，連不上時可能沒刪掉）；其他的接著拿
    static func retrying(_ payload: String?, cancelled: Bool, languageChosen: Bool) -> String? {
        guard cancelled || languageChosen, let payload, var old = try? JSONDecoder().decode(TranscribePayload.self, from: Data(payload.utf8)) else { return payload }
        (old.remoteId, old.detected, old.detectedFrom) = (nil, nil, nil)
        return (try? JSONEncoder().encode(old)).map { String(decoding: $0, as: UTF8.self) } ?? payload
    }

    /// 記下（或清掉）伺服器上的工作；語言跟著它，不在伺服器上了就重新偵測
    func with(remoteId: String?, detected: MeetingLanguage?, from original: MeetingLanguage) -> TranscribePayload {
        var updated = self
        updated.remoteId = remoteId
        updated.detected = remoteId == nil ? nil : detected?.rawValue
        updated.detectedFrom = updated.detected == nil ? nil : original.rawValue
        return updated
    }
}
