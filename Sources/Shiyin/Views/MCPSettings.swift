import SwiftUI

/// 設定「AI 工具」（design §44.4、§143.3）：開關、AI 工具可以做的事（design §133.5）、這台 Mac 上有的 AI 工具一列一個（加入、已加入、移除）、
/// 其他工具複製設定
struct MCPSettings: View {
    @AppStorage(AppSettings.mcpEnabledKey) private var enabled = false
    @AppStorage(AppSettings.mcpAccessKey) private var accessSetting = ""
    /// 這台 Mac 上有的工具（打開這頁時找一次：找 claude、codex 會讀檔案系統，不在每次重畫時做）；nil 是還在找
    @State private var installed: [MCPClient]?
    @State private var statuses: [MCPClient: MCPClientStatus] = [:]
    /// 結果寫在那一列的名字下面（nil 是「其他工具」那一列）；啟動檔的問題寫在開關下面
    @State private var outcome: (client: MCPClient?, result: MCPSetup.Outcome)?
    @State private var launcherProblem: String?
    /// 正在加入、移除的工具：同時只做一個
    @State private var busy: MCPClient?
    /// 每次加入、移除加一：比它早開始的檢查結果是舊的，回來時不用（不然會把剛加好的那一列蓋回「加入」）
    @State private var generation: [MCPClient: Int] = [:]

    /// 公司的企業伺服器關掉了（R69.6）
    private var blocked: Bool { EnterpriseServer.shared.account?.mcp == false }

    var body: some View {
        Section {
            Toggle("讓 AI 工具讀取會議", isOn: blocked ? .constant(false) : $enabled)
                .disabled(blocked)
                .onChange(of: enabled) { _, on in
                    outcome = nil
                    launcherProblem = nil
                    guard on else { return }
                    do { try MCPSetup.installLauncher() } catch let error as MCPSetup.SetupError {
                        launcherProblem = error.localizedDescription
                    } catch {}
                }
            Group {
                if blocked {
                    Text("公司的企業伺服器關掉了這個功能。")
                } else {
                    Text("Claude Code、Claude Desktop、Codex 等支援 MCP 的 AI 工具可以搜尋、讀你的會議紀錄和逐字稿，拾音不用開著。讀到的內容會交給那個 AI 工具處理，跟整理會議紀錄一樣會離開這台電腦。")
                }
            }
            .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            if let launcherProblem {
                Text(launcherProblem).font(.callout).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
            }
            if enabled && !blocked {
                // 修改、刪除要使用者自己允許（design §133.5、R158.1）；只能讀取時不留值
                Picker("AI 工具可以做的事", selection: Binding(get: { MCPAccess(setting: accessSetting) }, set: { new in
                    if new == .read { UserDefaults.standard.removeObject(forKey: AppSettings.mcpAccessKey) } else { accessSetting = new.rawValue }
                })) {
                    Text("只能讀取").tag(MCPAccess.read)
                    Text("可以修改").tag(MCPAccess.edit)
                    Text("可以修改和刪除").tag(MCPAccess.delete)
                }
                .pickerStyle(.radioGroup)
                Text(accessNote).font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
        }
        if enabled && !blocked {
            Section("加到 AI 工具") {
                if let installed {
                    if installed.isEmpty {
                        Text("這台電腦上沒有找到支援的 AI 工具，可以用「其他工具」複製設定自己貼上。")
                            .foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                    }
                    ForEach(installed) { row($0) }
                } else {
                    ProgressView().controlSize(.small)
                }
                LabeledContent {
                    // 「複製」在翻譯表是 Duplicate（複製一份範本），這裡是 Copy
                    Menu(MeetingLanguage.ui(zh: "複製", en: "Copy")) {
                        Button("複製 Claude Code 指令") { copy(.claudeCodeCommand) }
                        Button("複製設定（JSON）") { copy(.configJSON) }
                    }
                    .fixedSize()
                } label: {
                    Text("其他工具")
                    Text("其他支援 MCP 的工具：複製設定，自己貼到那個工具的設定裡。")
                    message(for: nil)
                }
            }
            .task { await scan() }
        }
    }

    /// 一個工具一列（design §143.3）：沒加的「加入」；已加入的灰字打勾、「⋯」和右鍵「從 X 移除」；設定檔看不懂的寫原因
    @ViewBuilder
    private func row(_ client: MCPClient) -> some View {
        let status = statuses[client] ?? .checking
        LabeledContent {
            if busy == client {
                ProgressView().controlSize(.small)
            } else {
                switch status {
                case .checking:
                    ProgressView().controlSize(.small)
                case .notAdded, .unknown:
                    Button("加入") { run(client, expecting: .added) { await MCPSetup.add(client) } }
                        .disabled(busy != nil)
                case .added:
                    HStack(spacing: 8) {
                        Label("已加入", systemImage: "checkmark").foregroundStyle(.secondary)
                        Menu {
                            removeButton(client)
                        } label: {
                            Image(systemName: "ellipsis")
                        }
                        .menuStyle(.borderlessButton)
                        .menuIndicator(.hidden)
                        .tint(.secondary)   // 不塗強調色，同旁邊的「已加入」
                        .fixedSize()
                        .disabled(busy != nil)
                        .help(Text("更多"))
                    }
                case .unreadable:
                    EmptyView()
                }
            }
        } label: {
            Text(client.name)
            if case .unreadable(let reason) = status {
                Text(reason).foregroundStyle(.red).textSelection(.enabled)
            } else {
                message(for: client)
            }
        }
        .contentShape(Rectangle())   // 右鍵整列都算，不只字上（design §143.3）
        .contextMenu {
            if status == .added { removeButton(client) }
        }
    }

    /// 剛剛按的結果（「已加到 X，重新開啟 X 後就能用。」、失敗的原因）
    @ViewBuilder
    private func message(for client: MCPClient?) -> some View {
        if let outcome, outcome.client == client {
            Text(outcome.result.message)
                .foregroundStyle(outcome.result.ok ? Color.secondary : Color.red)
                .textSelection(.enabled)
        }
    }

    private func removeButton(_ client: MCPClient) -> some View {
        Button(role: .destructive) {
            run(client, expecting: .notAdded) { await MCPSetup.remove(client) }
        } label: {
            Label(String(localized: "從 \(client.shortName) 移除"), systemImage: "minus.circle")
        }
        .disabled(busy != nil)
    }

    /// 打開這頁時：找有裝的工具，JSON 的馬上看設定檔，CLI 的在背景問（跑完前那一列轉圈）
    private func scan() async {
        installed = MCPClient.allCases.filter(\.installed)
        await ShellEnvironment.load()   // 讀到 shell 的 COPILOT_HOME 後可能多一個
        let found = MCPClient.allCases.filter(\.installed)
        installed = found
        let started = generation
        await withTaskGroup(of: (MCPClient, MCPClientStatus).self) { group in
            for client in found { group.addTask { (client, await MCPSetup.status(client)) } }
            for await (client, status) in group where busy != client && generation[client] == started[client] {
                statuses[client] = status.resolved(previous: statuses[client])
            }
        }
    }

    /// expecting：這個動作成功後應該是什麼狀態（之後問不出來時用）
    private func run(_ client: MCPClient, expecting: MCPClientStatus, _ action: @escaping () async -> MCPSetup.Outcome) {
        busy = client
        generation[client, default: 0] += 1
        outcome = nil
        Task {
            let result = await action()
            statuses[client] = await MCPSetup.status(client).resolved(previous: statuses[client], expected: result.ok ? expecting : nil)
            outcome = (client, result)
            busy = nil
        }
    }

    /// 選的權限能做什麼
    private var accessNote: String {
        switch MCPAccess(setting: accessSetting) {
        case .read: String(localized: "AI 工具只能搜尋、讀會議，不能改。")
        case .edit: String(localized: "AI 工具可以改會議紀錄、標題、日期、參與者、資料夾、說話者的名字，也可以取代逐字稿裡的字。改過的會議紀錄可以從版本紀錄復原。正在錄音、轉錄或整理的會議不能改。")
        case .delete: String(localized: "AI 工具可以改會議紀錄、標題、日期、參與者、資料夾、說話者的名字，也可以取代逐字稿裡的字，或把會議移到垃圾桶（30 天內可以還原）。改過的會議紀錄可以從版本紀錄復原。正在錄音、轉錄或整理的會議不能改。")
        }
    }

    private func copy(_ item: MCPSetup.CopyItem) {
        guard !MCPSetup.isTranslocated else {
            outcome = (nil, MCPSetup.Outcome(ok: false, message: MCPSetup.SetupError.translocated.localizedDescription))
            return
        }
        MCPSetup.copy(item)
        outcome = (nil, MCPSetup.Outcome(ok: true, message: String(localized: "已複製")))
    }
}
