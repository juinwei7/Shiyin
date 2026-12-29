import XCTest
@testable import Shiyin

/// 從網址匯入影片、音檔（R156、design §131.7）：同 Windows 的 MediaImportTests
final class MediaImportTests: ShiyinTestCase {
    /// 網址分類：整段文字取第一個 http、https 網址；結尾是拾音讀得了的副檔名就直接下載，其他交給 yt-dlp
    func testParse() {
        XCTAssertEqual(MediaLink.parse("https://www.youtube.com/watch?v=aqz-KE-bpKQ"),
                       .site(URL(string: "https://www.youtube.com/watch?v=aqz-KE-bpKQ")!))
        XCTAssertEqual(MediaLink.parse("講座錄影（https://youtu.be/abc123）請看"), .site(URL(string: "https://youtu.be/abc123")!))
        XCTAssertEqual(MediaLink.parse("http://example.com/talk.MP3"), .direct(URL(string: "http://example.com/talk.MP3")!))
        XCTAssertEqual(MediaLink.parse("https://cdn.example.com/a/b/lecture.m4a?token=1"),
                       .direct(URL(string: "https://cdn.example.com/a/b/lecture.m4a?token=1")!))
        XCTAssertEqual(MediaLink.parse("先看 shiyin://share?x=1 再看 https://podcasts.example.com/ep/1"),
                       .site(URL(string: "https://podcasts.example.com/ep/1")!))
        XCTAssertNil(MediaLink.parse("ftp://example.com/a.mp3"))
        XCTAssertNil(MediaLink.parse("沒有網址"))
        XCTAssertNil(MediaLink.parse(""))
    }

    /// 顯示、log 用的網站名稱：去掉 www.、m.，小寫
    func testSiteName() {
        XCTAssertEqual(MediaLink.siteName(URL(string: "https://WWW.YouTube.com/watch?v=1")!), "youtube.com")
        XCTAssertEqual(MediaLink.siteName(URL(string: "https://m.youtube.com/watch?v=1")!), "youtube.com")
        XCTAssertEqual(MediaLink.siteName(URL(string: "https://podcasts.apple.com/tw/podcast/x")!), "podcasts.apple.com")
    }

    /// `yt-dlp -J` 的輸出（2026-12-08 實測 YouTube 的回應，只留用到的欄位）
    func testDecodeInfo() throws {
        let url = URL(string: "https://www.youtube.com/watch?v=aqz-KE-bpKQ")!
        let json = """
            {"_type": "video", "title": "Big Buck Bunny 60fps 4K - Official Blender Foundation Short Film", "duration": 635,
             "uploader": "Blender", "upload_date": "20141110", "extractor_key": "Youtube", "live_status": "not_live", "is_live": false}
            """
        let info = try XCTUnwrap(MediaInfo.decode(Data(json.utf8), url: url))
        XCTAssertEqual(info, MediaInfo(title: "Big Buck Bunny 60fps 4K - Official Blender Foundation Short Film", duration: 635,
                                       uploader: "Blender", uploadDate: "2014-11-10", site: "youtube.com"))
        // 播放清單、直播：預覽時說明不能匯入
        XCTAssertEqual(MediaInfo.decode(Data(#"{"_type": "playlist", "title": "清單"}"#.utf8), url: url)?.isPlaylist, true)
        XCTAssertEqual(MediaInfo.decode(Data(#"{"title": "直播", "live_status": "is_live"}"#.utf8), url: url)?.isLive, true)
        XCTAssertEqual(MediaInfo.decode(Data(#"{"title": "預告", "live_status": "is_upcoming"}"#.utf8), url: url)?.isLive, true)
        // 沒有標題用網站名稱；日期格式不對就不用；上傳者沒有時用頻道
        let bare = try XCTUnwrap(MediaInfo.decode(Data(#"{"upload_date": "2014", "channel": "頻道"}"#.utf8), url: url))
        XCTAssertEqual(bare.title, "youtube.com")
        XCTAssertNil(bare.uploadDate)
        XCTAssertEqual(bare.uploader, "頻道")
        XCTAssertNil(MediaInfo.decode(Data("null".utf8), url: url))
    }

    /// 下載時標準輸出的一行（design §131.5）
    func testParseLine() {
        XCTAssertEqual(MediaTool.parseLine("SHIYIN 1024 30767611 NA"), .progress(1024.0 / 30767611))
        XCTAssertEqual(MediaTool.parseLine("SHIYIN 500 NA 1000"), .progress(0.5))
        XCTAssertEqual(MediaTool.parseLine("SHIYIN 2000 1000 NA"), .progress(1))
        XCTAssertNil(MediaTool.parseLine("SHIYIN 500 NA NA"))
        XCTAssertNil(MediaTool.parseLine("[download] 50%"))
        XCTAssertEqual(MediaTool.parseLine("FILE /tmp/x/media.m4a\n"), .file("/tmp/x/media.m4a"))
    }

    /// 失敗的原因看 yt-dlp 的欄位（R156.9、design §149.5；2026-12-29 用 yt-dlp 2026.12.12 實測，只留用到的欄位）
    func testExplain() throws {
        func explain(_ json: String) throws -> String? {
            MediaTool.explain(try XCTUnwrap(JSONSerialization.jsonObject(with: Data(json.utf8)) as? [String: Any]))
        }
        // 私人、不存在、地區限制、有版權保護：沒有任何格式
        XCTAssertEqual(try explain(#"{"live_status": null, "availability": null, "formats": []}"#), "這部影片拿不到聲音：可能不存在、不公開，或在這個地區看不到")
        XCTAssertEqual(try explain(#"{"live_status": "not_live", "availability": "public", "formats": []}"#), "這部影片拿不到聲音：可能不存在、不公開，或在這個地區看不到")
        XCTAssertEqual(try explain(#"{"live_status": "not_live", "availability": "needs_auth", "formats": []}"#), "這部影片要登入才看得到，拾音沒辦法下載")
        XCTAssertEqual(try explain(#"{"live_status": "is_live", "availability": "public", "format_id": "94", "formats": [{}]}"#), "直播中、還沒開始的影片不能匯入")
        XCTAssertEqual(try explain(#"{"live_status": "is_upcoming", "formats": []}"#), "直播中、還沒開始的影片不能匯入")
        // 有格式但挑不到拾音讀得了的
        XCTAssertEqual(try explain(#"{"live_status": "not_live", "availability": "public", "formats": [{}, {}]}"#), "這個網址沒有拾音讀得了的聲音格式")
        // 讀得到、挑得到：不是這部影片的問題
        XCTAssertNil(try explain(#"{"live_status": "not_live", "availability": "public", "format_id": "140", "formats": [{}]}"#))
        XCTAssertNil(try explain(#"{"_type": "playlist"}"#))
    }

    /// 欄位、自己連一次的結果、認不認得這個網站 → 原因（design §149.5）
    func testReason() {
        let good: [String: Any] = ["format_id": "0", "formats": [["format_id": "0"]]]
        XCTAssertEqual(MediaTool.reason(info: ["formats": [Any](), "live_status": "is_live"], page: .status(200), supported: true), "直播中、還沒開始的影片不能匯入")
        XCTAssertEqual(MediaTool.reason(info: nil, page: .unreachable, supported: false), "網路連不上，請確認網路再試一次")
        for status in [404, 410] { XCTAssertEqual(MediaTool.reason(info: nil, page: .status(status), supported: false), "影片不存在、被刪除或不公開") }
        XCTAssertEqual(MediaTool.reason(info: nil, page: .status(200), supported: false), "拾音不支援這個網站的網址")
        // 一般網頁裡嵌的影片：yt-dlp 只用 generic 就讀得到，下載到一半失敗不是「不支援」
        XCTAssertNil(MediaTool.reason(info: good, page: .status(200), supported: false))
        // 網頁自己就不正常（擋下來、伺服器壞了）、認得的網站、查不到：不下結論
        XCTAssertNil(MediaTool.reason(info: nil, page: .status(403), supported: false))
        XCTAssertNil(MediaTool.reason(info: nil, page: .status(503), supported: false))
        XCTAssertNil(MediaTool.reason(info: nil, page: .unknown, supported: false))
        XCTAssertNil(MediaTool.reason(info: nil, page: .status(200), supported: true))
        XCTAssertNil(MediaTool.reason(info: nil, page: .status(200), supported: nil))
    }

    /// 欄位說不出原因：附 yt-dlp 最後一行 ERROR: 的內容，不拿它判斷
    func testUnexplained() {
        XCTAssertEqual(MediaTool.unexplained("WARNING: x\nERROR: [generic] something odd happened\n"), "something odd happened")
        XCTAssertEqual(MediaTool.unexplained("ERROR: unable to download video data: HTTP Error 403: Forbidden"), "unable to download video data: HTTP Error 403: Forbidden")
        XCTAssertEqual(MediaTool.unexplained("ERROR: Unsupported URL: https://example.com/"), "Unsupported URL: https://example.com/")
        XCTAssertEqual(MediaTool.unexplained(""), "下載工具沒有說明原因，請稍後再試")
        // 下載工具、直接連結的網路錯誤：看系統的錯誤碼
        XCTAssertEqual(MediaTool.describe(URLError(.notConnectedToInternet)), "網路連不上，請確認網路再試一次")
        XCTAssertEqual(MediaTool.describe(MediaImport.Failure.message("找不到這個檔案（網址可能失效了）")), "找不到這個檔案（網址可能失效了）")
    }

    /// yt-dlp 認不認得這個網站（`--list-extractors <網址>`）：網址列在哪個網站底下，只有 generic 是不認得
    func testRecognized() {
        XCTAssertEqual(MediaTool.recognized("generic\n  https://example.com/\n", url: "https://example.com/"), false)
        XCTAssertEqual(MediaTool.recognized("youtube\n  https://youtu.be/abc\ngeneric\n", url: "https://youtu.be/abc"), true)
        XCTAssertNil(MediaTool.recognized("youtube\ngeneric\n", url: "https://youtu.be/abc"))
        XCTAssertNil(MediaTool.recognized("", url: "https://youtu.be/abc"))
    }

    /// 看起來是分享的網址卻認不得（複製不完整、伺服器不是 https）：不當成影片網址（design §131.1）
    func testLooksLikeShareLink() {
        XCTAssertTrue(EnterpriseShares.looksLikeShareLink("https://shiyin.example.com/s/abc"))
        XCTAssertTrue(EnterpriseShares.looksLikeShareLink("王小明分享了週會 http://10.0.0.5/s/abcdefghijklmnopqrstu"))
        XCTAssertTrue(EnterpriseShares.looksLikeShareLink("https://shiyin.example.com/shares/123"))
        XCTAssertTrue(EnterpriseShares.looksLikeShareLink("https://shiyin.example.com/s/"))
        XCTAssertFalse(EnterpriseShares.looksLikeShareLink("https://www.youtube.com/watch?v=aqz-KE-bpKQ"))
        XCTAssertFalse(EnterpriseShares.looksLikeShareLink("https://www.dropbox.com/s/abc123/talk.mp3?dl=1"))
        XCTAssertFalse(EnterpriseShares.looksLikeShareLink("https://podcasts.example.com/ep/1"))
        XCTAssertFalse(EnterpriseShares.looksLikeShareLink("https://www.reddit.com/r/videos/s/AbCdEf1234"))
        XCTAssertFalse(EnterpriseShares.looksLikeShareLink("https://www.dropbox.com/s/abc123/talk?dl=1"))
    }

    /// 官方 SHA2-256SUMS 的格式（「雜湊  檔名」，可能有 *）
    func testExpectedHash() {
        let sums = """
            AA11  yt-dlp
            bb22  yt-dlp.exe
            cc33 *yt-dlp_macos
            """
        XCTAssertEqual(MediaTool.expectedHash(sums, asset: "yt-dlp_macos"), "cc33")
        XCTAssertEqual(MediaTool.expectedHash(sums, asset: "yt-dlp"), "aa11")
        XCTAssertNil(MediaTool.expectedHash(sums, asset: "yt-dlp_arm64.exe"))
    }

    /// 下載工作的內容：重新下載時原樣再排一次
    func testPayload() throws {
        let payload = MediaImport.Payload(url: "https://youtu.be/abc", direct: false)
        let decoded = try JSONDecoder().decode(MediaImport.Payload.self, from: JSONEncoder().encode(payload))
        XCTAssertEqual(decoded, payload)
        XCTAssertEqual(JobKind.download.lane, .download)
        XCTAssertFalse(JobKind.download.isAuxiliary)
    }
}
