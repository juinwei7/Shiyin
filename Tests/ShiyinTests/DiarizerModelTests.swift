import FluidAudio
import XCTest
@testable import Shiyin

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
}
