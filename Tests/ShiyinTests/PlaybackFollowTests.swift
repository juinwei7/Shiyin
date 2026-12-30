import XCTest
@testable import Shiyin

/// 播放跟隨（R20.3.2、design §21.12）：什麼時候捲過去、什麼時候出現「回到播放位置」。情況同 Windows 的 PlaybackFollowTests
final class PlaybackFollowTests: ShiyinTestCase {
    private var follow = PlaybackFollow()
    /// 清單裡有 1～100 句，畫面上看得到這幾句；hidden 是被說話者篩選、精簡版藏起來的
    private var screen: ClosedRange<Int64> = 1...5
    private var hidden: Set<Int64> = []

    private func play(_ id: Int64?, jumped: Bool = false, on: Bool = true) -> Bool {
        follow.play(id, jumped: jumped, on: on) { [screen, hidden] in (1...100).contains($0) && !hidden.contains($0) ? screen.contains($0) : nil }
    }

    /// 使用者捲到別的地方，正在播的是 id
    private func scroll(to range: ClosedRange<Int64>, playing id: Int64) {
        screen = range
        follow.looked(isShown: range.contains(id))
    }

    func testFollowsWhileThePlayingSentenceIsOnScreen() {
        for id in Int64(1)...6 { XCTAssertTrue(play(id), "第 \(id) 句：第 6 句還在畫面下面，上一句看得到，照樣捲過去") }
        XCTAssertFalse(follow.away)
    }

    func testScrollingAwayStopsAndComingBackResumes() {
        _ = play(3)
        scroll(to: 40...45, playing: 3)
        XCTAssertTrue(follow.away)
        XCTAssertFalse(play(4))
        XCTAssertTrue(follow.away)
        XCTAssertTrue(play(40), "播到畫面上的這幾句了：自己接回來跟")
        scroll(to: 60...65, playing: 40)
        scroll(to: 39...44, playing: 40)
        XCTAssertFalse(follow.away)
        XCTAssertTrue(play(41))
        scroll(to: 60...65, playing: 41)
        follow.returned()
        XCTAssertFalse(follow.away)
    }

    func testSeekingResumes() {
        _ = play(3)
        scroll(to: 40...45, playing: 3)
        XCTAssertTrue(play(80, jumped: true))
        XCTAssertFalse(follow.away)
        screen = 78...82
        XCTAssertFalse(play(80, jumped: true), "跳到正在播的同一句，看得到就不用捲")
        scroll(to: 1...5, playing: 80)
        XCTAssertTrue(play(80, jumped: true), "捲走了，再按一次同一個重點標記")
        XCTAssertFalse(follow.away)
    }

    /// 播完捲到別處再按播放：回到開頭、第一句過幾秒才開始，播到第一句時捲回去
    func testPlayingAgainFromTheStart() {
        _ = play(100)
        screen = 40...45
        XCTAssertFalse(play(nil, jumped: true, on: false))
        XCTAssertFalse(play(nil))
        XCTAssertTrue(play(1))
        XCTAssertFalse(follow.away)
    }

    /// 暫停時換了位置，之後才按播放：不拉走，看不到正在播的那一句就出現按鈕；看得到就跟
    func testSeekWhilePausedDoesNotPullLater() {
        _ = play(3)
        XCTAssertFalse(play(80, jumped: true, on: false))
        screen = 40...45
        XCTAssertFalse(play(80))
        XCTAssertTrue(follow.away)

        XCTAssertFalse(play(20, jumped: true, on: false))
        screen = 18...22
        XCTAssertTrue(play(20))
        XCTAssertFalse(follow.away)
        screen = 19...21
        XCTAssertTrue(play(22), "上一句看得到")
    }

    /// 還沒播過也一樣：搜尋結果點進來（換了位置、沒在播），那一句露出來過，捲到別的地方看，按播放不拉走
    func testFirstPlayAfterSeekWhilePaused() {
        // 換位置的時候還沒捲到，之後才露出來
        XCTAssertFalse(play(30, jumped: true, on: false))
        screen = 28...32
        follow.seen(30)
        screen = 60...65
        XCTAssertFalse(play(30), "同一句，看不看得到由捲動那邊記")
        follow.looked(isShown: false)
        XCTAssertFalse(play(31))
        XCTAssertTrue(follow.away)

        // 換過去的時候就在畫面上
        follow = PlaybackFollow()
        screen = 28...32
        XCTAssertFalse(play(30, jumped: true, on: false))
        screen = 60...65
        XCTAssertFalse(play(30))
        XCTAssertFalse(play(31))
        XCTAssertTrue(follow.away)

        // 停在那一句沒捲開：照樣跟
        follow = PlaybackFollow()
        screen = 28...32
        XCTAssertFalse(play(30, jumped: true, on: false))
        XCTAssertFalse(play(30))
        XCTAssertTrue(play(31))
        XCTAssertFalse(follow.away)
    }

    /// 暫停著，從別的分頁切回來：清單從最上面開始，那一句沒露出來過，不是使用者捲走的，按播放就捲過去
    func testPlayAfterComingBackToTheTab() {
        XCTAssertFalse(play(30, jumped: true, on: false))
        XCTAssertTrue(play(30))
        XCTAssertFalse(follow.away)
    }

    /// 暫停、捲走、再按播放：是同一句，看不看得到由捲動那邊記
    func testPauseAndResume() {
        _ = play(3)
        XCTAssertFalse(play(3, on: false))
        XCTAssertFalse(play(3))
        XCTAssertFalse(follow.away)
        scroll(to: 40...45, playing: 3)
        XCTAssertFalse(play(3))
        XCTAssertTrue(follow.away)
    }

    /// 改字、選從哪裡拆的時候播過的句子不算：本來在跟的改完照樣跟，本來就捲走的不拉走
    func testEditingKeepsWhatItWas() {
        _ = play(3)
        for id in Int64(4)...12 { XCTAssertFalse(play(id, on: false)) }
        XCTAssertTrue(play(13), "播到畫面外了，改之前跟的那一句還在畫面上")

        scroll(to: 40...45, playing: 13)
        XCTAssertFalse(play(14, on: false))
        XCTAssertFalse(play(15))
        XCTAssertTrue(follow.away)
    }

    /// 說話者篩選、精簡版藏起來的句子跳過，下一句列著的照原本的；跳到藏起來的句子，播到列著的那一句再捲
    func testHiddenSentencesAreSkipped() {
        hidden = [6, 7]
        _ = play(5)
        XCTAssertFalse(play(6))
        XCTAssertFalse(play(7))
        XCTAssertTrue(play(8))
        scroll(to: 40...45, playing: 8)
        hidden = [9]
        XCTAssertFalse(play(9))
        XCTAssertFalse(play(10))
        XCTAssertTrue(follow.away)
        hidden = [10]
        XCTAssertFalse(play(11), "換了篩選，上一次跟的那一句不在清單裡了：捲走的不拉回來")
        XCTAssertTrue(follow.away)

        hidden = [70, 71]
        XCTAssertFalse(play(70, jumped: true))
        XCTAssertFalse(play(71))
        XCTAssertTrue(play(72))
        XCTAssertFalse(follow.away)
    }

    /// 重新轉錄：每一句都是新的
    func testReplacedSentencesKeepFollowing() {
        _ = play(3)
        hidden = Set(1...50)
        screen = 51...55
        XCTAssertTrue(play(90))
        XCTAssertFalse(follow.away)
    }
}
