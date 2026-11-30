// 模擬線上會議的 app（design §50.4、§50.6）：用 AVAudioEngine 開語音處理（voice processing）收麥克風幾秒再關掉。
// 別的 app 開關語音處理時內建麥克風會從 1 聲道變 3 聲道、揚聲器多一個輸入串流，拿來驗證錄音中的麥克風不會因此重新連接。
//
//   swiftc scripts/dev/fake-call.swift -o ~/Library/Caches/ShiyinBuild/fake-call
//   ~/Library/Caches/ShiyinBuild/fake-call [秒數，預設 5]
//
// 從終端機跑，用的是終端機的麥克風權限；沒有權限時直接結束，不讓系統跳出詢問。會壓低其他聲音的設定調到最小。
import AVFoundation
import Foundation

setlinebuf(stdout)
let seconds = Double(CommandLine.arguments.count > 1 ? CommandLine.arguments[1] : "5") ?? 5
guard AVCaptureDevice.authorizationStatus(for: .audio) == .authorized else {
    print("fake-call: 終端機沒有麥克風權限")
    exit(2)
}
let engine = AVAudioEngine()
do {
    try engine.inputNode.setVoiceProcessingEnabled(true)
    engine.inputNode.voiceProcessingOtherAudioDuckingConfiguration = .init(enableAdvancedDucking: false, duckingLevel: .min)
    // 只收不放：碰了 mainMixerNode 的話輸出那一端開不起來（-10875）
    engine.inputNode.installTap(onBus: 0, bufferSize: 4096, format: nil) { _, _ in }
    engine.prepare()
    try engine.start()
    let format = engine.inputNode.outputFormat(forBus: 0)
    print("fake-call: 語音處理開始（\(Int(format.sampleRate)) Hz、\(format.channelCount) 聲道），\(seconds) 秒後結束")
} catch {
    print("fake-call: 開始失敗 \(error)")
    exit(1)
}
DispatchQueue.main.asyncAfter(deadline: .now() + seconds) {
    engine.stop()
    print("fake-call: 結束")
    exit(0)
}
RunLoop.main.run()
