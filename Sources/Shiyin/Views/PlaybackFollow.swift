/// 播放跟隨（R20.3.2、design §21.12）：播到下一句就捲過去；使用者把正在播的那一句捲出畫面（往前、往後看）就先不跟，
/// 出現「回到播放位置」，按了、自己捲回來、換了播放位置再繼續跟。規則同 Windows 的 PlaybackFollow
struct PlaybackFollow {
    /// 使用者捲走了。暫停、改字、播到沒列出來的句子時留著，回來照舊不跟
    private(set) var away = false
    /// 上一次跟的那一句
    private var followed: Int64?
    /// 換了播放位置、還沒播到列著的句子：播完再按播放、跳到第一句開始之前、跳到被篩選藏起來的那幾句
    private var jumped = false

    /// 播到哪一句變了、換了播放位置、開始播。回傳要不要捲到那一句。
    /// id 是 nil：這時候還沒有句子；jumped：換了播放位置（時間軸、時間點），不是播到下一句；on：在播、沒在改字、沒在選從哪裡拆；
    /// isShown：看不看得到，沒列在清單裡（說話者篩選、精簡版藏起來、已經不在這一場）是 nil
    mutating func play(_ id: Int64?, jumped seek: Bool, on: Bool, isShown: (Int64) -> Bool?) -> Bool {
        if seek { jumped = true }
        guard let id else { return false }
        guard on else {
            jumped = false   // 暫停時換的：之後按播放不拉走，看不到就出現按鈕
            if isShown(id) == true { seen(id) }
            return false
        }
        guard let shown = isShown(id) else { return false }
        let (jump, previous) = (jumped, followed)
        (jumped, followed) = (false, id)
        // 同一句：捲走了沒由 looked 記；跳到正在播的同一句，看得到就不用捲（拖時間軸時一直收到）
        if id == previous {
            guard jump else { return false }
            away = false
            return !shown
        }
        // 上一句、這一句都不在畫面上，就是使用者捲走了。上一句已經不在清單裡（換了篩選、重新轉錄）就照原本的
        let left = previous.map { isShown($0).map { !$0 } ?? away } ?? false
        away = !jump && left && !shown
        return !away
    }

    /// 播到的那一句露出來過（沒在播的時候也算）。這一頁還沒播過也一樣：搜尋結果點進來、捲開之後才按播放，不拉走。
    /// 沒露出來過（暫停著，從別的分頁切回來，清單從最上面開始）的，按播放就捲過去
    mutating func seen(_ id: Int64) { if followed == nil { followed = id } }

    /// 使用者捲動之後：正在播的那一句看不看得到
    mutating func looked(isShown: Bool) { away = !isShown }

    /// 按了「回到播放位置」
    mutating func returned() { away = false }
}
