import SwiftUI

// 錄音畫面的麥克風選單（從 RecordingView.swift 分出來，2026-12-01）

/// 錄音畫面的麥克風名稱（design §38.3、R58.2）：寫出實際在收音的那一支，點一下從清單換，錄音不中斷。
/// 自己畫的選單（R105.5）；名字放不下時從中間截掉（視窗窄的時候先縮這個），所以不用固定大小的 FloatingMenuDropdown
struct MicrophoneMenu: View {
    @Environment(AppModel.self) private var model
    let recorder: Recorder
    @State private var box = MenuAnchorBox()
    @State private var hovering = false

    var body: some View {
        let current = recorder.micDevice
        Button {
            if let view = box.view { FloatingMenuController.shared.show(entries(), below: view) }
        } label: {
            HStack(spacing: 4) {
                Text(current?.name ?? String(localized: "麥克風")).lineLimit(1).truncationMode(.middle)
                Image(systemName: "chevron.down").font(.system(size: 9, weight: .semibold)).foregroundStyle(.secondary)
            }
            .padding(.horizontal, 6)
            .padding(.vertical, 3)
            .background(Color.primary.opacity(hovering ? 0.06 : 0), in: RoundedRectangle(cornerRadius: 6))
            .contentShape(Rectangle())
            .background(MenuAnchor(box: box))
        }
        .buttonStyle(.borderless)
        .onHover { hovering = $0 }
        .help(current.map { String(localized: "正在用「\($0.name)」收音，點一下可以換") } ?? String(localized: "點一下可以換麥克風"))
        .accessibilityLabel(String(localized: "麥克風：\(current?.name ?? "")"))
        #if DEBUG
        .onAppear { FloatingMenuDropdownRegistry.shared.add(String(localized: "麥克風"), box: box, entries: entries) }
        #endif
    }

    /// 暫停麥克風、系統預設、每一支麥克風（正在用的打勾）
    private func entries() -> [MenuEntry] {
        let monitor = MicrophoneMonitor.shared, recorder = recorder, model = model
        var items: [MenuEntry] = []
        // 單獨暫停麥克風、電腦聲音照錄（design §90、R116）
        if recorder.canPauseMic {
            items.append(.action(recorder.micPaused ? String(localized: "繼續錄麥克風") : String(localized: "暫停麥克風（只錄電腦聲音）"),
                                 icon: recorder.micPaused ? "mic" : "mic.slash") { recorder.setMicPaused(!recorder.micPaused) })
            items.append(.divider)
        }
        items.append(.action(monitor.defaultInput.map { String(localized: "系統預設（\($0.name)）") } ?? String(localized: "系統預設")) {
            model.switchMicrophone("")
        })
        items.append(.divider)
        let current = recorder.micDevice?.uid
        items += monitor.inputs.map { device in
            .action(device.name, icon: device.uid == current ? "checkmark" : nil) { model.switchMicrophone(device.uid) }
        }
        return items
    }
}
