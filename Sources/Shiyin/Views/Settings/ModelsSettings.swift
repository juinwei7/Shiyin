import SwiftUI

/// 模型與空間（R108）：模型清單、儲存空間、第二版留下的檔案
struct ModelsSettings: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        Form {
            Section("模型") { ModelRows() }
            MediaImportSection()
            Section("儲存空間") { StorageSection() }
            if model.legacyBytes > 0 {
                Section("第二版留下的檔案") {
                    Text("第二版用的 Python 環境和舊模型已經用不到了，佔用 \(ByteCountFormatter.string(fromByteCount: model.legacyBytes, countStyle: .file))。")
                        .fixedSize(horizontal: false, vertical: true)
                    Button("刪除第二版的 Python 環境和舊模型", role: .destructive) { model.deleteLegacyItems() }
                }
            }
        }
        .formStyle(.grouped)
    }
}

/// 模型清單（R10.3；R108 在「模型與空間」一頁）
struct ModelRows: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.modelSourceKey) private var source = ""

    private static var transcribingReason: String { String(localized: "正在轉錄，完成後才能刪除模型") }
    private var transcribing: Bool { model.runner.running[.transcribe] != nil }

    var body: some View {
        ModelRow(title: ModelStore.breeze.name, state: model.models.state,
                 start: { model.models.start() }, pause: { model.models.pause() },
                 delete: { model.models.delete(); model.refreshEnvironment() }, deleteBlocked: transcribing ? Self.transcribingReason : nil,
                 speed: { model.models.speed(.breeze) })
        Text("中文、英文會議用，1.66 GB。").font(.caption).foregroundStyle(.secondary)
        ModelRow(title: String(localized: "Qwen3-ASR 1.7B（q8_0，含音訊編碼器）"), state: model.models.combinedState(.qwen),
                 start: { model.models.startAll(.qwen) }, pause: { model.models.pauseAll(.qwen) },
                 delete: { model.models.deleteAll(.qwen); model.refreshEnvironment() }, deleteBlocked: transcribing ? Self.transcribingReason : nil,
                 speed: { model.models.speed(.qwen) })
        Text(MeetingLanguage.uiNames(model: "qwen").isEmpty ? String(localized: "正式轉錄選「Qwen3-ASR」時用，2.5 GB。")
             : String(localized: "正式轉錄選「Qwen3-ASR」時用；\(MeetingLanguage.uiNames(model: "qwen"))會議一律用。2.5 GB。"))
            .font(.caption).foregroundStyle(.secondary)
        ModelRow(title: ModelStore.japanese.name, state: model.models.state(.japanese),
                 start: { model.models.start(.japanese) }, pause: { model.models.pause(.japanese) },
                 delete: { model.models.delete(.japanese); model.refreshEnvironment() }, deleteBlocked: transcribing ? Self.transcribingReason : nil,
                 speed: { model.models.speed(.japanese) })
        Text("\(MeetingLanguage.uiNames(model: "turbo"))會議用，574 MB。第一次轉錄這些語言的會議時會自動下載。").font(.caption).foregroundStyle(.secondary)
        ModelRow(title: ModelStore.languageDetection.name, state: model.models.state(.languageDetection),
                 start: { model.models.start(.languageDetection) }, pause: { model.models.pause(.languageDetection) },
                 delete: { model.models.delete(.languageDetection); model.refreshEnvironment() }, deleteBlocked: model.recorder.isRecording ? String(localized: "正在錄音，錄完才能刪除模型") : nil,
                 speed: { model.models.speed(.languageDetection) })
        Text("自動偵測會議語言用，60 MB。").font(.caption).foregroundStyle(.secondary)
        ModelRow(title: String(localized: "說話者辨識模型（FluidAudio）"), state: model.models.diarizerState,
                 start: model.models.prepareDiarizer, pause: nil, delete: nil)
        // Nemotron-3（R87、R181.2）：第一次轉錄英文會議時自己下載，在下載、下載過才列
        if model.models.nemotronState != .missing {
            ModelRow(title: String(localized: "說話者辨識模型 Nemotron-3（NVIDIA）"), state: model.models.nemotronState,
                     start: model.models.prepareNemotron, pause: nil,
                     delete: { model.models.deleteNemotron() }, deleteBlocked: transcribing ? Self.transcribingReason : nil)
            // 沒有內建雜湊：只從官方下載（design §132.3）
            Text(ModelSource(setting: source) == .hfMirror ? String(localized: "英文會議的說話者辨識用，約 190 MB。這個模型只從 Hugging Face 下載。")
                 : String(localized: "英文會議的說話者辨識用，約 190 MB。"))
                .font(.caption).foregroundStyle(.secondary)
        }
        ModelSourceRows()
    }
}

/// 下載來源（design §132.4、R157）：官方或鏡像，平常都從官方下載、不出現（R181.10）；連不到官方時提示改用鏡像。
/// 換了就讓下載中、失敗的模型從新的來源重新下載
private struct ModelSourceRows: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.modelSourceKey) private var stored = ""

    private var source: ModelSource { ModelSource(setting: stored) }

    var body: some View {
        if ModelSource.suggestsMirror(source: source, connectivityFailed: model.models.connectivityFailed,
                                      simplifiedInterface: MeetingLanguage.simplifiedInterface, region: Locale.current.region?.identifier) {
            HStack(spacing: 12) {
                VStack(alignment: .leading, spacing: 4) {
                    Text("連不到 Hugging Face")
                    Text("在中國大陸的話，可以改從 hf-mirror.com 下載。").font(.caption).foregroundStyle(.secondary)
                }
                Spacer()
                Button("改用 hf-mirror.com") { choose(.hfMirror) }.primaryActionStyle()
            }
        }
        if ModelSource.showsPicker(source: source, connectivityFailed: model.models.connectivityFailed) {
            Picker(selection: Binding(get: { source }, set: choose)) {
                Text("Hugging Face（官方）").tag(ModelSource.huggingFace)
                Text("hf-mirror.com（鏡像）").tag(ModelSource.hfMirror)
            } label: {
                Text("下載來源")
                Text("hf-mirror.com 是第三方架設的鏡像，給連不到 Hugging Face 的地區（例如中國大陸）用。不管從哪裡下載，每個檔案都會比對拾音內建的 SHA-256，跟官方的不一樣就不使用。")
            }
        }
    }

    private func choose(_ new: ModelSource) {
        guard new != source else { return }
        // 官方是預設：不留值
        if new == .huggingFace { UserDefaults.standard.removeObject(forKey: AppSettings.modelSourceKey) } else { stored = new.rawValue }
        model.models.sourceChanged()
    }
}

/// 儲存空間（R9.4，「模型與空間」頁）：是 Form 的 Section 的內容
struct StorageSection: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.compressAudioKey) private var compress = true
    @State private var audioBytes: Int64 = 0
    @State private var modelBytes: Int64 = 0

    var body: some View {
        LabeledContent(MeetingLanguage.ui(zh: "錄音", en: "Recordings"), value: ByteCountFormatter.string(fromByteCount: audioBytes, countStyle: .file))
        LabeledContent("模型", value: ByteCountFormatter.string(fromByteCount: modelBytes, countStyle: .file))
        Toggle("轉錄完成後把錄音壓縮成 m4a（約每小時 10～30 MB）", isOn: $compress)
        LabeledContent("資料位置") {
            Button(Paths.home.path) { NSWorkspace.shared.activateFileViewerSelecting([Paths.home]) }
                .buttonStyle(.link)
        }
        .onAppear(perform: measure)
    }

    private func measure() {
        audioBytes = AppModel.directorySize(Paths.audioDir)
        modelBytes = AppModel.directorySize(Paths.modelsDir)
    }
}

struct ModelRow: View {
    let title: String
    let state: ModelStore.State
    let start: () -> Void
    let pause: (() -> Void)?
    let delete: (() -> Void)?
    /// 不能刪的原因（正在轉錄、正在錄音）：用到一半的模型被刪掉，那場轉錄會失敗。nil 是可以刪
    var deleteBlocked: String?
    /// 下載速度（R159）：下載中每秒讀一次；nil 是這個模型沒有位元組的進度（說話者辨識）
    var speed: (() -> Double?)? = nil

    var body: some View {
        HStack(spacing: 12) {
            VStack(alignment: .leading, spacing: 4) {
                Text(title)
                switch state {
                case .downloading(let received, let total):
                    if total > 0 {
                        ProgressView(value: Double(received), total: Double(total))
                        // 速度每秒更新（卡住時要降下來，不能等下一次進度回報，design §134.3）
                        TimelineView(.periodic(from: .now, by: 1)) { _ in
                            let size = "\(ByteCountFormatter.string(fromByteCount: received, countStyle: .file))／\(ByteCountFormatter.string(fromByteCount: total, countStyle: .file))"  // l10n-skip
                            Group {
                                if let rate = speed?() { Text("\(size)・\(DownloadRate.text(rate))") } else { Text(verbatim: size) }
                            }
                            .font(.caption).monospacedDigit().foregroundStyle(.secondary)
                        }
                    } else {
                        ProgressView().controlSize(.small)
                    }
                case .paused(let received, _):
                    Text(received > 0 ? "已暫停（\(ByteCountFormatter.string(fromByteCount: received, countStyle: .file))）" : "已暫停，可以接著下載")
                        .font(.caption).foregroundStyle(.secondary)
                case .verifying: Text("正在驗證檔案…").font(.caption).foregroundStyle(.secondary)
                case .installed: Text("已下載").font(.caption).foregroundStyle(Color.celadon)
                case .missing: Text("還沒下載").font(.caption).foregroundStyle(.secondary)
                case .failed(let message): Text(message).font(.caption).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
                }
            }
            Spacer()
            switch state {
            case .downloading: if let pause { Button("暫停", action: pause) }
            case .verifying: EmptyView()
            case .installed:
                if let delete {
                    // 拾音樣式的確認（R160.1、R160.8：會開確認的加「…」）
                    Button("刪除…", role: .destructive) {
                        AppDialog.present(ConfirmRequest(id: "deleteModel", title: String(localized: "刪除「\(title)」？"),
                                                         message: String(localized: "之後要用的時候需要重新下載。"),
                                                         confirmTitle: String(localized: "刪除"), action: delete))
                    }
                    .disabled(deleteBlocked != nil)
                    .help(deleteBlocked ?? "")
                }
            case .paused, .failed: Button("繼續下載", action: start)
            case .missing: Button("下載", action: start).primaryActionStyle()
            }
        }
    }
}

/// 從網址匯入（R156.3、R156.4、design §131）：同意過的使用說明可以撤回；下載過 yt-dlp 才列它的版本、大小、刪除（下次用到再下載）。
/// 沒用過的人整段不出現（R181.10）
private struct MediaImportSection: View {
    @Environment(AppModel.self) private var model
    @State private var consented = AppSettings.mediaImportConsented
    @State private var installed = MediaTool.isInstalled
    @State private var version: String?

    var body: some View {
        if consented || installed {
            Section("從網址匯入") {
                if consented, let date = AppSettings.mediaImportConsentDate {
                    LabeledContent("已同意使用說明（\(DateText.string(date))）") {
                        Button("撤回同意") {
                            model.withdrawMediaImportConsent()
                            consented = false
                        }
                        .help("排著的、下載中的也會取消")
                    }
                }
                if installed {
                    LabeledContent {
                        Button("刪除", role: .destructive) {
                            MediaTool.remove()
                            installed = MediaTool.isInstalled
                        }
                        .disabled(model.runner.running[.download] != nil)
                    } label: {
                        Text([version.map { "yt-dlp \($0)" } ?? "yt-dlp",   // l10n-skip
                              ByteCountFormatter.string(fromByteCount: MediaTool.installedSize, countStyle: .file)].joined(separator: " · "))
                        Text("從網址匯入影片、音檔時用的開源下載工具，每天檢查一次新版。刪掉的話下次用到再下載。")
                    }
                    .task { version = await MediaTool.installedVersion() }
                }
            }
        }
    }
}
