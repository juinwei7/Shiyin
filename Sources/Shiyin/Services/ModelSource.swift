import Foundation

/// 模型的下載來源（design §132.1、R157）：官方的 Hugging Face，或使用者自己選的鏡像 hf-mirror.com
/// （給連不到 Hugging Face 的地區）。不管從哪裡下載，每個檔案都比對拾音內建的 SHA-256（§132.2）
enum ModelSource: String, CaseIterable, Sendable {
    case huggingFace = "huggingface"
    case hfMirror = "hf-mirror"

    /// 設定的值；沒有值、不認得的值都當官方
    init(setting: String?) { self = ModelSource(rawValue: setting ?? "") ?? .huggingFace }

    static let officialPrefix = "https://huggingface.co/"
    static let mirrorPrefix = "https://hf-mirror.com/"

    /// 下載用的網址：官方 Hugging Face 的網址在鏡像時只換主機，路徑（repo、固定 commit、檔名）不變；其他網址照舊
    func url(_ official: URL) -> URL {
        let text = official.absoluteString
        guard self == .hfMirror, text.hasPrefix(Self.officialPrefix) else { return official }
        return URL(string: Self.mirrorPrefix + text.dropFirst(Self.officialPrefix.count)) ?? official
    }

    /// 連線類的錯誤（逾時、找不到主機、連不上、連線中斷、加密連線失敗）：換鏡像可能有用。沒有網路不算
    static func isConnectivityError(_ error: Error) -> Bool {
        let error = error as NSError
        guard error.domain == NSURLErrorDomain else { return false }
        return [NSURLErrorTimedOut, NSURLErrorCannotFindHost, NSURLErrorCannotConnectToHost, NSURLErrorNetworkConnectionLost,
                NSURLErrorDNSLookupFailed, NSURLErrorSecureConnectionFailed].contains(error.code)
    }

    /// 設定裡要不要有「下載來源」可以選（R181.10）：平常都從官方下載，選了鏡像、或這次打開之後連不到官方才有
    static func showsPicker(source: ModelSource, connectivityFailed: Bool) -> Bool { source == .hfMirror || connectivityFailed }

    /// 要不要提示改用鏡像（R157.4）：連不到官方，而且是簡體介面或系統地區是中國大陸
    static func suggestsMirror(source: ModelSource, connectivityFailed: Bool, simplifiedInterface: Bool, region: String?) -> Bool {
        source == .huggingFace && connectivityFailed && (simplifiedInterface || region == "CN")
    }
}
