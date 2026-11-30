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
/// remoteId 是企業伺服器上還沒拿到結果的工作（design §36.3），app 重開時接著傳、接著等
struct TranscribePayload: Codable {
    var until: Double?
    var remoteId: String?
}
