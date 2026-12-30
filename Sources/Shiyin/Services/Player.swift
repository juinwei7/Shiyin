import AVFoundation
import Combine
import Observation

/// 播放錄音、時間點跳播（R4.2、R5.3）
@MainActor
@Observable
final class Player {
    /// 播放的位置（秒）：播放時每 0.1 秒變一次，不讓 SwiftUI 觀察（GitHub #62、design §21.12）：SwiftUI 裡任何一個 view 變了，
    /// 整個視窗都要重新排版，長逐字稿、紀錄捲起來會卡。要跟著動的畫面訂閱 `time`、算出來的值變了才改狀態，或用 AppKit 自己畫（`PlaybackClock`、時間軸的播放頭）
    @ObservationIgnored let time = CurrentValueSubject<Double, Never>(0)
    /// 換過幾次位置（seek）：逐字稿跟隨分得出「跳過去」和主執行緒卡一下時的時間差（GitHub #68）。換檔案後接回原本的位置不算
    @ObservationIgnored private(set) var seeks = 0
    /// 正在換檔案（replaceFile）：中間的歸零、接回去都不是使用者換了位置
    @ObservationIgnored private var isReplacing = false
    var currentTime: Double { time.value }
    private(set) var duration: Double = 0
    private(set) var isPlaying = false
    private(set) var isLoaded = false
    /// 倍速（R8.2）
    private(set) var rate: Float = 1
    /// 從哪一條紀錄的時間點開始播的（design §101.2、R127.3）：那一條的時間點用強調色；其他地方跳轉就清掉
    private(set) var anchor: String?

    @ObservationIgnored private var player: AVPlayer?
    @ObservationIgnored private var observer: Any?
    @ObservationIgnored private var rateObserver: AnyCancellable?
    @ObservationIgnored private var loadedURL: URL?
    /// 雙聲道的錄音混在一起播（design §49、R73）：音軌讀到、裝好混音後才是 true
    @ObservationIgnored private(set) var isMixing = false
    /// 開始播放時（本機只留最近的錄音從最後一次用到算，design §127）
    @ObservationIgnored var onPlay: (() -> Void)?

    /// mixChannels：「麥克風＋電腦聲音」的錄音（左右聲道是不同的音源），兩個聲道混在一起播
    func load(_ url: URL, mixChannels: Bool = false) {
        guard url != loadedURL else { return }
        unload()
        guard FileManager.default.fileExists(atPath: url.path) else { return }
        let item = AVPlayerItem(asset: AVURLAsset.precise(url))
        item.audioTimePitchAlgorithm = .timeDomain   // 變速時人聲不變調
        let player = AVPlayer(playerItem: item)
        player.defaultRate = rate
        self.player = player
        loadedURL = url
        isLoaded = true
        if mixChannels {
            Task {
                guard let mix = await ChannelMix.audioMix(for: item.asset), self.player?.currentItem === item else { return }
                item.audioMix = mix
                isMixing = true
            }
        }
        observer = player.addPeriodicTimeObserver(forInterval: CMTime(value: 1, timescale: 10), queue: .main) { [weak self] time in
            MainActor.assumeIsolated {
                guard let self, self.player != nil else { return }
                self.setTime(time.seconds.isFinite ? time.seconds : 0)
                self.updatePlaying()
            }
        }
        // 播到最後停下來之後不會再來上面那一下（macOS 27）：看著 rate，不然按鈕停在「暫停」，按了卻是從頭播
        rateObserver = player.publisher(for: \.rate).receive(on: DispatchQueue.main).sink { [weak self] _ in
            MainActor.assumeIsolated { self?.updatePlaying() }
        }
        Task {
            if let seconds = try? await player.currentItem?.asset.load(.duration).seconds, seconds.isFinite {
                self.duration = seconds
            }
        }
    }

    /// 換了錄音檔（壓縮成 m4a）：reload 載入新的檔案，接著原本的位置，正在播的繼續播。
    /// 中間不送出時間：逐字稿跟隨會當成換了位置，把使用者捲走的拉回來（design §21.12）
    func replaceFile(_ reload: () -> Void) {
        let (time, playing) = (currentTime, isPlaying)
        isReplacing = true
        unload()
        reload()
        if time > 0 || playing { seek(to: time, play: playing) }
        isReplacing = false
        if !isLoaded { setTime(0) }
    }

    func unload() {
        if let observer { player?.removeTimeObserver(observer) }
        rateObserver = nil
        player?.pause()
        player = nil
        observer = nil
        loadedURL = nil
        isMixing = false
        setTime(0)
        duration = 0
        isPlaying = false
        isLoaded = false
        anchor = nil
    }

    #if DEBUG
    /// shiyinctl playvolume：AVPlayer 的音量在混音的 tap 之後，設 0 時照樣混音、聽不到（design §49.3）
    func setVolume(_ value: Float) {
        player?.volume = value
    }
    #endif

    func setRate(_ value: Float) {
        rate = value
        player?.defaultRate = value
        if let player, player.rate > 0 { player.rate = value }
    }

    func toggle() {
        guard let player else { return }
        if player.rate > 0 {
            player.pause()
        } else {
            if duration > 0 && currentTime >= duration - 0.2 { seek(to: 0, play: false) }
            player.play()
            onPlay?()
        }
        isPlaying = player.rate > 0
    }

    func seek(to seconds: Double, play: Bool = true, anchor: String? = nil) {
        guard let player else { return }
        if !isReplacing { seeks += 1 }
        if self.anchor != anchor { self.anchor = anchor }
        let target = max(0, duration > 0 ? min(seconds, duration) : seconds)
        player.seek(to: CMTime(seconds: target, preferredTimescale: 600), toleranceBefore: .zero, toleranceAfter: .zero)
        if play {
            player.play()
            onPlay?()
        }
        isPlaying = player.rate > 0 || play
        // 最後才送出新的位置：訂閱的地方（逐字稿跟隨）收到時已經是播放中
        setTime(target)
    }

    /// 開始、停下來（按了暫停、播到最後、被系統停下來）。值變了才設（R160.13）：@Observable 設一樣的值也會讓讀它的畫面（播放列）重算
    private func updatePlaying() {
        guard let player else { return }
        let playing = player.rate > 0
        guard isPlaying != playing else { return }
        isPlaying = playing
        // 停下來的位置：每 0.1 秒回報一次的最後那一次可能還差一點，播完再按「播放」就從那裡播起，聽起來像沒反應（toggle 看離最後不到 0.2 秒才從頭）
        let now = player.currentTime().seconds
        if !playing, now.isFinite { setTime(now) }
    }

    private func setTime(_ value: Double) {
        if !isReplacing, time.value != value { time.send(value) }
    }
}
