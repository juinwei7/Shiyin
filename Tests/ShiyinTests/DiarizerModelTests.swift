import FluidAudio
import XCTest
@testable import Shiyin

/// FluidAudio 也有一個叫 Diarizer 的
private typealias Diarizer = Shiyin.Diarizer

/// 說話者辨識的模型照會議語言（R181.2、design §61.2）
final class DiarizerModelTests: ShiyinTestCase {
    func testOnlyEnglishUsesNemotron() {
        for language in MeetingLanguage.allCases {
            XCTAssertEqual(Diarizer.model(for: language), language == .en ? .nemotron : .standard, language.rawValue)
            // languages.json 的值都要認得：寫錯字會默默變成標準的
            XCTAssertNotNil(Diarizer.Model(rawValue: language.profile.diarization), language.rawValue)
        }
    }

    /// Nemotron-3 固定下載評估過的那一版，不跟著 main 變。模型庫換了 repo 名稱、不看這張表時會紅
    func testNemotronRevisionIsPinned() {
        Diarizer.pinModelRevisions()
        XCTAssertEqual(ModelRegistry.revisionOverrides[Repo.nemotron3Diarization.remotePath], Diarizer.nemotronRevision)
        XCTAssertEqual(Diarizer.nemotronRevision.count, 40)
    }

    /// 英文會議填了「大約幾個人」，Nemotron-3 分得比那個數字少、標準流程分得比較多時用標準的（R87.3）：
    /// 人數只有標準流程會照著做，不然按「重新辨識說話者…」選 4 個人，出來還是一樣的 2 位
    func testRequestedSpeakerCountFallsBackToStandard() {
        XCTAssertNil(combine(standard: 4, nemotron: 2, minSpeakers: 4))
        XCTAssertNil(combine(standard: 3, nemotron: 2, minSpeakers: 4), "沒分到 4 位，還是比較接近")
        XCTAssertEqual(combine(standard: 4, nemotron: 4, minSpeakers: 4)?.model, .nemotron)
        XCTAssertEqual(combine(standard: 4, nemotron: 5, minSpeakers: 4)?.model, .nemotron)
        XCTAssertEqual(combine(standard: 2, nemotron: 2, minSpeakers: 4)?.model, .nemotron, "標準的也只分出 2 位：換了沒有比較好")
        XCTAssertEqual(combine(standard: 4, nemotron: 2, minSpeakers: nil)?.model, .nemotron, "沒填人數：照舊用 Nemotron-3")
    }

    /// 最多分 8 人：分滿了、標準流程分出更多人時用標準的
    func testMoreThanEightSpeakersFallsBackToStandard() {
        XCTAssertNil(combine(standard: 9, nemotron: 8))
        XCTAssertEqual(combine(standard: 8, nemotron: 8)?.model, .nemotron)
        XCTAssertNil(combine(standard: 3, nemotron: 0), "Nemotron-3 什麼都沒分出來")
    }

    /// 「說話者可能分得不夠」看的是標準流程有沒有把不同的人併在一起（§24.5）：Nemotron-3 分出比較多人時不提醒
    func testMergeHintDroppedWhenNemotronSeparatesMore() {
        XCTAssertNil(combine(standard: 1, nemotron: 4)?.quality)
        XCTAssertNotNil(combine(standard: 4, nemotron: 4)?.quality)
        XCTAssertNotNil(combine(standard: 4, nemotron: 3)?.quality)
    }

    /// 只出聲零點幾秒的不算一位：逐字稿上一句都分不到，算進去的話填 4 個人還是只看到 3 位、該提醒的也不提醒
    func testNoiseIsNotCountedAsASpeaker() {
        XCTAssertNil(combine(standard: 5, nemotron: 3, noise: 0.3, minSpeakers: 4), "看得到的只有 3 位")
        XCTAssertNotNil(combine(standard: 1, nemotron: 1, noise: 0.3)?.quality, "還是併在一起，照樣提醒")
        XCTAssertNil(combine(standard: 8, nemotron: 7, noise: 0.3), "8 個位置用完了，雜訊佔掉的也算：後面的人沒有位置")
        XCTAssertEqual(combine(standard: 7, nemotron: 7, noise: 0.3)?.model, .nemotron, "用完了，但是標準的沒有分出更多人")
        XCTAssertNil(combine(standard: 1, nemotron: 1, noise: 1.5)?.quality, "說了 1 秒以上的算一位")
        XCTAssertEqual(combine(standard: 1, nemotron: 0, noise: 0.5)?.model, .nemotron, "很短的錄音：人數算起來是 0，照舊用 Nemotron-3 的時段")
    }

    /// 每位說話者說 10 秒，一個接一個；noise：最後多一位只出聲這麼久的
    private func combine(standard: Int, nemotron: Int, noise: Double? = nil, minSpeakers: Int? = nil) -> Diarizer.Output? {
        func turns(_ count: Int, noise: Double? = nil) -> [Diarizer.Turn] {
            let start = Double(count) * 10
            return (0..<count).map { Diarizer.Turn(speaker: $0 + 1, start: Double($0) * 10, end: Double($0 + 1) * 10) }
                + (noise.map { [Diarizer.Turn(speaker: count + 1, start: start, end: start + $0)] } ?? [])
        }
        let quality = Diarizer.Quality(collisionRate: 1, multiSpeakerChunks: 50, cohesion: 0.5, clusters: standard, chunks: 100)
        let output = Diarizer.Output(turns: turns(standard), voiceprints: [:], speechSeconds: [:], quality: quality)
        return Diarizer.combine(standard: output, nemotron: turns(nemotron, noise: noise), minSpeakers: minSpeakers)
    }
}
