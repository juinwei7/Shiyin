# 拾音 Shiyin Windows 版：設計

> 狀態：4.0.0 起發布。對應 `requirements.md` 第 22 節（R26～R28）。
> Mac 版的設計在 `design.md`，本文件以「M§n」指那邊的章節。行為跟 Mac 相同的部分只寫「同 M§n」，這裡只寫 Windows 不同的地方。
> 套件版本在 `windows/Directory.Packages.props` 釘死。

## 1. 架構

```
Shiyin.exe（WinUI 3，單一程序，不需要 Python、ffmpeg、系統管理員權限，也不用另外裝 .NET）
 ├─ Capture        WASAPI 擷取（麥克風）＋ WASAPI loopback（電腦聲音，預設輸出裝置，D129）
 │    ├─► RecordingWriter   16 kHz WAV，左聲道麥克風、右聲道電腦聲音（同 M§5.2），WAVRepair
 │    └─► LiveTranscriber   sherpa-onnx：Silero VAD ＋ SenseVoice → 即時逐字稿（暫定＋定稿）
 ├─ JobRunner      三條線（同 M§21.2）
 │    ├─ 轉錄線：解碼（Media Foundation）→ whisper.dll + Breeze → 說話者辨識（sherpa-onnx）＋聲紋比對 → 壓縮成 m4a
 │    ├─ 整理線：整理、校稿、草稿紀錄（LLMBackend，同 M§19）
 │    └─ 輔助線：逐字稿校正、猜說話者
 ├─ ModelStore     下載、續傳、驗證模型
 ├─ AppDatabase    Microsoft.Data.Sqlite（WAL）＋ FTS5 trigram
 ├─ Exporter / Importer
 └─ 視窗           主視窗、首次使用引導、使用說明、回報問題、問所有會議、設定、系統匣小視窗、偵測會議的小視窗
```

專案依「能不能在 Mac 上測」分開。上面六個是 `net10.0`，在這台 Mac 上就能 `dotnet test`，大部分邏輯、甚至轉錄和說話者辨識的評估都不用開虛擬機：

| 專案 | 目標 | 內容 | 在 Mac 上能跑 |
|---|---|---|---|
| `Shiyin.Core` | net10.0（只用 BCL） | 資料模型、MeetingLanguage、時間格式、提示詞和 schema、範本、匯出（txt、md、srt、vtt、html）、封包的 JSON、匯入的解析、說話者對應、合併和復原、聲紋比對規則、分不準的判斷、收音提醒、語言偵測的累積、whisper 的提示詞和接縫、版本比較、翻譯查表 | 能 |
| `Shiyin.Data` | net10.0 | migration v1～v9、FTS rowid、搜尋、工作佇列、校正、草稿 | 能 |
| `Shiyin.LLM` | net10.0 | 六種整理工具、重試、退回 JSON 模式；「找外部程式」是介面，Windows 的實作在 Platform | 能 |
| `Shiyin.Engines` | net10.0 | whisper（P/Invoke shim）、SenseVoice、VAD、說話者辨識、聲紋嵌入 | 能（osx-arm64 的原生檔） |
| `Shiyin.Services` | net10.0 | 不碰畫面的 app 邏輯：設定、模型下載、匯入、封包、轉錄流程、工作佇列、錄音（寫檔、看門狗、收音提醒、即時逐字稿、自動偵測語言、模擬錄音）、會議的操作（對應 Mac 的 `AppModel`、`JobRunner`、`Recorder`）。平台的部分（WASAPI、Media Foundation、睡眠、docx、PDF）是介面 | 能（用 WAV、模擬的音源、假的引擎） |
| `Shiyin.Eval` | net10.0 命令列 | 對應 Mac 的 `transcribe-eval`、`voiceprint-eval`、`detect-eval`，輸出格式相同 | 能 |
| `Shiyin.Platform.Windows` | net10.0-windows10.0.22621 | WASAPI、Media Foundation、認證管理員、快捷鍵、偵測會議、防止睡眠、通知、找 CLI、檔案關聯、更新驗證 | 不能 |
| `Shiyin.App` | WinUI 3（不打包、自帶 Windows App SDK） | 畫面、ViewModel、系統匣、PDF、DEBUG 控制通道 | 不能 |
| `Shiyin.Ctl` | net10.0 | `shiyinctl.exe` | — |

`Shiyin.Core`、`Data`、`LLM` 照 Mac 的 Swift 檔案一個對一個翻（`Model/`、`Notes/`、`Store/`、`IO/`、`Transcribe/TranscriptionPipeline.swift`…），方便以後對照修改。用使用者的錄音評估時用 `Shiyin.Eval` 在 Mac 上跑，錄音不用複製進虛擬機。

## 2. 技術選型

| 需求 | 選擇 | 依據 |
|---|---|---|
| 語言、介面（R26.3） | C# .NET 10（LTS，支援到 2028-11）＋ WinUI 3：Windows App SDK 2.5，**只參考用到的元件套件**（WinUI、Foundation、InteractiveExperiences） | 使用者決定（D42）。整包的 Windows App SDK 會帶進 Windows ML 的 `onnxruntime.dll`，跟 sherpa-onnx 的同名檔衝突 |
| 麥克風（R1.1） | NAudio 3.3（MIT，`NAudio.Wasapi`）；不行就用 CsWin32 自己包 WASAPI | 3.x 是 2026-08 才出的新大版，版本釘死 |
| 電腦聲音（R1.2、R54） | 預設輸出裝置的 WASAPI loopback（endpoint loopback），換預設裝置時重開 | 原本用 process loopback 排除拾音自己（對應 Mac 的「全域 tap 排除自己」），新版 Teams 的聲音收到的全是 0（D129） |
| 即時逐字稿（R2） | sherpa-onnx 1.13（Apache-2.0）：Silero VAD ＋ SenseVoice-Small int8；中文用 OpenccNetLib（MIT，s2twp）轉台灣繁體 | Windows 沒有可用的內建離線中文辨識（D44）；T-W5 的結果見 §7、D61 |
| 快速辨識（R4.1、R20.8） | 同一個 SenseVoice 模型讀整個檔案 | 取代 macOS 內建（D45） |
| 正式轉錄（R4） | whisper.cpp b5454（v1.9.5、commit `d1be6fd`，跟 `Package.swift` 同一版）自己建：x64 CPU 各種指令集，AMD 的電腦另外下載 Vulkan 版（D127）；NVIDIA 另外下載官方的 CUDA 版（D64）；ARM64 一個 CPU 版本（clang，§8）。加一層小的 C shim，C# 用 P/Invoke | 結果跟 Mac 一致（R28.4，D46、D56），T-W3 的結果見 §8 |
| 語言偵測（R16） | 同上的 whisper ＋ Whisper base（同 M§18.8） | 同一個模型和門檻；要中英日三個機率，Whisper.net 拿不到 |
| 說話者辨識、聲紋（R5、R19.3） | sherpa-onnx 的說話者分段（pyannote segmentation-3.0，6 MB）切段落＋聲紋嵌入（3D-Speaker ERes2Net base，512 維，40 MB），自己分群 | 有 .NET 套件、跑在 CPU（D47、D58） |
| 解碼、壓縮 m4a | Media Foundation（NAudio 的 `MediaFoundationReader`、`MediaFoundationEncoder`）；AIFF 用 NAudio 的 `AiffFileReader` | 系統內建，不用 ffmpeg（R4.5）；解得開的格式見 §8 |
| 播放（R8.2） | `Windows.Media.Playback.MediaPlayer` 的 `PlaybackRate` | 變速時有沒有保持音高，要在有音效裝置的電腦確認（tasks 的「播放」）；會變調的話換成 WASAPI 加自己的變速。沒有輸出裝置的電腦先不給來源（§11.16、D289） |
| 資料庫 | Microsoft.Data.Sqlite 10 ＋ SQLitePCLRaw 2.1（自帶 SQLite，含 FTS5、有 win-arm64），Dapper | trigram 要 SQLite 3.34 以上，不能用系統的 |
| API key | 認證管理員（CredWriteW／CredReadW，CsWin32 產生呼叫） | 對應鑰匙圈（D49） |
| 設定 | `SHIYIN_HOME\settings.json` | 對應 UserDefaults（D48） |
| 通知 | Windows 本身的 ToastNotificationManager（§12.2） | 有按鈕、點了帶參數打開拾音（D62） |
| 系統匣 | WinUIEx 2.9（MIT，TrayIcon；檔案總管重開後自動恢復）＋自己做的小視窗 | H.NotifyIcon 的新版還在 beta |
| docx | DocumentFormat.OpenXml 3.5（MIT），直接從會議紀錄的資料產生 | Windows 沒有 NSAttributedString 的 docx 輸出 |
| PDF | WebView2 把跟 Mac 同一份匯出的 HTML 印成 PDF | Windows 11 內建 WebView2 執行環境 |
| 安裝、更新 | Velopack 1.2（MIT；1.2.158 被標為不要用）＋ 自己的更新金鑰（ECDSA P-256） | 不用系統管理員、有差異更新（D50、§14） |
| UI 自動化（驗證） | Windows 內建的 UIAutomationClient（PowerShell）；截圖在 Mac 上截 UTM 的視窗 | §15.4 |

授權寫進第三方授權（R27 R13.1）：`scripts/windows/make-third-party-licenses.py` 依 app 實際用到的套件（`dotnet list package --include-transitive`）組出 `windows/src/Shiyin.App/ThirdPartyLicenses.txt`，「關於拾音」和安裝資料夾的 `Third-Party Licenses.txt` 都是這份。做法同 Mac（M§12.1）：條文取套件附的檔案，或套件記的原始碼 commit 上的檔案，原文不改；套件清單多了腳本不認得的套件就停下來。要特別標示的（2026-10-21 查過）：
- 快速辨識的模型是原版 SenseVoice-Small（2024-07-17，sherpa-onnx 轉成 int8，D61），FunASR Model License 不是 OSI 授權，附原文
- 3D-Speaker 的聲紋模型：ModelScope 的模型頁標 Apache License 2.0
- Windows App SDK、WebView2 是 Microsoft 的授權條款（可以跟 app 一起散布，不是開源授權），照附
- whisper 的 DLL 靜態連結 C/C++ 執行階段（§8），不用附 VC++ 可轉散發套件；OpenMP 關掉了，也不用 `libomp140.aarch64.dll`
- 模型不在安裝檔裡（第一次用時從 Hugging Face、GitHub 下載），一樣列出來源和授權

## 3. 檔案配置

**原始碼**：

```
windows/
├── Shiyin.Windows.slnx
├── global.json                 固定 .NET SDK 10.0.x
├── Directory.Packages.props    所有套件的版本
├── Directory.Build.props       ArtifactsPath：建置輸出放到 repo 外（Mac 是 ~/Library/Caches/ShiyinBuild-win）
├── src/Shiyin.Core/  Shiyin.Data/  Shiyin.LLM/  Shiyin.Engines/  Shiyin.Eval/
├── src/Shiyin.Platform.Windows/  Shiyin.App/  Shiyin.Ctl/  Shiyin.Services/
├── tests/Shiyin.Tests/         xUnit：標準答案、資料庫、整理工具、服務（Mac、CI 都跑）；畫面用虛擬機的 UI Automation 驗（§15.4）
└── native/whisper/             CMake 腳本（CMakeLists.txt）、shim（shiyin_whisper.c、.h）
shared/golden/                  Mac 產生的標準答案（§4）
scripts/windows/                build-whisper.ps1、pack.ps1、update-key.cs、make-third-party-licenses.py；vm/ 驗證用虛擬機的工具（§15.2）
```

建置輸出不能放在專案裡（桌面有 iCloud 同步）。

**資料**（`%LOCALAPPDATA%\Shiyin`，環境變數 `SHIYIN_HOME` 可以改；預設的 ACL 只有這個使用者讀得到）：

```
shiyin.sqlite
settings.json                    設定（§12.8）
audio\<會議id>.m4a｜.wav
audio\recording\<會議id>-<uuid>.wav   錄音中的檔案
models\breeze-asr-25-q8_0.bin     跟 Mac 同一份網址和 SHA-256（M§7）
models\ggml-large-v3-turbo-q5_0.bin
models\ggml-base-q5_1.bin
models\sensevoice\                快速辨識、即時逐字稿
models\vad\
models\diarization\               說話者分段、聲紋嵌入
backups\  tmp\  logs\
```

**安裝位置**跟資料分開：Velopack 預設裝在 `%LOCALAPPDATA%\<套件代號>`，解除安裝時刪掉整個資料夾。套件代號用 `ShiyinApp`（裝在 `%LOCALAPPDATA%\ShiyinApp`），不能跟資料資料夾同名（R27：解除安裝不刪錄音和資料庫）。

## 4. 跟 Mac 一致：標準答案（R28）

### 4.1 Mac 產生標準答案

輸入是手寫的 `shared/golden/fixtures.json`：三場測試會議（中文、英文、日文：有說話者名字、低信心段落、重點標記、使用者筆記、詞彙表、完整的會議紀錄、待辦、自訂段落、待確認）、各種邊界的小案例（時間格式、檔名、匯入、模型回傳的檢查），以及一串資料庫操作（`db`：匯入、搜尋、聲紋、合併、復原、校正、工作佇列…，每一步後倒出資料表）。

Mac 的 DEBUG 控制通道加 `shiyinctl dump-golden <fixtures.json> <輸出資料夾>`（`Debug/GoldenDump.swift`，只在 DEBUG 版，R26.5）。它用 Mac 的程式算出結果寫進 `shared/golden/expected/`；資料庫在暫存資料夾另開一個，不碰使用者的資料。跑兩次結果相同。輸出：

| 檔案 | 內容 |
|---|---|
| `prompts/<語言>/` | 組好的提示詞：整理（五個內建範本、自訂範本）、修訂、逐字稿校正（全部、一批）、猜說話者、對一場會議提問、錄音中提問（§11.77）、問所有會議、抽關鍵詞的 system 和 user。草稿用的是整理同一份提示詞 |
| `schemas/` | JSON schema、Anthropic 用的工具名稱和說明 |
| `templates/` | 內建範本（中英日）、段落名稱、範本定義的寬鬆解碼 |
| `whisper/` | whisper 的 initial prompt（詞彙表）、下一段的提示詞（前一段結尾）、幻覺字串、壓縮比 |
| `export/<語言>/` | 會議紀錄的 md、純文字、HTML；逐字稿的 txt、md、HTML（時間、說話者四種組合）、srt、vtt |
| `package/<語言>/` | .shiyin 裡的 manifest.json、meeting.json、transcript.json（內容，不比 zip 的位元組） |
| `pipeline/` | 合成訊號的分段點、語言偵測收集的結果、接縫和回音的比對、說話者編號、分不準的判斷、重新辨識的名字沿用 |
| `db/` | `schema.sql`（跑完 migration v1～v9 後 `sqlite_master` 的 SQL）、每一步資料庫操作後的資料表和回傳值（含搜尋、詞彙建議、聲紋比對） |
| `util/` | 時間、日期、檔名、匯入、模型回傳的檢查等小工具的結果 |
| `documents/` | 參考文件（M§39.7）：長度分配和組好的區塊、整理文字、檔名、封包裡的路徑、pptx 的 Target、`shared/golden/documents/` 測試檔讀出來的文字 |
| `llm/mac-requests.jsonl` | Mac 的 DEBUG 版接假伺服器（`scripts/dev/fake-llm-server.py`）實際送出的四種 API 請求；Windows 送同樣的提示詞，body 要解析後相同 |

### 4.2 Windows 比對

`tests/` 讀 `fixtures.json`，用 C# 產生同樣的東西，跟 `shared/golden/` 比對：

- **逐位元組**：提示詞、schema 的文字、範本、md、txt、srt、vtt、HTML、`schema.sql`。匯出一律 UTF-8 無 BOM、換行 `\n`，跟 Mac 相同。
  - `shared/golden/**` 在 `.gitattributes` 設成 `-text`：Windows 上的 git（`core.autocrlf`）取出時會把換行改成 CRLF，逐位元組比對全部失敗。
- **比解析後的內容**：JSON 檔（Mac 的 JSONEncoder 輸出 `"key" : value`、鍵有排序、不跳脫 `/`，System.Text.Json 不同）和送給整理工具的請求 body（M§19.5 本來就不比位元組）。
- **容許誤差**：低信心的壓縮比（zlib）兩邊的壓縮器輸出大小不同，允許 ±0.05；測試資料避開門檻 2.4 附近。說話者分得準不準的凝聚度是浮點數的加總，順序不同，比到小數 6 位。
- **Mac 每次結果不同的地方**（Mac 的行為不改，R26.5）：
  - 沒有 `sortedKeys` 的 JSONEncoder 每次啟動鍵的順序不同：範本的定義（`TemplateDefinition.jsonString()`，所以 Mac 每次啟動都會覆寫內建範本，沒有害處）、說話者的復原資料。標準答案先重新排序；Windows 寫的時候用宣告的順序，讀的時候只看內容
  - 字典的順序不固定：一段逐字稿跟兩位說話者重疊一樣多時，Mac 選哪一位不一定（`Diarizer.assignNumbering`、重新辨識的名字沿用）。Windows 一律選編號小的；測試資料避開剛好一樣的情況
- **Swift 的字串規則**（不照做提示詞就會差一個字）：長度、截斷用字形叢集；排序用 Unicode 純量值（不是 UTF-16）；`rounded()` 是四捨五入；正規表示式的 `\d` 是 `Character.isNumber`，包括「一」「十」「兩」「萬」這些 Unihan 有數值的漢字（「說話者 一」也算預設名稱）。都放在 `Shiyin.Core/Text/SwiftText.cs`
- **.shiyin 雙向匯入**：Mac 匯出的封包 Windows 匯入、Windows 匯出的 Mac 匯入，內容完整（R28.3）。這是最能抓到格式差異的測試。
- **直接讀 Mac 的原始碼比**（標準答案沒有的常數；CI 上 `.swift` 是 CRLF，讀進來先換成 `\n`）：設定的頁面和分組（`SettingsPagesTests`）、共用模型的下載網址、大小、SHA-256（`ModelCatalogTests` 讀 `Sources/Shiyin/Services/ModelStore.swift`：Breeze、large-v3-turbo、語言偵測、Qwen3-ASR 和它的音訊編碼器；Windows 專用的快速辨識、說話者辨識、顯示卡元件、llama.cpp 執行檔列成明確的清單，任何一邊新增模型沒有歸類測試就紅）。

### 4.3 以後 Mac 改了提示詞或匯出

Mac 改完重跑 `dump-golden`、commit 新的 `shared/golden/`，Windows 的測試就會失敗，照著改 C#。CI 每次推送都跑，所以不會漏掉。

## 5. 資料庫

- Microsoft.Data.Sqlite ＋ SQLitePCLRaw 的 e_sqlite3（版本 ≥ 3.34、有 FTS5 trigram）。連線設定照 GRDB：WAL、`foreign_keys=ON`、busy timeout；一條寫入連線＋讀取連線（對應 DatabasePool）。
- migration v1～v9 的 SQL 從 `Sources/Shiyin/Store/AppDatabase+Migrations.swift`（2026-12-01 以前在 `AppDatabase.swift`）照抄。也建立 GRDB 用的 `grdb_migrations` 表、寫入同樣的識別字，**Mac 的資料庫檔案可以直接在 Windows 打開**（用使用者的真實資料測 migration、搜尋時用得到）。以後 Mac 加 v10，Windows 用同樣的識別字加。
- 遷移前先備份到 `backups\shiyin-<時間>-before-<vN>.sqlite`（同 Mac 的程式）。
- 日期、JSON 欄位、FTS rowid 的算法（D27）跟 Mac 相同；聲紋嵌入是 Float32 little-endian 的 BLOB。
- 聲紋的模型跟 Mac 不同（§9）：比對時長度不符的聲紋略過，不改 schema。

## 6. 錄音

- **鎖裡不等別的執行緒**（2026-12-01，win-v5.5.2 的 CI 在 x64 卡了兩次）：`Recorder.Stop()` 原本拿著 `gate` 停音源、`writer.Finish()`（裡面 `Join` 寫檔執行緒），寫檔執行緒這時如果正把最後一段交給即時逐字稿，逐字稿的事件要拿同一把 `gate`，兩邊互等到永遠。測試的 `FakeLive` 在同一條執行緒上發事件，所以整個測試程序卡死、沒有輸出；真的 app 的逐字稿從自己的執行緒發事件，不會永久卡住，但裝置停得慢時畫面會跟著凍住。現在鎖裡只取出音源和 writer、設 `stopping`，放掉鎖才停音源、關檔，再拿鎖收尾；`Tick`、換語言、重新連接看到 `stopping` 就跳過。`RecorderTests.StopWhileLiveTranscriptIsFedDoesNotDeadlock`（逐字稿每次收音拖 95 毫秒）在舊的程式上整個卡死、修正後 3 秒過。
  - 重新連接也一樣（2026-12-01）：原本 `RestartSource` 在鎖裡 `Stop`＋`Start`，音源停的時候要等收音的執行緒，那條執行緒正好回報「裝置變了」（`OnInterruption` → `ScheduleRestart` 要拿 `gate`）就互等；藍牙裝置開得慢時，讀狀態的畫面、每 0.05 秒的 `Tick` 也跟著卡。現在分兩半：`BeginRestart`（鎖裡：算次數、把音源記進 `restarting`）回傳音源，呼叫的人放掉鎖才 `RestartSource`（停、開音源），做完再拿鎖更新提示、正在收音的麥克風。看門狗（`Tick` 的鎖裡）決定要重新連接的先記下，放掉鎖才做。同一個音源正在重新連接時不再同時來一次（`restarting`），中途又有人要（換了麥克風、裝置又變了）就做完再來一次。停音源和重新連接用另一把 `sourceGate` 排隊（都在 `gate` 外面；拿著 `gate` 不能拿 `sourceGate`）：`Stop` 等正在重新連接的做完才停音源，輪到重新連接時錄音已經停了就不再開。`RecorderTests.RestartWhileTheSourceThreadReportsBackDoesNotDeadlock`、`SlowRestartDoesNotHoldTheRecorderLockAndStopWaitsForIt`（舊的程式上一個整個卡死、一個 2 秒失敗）。
- CI 的測試步驟有上限（步驟 15 分鐘、測試程序 10 分鐘），超過 60 秒的測試會被點名（`--long-running 60 --xunit-diagnostics on`）；`windows.yml` 推 main 也跑（原本只有 `windows` 分支和 PR，實際上只有發布時才跑到 Windows 的測試）。

- **麥克風**：WASAPI 共用模式、事件驅動，用 Console／Multimedia 角色的端點，**不用 Communications**（Windows 會把其他聲音自動降低 80%）。裝置用端點 ID 記在設定。換裝置、拔耳機：NAudio 3.2 起的 `MMDeviceEnumerator.CreateNotificationClient()` 事件（3.0 起 `IMMNotificationClient` 不公開了），收到就重新開（D25）。
- **電腦聲音**（R54、D129）：預設輸出裝置（Render、Console 角色）的 endpoint loopback，跟麥克風同一套：先請系統轉成 16 kHz 單聲道，不接受時用裝置的格式自己轉。
  - 換預設輸出裝置（`DefaultDeviceChanged` 的 Render、Console）、正在錄的裝置被停用或拔掉時重新開始，接著錄新的預設裝置（同 D25 的 0.3 秒合併）。
  - 沒有任何輸出裝置（例如虛擬機、沒接喇叭的桌機）：不算開始失敗，音源照時間補靜音，等 `DefaultDeviceChanged` 出現新的預設裝置再重開。
  - 不排除拾音自己：錄音中在拾音裡播放錄音會錄進去（R54.3）。process loopback 錄不到新版 Teams（Windows 給全是 0 的資料、不回報錯誤），見 D129。
  - Teams 的聲音不在預設輸出裝置上時錄不到：Teams 的喇叭指定了別的裝置，或藍牙耳機通話時聲音改送到「免持」裝置（預設的通訊裝置，Communications 角色）。2026-10-29 issue #2 的回報者回覆：Windows 預設的輸出和 Teams 的喇叭是同一台 USB 會議揚聲器（Jabra Speak 710），R54 就錄得到；失敗的那幾場是「沒有辨識到語音」（只錄到靜音），不是模型載入失敗。所以「也錄 Teams 指定的裝置」和「顯示卡載入模型失敗時改用 CPU」先不做，有人回報再做（requirements 第 37 節）。
- **沒有聲音在播時，電腦聲音完全不送資料**（連靜音都不送）。所以：
  - 寫檔時電腦聲音那一聲道依時間（QPC）補靜音，不是等它送資料。
  - 3 秒 watchdog（M§20.2）只看麥克風；電腦聲音沒有資料不算中斷。
  - 麥克風有送資料、但這場收到過聲音之後連續 10 秒完全是 0：重新連接，還是 0 至少隔 30 秒再試（M§20.2、R18.8，`Recorder.RestartIfMicSendsZeros`、`RecordingWriter.HasHeard`）；一開始就是 0、暫停麥克風時不重試。Mac 的「通話佔著麥克風」那一條 Windows 沒有。秒數是 `ZeroRestartSeconds`、`ZeroRetrySeconds`（測試改短）。
  - 「電腦聲音一直沒聲音」的提醒（M§26）把沒有資料當成靜音計時。
- **轉成 16 kHz 單聲道**：先請系統直接給 16 kHz 單聲道浮點（`AUTOCONVERTPCM`＋`SRC_DEFAULT_QUALITY`）；麥克風不接受時用裝置的格式，每個來源一個重新取樣器（NAudio 的 `WdlResampler`，純 C#，在 `Services/Capture/StreamResampler.cs`），狀態跨 buffer 保留（對應 `StreamConverter`）。NAudio 3.3 版本釘死，升級時重跑轉錄的比對。
- **電腦聲音補靜音**：音源自己依時間（Stopwatch）補：100 毫秒沒有資料、而且送出的量落後時間超過 0.1 秒時，補到落後 50 毫秒。寫檔的對齊規則因此跟 Mac 完全相同（`RecordingWriter` 照搬）。
- **寫檔**：自己寫 RIFF，格式、雙聲道對齊、補靜音的規則跟 `Capture/RecordingWriter.swift` 相同；每幾秒更新一次標頭，意外結束後用 WAVRepair（照搬）修。暫停時丟掉樣本。
  - 跟 Mac 不同：復原時錄音檔只有 44 bytes 的標頭（錄音開始一兩秒內就當掉，資料還在緩衝區）就刪掉，空的會議一起清掉。Mac 會一直留著、每次開啟都再失敗一次（Mac 版之後再改）
- **音量、收音提醒、磁碟空間**：算法和門檻同 M§26（`Recorder.checkLevels`、1 GB／300 MB），放在 Core，用標準答案比對。音量條的畫法見 §11.2。
- **防止睡眠**（R1.9）：`PowerCreateRequest`＋`PowerSetRequest(PowerRequestSystemRequired)`，整個程序有效；錄音和工作結束時清掉。`powercfg /requests` 看得到。
- **麥克風權限**（R27 R1.8）：開啟時回 `E_ACCESSDENIED` 就顯示「拾音沒有麥克風權限」，按「打開設定」打開 `ms-settings:privacy-microphone`（固定的網址）。Windows 之後如果對桌面 app 也個別詢問，照同樣的流程。
- **開始失敗、中途出問題**：同 Mac 的「錄音的提醒」，Recorder 記下原因（`FailureMessage`、`PermissionDenied`），主視窗顯示一次就清掉。原因要保留原本的說明（例如「找不到可以用的麥克風」），不要換成錯誤代碼。

### 6.3 忘了停止錄音（R48，M§35）

- `Recorder` 記 `LastSpeechAt`，每秒算沒人說話多久：即時逐字稿在跑時，VAD 偵測到說話或出現新的字就算有人說話；沒有即時逐字稿時照 M§35.1 看聲音。暫停時不計時。
- 15 分鐘提醒（錄音列、系統匣的小視窗、Windows 通知，按鈕「停止錄音」「繼續錄」）、30 分鐘自動停止，自動停止的轉錄工作帶 `until`，照 M§35.2、M§35.3。設定 `idleStop` 同 Mac；DEBUG 用 `--set idleRemindSeconds=…`、`--set idleStopSeconds=…`。

## 7. 即時逐字稿（R2、R27 R2.1）

- 混音（左右平均，同 Mac 的 MixTap）先經過自動增益，再送進 Silero VAD（門檻 0.35，D61）；VAD 判定在說話時，約每 0.4 秒把這一句目前的聲音整句丟給 SenseVoice 重新辨識，結果當暫定文字；VAD 判定一句結束時（一句最長約 15 秒，超過就切），最後一次的結果當定稿，存成 `kind='live'` 的段落（同 M§5.3）。
- SenseVoice 的語言跟著會議語言（zh、en、ja）；開 ITN（標點、數字）；拿掉情緒、事件標籤。結果一個字都沒有的當成沒有（`SpeechText.Words`）：咳嗽、敲桌子這類聲音有時整段只回「。」（2026-12-29 拿 30 段雜訊試，3、4 段是這樣），留著逐字稿會多一行句號。
- 中文輸出用 OpenccNetLib 的 s2twp 轉成台灣繁體（字典已內建）。
- 在背景執行緒、低於一般的優先順序跑，不能拖到錄音寫檔（R25.2）。
- **自動增益**（D61）：遠距收音的會議很小聲（AISHELL-4 的音量中位數 −46 dBFS），VAD 只抓到兩成的時間。看最近 30 秒的音量（每 0.1 秒一格，第 90 百分位當說話的音量），放大到約 −22 dBFS，最多 24 dB，不縮小，每秒更新；只影響送進 VAD 和辨識的聲音，錄音檔不變。快速辨識也一樣。
- T-W5（Mac 上，D61 的設定，各語言的前 5 分鐘照錄音的速度餵）：定稿延遲中位數 0.50～0.58 秒、第 90 百分位 0.68～0.83 秒；AISHELL-4（中文、遠距）錯字率 18.3%、AMI（英文）WER 33.8%，日文國會聽證有假名；中文轉出來是台灣繁體。
- 自動偵測語言（R16）：照 M§18.8，用 whisper base；切換語言時即時辨識換語言，時間偏移照舊。

## 8. 正式轉錄

> Mac 4.1 起設定裡可選 Qwen3-ASR，預設維持 Breeze（M§32、R43；使用者 2026-10-24 決定）。Windows 4.1 同樣可選（§8.4、D95）：llama.cpp 官方預建的 `llama-server.exe` 當子程序跑，分段、重試、防線照 M§32.4，簡轉繁 `Shiyin.Core/Text/ChineseScript.cs`（標準答案 `util/s2tw.json`）。

- **whisper**：`native/whisper/` 的 CMake 腳本從 commit `d1be6fd` 建置，CI 建好（`build-whisper.ps1` 在建置記錄印出每個 DLL 的 SHA-256）放進安裝檔，不從別處下載。C/C++ 執行階段靜態連結（`CMAKE_MSVC_RUNTIME_LIBRARY`），沒裝 VC++ 可轉散發套件的電腦也載得起來；`build-whisper.ps1` 檢查 DLL 沒有匯入 VC++ 的 DLL（sherpa-onnx、onnxruntime 的 DLL 本來就是靜態連結）。
  - x64：`GGML_BACKEND_DL`＋`GGML_CPU_ALL_VARIANTS`（執行時依 CPU 指令集選）。Vulkan 版另外建、AMD 的電腦才下載（不放進安裝檔，見下面的「AMD 顯示卡加速」、D127）。
  - ARM64：只建一個 CPU 版本，指定最低等級 `armv8.2-a+dotprod+fp16`（Snapdragon 7c、8cx、X 都有；`GGML_CPU_ARM_ARCH`），用 clang 建（同 whisper.cpp 官方的 Windows ARM64 版）。ggml 在 Windows ARM 不支援建多個版本（`GGML_CPU_ALL_VARIANTS`：「Unsupported ARM target OS: Windows」）；用 MSVC 建 ARM64 一定要依建置的機器偵測 CPU 功能（`GGML_NATIVE`），GitHub 的 ARM 機器是伺服器 CPU，偵測出的指令（SVE 等）一般的 Snapdragon 筆電沒有。官方用 armv8.7-a，舊的 Snapdragon 可能碰到不支援的指令；只建新指令集（i8mm）的版本也一樣。取捨：Snapdragon X 用不到 i8mm，稍慢。GPU（OpenCL-Adreno）還是實驗性，先不用。
  - Mac 也建一份 dylib，`Shiyin.Engines` 的測試在 Mac 上就能跑。官方 zip 裡的 `whisper-cli.exe` 拿來交叉比對結果。
- **NVIDIA 顯示卡加速**（R27 R4.6，D64）：x64 有 NVIDIA 顯示卡時（顯示卡驅動的登錄裡 `MatchingDeviceId` 有 `VEN_10DE`），第一次啟動自動下載 whisper.cpp 官方同一版（b5454）的 `whisper-bin-win-cuda-12.4.0-x64.zip`（685 MB，固定網址和 SHA-256，`ModelStore.Model.GpuCuda`），驗證後只解出 whisper、ggml、ggml-base、ggml-cpu-*、ggml-cuda、cudart、cublas、cublasLt（約 1.1 GB）到 `models\gpu-cuda12\`，刪掉壓縮檔。自動下載只做一次（設定的 `gpuPackOffered`），使用者刪掉後不再下載。
  - 載入：整套 whisper 都用元件資料夾裡的（同一次建置的 ggml 才能搭配 ggml-cuda），不跟安裝資料夾的 CPU 版混用。第一次用到 whisper 之前，把安裝資料夾的 `shiyin_whisper.dll` 和 VC++ 執行階段（msvcp140、vcruntime140、vcruntime140_1、vcomp140）複製過去（不一樣才複製，app 更新後 shim 也跟著換），`SetDllDirectory` 加上元件資料夾，再從那裡載入 shim。ggml 用 `LoadLibraryW` 載入 `ggml-cuda.dll`，它要的 cudart、cublas 只會照一般的順序找（安裝資料夾、系統），所以一定要加 `SetDllDirectory`。
  - whisper 已經從安裝資料夾載入（這次開啟已經轉錄過）時換不了，下載好時提示重新開啟拾音。驅動太舊、沒有 CUDA 裝置時 ggml-cuda 不會有裝置，whisper 自己用 CPU。
  - 指定第幾張卡（企業伺服器用，M§36.6、D125）：shim 的 `shiyin_init_device(路徑, use_gpu, flash_attn, gpu_device)`，`shiyin_init` 等於 gpu_device 0；`WhisperControl.GpuDevice` 是 null 時用 `shiyin_init`（app 一律如此）。Qwen 的子程序設 `CUDA_VISIBLE_DEVICES`、`CUDA_DEVICE_ORDER=PCI_BUS_ID`（`QwenServer.Options.Device`）。
  - shim 的 `shiyin_gpu_device` 回傳 whisper 會用的顯示卡（第一個 GPU 裝置的名稱和說明），寫進 log 和回報問題。
  - 元件靠安裝檔裡的 VC++ 執行階段：CI 改成靜態連結執行階段的 whisper 之後，安裝檔還是要帶這四個 DLL（x64 約 0.9 MB）。
- **AMD 顯示卡加速**（R27 R4.7，D127）：x64、顯示卡驅動的登錄裡 `MatchingDeviceId` 有 `VEN_1002`（AMD，含 Radeon 內顯）、而且沒有 NVIDIA 時，第一次啟動自動下載一次拾音自己建的 Vulkan 版 whisper（`ModelStore.Model.GpuVulkan`）。同時有 NVIDIA 和 AMD（AMD 內顯＋NVIDIA 獨顯的筆電）時用 CUDA，不下載 Vulkan。
  - 建置：`windows-gpu-pack.yml`（手動執行）在 windows-latest 裝固定版本的 Vulkan SDK，`build-whisper.ps1 -Arch x64 -Vulkan` 從同一個 commit `d1be6fd`、同一份 CMake 設定建（`GGML_BACKEND_DL`＋`GGML_CPU_ALL_VARIANTS`＋`GGML_VULKAN`）；只打包 whisper、ggml、ggml-base、ggml-cpu-*、ggml-vulkan 成 `whisper-vulkan-x64.zip`（shim 不放：跟 CUDA 一樣用安裝資料夾的那一份），上傳到 GitHub 的 prerelease `win-gpu-vulkan-b5454`。官網（website.md §7）和 Windows 的檢查更新（D94）都跳過 prerelease，Mac 的更新網址是 latest，所以這個 release 不會被當成新版。app 固定網址、大小、SHA-256；whisper 升版才重建。2026-10-29 建的：下載 19.8 MB、解開 59.2 MB（`ggml-vulkan.dll` 45.6 MB）；zip 裡另外有 `parakeet.dll`（whisper 沒有用到），不解出來。
  - CI 沒有顯示卡：裝 Mesa 的 lavapipe（軟體實作的 Vulkan，固定版本），用 Vulkan 版跑一次語言偵測，跟 CPU 版判斷出同一個語言、中英日三個機率差 ≤ 0.03，確認建出來的 ggml-vulkan 算得對。Vulkan 用 fp16 算、CPU 用 fp32，本來就有一點差（Mac 的 Metal、NVIDIA 的 CUDA 也是 fp16；2026-10-29 lavapipe 英文 0.985、CPU 0.998）；算錯的話會判斷錯語言或機率亂掉。lavapipe 要登記到登錄（GitHub 的機器是系統管理員權限，Vulkan 載入器不看 `VK_DRIVER_FILES`）、`GGML_VK_VISIBLE_DEVICES=0`（ggml-vulkan 預設只用獨顯、內顯，lavapipe 是 CPU 類型），Vulkan 的載入器（`vulkan-1.dll`）從 LunarG 的執行階段拿（使用者的電腦是顯示卡驅動附的）。真的 AMD 顯示卡的速度要使用者的電腦量。
  - 解到 `models\gpu-vulkan\`，載入同 CUDA（複製 shim、`SetDllDirectory`、`WhisperEngine.NativeDirectory`；`GpuAcceleration` 依 `Pack` 處理兩種）。Vulkan 的執行階段（`vulkan-1.dll`）是顯示卡驅動附的，不另外帶；驅動太舊、沒有 Vulkan 裝置時 ggml-vulkan 沒有裝置，whisper 用 CPU。
  - Intel 內顯也用這一包，但要先通過檢查才用顯示卡（見下面的「Intel 顯示卡加速」、R4.8、D138）。
  - 自動下載只做一次（設定的 `gpuVulkanOffered`），使用者刪掉後不再下載；轉錄用企業伺服器時不下載（R50.7）。回報問題的「whisper 用的顯示卡」是 ggml 的裝置名稱（例如 `Vulkan0 (AMD Radeon 780M Graphics)`）。
- **Intel 顯示卡加速**（R27 R4.8，D138）：x64、顯示卡驅動的登錄裡 `MatchingDeviceId` 有 `VEN_8086`（Intel）、沒有 NVIDIA 和 AMD 時，`GpuAcceleration.PackFor(x64, nvidia, amd, intel)` 也是 `Pack.Vulkan`，`CheckFirst = true`。下載同 AMD（`ModelStore.Model.GpuVulkan`、同一個 `gpuVulkanOffered`、企業伺服器時不下載）。ggml-vulkan 在 Intel 內顯算得對不對、快不快沒有在實機量過，靠第一次正式轉錄時的檢查決定。
  - 檢查的狀態：設定 `gpuVulkanCheck`：沒有值（還沒檢查）、`running`（檢查中）、`gpu`（通過）、`cpu`（沒通過）。`GpuVulkan` 下載好（`ModelStore.Installed`）時清掉，重新下載就重新檢查。
  - 啟動（`GpuAcceleration.Start`）：`running` 改成 `cpu`（上次檢查到一半拾音當掉，例如顯示卡驅動出錯，log `gpu check: crashed last time`）；`cpu` 不載入 Vulkan 版（從安裝資料夾載入 CPU 版，跟沒有元件一樣）；其他照 AMD 載入 Vulkan 版，`WhisperEngine.UseGpu = 狀態是 gpu`。所以通過之前語言偵測、轉錄都用 Vulkan 版裡的 CPU 後端（同一次建置的 `ggml-cpu-*`）。
  - 第一次載入（`GpuAcceleration.ProbeFirstLoad`，AppHost 在 `Gpu.Start()` 之後、`Controller.Start()` 之前呼叫）：還沒檢查、這次要從 Vulkan 版載入時，先寫 `running`、讀一次 `WhisperEngine.GpuDevice`（shim 一載入就 `ggml_backend_load_all`，ggml-vulkan 會建立 Vulkan instance、列出裝置，`use_gpu=0` 也一樣），讀完清回還沒檢查。驅動在這裡當掉時下次開啟就是 `cpu`，不會之後每次語言偵測、轉錄都當掉；丟出例外（例如少了 DLL）記 `cpu`。只有還沒檢查時才多這一步，在 UI 執行緒，約 1 秒內。
  - 什麼時候檢查（`SpeechEngines.WhisperFile`、`WhisperSamples` → `GpuCheckFlow.Run`）：`CheckFirst`、whisper 從 Vulkan 版載入（`WhisperEngine.NativeDirectory`、`LoadedDirectory` 是元件資料夾）、還沒檢查。whisper 的顯示卡是空的（驅動沒有 Vulkan 裝置）直接記 `cpu`。Qwen 不檢查。
  - 怎麼檢查：從錄音開頭讀最多 180 秒（分聲道轉錄用已經解碼好的那一聲道），每 5 秒一格找平方和最大的 30 秒（`GpuCheckRules.LoudestWindow`）。`WhisperEngine.TimedTranscribe` 用同一個模型、提示詞、語言、參數（beam 5…）開一個 context 轉這 30 秒、計時（不含載入）：**CPU 先**（電腦還沒熱起來時量 CPU，對顯示卡偏保守），再用顯示卡；顯示卡那次先用開頭 2 秒暖機一次、不計時（ggml-vulkan 第一次用到才編譯 pipeline）。讀過的取樣用 `ReplayStream` 接回串流前面，正式轉錄照樣從頭，`CountingStream` 的長度不變。開始前先寫 `running`。
  - 判斷（`GpuCheckRules.Decide`）：CPU 的文字去掉空白少於 10 個字 → 判斷不了，清回還沒檢查（下一場再試）；兩邊的相似度（`QwenRules.Similarity`，difflib 的 ratio）< 0.8 → `cpu`；顯示卡的時間 > CPU 的 0.8 倍 → `cpu`（只快一點點時寧可用 CPU）；其他 → `gpu`。CPU 那次出錯（例如模型壞了）→ 不是顯示卡的問題，清回還沒檢查、照原樣丟出（這一場照一般的轉錄失敗處理）；顯示卡那次出錯（載入失敗、轉錄失敗、驅動丟出的其他例外）→ `cpu`，這一場接著用 CPU 轉；取消 → 清回還沒檢查、照樣取消。
  - 結束拾音時：工作被取消，檢查停得下來就清回還沒檢查；超過 `StopWork` 的等待（顯示卡卡住）留下 `running`，下次開啟當成沒通過。
  - 結果：`gpu` → `UseGpu = true`，這一場接著用顯示卡；`cpu` → `UseGpu = false`，這一場用 Vulkan 版的 CPU 後端，下次開啟改從安裝資料夾載入。log：`gpu check: gpu|cpu|inconclusive similarity=… gpu=…s cpu=…s`（沒有文字內容）。檢查時進度停在 0，這一場多花約 1～2 分鐘（30 秒用 CPU 轉一次，加上顯示卡的暖機和轉錄）。
  - Qwen 的 Vulkan 版只給 AMD：`QwenRuntime`、`OfferQwenGpu`、模型清單都看 `CheckFirst`。
  - 還沒處理：Intel 內顯＋AMD 獨顯的電腦照 AMD（不檢查），ggml-vulkan 用第一個裝置，可能是 Intel 內顯（R4.7 就這樣）。
  - 畫面：模型清單的名稱改「AMD、Intel 顯示卡加速（Vulkan）」；Intel 的說明寫檢查的規則和結果（還沒檢查、用顯示卡、用 CPU）；下載好要重新開啟的提示 Intel 另外一句。回報問題的 whisper 欄：Intel 還沒通過時寫「CPU（Intel 顯示卡還沒檢查）」或「CPU（Intel 顯示卡沒通過檢查）」。
  - DEBUG：`--set debugIntel=YES` 當成有 Intel 顯示卡（同 `debugAmd`）。
  - 驗證：Mac 上的測試（判斷規則、啟動時的狀態、第一次載入、檢查流程用假的轉錄：CPU 先、兩邊各種失敗、取消、分聲道、`ReplayStream`）；`shiyin-eval gpu-check` 用 Mac 的 dylib（Metal 對 CPU）跑一段真的錄音。真的 Intel 電腦（tasks W-INTEL）：發布後看統計裡 Intel 的轉錄倍速、回報問題的 whisper 欄。
- **shim**（D56）：約 100 行的 C，匯出 `shiyin_whisper_full(ctx, const ShiyinParams*, 進度 callback, 取消 callback, …)`，在 C 這邊填好 `whisper_full_params`。不在 C# 複製這個 struct：它用傳值的方式傳、C 的 `bool` 是 1 byte、裡面有巢狀 struct 和 callback，很容易對錯而且不會報錯。其他簡單的函式（`whisper_full_n_segments`、`whisper_full_get_segment_*`、`whisper_full_get_token_p`、`whisper_pcm_to_mel`、`whisper_lang_auto_detect`、`whisper_lang_id`…）直接 P/Invoke，跟 `WhisperEngine.swift`、`LanguageDetector.swift` 用的一樣。
- **參數**同 Mac：beam 5、best_of 5、執行緒數 clamp(核心數 − 2, 2, 8)、`suppress_blank`、有顯卡時用 GPU。只有 CPU 時要不要改（beam、執行緒）等 CI 量完速度再定（tasks 的「速度和記憶體」），改了寫進決策紀錄、設定頁顯示。
- **分段、提示詞、接縫、過濾、低信心**：同 M§21.16、M§6.2，程式在 Core，用 §4 的 `pipeline/` 比對。
- **快速辨識**（R4.1、R20.8）：SenseVoice＋VAD 讀整個檔案。Breeze 還沒下載好時自動用（同 D35），轉完提示「可以用 Breeze 重新轉錄」。錯字率（D61 的設定）：合成會議 9.2%（Mac 的內建辨識 9.2%、Breeze 6.0%）、AISHELL-4 26.4%（Mac 的內建辨識約 25%）、AMI 英文 WER 39.0%（約 26%）、日文 15.5～28.1%（日文的 Whisper large-v3-turbo 4.5～9.2%）。38 分鐘的錄音 14 秒轉完（M3 Pro）。快速辨識的模型還沒下載好時，轉錄線先不接工作、自動開始下載（Mac 的內建辨識不用下載）。
- **跟 Mac 比對（Mac 上，T-W3）**：C# 經 shim 呼叫同一版 whisper.cpp（Mac 的 dylib、Metal），餵一樣的取樣時結果跟 Mac 逐段相同；m4a 解碼器不同造成的取樣差異會讓少數段落不同（合成會議錯字率 5.2% → 6.0%），Windows 用 Media Foundation 解碼後要再比一次。CI x64、ARM64 的 CPU 倍速見 tasks 的「速度和記憶體」。
- **快速辨識的模型怎麼來**（R27 R20.8）：不附在安裝檔，第一次使用時下載（`ModelStore.FastRecognition`：SenseVoice 和 VAD，約 240 MB，比 Breeze 小很多）。首次使用引導一打開就在背景依序下載快速辨識、說話者辨識、正式轉錄的模型（R44.6，`OtherWindows.Onboarding`）；快速辨識的模型下載好就有即時逐字稿。開始錄音時還沒下載好的話，這場沒有即時逐字稿、模型在背景接著下載（`AppHost.MakeLive`），錄完照常轉錄。
- **解碼**：Media Foundation 的 SourceReader 依序讀、轉成 16 kHz 單聲道浮點（同 D34 的串流讀法）。Media Foundation 不支援 CAF、AIFF：AIFF 用 `AiffFileReader`，CAF 不支援（不在匯入的格式清單裡）。T-W9：m4a、mp3、aac、flac、aiff、aif、wma、mp4、mov、m4v、wmv、webm 都解得開；ogg、opus 是 Ogg 容器，要「Web 媒體延伸模組」（一般的 Windows 11 有預裝），沒有時錯誤是 `MF_E_UNSUPPORTED_BYTESTREAM_TYPE`，畫面說明可以先轉檔或去 Microsoft Store 裝（不顯示內部的檔名）。Windows 的 N 版沒有 Media Foundation，要裝 Media Feature Pack（寫進系統需求）。
- **mp3、aac、flac 的總長和跳轉**（R172、M§6.1）：這三種沒有索引時 Media Foundation 照流量估，總長和跳到的位置都會差很多（四分鐘的 mp3 總長寫成 280 或 132 秒、按 230 秒播到 208 秒或沒有聲音；沒有跳轉表的 flac 差十幾秒），而且不會有錯誤。改成自己從每一格的開頭算（`SeekMap`：mp3、aac 從頭一格一格數過去，flac 每格寫著自己的編號、對半找），`IndexedReader` 照它給總長，跳轉時從那一格的位置重新開一個串流解碼（mp3 往前多解碼 10 格再丟掉）。剪接、雲端轉錄前的轉檔、播放（`MixedAudioSource`）都走它；系統不肯從中間開始讀時從頭解碼過去（慢，但是對的）。從頭依序讀的本機轉錄本來就完整。兩小時的 mp3（42 MB）數完不到 0.1 秒，但要讀整個檔案，慢的硬碟會更久：記住最近四個檔案的（`SeekMap.Read`），播放器在背景開檔（`Player.Load`），按播放、跳轉時還沒好才等。換了取樣率、讀不出每一格的照舊交給系統。aac 的取樣率、聲道以解出第一段聲音之後的為準（`DecodedFormat`）：低取樣率單聲道的從串流開會先報成兩倍取樣率、兩聲道（照著播會快四倍），從檔案開的 HE-AAC 只有一半。給 `MediaPlayer` 的來源放掉之後，晚到的事件不能再讀：NAudio 會自己重新開檔，錄音就一直被開著。`FrameIndexTests`、`FlacMapTests`。
- **結束拾音**時等 whisper 收尾最多 10 秒（R18.12）。


### 8.4 Qwen3-ASR（R43.9，D95）

- **為什麼是子程序**：whisper（b5454）和 llama.cpp（b11840）各帶一套 `ggml.dll`、`ggml-base.dll`、`ggml-cpu*.dll`。Windows 的載入器處理隱含匯入時只認模組名稱——同名的 DLL 已經載入就直接用它，不看路徑——兩個版本的 ggml 沒辦法在同一個程序裡並存（Mac 的問題是 Swift 不能同時 import 兩份 `ggml.h`，用 C 薄層解；Windows 的問題在載入器，薄層解不了）。所以 Qwen 用 llama.cpp 官方 Windows 版自帶的 `llama-server.exe`：獨立程序、HTTP 在 127.0.0.1 的隨機埠；原生程式當掉不會拖垮拾音，也不用自己建 C 程式（官方有 cpu x64／arm64、cuda 12.4 x64）。
- **模型和執行檔**（`ModelStore.Model.Qwen`，三個檔一起下載、一起算裝好、一起刪）：`qwen3-asr-1.7b-q8_0.gguf`（2.17 GB）、`qwen3-asr-1.7b-mmproj-q8_0.gguf`（356 MB）同 Mac（固定 commit、SHA-256，檔名相同，模型檔可以直接從 Mac 複製）；`llama-b11840-bin-win-cpu-<x64|arm64>.zip`（24／13 MB，固定 SHA-256）只解出 `llama-server.exe`、`llama-server-impl.dll`、`llama-common.dll`、`llama.dll`、`mtmd.dll`、`ggml*.dll`、`libomp.dll` 到 `models\qwen-runtime\`。
- **NVIDIA**（x64）：`Model.QwenCuda`：`llama-b11840-bin-win-cuda-12.4-x64.zip`（272 MB）解到 `qwen-runtime-cuda\`（含 `ggml-cuda.dll` 578 MB，整套 ggml 用同一次建置的）；cudart、cublas 用 whisper 的 `gpu-cuda12\` 那一份（子程序的 `PATH` 加上那個資料夾），所以 GpuCuda 也裝好才用 CUDA 版，不然用 CPU 版。有 NVIDIA 顯示卡而且選了 Qwen（或 Qwen 已經裝好）時自動下載一次（設定 `qwenCudaOffered`），使用者刪掉後不再下載。
- **AMD**（x64，R4.7、D127）：`Model.QwenVulkan`：`llama-b11840-bin-win-vulkan-x64.zip`（37 MB）解到 `qwen-runtime-vulkan\`（`ggml-vulkan.dll` 41.5 MB 加上 CPU 版那些檔案，大小跟 CPU 版一樣），不用另外的執行階段。條件同 whisper 的 Vulkan（有 AMD、沒有 NVIDIA），選了 Qwen（或 Qwen 已經裝好）時自動下載一次（設定 `qwenVulkanOffered`），不需要 whisper 的 Vulkan 元件；`-ngl 999`。Intel 同 whisper 先不用。
- **每次轉錄**（`Shiyin.Engines/Qwen/QwenServer.cs`）：啟動 llama-server（`-m`、`--mmproj`、`-c 4096 -b 2048 -ub 512`、`-t` 同 whisper 的執行緒數、`-ngl 0`（CPU）或 `999`（CUDA、Vulkan）、`--host 127.0.0.1 --port <先找到的空埠> -np 1 --no-webui --no-warmup --jinja`），等 `/health` 回 200（最多 5 分鐘，程序先結束就把 stderr 的最後幾行寫進 log），逐段 `POST /v1/chat/completions`：system = 詞彙表（空的也送，跟 Mac 的薄層一樣）、user = `input_audio`（這一段 16 kHz 16-bit WAV 的 base64）、assistant 先填 `language <Chinese|English|Japanese><asr_text>`（llama-server 預設接著寫下去）；`temperature`、`seed`、`repeat_penalty`、`repeat_last_n`、`max_tokens` 同 Mac 的薄層，`top_k 0`、`top_p 1`、`min_p 0` 讓取樣鏈只剩懲罰和溫度；回應的 `finish_reason` 是 `length` 就是到達 max_tokens。轉完結束子程序（同 Mac 每次載入、釋放）。Windows 用 Job Object（`KILL_ON_JOB_CLOSE`）綁住子程序，拾音當掉子程序也跟著結束；取消是取消 HTTP 請求、結束程序。Mac 原型（`qwen-eval.py`）走的就是這條 HTTP 路，評估結果跟 Mac app 的薄層一致。
- **規則**：分段、重試、幻覺防線、縮寫併回去在 `Shiyin.Core/Transcribe/QwenRules.cs`，流程在 `Shiyin.Engines/Qwen/QwenTranscriber.cs`，照 M§32.4 一字不差（能量用 float 相乘再加進 double，跟 Swift 一樣）；說話者先辨識再分段，段落的說話者用 `SpeakerRules.AssignNumbering` 加短句再確認（§9）。分段用 Mac `shiyinctl qwenchunks` 倒出的 turns 餵 `shiyin-eval qwen-chunks` 比對切點（§4 的標準答案沒有這一項：要真的錄音和說話者片段）。
- **設定**：「正式轉錄」三選一（Breeze、Qwen3-ASR、快速辨識），存 `transcriptionEngine=qwen`（同 Mac）；Qwen 沒下載好、Breeze 在時先用 Breeze（R43.7），兩個都沒有才用快速辨識；日文一律 large-v3-turbo。設定的模型清單多 Qwen（和 NVIDIA 的 QwenCuda）。匿名統計 `engines.qwen`（後台 2026-10-25 已加欄）。
- **評估**：`shiyin-eval transcribe-eval` 的設定 `"engine": "qwen"`（tuning 同 Mac：`qwenChunkSeconds`、`qwenRetry`、`qwenTurns`、`qwenGuard`、`qwenCutsAny`、`qwenSplitMixed`），說話者辨識用 `SHIYIN_DIARIZATION_MODELS`；Mac 上 `SHIYIN_QWEN_SERVER` 指到 macOS 版的 llama-server（原型工具 `~/Library/Caches/ShiyinSpike/qwen3asr/llama/llama-b11840/llama-server`）、`SHIYIN_MODELS` 指到有兩個 GGUF 的資料夾，同一套 C# 流程就能在 Mac 上跑、跟 Mac app 比。`shiyin-eval qwen-chunks <錄音.wav> <turns.json|-> <輸出.json>` 只做分段。

## 9. 說話者辨識與聲紋

sherpa-onnx 的說話者分段是凝聚式分群（`FastClusteringConfig` 只有「剛好 N 群」或門檻），**沒有 PLDA、VBx、「至少 N 人」，也不回傳每個人的聲紋**。用它原本的門檻分群（D47 的 A 方案），中文會議（AISHELL-4）不管門檻怎麼調都會把 6 個人併成 1～3 人（整場錄音的聲紋都很像）。所以改成（D58）：

1. **sherpa-onnx 只用來切段落**：固定分成 30 群（分得很細，切出的段落才不會跨兩個人；錄音很短時不超過每 10 秒一群），pyannote 的窗每次移 0.5（sherpa-onnx 預設 0.1，快五倍、結果差不多）。
2. **每段切成約 3 秒的小段**，各算一次聲紋（3D-Speaker ERes2Net base，中文 3D-Speaker 資料集訓練，512 維，40 MB）。不到 0.5 秒的不算。
3. **重新分群**（`Core/Transcribe/SpeakerClustering.cs`）：先減掉整場的平均聲紋再比 cosine；凝聚式分群，群中心是依長度加權的和，最像的兩群低於 0.25 就停，有「至少 N 人」時合併到剩 N 群也停。說話總長不到 30 秒（而且不超過總長的 5%，短的會議不會把話少的人併掉）的群，每個小段各自併到最像的大群，但至少留 N 群。最後看「不減平均」的群中心（但不少於「至少 N 人」）：只有一個人說話的錄音，減掉平均後剩下的是雜訊，會被拆成好幾群。兩步：最像的兩群在 0.7 以上就合併，重複到沒有；剩下的群每一對都在 0.6 以上，就是只有一個人，全部合併。每段取它小段裡長度最多的群；沒有小段的短段落跟著 sherpa 的同一位最常被分到的群。
   - 門檻怎麼定的：分群後的群（各 20 秒以上）不減平均的中心相似度，不同的人最高 0.58（AMI ES2004c 的陣列麥克風，遠距收音時房間的共同成分重），同一個人被拆開的群最低 0.63（AMI 剪出的 5 段單人錄音、合成會議）。只用一個 0.55 的門檻時，陣列麥克風那場的兩位女性被併成一位、聲紋帶錯名字，所以分兩步
   - 結果：單人錄音 6 段都是 1 位；AMI、AISHELL-4、聲紋比對都跟沒有這一步時一樣，只有 AMI TS3003a 從 4 位變 2 位（另外兩位只說了 7 秒、6 秒）
   - 分不準的提醒（第 5 點）：一個窗裡 sherpa 的編號聲紋（不減平均）在 0.6 以上的先當成同一個聲音再算碰撞，不然單人錄音的碰撞率很高、會誤報。單人錄音 0、正常分群 0.18～0.32、故意併成一人 0.42～1，門檻 0.37 不變
4. **每位說話者的聲紋**：最長的幾段（加起來到 60 秒）的小段聲紋依長度加權平均（Mac 是最長的幾段各算一次）。
5. **分不準的提醒**（D39）：每 10 秒一窗，窗裡每個 sherpa 的編號（分得很細）說了 1.5 秒以上的，用那幾個小段的聲紋平均當「片段的說話者」，算法照 `Diarizer.quality`（凝聚度、只分出一群時看碰撞率）。

在哪裡算：`Diarizer.Options.Provider`（`SpeakerEmbedder` 一起帶），app 一律 `cpu`；伺服器的轉錄工人有 NVIDIA 顯示卡時給 `cuda`（要換成 sherpa-onnx 的 GPU 版原生檔），執行緒數也由工人設（`SpeechEngines.DiarizerProvider`、`DiarizerThreads`）。

外面分好的段落（`Diarizer.FromTurns`，只有雲端的轉錄工人用，app 不用）：雲端用 Nemotron-3-Diarization 分人（最多 8 人；雲端 design §7.7），這裡只補編號（照第一次出現的順序）、每人的說話秒數、聲紋（同第 4 點：每人最長的、1 秒以上的幾段加到 60 秒，切成約 3 秒的小段一次算），分不準的提醒（第 5 點）是 sherpa 細分的做法、不算（null）。段落可以重疊（同時兩個人說話）：標逐字稿、Qwen／turbo 的分段本來就照重疊最多、照開始時間排的換人處算。

結果（Mac M3 Pro、5 個執行緒；Mac 的 FluidAudio 在括號裡）：AMI ES2004a（英文，17.5 分鐘）4 人、單人說話的時間裡標對 94.9%（94.6%）、50 秒；AISHELL-4（中文，38 分鐘）6 人、96.6%（96.7%）、104 秒；AMI 9 場有 7 場剛好 4 人（ES2004b 多 1 人、ES2002a 少 1 人；Mac 9 場都對）。

- 門檻 0.2～0.35、最小群 20～45 秒在這三組資料上都差不多，取中間。sherpa 內部改用 CAM++ 只快 30%，AISHELL-4 會多分 1 人；兩段都用 CAM++ 時 AISHELL-4 掉到 87.6%。
- **聲紋比對門檻 0.6**（Mac 0.65）：AMI ES2004a 學、b～d 和遠距麥克風比對，同一人最低 0.632（遠距麥克風）、最高 0.916；別組 4 場的陌生人跟名單裡任何人最高 0.535。間距比 Mac 小（兩邊各約 0.03～0.07），使用者實際用了再看。
- **聲紋分兩段**（R33、M§21.4、D91）：同 Mac，很有把握才直接帶入、中間的改成待確認的說話者題目。Windows 的模型分數比較低，門檻另外定：相似度 ≥ **0.78** 而且比第二像的人高 **0.15** 以上才直接帶入，0.6～0.78 改成問。用 `vp-two.json`（AMI 9 場）模擬：只用第一場學時 17 位直接帶入 10、問 7、帶錯 0；聲紋越存越多時直接帶入 16、問 1。0.75 時第一次也是問 7，取 0.78 多留一點給中間的。`DatabaseTests.SameAsMac` 比標準答案時換成 Mac 的 0.65、0.88、0.15。
- **分不準的提示門檻 0.37**（Mac 0.4）：AMI 9 場正常分群的分數 0.21～0.33、AISHELL-4 0.19；故意併成 1 人時 0.34～0.48（9 場有 8 場超過 0.37）、併成 2 人時 0.30～0.40。
- **很短的一句**（R34、M§6.3.2、D93）：分好說話者之後，0.5～4 秒的句子各自用同一個聲紋模型（ERes2Net）算一次聲紋，跟每位說話者的聲紋（第 4 點）比，比另一位像 **0.25** 以上就改成那一位（`Core/Transcribe/SpeakerRecheck.cs`，接在 `TranscriptionPipeline.Speakers` 和 `JobRunner.Rediarize` 的 `AssignNumbering` 後面；使用者改過的句子不動；算不出來就照原本的結果）。Mac 的第 1 步（FluidAudio 不到 1 秒就不算聲紋的設定）Windows 沒有：每個 0.5 秒以上的段落本來就各算聲紋，沒重疊的 2 秒內句子原本就標對 59.5%（Mac 改之後 59.8%）。
  - 評估：`Shiyin.Eval diarize-eval` 的設定加 `embedSegments` 輸出每句的聲紋（離線試門檻），加 `recheck` 照 app 的規則跑（`margin` 換門檻）。逐字稿用標準答案的每一句（同 M§6.3.2），「完整逐字稿」用 Mac 的 Breeze 逐字稿。結果：AMI 9 場沒重疊、2 秒內的句子 59.5% → 61.4%（改錯 0），含重疊 42.8% → 47.1%；AISHELL-4 含重疊 73.3% → 77.5%；完整逐字稿單人說話的時間裡標對 AMI 94.9% → 95.5%、AISHELL-4 96.6% → 97.1%（人數不變）。
  - 門檻怎麼定的：照 Mac 用長句（3 秒以上、最長的 20 句）的平均、差距 0.15，AMI 沒重疊的句子改錯 5：Windows 的模型只聽得到這一句，0.5～1 秒的聲紋很散。改用每位說話者的聲紋，0.25～0.3 都是改錯 0，0.24 以下開始改錯。先減掉整場的平均再比反而比較差。句長上限 2～10 秒結果差不多，照 Mac 用 4 秒。
  - 時間：約是說話者辨識的 10～20%（M3 Pro，AISHELL-4 38 分鐘多 11.6 秒）；不用另外下載模型。
- 合併、改句子的說話者、復原、重新辨識的邏輯同 M§23、M§24（在 Core、Services）。

## 10. 整理工具

- 六種後端照 `Notes/Backends/` 翻成 C#（HttpClient），重試、取消、錯誤分類同 M§19、M§21。
- **找 claude、codex**（T-W6）：claude 先找原生安裝的 `%USERPROFILE%\.local\bin\claude.exe`、PATH 裡的 `claude.exe`，再找 npm 的；codex 找 npm 套件裡真正的執行檔。**不能透過 `.cmd` 執行**：cmd.exe 的命令列只有 8191 個字元、跳脫規則不同，`--system-prompt`、`--json-schema` 會被截斷或解讀錯，還有參數注入的風險（BatBadBut 那一類）。找不到真正的執行檔時用 `node.exe` 加 js 的路徑。
  - npm 的全域資料夾：官方安裝檔是 `%APPDATA%\npm`；zip 版的 Node、nvm、scoop、Volta 在別的地方，所以也找 PATH 裡有 `claude.cmd`、`codex.cmd` 的資料夾（只拿來定位套件，不執行 .cmd）。
  - 套件的樣子（2026-10-21，claude-code 2.1.306、codex 最新版）：claude-code 的 npm 套件直接帶 `bin\claude.exe`（已經沒有 `cli.js`，舊版才用 node 跑 cli.js）；codex 的執行檔在平台子套件 `@openai/codex-win32-<arm64|x64>/vendor/<平台>/bin/codex.exe`，旁邊的 `codex-path`（有 rg.exe）加進子程序的 PATH（同 codex.js）。
  - 長度：逐字稿和提示詞走標準輸入（claude 的 `-p`、codex 的 `exec -`），命令列只放系統提示詞和 JSON schema（標準答案裡最長的約 2,400 字和 1,800 字），遠低於 Windows 命令列 32,767 字元的上限。
- 參數一律用 `ProcessStartInfo.ArgumentList`（同 Mac 的規則）；子程序的 PATH 用 `;` 接上找到的資料夾；工作目錄是 `tmp` 下的空資料夾。
- 子程序放進 Job Object（`KILL_ON_JOB_CLOSE`）：拾音當掉時子程序一起結束；逾時時整棵程序樹一起結束。
- 登入：用固定參數開 Windows Terminal（沒有就用 `cmd.exe /k`）執行 `claude` 或 `codex login`，參數裡不放任何使用者內容。
- **還沒設定整理工具**（R35、M§19.6、D95）：同 Mac。`AppSettings.DetectCli` 由 App 用 `WindowsToolLocator` 找 claude、codex（要掃過 PATH 的每個資料夾，快取 30 秒）；Services、測試裡沒給就是找不到。DEBUG 加 `--set debugNoCli=YES` 當成找不到。
- **Codex 桌面版附的 codex**（R55、M§37、D128）：npm、PATH 都找不到 codex 時才找（`WindowsToolLocator.CodexDesktop`，結果留 30 秒，不記住路徑）。實際的樣子是從 openai/codex 的 issue 查到的（#40700、#40867、#42645、#54698，2026-08～10 的 26.820～26.930 版；虛擬機沒有 Microsoft Store，裝不了）：
  - 套件：Microsoft Store 的 MSIX `OpenAI.Codex`，package family `OpenAI.Codex_2p2nqsd0c76g0`，裝在 `C:\Program Files\WindowsApps\OpenAI.Codex_<版本>_x64__2p2nqsd0c76g0\`。安裝資料夾用 `Platform/Packages.cs`（kernel32 的 `GetPackagesByPackageFamily` 加 `GetPackagePathByFullName`，LibraryImport）查：`WindowsApps` 一般使用者列不出內容，不能用掃資料夾的方式找；資料夾名稱有版本號，所以每次重新查。2026-10-29 在虛擬機用控制通道的 `packages Microsoft.AAD.BrokerPlugin_cw5n1h2txyewy` 驗過：查得到完整名稱、`C:\Windows\SystemApps\…` 的位置和 `Application` 的 Id；沒裝的 `OpenAI.Codex_2p2nqsd0c76g0` 是空的。
  - 執行檔：套件裡是 `app\resources\codex.exe`（旁邊有 `codex-command-runner.exe`、`codex-code-mode-host.exe`），沒有 Mac 那種說明檔。但**直接執行 WindowsApps 裡的那份，有些電腦會拒絕存取**；桌面版自己是先複製到 `%LOCALAPPDATA%\OpenAI\Codex\bin\<16 位的雜湊>\codex.exe`（每個版本一個資料夾，`.staging-…` 是複製到一半的）再執行。所以順序是：
    1. `%LOCALAPPDATA%\OpenAI\Codex\bin\` 底下最新建立的雜湊資料夾裡的 `codex.exe`（套件還在才找：移除桌面版之後當成沒有安裝，R55.4）
    2. 還沒複製過（裝了但沒開過桌面版）：`Shiyin.LLM/DesktopApps.cs` 的 `CodexPackage.Find(<安裝資料夾>\app\resources)`（跨平台，Mac 上的 `dotnet test` 測得到）：先找跟 Mac 一樣的說明檔 `codex-cli\codex-package.json`（以後的版本可能會有；規則同 M§37.1：`layoutVersion` 1；`entrypoint`、`pathDir` 是相對路徑，不接受絕對路徑、磁碟代號、`..`，展開後要在 `codex-cli` 裡面；**`entrypoint` 一定要是 .exe**：.cmd、.ps1 要經過 cmd.exe 或 PowerShell，參數會被改寫）。有說明檔但不對就當作沒有；沒有說明檔時用 `resources\codex.exe`。不對的原因記 log（同一個原因只記一次）。
  - 執行不了（`Process.Start` 丟 `Win32Exception`，例如拒絕存取）：`CodexCli` 把它變成「沒辦法執行 Codex 附的 codex（原因）。可以另外安裝 Codex CLI（npm install -g @openai/codex）再試。」（R55.4）；查登入狀態失敗時照舊當作看不出來。
  - app 的名稱、打開 app：`Packages.Manifest` 讀套件資料夾的 `AppxManifest.xml`，名稱用 `Properties/DisplayName`（是 `ms-resource:` 時用「Codex」），第一個 `Application` 的 `Id` 組成 `<package family>!<Id>`。找到的 `ToolCommand` 多 `DesktopApp`（名稱）、`AppUserModelId`；`CliLogin.Open` 遇到它們就 `Shell.OpenPackagedApp`（`explorer.exe shell:AppsFolder\<id>`，`ArgumentList`，不經過 cmd.exe），提示「拾音：正在打開 Codex。在那裡登入之後，回到拾音按「重新檢查」。」，不開終端機。
  - 訊息：`DesktopApps.CodexAppName`（App 啟動時接成 `Tools.Find("codex")?.DesktopApp`）給 `LLMException.NotLoggedIn("codex")`、`SummarizerProblem` 的訊息和按鈕；失敗橫幅的「打開 Codex 登入」看失敗的種類（`LLMException.NeedsLogin`，M§149.4）。設定頁、引導的文字同 Mac（「使用 Codex 附的 codex（這台電腦沒有另外安裝 Codex CLI）」「Codex（使用 Codex 附的 codex）」「打開 Codex 登入」）；Windows 沒有環境檢查的清單。
- **Claude 桌面版**（R56、M§37.3）：`WindowsToolLocator.HasClaudeDesktop`（接到 `DesktopApps.HasClaude`，留 30 秒）看 MSIX 套件 `Claude_pzs8sxrjxfjjc`（Store 和官網的安裝檔現在都是 MSIX），或舊版安裝在 `%LOCALAPPDATA%\AnthropicClaude\claude.exe`。提示在 `Shiyin.App/ClaudeCodeHint.cs`：指令是 PowerShell 的 `irm https://claude.ai/install.ps1 | iex`（「打開 PowerShell，貼上這一行安裝：」，Consolas 字型、可以選取）、「複製」（翻譯表裡的「複製」是 Duplicate，這裡用 `L.English ? "Copy" : "複製"`）、「安裝說明」、「重新檢查」（清掉桌面版的快取、重畫）。原生安裝放在 `%USERPROFILE%\.local\bin\claude.exe`，本來就找得到。出現的地方、訊息同 Mac。
- DEBUG：控制通道的 `packages <package family>`（`Packages.ByFamily`、`Manifest` 的結果）、`tools refresh`（清掉桌面版的快取）；`--set debugOnlyDesktopCli=YES`（不看使用者自己裝的 claude、codex，只找桌面版）、`--set debugCodexApp=<資料夾>`（把這個資料夾當成 Codex 桌面版的安裝資料夾，不問系統）、`--set debugClaudeDesktop=yes|no`；`--set debugNoCli=YES` 照舊連桌面版都找不到。`state` 多 `tools`：`claude`、`codex`（`path`、`desktopApp`、`appId`、`pathEnv`）、`claudeDesktop`。

### 10.1 整理工具設定好才用、失敗說清楚怎麼修（R45～R47、M§34）

- 同 Mac：`AppSettings.SummarizerProblem`（`NotChosen`、`Off`、`NotInstalled`、`NotLoggedIn`、`MissingKey`、`Incomplete`、`Paused`），自動排程改判斷 `SummarizerReady`；登入狀態用 `CliLogin` 的快取（app 啟動、視窗回到前景超過 60 秒、設定頁、引導時查），查不到當作準備好；key 用認證管理員有沒有這一筆（不讀出來）。
- 引導的整理工具這一步、設定視窗的整理工具頁、會議頁的提示和失敗橫幅照 M§34.3、M§34.4；沒安裝的 CLI 在下拉選單裡 `IsEnabled = false`。
- API key 貼錯家的提醒（R173、M§145）：`ApiKeyHint`（`Shiyin.LLM`，表和規則同 Mac，`ApiKeyHintTests.TableMatchesMac` 讀 Mac 的 `Notes/APIKeyHint.swift` 比對）；`SummarizerSetup.KeyHint` 做欄位下面的那一行，設定頁、引導共用。設定頁換整理工具時，`typedKey` 多一個放回去的條件（`ApiKeyHint.Keeps`）。
- `LLMError` 多 `Rejected`、`Limited`、`Unreachable`、`NotConfigured`；暫停只在記憶體，指紋是 provider、模型、OpenAI 相容 API 的網址、認證管理員的寫入次數。
- 統計的 `errorDetail` 同 M§34.5（`UsageStats.cs`），測試比對 Mac 產生的 JSON 鍵。
- 「其他」的種類（R86、M§61.1）：`LLMException.Cause`（`FailureCause`，`Key()` 是 Mac 的 rawValue），`LLMException.Failed(訊息, 種類)`；CLI 的結束代碼負數（NTSTATUS，被系統結束）或大於 128 是 `CliSignal`。統計的 `summarizeOther` 同 Mac（只送大於 0 的）；`LLMTests.FailureCausesFromApi`、`FailureCausesFromCli`、`UsageStatsTests.SummarizeOtherCauses`。
- 額度用完（R62、M§40）、其他失敗的原因（R180、M§149）：§11.99。

## 11. 介面

### 11.1 視窗對照

| Mac | Windows |
|---|---|
| 主視窗（NavigationSplitView：側欄、搜尋、會議內容） | 主視窗：左邊會議清單（含資料夾、搜尋框、垃圾桶、匯入），右邊會議內容 |
| 會議頁的分頁（紀錄、逐字稿、提問，R44.1） | `SelectorBar`，Ctrl+1～3；待確認是紀錄頂部的 `Expander`、我的筆記是逐字稿頂部的 `Expander`（§11.6） |
| 錄音中的畫面、播放列、時間軸 | 同樣的排版；時間軸用 Canvas 放矩形、三角形、圓點 |
| Settings（左邊側欄十一項，R108、M§82） | 獨立的設定視窗，左邊 `NavigationView` 十一項分四組、上方搜尋（§11.41）；「一般」頁多一個介面語言（R26.4、D57） |
| 引導、使用說明、回報問題、問所有會議 | 各自的視窗 |
| MenuBarExtra | 系統匣圖示（WinUIEx 的 TrayIcon）：左鍵打開主視窗，右鍵選單有錄音狀態、暫停、停止、進行中的工作、打開、說明、設定、結束。Windows 11 預設把新圖示收進「^」，引導的最後一步說明 |
| 偵測會議的浮動視窗（NSPanel） | 右下角、最上層、不搶焦點的小視窗（`WS_EX_NOACTIVATE`），30 秒收起 |
| sheet、alert、popover | `ContentDialog`、`Flyout` |
| 關掉主視窗 | 隱藏到系統匣，錄音和工作繼續（R1.7）；從系統匣或選單「結束」時，有工作在跑要確認（同 Mac） |

快捷鍵：Mac 的 ⌘ 換成 Ctrl（Ctrl+O 匯入、Ctrl+R 錄音、Ctrl+Shift+P 暫停、Ctrl+B 標記重點、Ctrl+E 匯出、Ctrl+F 搜尋逐字稿、Ctrl+1～3 分頁、空白鍵播放、Ctrl+Delete 丟到垃圾桶）。

**畫面全部用 C# 建，不用 XAML 檔**（D59）：`Shiyin.App/Ui/Ui.cs` 集中顏色、字型和常用元件的寫法；資源只加 `XamlControlsResources`，主題色設成青瓷綠。這樣 Mac 上也能編譯檢查（XAML 編譯器是 Windows 的程式）。

### 11.2 效能（同 R20.3、R25）

- 一直在變的東西（音量條、計時、播放位置）不經過綁定通知整個畫面：音量條用 Composition 的 visual 自己定時讀音量（對應 D40）；計時只更新那一個 TextBlock。
- 逐字稿列表用 `ListView` 的虛擬化，`ContainerContentChanging` 時才建出那一段的畫面（不用 DataTemplate 和綁定），播放、搜尋時只重畫看得到的幾段。
- 服務的事件在背景執行緒觸發，`AppHost.Post` 切回 UI 執行緒；資料改了 0.15 秒內合併成一次重讀（`MainState`），一直有新的變動進來時從第一個算起最多等 0.5 秒（`ReloadDebounce`，原本每個變動都把計時器往後延）。模型的狀態（`ModelStore.Changed`，下載中約每 0.25 秒一次）不在資料庫裡，不重讀：進度往前只重畫側欄底部的進度條（`MainState.ModelProgress`），開始、暫停、裝好、刪掉才重畫整個畫面（「可以重新轉錄」的提示會變）。錄音中的變化（計時、即時文字、提示）只更新錄音的畫面，不重讀資料庫；工作的進度每秒更新一次，只改列表每一列的狀態文字、進度條和會議頁狀態列的文字、進度條：會議沒有增減、標題日期資料夾沒變時不重建列表（整個重建會一直閃），狀態列的樣子（狀態、階段、在跑的工作）沒變時不換掉（不然「取消」按鈕每秒被換掉一次）。
- 量法同 Mac：DEBUG 的 `metrics` 回報 UI 執行緒最長卡住多久（每 10 毫秒一次的計時器，`metrics reset` 歸零）。T-W10（虛擬機）：2,100 段、2.1 小時的逐字稿只建出看得到的 54 列；一頁一頁捲最長卡 82 ms、一行一行 51 ms、跳著捲 122 ms（Mac 播放跟隨的標準是 85 ms）。播放跟隨用 DEBUG 的假播放驗（`playerclock`，§11.97）。
- 錄音中（`record-sim` 1 倍速、即時逐字稿開著）CPU 約一個核心的 31%（虛擬機 4 核；SenseVoice 在程序裡跑，Mac 的 SpeechAnalyzer 在系統的程序裡，不能直接比）。

### 11.2.1 WinUI 的寫法要注意（虛擬機驗證時踩到的）

- 同一個元件不能放進第二個父元件（0x800F1000，UI 執行緒的例外會讓程式結束）：一直留著的元件（輸入框、音量條）重畫時先從舊的父元件拿下來，或一開始建好只切換顯示。
- `TextBox` 要多行時，`AcceptsReturn` 一定要在 `Text` 之前設：單行的 TextBox 設 Text 時只留第一行（範本的說明、回報問題的內容曾經被截掉）。TextBox 把換行存成 `\r`，存進資料庫或提示詞前換成 `\n`。
- 閱讀的欄位（紀錄、提問、編輯會議紀錄、使用說明）用 `ReadingColumn`（同 Mac：填滿可用的寬度到上限為止；紀錄、提問這些頁面的上限和置中見 §11.93，使用說明照舊最寬 680、靠左）。不能用 StackPanel 設 `MaxWidth` 加靠左：靠左時寬度是內容要的寬度，會換行的文字算出來很窄，整欄擠成一半。文字後面接時間點用 `Ui.Inline`（文字一欄、時間照內容寬），不能兩欄都給比例寬度（會各分一半）；放在橫的 StackPanel 裡的文字不會換行，長的會被切掉。
- **要宣告支援高 DPI**（`src/Shiyin.App/app.manifest` 的 PerMonitorV2，csproj 的 `ApplicationManifest`）：WinUI 的專案範本會帶這個檔案，純 C# 建的專案沒有，app 會是 DPI unaware，縮放不是 100% 時 Windows 把整個視窗的點陣圖拉大、字會糊（大部分筆電預設 125%～150%）。Windows App SDK 建置時會把元件註冊合併進這個 manifest。視窗大小的程式本來就是照 `GetDpiForWindow` 換算的邏輯像素。
- 逐字稿每一段的時間點跳到段落真正的開始（`Ui.Time` 的 `at`）：顯示的時間去掉了小數，24.4 秒的段落顯示 00:24，照顯示的時間跳到 24.0 秒，播放位置的高亮會落在上一段。會議紀錄裡的時間點（整理工具寫的字串）照舊。Mac 也是照顯示的時間跳（tasks 的「Mac 的小問題」）。
- 粗體用 `FontWeights.Bold`（`Ui.Text(bold: true)`），不要用 SemiBold：中文、日文沒有 SemiBold 的字重，Windows 會換成明體的假粗體，跟其他文字不一樣。ContentDialog 內建的標題也是 SemiBold，標題要用 `Ui.DialogTitle`。
- 文字加按鈕的一列（狀態列、範本的說明、錄音列）用 `Ui.Bar`：長的文字或會被截的東西放中間那欄（左欄寬度跟著內容、不會換行），按鈕放右邊照內容寬。全部放在橫的 StackPanel 裡時，英文的按鈕比較寬，會被擠出視窗。放不下時整個藏起來、不要切一半的（錄音列的兩個音量條）用 `FitRow`。逐字稿的搜尋列是 Grid：搜尋框最寬 300、可以縮。
- `TextHighlighter` 要給 `Foreground`：預設是黑色，深色模式下標起來的字看不見。
- 視窗的最小尺寸同 Mac（主視窗 960×620、設定 720×500（§11.41）、其他 520×440，`WindowPlacement.MinimumSize`，不超過螢幕的工作區）。
- 介面巡檢的做法：虛擬機用 `ctl.sh open settings|guide|report|ask|onboarding`、`uia.sh` 按分頁和選單、`shot.sh` 截圖，淺色、深色（改 `AppsUseLightTheme` 再廣播 `ImmersiveColorSet`，app 不用重開）、中文、英文（`--set interfaceLanguage=en`）、最小視窗（`SetWindowPos` 拉到比最小還小）各走一次；測試資料夾裡有各種狀態的會議（整理失敗、猜到名字、校正建議、分不準的提醒、待確認、日文）。
- 可以選取的 `TextBlock` 有自己的右鍵選單（拷貝、全選），會蓋掉外層的 `ContextFlyout`：文字上也要設同一個選單。
- 快捷鍵掛在整個視窗時設 `KeyboardAcceleratorPlacementMode = Hidden`，不然滑鼠停在視窗裡會跳出快捷鍵提示。
- 無障礙名稱（螢幕閱讀器、UI Automation）：只有圖示的按鈕、沒有標題的輸入框和下拉選單、`ListViewItem`（內容是好幾個文字元件時，名稱會是空的或資料的型別名稱）都要設 `AutomationProperties.Name`。新的畫面用虛擬機的 `uia.sh dump` 檢查。
- 錄音開始時先接好每個聲道的 `OnSamples`，全部接好再 `Start()`：模擬錄音的第二個聲道是第一個的鏡像，第一個一開始就送資料，第二個還沒接上的話開頭那幾段會丟掉、兩個聲道對不齊（CI 的 macOS 機器比較慢時 `RecorderTests` 失敗）。真的錄音（WASAPI）順序沒有差別。
- `ReleasePointerCapture` 會馬上（同步）觸發 `PointerCaptureLost`：在 `PointerReleased` 裡放掉捕捉之前，先把要用的拖曳狀態記下來（2026-11-17 虛擬機：編輯會議在波形上拖曳選取，`PointerCaptureLost` 先把「拖曳中」清掉，放開時變成點一下）。
- `ContentDialog` 一律走 `Dialogs.Show`（主視窗、設定視窗、`SheetDialog` 都是）：閘門一個 `XamlRoot` 一個（`ConditionalWeakTable`，視窗關了跟著回收），同一個視窗前一個還開著時排在後面，不同視窗互不擋；直接 `ShowAsync()` 遇到已經開著的會丟 `COMException`。等的時候、開著的時候要拿著那個 `XamlRoot` 的物件（表是照物件比對的）。
- `async void`、事件裡的 `async` lambda 最外層要接 `Exception`（log 只寫型別，該讓使用者知道的顯示出來）：沒接到的例外不會走 `UnhandledException`，程序直接結束；`await` 之前丟的也一樣。接住之後還要動畫面的用 `Ui.Guard`。
- 服務要在 UI 執行緒建、在 UI 執行緒關（MediaPlayer、全域快捷鍵）；結束時背景只做停止錄音和工作，`AppHost.Post` 不再更新畫面，回到 UI 執行緒再關播放器和資料庫（錄音中按「結束」曾經卡死）。

### 11.3 外觀、字型

- 顏色（celadon、signal、說話者 8 色）在 `Ui/Ui.cs`，每個顏色有淺色、深色兩個值，跟著視窗的主題換（Mac 是 `Views/Theme.swift`）。
- 視窗的底色：淺色白、深色 #202020（Windows 11 的 SolidBackgroundFillColorBase），每個視窗的最外層用 `Ui.WindowBackground` 設、跟著深淺色換。沒設時深色模式是純黑。主視窗的側欄淺色 #F7F7F7、深色 #2B2B2B（跟內容區分得出來，同 Mac 的側欄）。對比主題（高對比）開著時兩種都換成系統的視窗底色（`UISettings.UIElementColor(Window)`）。
- 對比主題（高對比，設定 → 協助工具 → 對比佈景主題；2026-11-16 在虛擬機用「夜空」「沙漠」巡檢）：畫面只用系統色（視窗底、文字、反白／反白的字、超連結、停用的字、按鈕），做法如下。
  - `Application.HighContrastAdjustment = None`（`App` 的建構式）：預設 Auto 時 WinUI 把不是系統色的字換成文字的顏色、後面墊一塊視窗底色的底板，選到的列（反白的底）、強調色的按鈕上每段字都是一塊黑底（「夜空」）。關掉之後顏色由拾音自己負責。
  - `Ui` 的顏色在對比主題時直接給系統色（`Ui.SystemColor`／`SystemBrush`，`UISettings.UIElementColor`）：`Celadon`、`AccentText`、`AccentFill` 是反白的顏色（同 WinUI 的強調色在對比主題的做法）；`Signal`、`Danger`、說話者 8 色、`Primary`／`Secondary`／`Tertiary`、`Divider` 是文字的顏色（琥珀、紅靠圖形和文字分辨）；`CardBackground` 是視窗底色；`Subtle`（淡淡的底）透明，畫圖形沒亮的部分改用 `Ui.Track`（停用的字的顏色；音量條、引導的步驟、播放列的底線）；青瓷綠實心上面的打勾、數字用 `Ui.OnCeladon`（反白的字）。
  - 淡淡上色的一塊（建議條、狀態條、待確認展開的那一塊、提問的回答、錄自己聲音的那段文字）：`Ui.Tint` 在對比主題時透明，`Ui.Tinted(border, 底色)` 改成沒有底色、一圈文字顏色的細框（同 Windows 設定的卡片在對比主題的樣子）。逐字稿目前播放、跳過來的段落改成一圈框（播放的是反白的顏色），標起來的字（搜尋、校正建議）是反白的底配反白的字。
  - 清單的列、超連結按鈕、整列是按鈕的會議列裡的字和圖示不自己給顏色：`Ui.FollowForeground(內容)` 在對比主題時把 `TextBlock`、圖示的 `Foreground` 清掉，跟著列或按鈕的前景色（平常是按鈕的字或文字的顏色，選到、滑過去是反白的字，超連結是超連結的顏色）；跳過控制項（「⋯」這些按鈕自己處理）和有自己底色的一小塊（頭像、資料夾齒輪的小圓）。會議列的狀態文字（失敗、待確認）每秒更新時也不上色。用在側欄的導覽、會議、人物、搜尋結果的列，會議頁上方和逐字稿的說話者，人物頁的會議列和待辦表的會議連結、常參加的人。
  - 頭像：視窗底色的圓、文字顏色的字和外圈（「我」的外圈 2）；底色不透明，放在選到的列上也看得清楚。
  - `Ui.Borderless`（沒有框的按鈕：會議設定、文件、鉛筆、合併到、移除這個人、篩選的漏斗和 ✕、「⋯」）在對比主題時照平台的按鈕（按鈕色的字和框，滑過去反白）：沒有框的按鈕看起來跟一般的字一樣，原本覆寫的滑過底色（`Subtle`）和字（反白的顏色）也不是成對的系統色。紅字的按鈕（移除這個人…）也是按鈕色。待確認的標記「？」同樣不上琥珀色。時間點（`Ui.Time`）、提問的出處連結不給青瓷綠，照平台的超連結顏色。彈窗、編輯畫面右上角的 ✕（`Sheet.Header`）平常往右上多出去一點對齊，對比主題時不移：按鈕有框，多出去的那段被欄位切掉、框缺一角（2026-11-17「水生」）。
  - 開著 app 開關對比主題、換一個對比主題（`ActualTheme` 不變）：`Ui.OnContrastChanged(元件, 動作)` 聽 `UISettings.ColorValuesChanged`（不在 UI 執行緒，排回元件的 `DispatcherQueue`），`Ui.ContrastKey`（沒開時空字串，開著時是用到的系統色；每次重讀對比主題開了沒，`Ui.HighContrast` 平常用記住的值，建一頁要問上千次）變了才做：主視窗重新給顏色（`restyle`）、重建列表、重畫；列表、人物頁「內容一樣時不重建」的比對加上 `Ui.ThemeKey`（深淺色＋`ContrastKey`）。`AccessibilitySettings.HighContrastChanged` 在沒打包的桌面 app 訂閱時丟 0x80070490（2026-11-15 虛擬機啟動就當掉），不用。已知：從一個對比主題直接換成另一個時，平台的 `SelectorBar`（紀錄／逐字稿／提問、條列／心智圖）選取的那一條底線留著前一個主題的反白顏色，重開拾音才換（一般→對比、對比→一般會換）；設定、引導這些另外開的視窗開著時換主題，自己的顏色要重開視窗才換（底色會換）。
  - 驗證：虛擬機用 `Start-Process` 開 `C:\Windows\Resources\Ease of Access Themes\hc2.theme`（夜空）、`hcwhite.theme`（沙漠）套用（`hc1` 黃昏、`hcblack` 水生），等 `CurrentTheme` 換好再關掉跳出來的設定視窗；改回原本的主題是同樣開 `%LOCALAPPDATA%\Microsoft\Windows\Themes\Custom.theme`，`HKCU\Control Panel\Accessibility\HighContrast` 的「High Contrast Scheme」、`Themes` 的 `LastHighContrastTheme` 會記成剛剛用過的對比主題，測前 `reg export`、測完改回（原本是「High Contrast Black」、`hcblack.theme`）；剛開機時第一次開 `.theme` 可能等不到套用（設定 app 還在啟動），再開一次。停虛擬機見 §15.2（不要強制斷電）。
- 介面字型用系統預設（Segoe UI Variable、微軟正黑體）。會議標題的明體：Mac 用宋體，Windows 中文、英文用新細明體（`PMingLiU`，沒有時退回 `Microsoft JhengHei UI`），日文用 `Yu Mincho`，都是粗體（`Ui.TitleFont`、`Ui.Heading`）。
- 會議內容依會議語言設定 `Language`（ja-JP 時日文字形，對應 D20）。
- 匯出（PDF、docx）的字型：中文 Microsoft JhengHei／PMingLiU、日文 Yu Gothic／Yu Mincho、英文 Segoe UI／Georgia（Mac 是 New York）。

### 11.4 介面文字（R26.4）

- 翻譯表兩份，app 都內嵌：**Mac 的 `Resources/Localizable.xcstrings` 直接拿來用**（同樣用中文當鍵，D12），再加上 Windows 才有的字串 `src/Shiyin.App/Strings/Windows.xcstrings`（同一個鍵以 Windows 的為準）。Mac 的檔案不動（R26.5）；Mac 的 `l10n.py extract` 刪掉 Swift 沒用到的條目時，Windows 用到的鍵會變成「缺英文」，`windows-check` 會抓到，補進 Windows 的表。
- `scripts/dev/l10n.py windows-check`：抽出 `L.T("…")`、`L.F("…")` 的鍵，列出兩份表都沒有英文的條目和沒查表的介面中文（`// l10n-skip` 跳過）；`windows-apply <翻譯.json>` 寫進 Windows 的表。CI 的 macOS 那一台每次都跑。
- C# 用 `L.T("中文")`、`L.F("已匯入 %lld 個檔案", n)`：鍵的寫法照 xcstrings（`%@`、`%lld`、`%1$@`、`%%`），英文的單複數照 xcstrings 的 variations（看第一個整數），才能沿用 Mac 的英文。
- 介面語言：預設跟著 Windows 的顯示語言（中文是中文，其他英文）；Windows 不能替不打包的桌面 app 個別設定語言，所以設定的「進階」裡另外可以選，重開後生效（R26.4、D57）。DEBUG 可以用 `--set interfaceLanguage=en`。
- 依會議語言的文字（匯出、預設說話者名稱）同 M§16（`MeetingLanguage.text`），在 Core。

### 11.5 待確認就地回答、收音提醒送通知（R41、R42，M§31）

- 對應規則、「是」當成確認、全部略過、統計欄位、修正中的題目不顯示（`MeetingDetail.RevisingReviewItems`）同 Mac（M§31.1～31.4）。對應在 `AppController` 載入會議時算（`MeetingDetail.ReviewLinks`）；畫面在 `NotesTabs.cs`：`ItemList`、`ActionItemsTable`、`TopicsTab` 的每一條後面加標記（`Ui.Inline` 多放一個按鈕），點了在那一條下面展開題目。題目列從 `ReviewTab` 抽成共用的 `ReviewQuestionRow`，回答的狀態搬到 `ReviewDraft`，兩邊共用同一份草稿（資料庫的 drafts，M§21.15）。
- `AppController.SubmitReview` 把「是」跟略過一起移除（版本原因同 Mac），只有修改的題目排 `revise`。標準答案的 `db` 操作加「確認、略過」一步，`DatabaseTests` 比對移除後的紀錄和版本原因要跟 Mac 相同。
- 收音提醒（R42）：`Recorder.HintAppeared`（提示第一次出現，每場每種一次）→ 主視窗不是前景或沒開時送 Windows 通知（§12.2 的 `Notifier.LevelHint`，點了打開那場會議）。系統匣只有一個圖示（錄音中也只改提示文字），所以警示狀態是提示文字加「收音提醒」、右鍵選單多一行提示和「知道了」（R42.2 的「圖示變警示」在 Windows 是這樣對應）。提示的文字在 `LevelHints.Text`，錄音畫面、系統匣、通知共用。驗證：`ctl.sh state` 的 `lastToast`（通知被關掉時也記）、`recorder.hint`。

### 11.6 減法：三個分頁、五個動作、四頁設定、三步引導（R44，M§33）

- `DetailTab` 剩 Summary（「紀錄」）、Transcript、Ask；`NotesTabs` 的摘要和議題合成一頁；`ReviewTab` 的內容變成紀錄頂部可展開的一條（`ReviewBanner`，有待確認才顯示）；我的筆記收進逐字稿頂部的 Expander。控制通道 `tab` 接受舊名稱當別名。
- `MoreMenu` 分組同 M§33.2；復原上一版放編輯列、復原說話者的調整放改名視窗和右鍵選單（有東西可復原才顯示）。
- 引導三步，分法同 M§33.4（Windows 沒有 CLI 時「你平常用哪個 AI？」的第二段只列 API）。設定原本是四頁（M§33.3），R108 改成左邊導覽十一項（§11.41）。
- 標準答案不變；介面文字跑 `l10n.py windows-check`。

### 11.7 麥克風看得到、換得到，文字大小，匯出（R58～R60，M§38）

- 麥克風的資訊（R58）：`Services.Capture.MicrophoneDevice`（`Id`、`Name`、`IsBluetooth`、`IsBuiltIn`）。Platform 的 `Microphones.All()`（Capture、Active 的端點）、`Microphones.Default()`（Capture、Console 角色的預設，同 §6）。每次要用時才列（打開下拉選單的 `Opening`、設定頁建畫面時），不另外常駐監聽：下拉選單打開時就是當下的裝置。
- 藍牙、內建的判斷看端點的屬性（`MMDevice.Properties`）：`PKEY_Device_EnumeratorName`（`{a45c254e-df1c-4efd-8020-67d146a850e0}`,24）是 `BTHENUM`、`BTHHFENUM`、`BTHLE`、`BTHLEDEVICE`（`BTH` 開頭）算藍牙；`PKEY_AudioEndpoint_FormFactor`（`{1da5d803-d492-4edd-8c23-e0c0ffee7f0e}`,0）是 `Microphone`（4）、而且 enumerator 不是 USB、藍牙、`ROOT`（虛擬的音效驅動程式）算內建。讀不到屬性就當成都不是（不提醒，比誤報好）。虛擬機沒有音效裝置，判斷方法要在真的電腦上確認（MT6 的 `[~]`）。
- 內建麥克風：有麥克風陣列（`PKEY_AudioEndpoint_JackSubType` 是 KSNODETYPE_MICROPHONE_ARRAY、PROCESSING_MICROPHONE_ARRAY）時只有陣列算內建，耳機孔的麥克風（也是 HDAUDIO、外型可能是麥克風）不算；沒有陣列時照上面的規則（Mac 4.2.3 插著有線耳機時，「改用」按鈕指到耳機孔的麥克風，M§38.1）。要真的電腦確認。
- `WasapiSource`：麥克風的端點 ID 改成可以改的 `DeviceId`；開始（含重新開始）時記下實際開的端點 `Current`（指定的不在時是系統預設）。`IMicrophoneSource`（`IAudioSource` 加 `DeviceId`、`Current`）讓 Recorder 拿得到。
- `Recorder`（Core，用標準的單元測試測）：`MicDevice`（`Begin`、`RestartSource(0)` 之後更新；模擬錄音時照設定從 `Hooks.Microphones` 找，找不到用 `Hooks.DefaultMicrophone`）、`MicHint`（條件同 M§38.4）、`MicHintAppeared`（第一次出現，App 照 R42 送通知）、`SwitchMicrophone(id)`（寫 `inputDeviceUID`、改 `DeviceId`、`RestartSource(0)`，模擬錄音時 FileSource 從停下的位置接著送）、`DismissMicHint()`。`Hooks` 加 `Microphones`、`DefaultMicrophone`（預設值是空的，原本的測試不用改）。
- 錄音按鈕的下拉選單（R58.1）：來源、語言之間加子選單「麥克風：<目前的選擇>」，裡面是「系統預設（<名稱>）」、每一支、存的 ID 不在時的「之前選的麥克風（沒有接上，會用系統預設）」；子選單在 `MenuFlyout.Opening` 才建，接上、拔掉耳機後打開就是新的清單。錄音來源是「只錄電腦聲音」時不放。
- 錄音列（R58.2）：麥克風音量條後面加 `DropDownButton`（名稱，最寬 180、超過截斷），選單同上，選了 `SwitchMicrophone`。`FitRow` 放不下時整個藏起來（音量條還在）。系統匣的右鍵選單在錄音中多一行「麥克風：<名稱>」。
- 藍牙的提示列、通知、系統匣：同 §11.5 的收音提醒（提示列的「改用 <內建>」「知道了」、`Notifier.MicHint`、系統匣的提示文字和右鍵選單）。
- 文字大小（R59）：設定 `contentTextSize`（−1～5，同 Mac），`TextSizes.Scales` 在 Services。`Ui.ContentScale`（啟動和設定改了時設）、`Ui.C(size)` 乘上倍率；會議內容的元件（紀錄、待確認的題目、逐字稿的段落和欄寬、提問、錄音中的即時逐字稿、我的筆記、紀錄的編輯器）建的時候用 `Ui.C`，側欄、按鈕、提示列、搜尋列不用。設定改了：主視窗整個重畫、逐字稿重綁看得到的那幾段、錄音中的即時逐字稿重建。快捷鍵在主視窗的 `PreviewKeyDown` 處理（不用 `KeyboardAccelerator`：游標在輸入框時 TextBox 把 `Ctrl+-` 當成「插入選擇性連字號」吃掉，加速鍵收不到，2026-11-02 虛擬機發現；PreviewKeyDown 比輸入框先收到，處理完設 Handled，輸入框也不會多一個連字號）：`Ctrl+=`、`Ctrl+Shift+=`（加號）、數字鍵盤的 `Ctrl++` 放大，`Ctrl+-`、數字鍵盤的 `Ctrl+-` 縮小，`Ctrl+0`、數字鍵盤的 `Ctrl+0` 實際大小；Windows 沒有選單列，按了在下方提示「會議內容的文字大小：130%」。設定頁「進階」加「顯示」一組（介面語言之後）。
- 匯出（R60）：會議頁右上角「更多」左邊加 `SplitButton`（分享圖示加「匯出」，按下打開匯出對話框，箭頭是複製會議紀錄的三種格式）；`MoreMenu` 剩重新處理、移到資料夾、移到垃圾桶。條件同「更多」（不在垃圾桶、不是錄音中的那場）。
- DEBUG 控制通道（M§38.7）：`fakemic <名稱> <bluetooth 0|1> [內建的名稱]`（假的麥克風只在記憶體，當成系統預設，排在真的裝置前面；`fakemic off` 清掉）、`micswitch <id|default>`、`michint dismiss`、`textsize <−1～5>`；`state` 的 `recorder` 多 `micDevice`、`micHint`，最外層多 `textSize`。

### 11.8 會議的參考文件（R61，M§39）

- **Core**（跟 Mac 逐字相同，標準答案比對）：`Model/Records.cs` 的 `DocumentKind`、`MeetingDocument`（頁的文字用 `SwiftJsonWriter` 寫成跟 Mac 一樣的 JSON）；`Notes/DocumentPrompt.cs`（`DocumentText`、長度分配、區塊、截斷的說明、整理和提問的規則；字數用 `SwiftText.Count`、截斷用 `SwiftText.Prefix`）；`NotesPrompt.System(language, documents)`、`NotesContext.Documents`、`AskPrompt.MeetingSystem(l, documents)`、`MeetingPrompt(…, documents)`、`Validate(…, documentCitations)`。
- **讀出文字**：`Core/IO/DocumentReader.cs`：種類、拖放算不算文件、整理文字（M§39.2 的規則）、純文字的編碼、docx／pptx（`System.IO.Compression.ZipArchive` 只讀要的那幾個檔，一個檔解出來超過 64 MB 就停；`XmlReader` 不解析 DTD，規則同 M§39.2，只看本地名稱；pptx 的 Target 同 `OfficeText.resolve`）、`DocumentError`（`Code` 同 Mac，訊息用 Mac 的同一句中文查表）。
- **PDF**：PdfPig（`PdfPig` 0.1.16，Apache-2.0，純 C#，Mac 上的測試也跑得到）在 Services 的 `Documents.cs`：每頁用 `ContentOrderTextExtractor` 取文字，康熙部首（U+2F00～U+2FD5）換回一般的漢字（macOS 用蘋方輸出的 PDF，字型的對照表把「音」「一」對到部首，PdfPig 照表取出「拾⾳」，2026-11-02 虛擬機發現；Mac 的 PDFKit 會換掉）；要密碼的 PDF（`PdfDocumentEncryptedException`）是 `locked`；打不開是 `unreadable`。文字少於 20 字的頁、圖片交給 `IDocumentOcr`（Platform）；沒有實作（Mac 上的測試）時當成辨識不出文字。
- **文字辨識**（Platform 的 `WindowsOcr`）：`Windows.Media.Ocr.OcrEngine`，語言依會議語言（中文 `zh-Hant-TW`→`zh-TW`→`zh-Hans-CN`、英文 `en-US`、日文 `ja-JP`），都沒有就用 `TryCreateFromUserProfileLanguages`。PDF 的頁用 `Windows.Data.Pdf` 畫成長邊 2000 px（同 Mac），圖片用 `BitmapDecoder`（照 EXIF 方向），超過 `OcrEngine.MaxImageDimension` 先縮小。每一行把 `Words` 接起來：前後兩個字都不是中日文、不是數字接數字（或接 `/ . : , - %`）、而且兩個 word 的框之間的空隙超過字高的四分之一才加空格（Windows 的中文辨識一個字一個 word，直接用 `Line.Text` 會變成「會 議 議 程」，數字也會變成「1 2 / 1 5」）。辨識的品質比 Mac 的 Vision 差一點（「一、」的「一」常常漏掉）。這台電腦沒有可以用的辨識語言時，掃描的頁和圖片是空的，整份讀不到字時說明「「<檔名>」裡讀不到文字。這台電腦沒有<語言>的文字辨識：到「設定 → 時間與語言 → 語言與地區」加入<語言>再試。」（Windows 才有的字串）。
- **資料庫**：migration `v10` 的 SQL 從 Mac 照抄（`MigrationSql.V10`）；`AppDatabase` 建構時多 `documentsRoot`（同 Mac：null 時不碰檔案），`Documents`、`Document`、`AddDocument`、`DeleteDocument`、`DeleteMeeting` 先讀出文件的 `file` 再刪資料夾。`Paths.DocumentsDir`（`SHIYIN_HOME\documents`）；檔名照 Mac 的 `safeName`，另外把 Windows 檔名不能用的字元（`<>:"/\\|?*`、控制字元）換成 `-`（標準答案的檔名都沒有這些字元），`file` 是 `<id>/<檔名>`（資料庫裡用 `/`，組路徑時用 `Path.Combine` 拆開）。
- **Services**：`AppController.AddDocuments(paths, meetingId)`（依序讀、同一份不重複加、讀取中記在 `ReadingDocuments`、完成後 `DocumentsChanged`）、`RemoveDocument`、`DismissDocumentsChanged`、`Resummarize` 清掉提示；`MeetingDetail.Documents`、`DocumentUse`；`JobRunner` 整理時帶文件；`Asking` 單場提問帶文件；`MeetingPackage` 匯出、匯入 `documents.json`（路徑檢查同 Mac 的 `isSafeDocumentPath`；Mac 的封包裡檔名有 Windows 不能用的字元時，存檔時照上面換掉）。
- **畫面**：會議標題下資訊列的 `DropDownButton`（迴紋針圖示，文字同 Mac：「加入文件」「N 份文件」「正在讀取文件…」），選單每一份是子選單（打開、移除），最後「加入文件…」用 `FileOpenPicker`（多選，pdf、docx、pptx、txt、md、png、jpg、jpeg、heic）。打開用 `Shell` 的預設程式（`ShellExecute`，參數不經過 cmd.exe）。拖放：`RequestImport` 先挑出文件加到選取中的會議（同 M§39.4）。紀錄分頁頂部的提示列「文件有變動，會議紀錄還沒用上。」（不用、重新整理會議紀錄）。提問的出處 `Time` 是空的時候不放時間按鈕，放迴紋針圖示。使用說明照 Mac 加一段、改隱私那一條（「macOS 的文字辨識」改成「Windows 的文字辨識」，Windows 才有的字串）。
- **DEBUG 控制通道**：`adddoc <會議 id> <檔案>…`、`drop <檔案>…`、`removedoc <文件 id>`、`docread <檔案> <zh|en|ja> <輸出.json>`、`docbanner <會議 id> dismiss|resummarize`；`state` 多 `documents`、`readingDocuments`、`documentsChanged`（同 M§39.7）。
- **標準答案**：`documents/`（分配、整理文字、檔名、路徑、pptx 的 Target、`shared/golden/documents/` 測試檔讀出來的結果）、提示詞的 `*-documents`、`db/`、`package/` 的 `documents.json`。PDF、文字辨識兩邊引擎不同，不比標準答案：Windows 的測試用 Mac 上也跑得到的 PdfPig 讀測試用的 PDF，檢查每頁的文字有沒有讀到。

### 11.9 更多會議語言（R63～R65，M§41）

- 語言檔 `Resources/languages.json` 內嵌在 Shiyin.Core（`LogicalName="languages.json"`，同 opencc 的字表），`LanguageProfiles` 讀一次。`MeetingLanguage` 從 enum 改成以代碼為身分的 `readonly struct`（`default` 等於中文，原本 enum 的預設值就是中文）：`MeetingLanguage.Zh／En／Ja` 這些靜態欄位留著，`switch` 的常數比對都改成問 `Profile`。擴充方法照舊（`Code`、`Parse`、`Text`、`Name`、`UiName`、`WhisperCode`、`DefaultSpeaker`），加上 `Prompt`、`Format`、`Base`、`UsesTurbo`，意思同 Mac（M§41.1）。
- 跟 Mac 不同的地方：
  - 即時逐字稿、快速辨識是 SenseVoice（§7）：語言用 `live.windows`（粵語 `yue`、韓文 `ko`），輸出照 `live.windowsConvert` 轉（中文 `s2twp`、粵語 `s2tw`）再套 `scriptFixes`。粵語的 Qwen 還沒下載好時用快速辨識（Mac 是 macOS 內建）。
  - 匯出：HTML 的字型讀 `fonts.htmlWindows`（`ExportFonts.Mac`／`Windows` 改成從語言檔挑哪一組），Word 讀 `fonts.docx`；標題字型 `fonts.titleWindows`、內容的語言 `fonts.contentWindows`。
  - 文字辨識讀 `ocr.windows`，`windowsUserProfile` 是 true 的語言（英文）找不到時用使用者的語言設定。
  - 星期幾：中文、英文、日文照舊用寫死的表（跟 Mac 的系統格式相同）；一般語言用 `locale` 的 `CultureInfo`（韓文「목요일」，跟 Mac 一樣）。
  - 預設會議語言：英文介面而且 Windows 的語言是語言檔裡中文、英文以外的語言時用那個語言（`TwoLetterISOLanguageName` 比對代碼）。
- 標準答案：`util/languages.json`（每種語言推出來的名稱、說話者、提示詞、長度、星期、字串表、簡轉繁的修正）由 `UtilTests.LanguageProfiles` 逐項比；粵語、韓文的測試會議走跟中文、英文、日文同樣的提示詞、匯出、封包測試。
- `sync.sh` 同步到虛擬機時要帶 `Resources/languages.json`（漏了 Shiyin.Core 建置不過）。

### 11.10 心智圖（R67，M§42）

- 樹、排版、SVG 在 Shiyin.Core（`Notes/MindMap.cs`），跟 Mac 一字一句同一套規則，標準答案 `mindmap/*.json`、`*.svg` 逐字比。
- 畫面：紀錄分頁的編輯列左邊加「條列｜心智圖」切換（設定的 `notesView`）。心智圖是 `Canvas`：連線用 `Path`（`BezierSegment`），節點是 `Border`＋`TextBlock`（每行一個 `Run`、`LineBreak`，字型照會議語言的 `fonts.titleWindows`（根）、`contentWindows`（第一層用內文字型的 `Bold`：新細明體、Batang 沒有粗體，縮小時系統加粗的點陣字會糊掉；`SemiBold` 會被換成新細明體）；`Border` 的框線畫在內距裡面，第一層的內距要扣掉框線的 1.5，不然文字放不下），時間是可以按的連結（播放）。提示條、編輯列和心智圖整頁一起上下捲（同 Mac），心智圖比畫面寬時左右捲；整張比畫面寬時用 `Viewbox` 縮小（最小 0.6，乘上文字大小；不用 `ZoomFactor`：放在上下捲的頁面裡高度會照沒縮放的算）。
- 匯出：SVG 直接寫 `MindMap.Svg`；PDF 用現有的 WebView2 列印（`Pdf.Print`），HTML 裡只放那張 SVG，紙張設成跟圖一樣大（加邊）、一頁；PNG 用 `RenderTargetBitmap` 畫匯出模式的 `Canvas`（放在視窗裡一個看不到的 `Popup`，畫完拿掉），2 倍。右上角「匯出」選單的「複製心智圖（圖片）」用同一張 PNG 放進剪貼簿（`DataPackage.SetBitmap`）。

### 11.11 議題時間軸（R68，M§43）

- 段落用 Shiyin.Core 的 `MindMap.TopicRanges`（同 Mac，標準答案 `util/topic-ranges.json`）。
- 畫面：`PlayerBar` 的時間軸上面多一條議題帶（Grid 裡一段一個 `Border`＋`TextBlock`，`TextTrimming` 截短），寬度、時間比例同時間軸；正在播放的那段底色變深、字變粗（`Bold`，不用 `SemiBold`：中文會被換成新細明體的假粗體）；點了從那個議題開始播放；`ToolTip` 是「議題名稱　開始–結束」，`AutomationProperties.Name` 同樣的字。

### 11.12 讓 AI 工具讀取會議：本地 MCP（R69，M§44）

- 另外一個命令列程式 `shiyin-mcp.exe`（`src/Shiyin.Mcp`，只有入口，參考 Shiyin.Services），跟 `Shiyin.exe` 放在同一個資料夾（`pack.ps1` 發布到同一個 self-contained 的資料夾，執行環境共用、只多兩個小檔）。不像 Mac 用同一個執行檔：WinUI 的 exe 是視窗程式，啟動時有單一執行個體的轉送、Velopack 的 hook，stdio 也不是它的用法。
- 協定、工具、回傳的文字同 Mac：`Shiyin.Services` 的 `Mcp/McpTools.cs`、`Mcp/McpServer.cs`（要讀 settings.json、企業帳號，所以放 Services；標準答案 `mcp/calls.json`、`mcp/tools.json` 逐字比）。資料庫用 `AppDatabase.OpenReadOnly`（`Mode=ReadOnly`，不跑 migration；`grdb_migrations` 跟這版認得的比，同 Mac）；沒有 `-wal`、`-shm` 時（SQLite 14）改用 `Mode=ReadWrite`（不是 GRDB，不會建、刪暫時的表）。工具參數的數字看 JSON 的種類（`JsonValueKind.Number`），解析來的、程式建的都讀得到。
- 開關是 `settings.json` 的 `mcpEnabled`（每次 `tools/call` 重讀檔案）；`--set 鍵=值` 只對那次執行有效（測試用）。企業伺服器的 `mcp: false` 同 Mac：`EnterpriseInfo`、`EnterpriseAccount` 的 `Mcp`，`EnterpriseServer.McpBlocked(settings)` 直接讀存著的帳號。log 寫進 `logs\shiyin-<日期>.log`（同 app，只寫工具名稱、筆數、花多久）。
- 路徑：安裝版是 `%LOCALAPPDATA%\ShiyinApp\current\shiyin-mcp.exe`（Velopack 更新後路徑不變），不需要 Mac 的啟動檔。`SHIYIN_HOME` 是用環境變數指定的（DEBUG、示範資料）時，登記時一起帶（Claude Code `-e SHIYIN_HOME=…`，要放在名稱後面：`-e` 可以接好幾個值，放前面會把名稱也吃掉；Codex `--env SHIYIN_HOME=…`；Claude Desktop 的 `env`）。
- 加到 Claude Code、Codex（`Mcp/McpSetup.cs`）：`IToolLocator` 找到的 claude、codex（真正的 exe，或 node 加套件的 js；不會經過 cmd.exe），`ProcessRunner`（`ArgumentList`）；先 `mcp remove` 再 `mcp add`。Claude Desktop：寫法同 Mac（先備份成 `.bak`、只改 `mcpServers.shiyin`，Windows 的 `JsonObject` 保留其他鍵的順序）；設定檔的位置：MSIX 版（Store、官網的安裝檔都是 MSIX，`Claude_pzs8sxrjxfjjc`）的 AppData 被虛擬化，只讀 `%LOCALAPPDATA%\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Roaming\Claude\claude_desktop_config.json`（寫到 `%APPDATA%\Claude` 它讀不到，連它自己的「Edit Config」都開錯檔，anthropics/claude-code#26073、#29100）。偵測到 MSIX 套件（`Packages.ByFamily`；裝了還沒開過、資料夾還不在也算）或那個資料夾在就寫那裡（資料夾不在就建），都沒有才寫 `%APPDATA%\Claude\claude_desktop_config.json`。有沒有裝看 `WindowsToolLocator.HasClaudeDesktop()`。
- 設定的「AI 工具」那一頁（原本在進階，§11.41）同 Mac（M§143.3）：開關、「加到 AI 工具」清單（有裝的工具一列一個：「加入」或「✓ 已加入」＋「⋯」、右鍵「從 X 移除」，結果寫在那一列名字下面；`McpClients`、`McpConfigFile`、`McpSetup` 在 `Shiyin.Services/Mcp`，設定頁的 `McpClientList`）、「其他工具」的「複製」下拉選單（英文是 Copy，用 `MeetingLanguages.Ui`；翻譯表的「複製」是 Duplicate）。Windows 寫設定檔保留原本鍵的順序（Mac 的 `JSONSerialization` 會排序），Claude Desktop 寫出來的跟以前一樣；有指定 `SHIYIN_HOME` 時每一筆帶 `env`（Mac 寫在啟動檔裡）。有沒有裝：Claude Code、Codex、Claude Desktop 照原本的判斷；其他看 `%USERPROFILE%` 底下的設定資料夾，或 `%LOCALAPPDATA%\Programs`、`%ProgramFiles%` 裡的安裝（Cursor、VS Code、Antigravity、LM Studio）。CLI 的狀態每次畫這頁時在背景問，第一次跑完前那一列轉圈。DEBUG：`SHIYIN_MCP_SERVER` 指到 `dotnet build` 出來的 shiyin-mcp（DEBUG 的 app 資料夾裡沒有）、`SHIYIN_MCP_CLIENT_HOME` 讓 JSON 工具都看暫存資料夾（Claude Desktop 在 `<資料夾>\AppData\Roaming\Claude`）；同 Mac，DEBUG 的加入、移除要有暫存的位置（JSON 的 `SHIYIN_MCP_CLIENT_HOME`、Claude Code 的 `CLAUDE_CONFIG_DIR`、Codex 的 `CODEX_HOME`）才做。
- DEBUG 控制通道：`open settings <頁面>` 打開設定的那一頁（§11.41）、`openlink <網址>` 等於點了那個 shiyin: 網址。
- 會議連結：`NotificationLinks.Parse` 也認得 `shiyin://open?meeting=…&t=…`（`open` 是主機名稱、路徑是空的；通知用的 `shiyin:open?…` 照舊），`Link.Open` 多了 `Seconds`。有時間點時 `AppHost.ShowMeetingAt`：打開那場、切到逐字稿、從那裡開始（同「問所有會議」點出處）；沒有時同點通知（選到那場，分頁不變）。會議已經永久刪掉了（舊的連結、舊的通知）：打開主視窗、提示「找不到這場會議，可能已經刪掉了」（同 Mac），不選那個 id。
- 驗證：`dotnet test`（標準答案、協定、開關、唯讀、企業伺服器的 `mcp`、`McpSetup` 的參數和設定檔）；Mac 上 `shiyin-mcp.dll` 用 stdin 送協定訊息、跟 Mac 的 `Shiyin --mcp` 讀同一份資料庫逐字比；虛擬機裡 Claude Code 沒有登入時只驗設定檔寫對。

### 11.13 把一句拆成兩句（R70，M§46）

- `AppDatabase.SplitSegment`：同 Mac（UTF-16 的位置、時間的比例、快照的 `split`、校正建議移到後半句、復原時接回），標準答案 `db/35～38` 逐欄比。
- 逐字稿的右鍵選單在「這句是誰說的」上面加「拆成兩句…」；按了打開 `ContentDialog`（先收起已經開著的）：唯讀的 `TextBox`（`SelectionStart`）、預覽的前後半句、「後半句是」`ComboBox`、「拆開」「取消」。「拆開」照 R70.2 啟用。
- DEBUG 控制通道（對目前選取的會議）：`splitsegment <段落 id> <位置> <說話者|new>`、`splitmode <段落 id>`（打開對話框）、`splitcaret <位置>`（對話框的游標）、`undospeaker`。

### 11.14 中文逐字稿、會議紀錄用簡體（R71，M§47）

- `ChineseScript.ToSimplified`：同 Mac，字表內嵌同一份 `Resources/opencc/*.tsv`（多 `TSCharacters`、`TSPhrases`、`TWVariantsRevPhrases`），標準答案 `util/tw2s.json` 逐字比。
- `settings.json` 的 `chineseScript`；轉的地方同 Mac 的表（正式轉錄、即時逐字稿、整理、校正、猜說話者、匯出）。設定頁「錄音與轉錄」同一個位置。

### 11.15 簡體中文的介面（R72，M§48）

- 介面語言：`AppHost.InterfaceLanguage(setting)` 回傳 `zh`／`zh-Hans`／`en`（取代 `UsesEnglish`）；設定「進階」的選單：跟著 Windows、繁體中文、简体中文、English（選單裡的語言名稱用各自的寫法）。
- `L.Use(table, plurals, simplified)`：簡體時讀兩份 xcstrings 的 `zh-Hans`，查不到的鍵 `ChineseScript.ToSimplifiedUI`；`L.Simplified`。用語表 `Resources/l10n/zh-Hans-terms.tsv` 內嵌在 Shiyin.Core（同 opencc 的字表）。
- 字型：視窗的根元素（`Ui.WindowBackground`）、對話框（`Ui.InterfaceLanguage`）的 `Language = "zh-CN"`（簡體介面）；`Ui.ContentLanguage(language)` 對中文會議看「中文的字」。
- 執行時轉（`L.Ui`）：`MeetingLanguages.Ui`、語言名稱、內建範本的名稱和說明（設定裡的範本內容只顯示）、會議長度、心智圖和播放條的段落名稱、更新說明、存起來的失敗原因。`MeetingLanguages.SimplifiedChineseContent`（AppHost 接到設定）：中文會議用簡體時新增的預設說話者是「说话者 N」；`AppController.MindMapLayout(b, settings)` 匯出的心智圖段落名稱同匯出轉。
- `sync.sh` 帶 `Resources/l10n`。
- 驗證：`dotnet test`（`util/ui-hans.json`）；虛擬機 `--set interfaceLanguage=zh-Hans` 截圖主視窗、設定四頁、引導、對話框。

### 11.16 雙聲道的錄音兩耳都聽得到（R73，M§49）

- 混音：`Shiyin.Services.Capture.ChannelMix.Mix(ReadOnlySpan<float> interleaved, int channels, Span<float> mono)`：2 個聲道時 m = (L + R) × 0.7071、超過 ±1 截掉（同 M§49.1）；其他聲道數取平均。單元測試在 `UtilTests`。
- 播放：`Player.Load(path, mixChannels)`，`MainState` 傳 `meeting.Channels == "both"`。要混音時 `MediaPlayer.Source` 是 `MediaStreamSource`（`MixedAudioSource`）：NAudio 讀原檔（wav 用 `WaveFileReader`，其他用 `MediaFoundationReader`），PCM 16-bit 單聲道、原檔的取樣率，`SampleRequested` 每次讀 0.1 秒混好送出，`Starting` 時跳到要求的位置（`CurrentTime`）。`MediaPlayer.MediaFailed` 時改回直接播原檔（兩耳分開，至少聽得到）。
- 沒有輸出裝置（沒接喇叭、耳機的桌機，D289，2026-12-25）：`MediaPlayer` 換來源、跳轉、設倍速都要等裝置失敗才回來，每點一場會議畫面停 2～4 秒。`Player.Ready` 先問 `AudioOutputs.Available()`（預設輸出裝置在不在；問不出來當成有），沒有就把開好的錄音留著（`IsWaiting`）、跳到哪裡自己記，播放條、逐字稿照樣跟著跳；接上裝置後按播放、跳轉時才交過去，從記著的位置開始。虛擬機（沒有音效裝置）點 1、2、3 三場：原本 0.3、3.9、4.1 秒，改完各三輪都在 0.34 秒以內。控制通道 `audiooutput on|off|real` 當成有、沒有、照真的，`state` 的 `player.waiting`。
- 匯出（`MediaFoundationCompressor.Export(…, mixChannels)`）：`both` 的會議即使原檔是同一種格式也重新轉。m4a：讀原檔 → 混成單聲道（`ChannelMix.ToMono`）→ 照舊升頻到 48 kHz、AAC；wav 照舊解碼成 16 kHz 單聲道（原本原檔是 wav 時直接複製）。`.shiyin` 照舊。
- 驗證：`dotnet test`（混音）；虛擬機沒有音效裝置，`MediaPlayer` 播不出來（§15），播放要真的 Windows 電腦；匯出 m4a 在虛擬機上做、讀回來看兩邊一樣。

### 11.17 錄音中麥克風一直重新連接（R74，M§50）

- `Recorder` 的重新連接節奏同 M§50.1（`restarts`、`Delay(n)`、看門狗在重新連接完先等 5 秒、提示）。Windows 的重新連接本來就在背景（thread pool），沒有 M§50.2、§50.3 的問題。
- 驗證：`RecorderTests` 用會一直送通知、開始收音很慢的假音源（`IAudioSource`）。

### 11.18 錄不到電腦聲音時說清楚（R75.3、R75.4，M§51.2）

- `Shiyin.Platform.Windows.AudioOutputs.Playing()`：`MMDeviceEnumerator` 列出 `DataFlow.Render`、`DeviceState.Active` 的每個裝置，`AudioSessionManager.Sessions` 裡 `State == AudioSessionStateActive`、`AudioMeterInformation.MasterPeakValue > 0` 的工作階段，排除 `IsSystemSoundsSession` 和拾音自己的程序；回傳 `PlayingApp(ProcessId, Name, DeviceId, DeviceName, IsDefault)`，`IsDefault` 比對 `GetDefaultAudioEndpoint(Render, Console)`（錄音用的那一個，§6）。名稱：§12.4 的會議 app、瀏覽器用固定的名稱，其他用 `Process.MainModule.FileVersionInfo.FileDescription`，讀不到用程序名稱。COM 例外一律當成沒有。
- `Recorder.PlayingApps`（`Func<IReadOnlyList<PlayingApp>>?`，AppHost 接上）、`LevelHint.SystemElsewhere`、`LevelHint.SystemMissing`，規則同 M§51.2；文字在 `LevelHints.Text(hint, Recorder)`（要用記下來的 app、裝置名稱）。
- 錄音畫面的提示列、系統匣、通知照 §11.5。
- 驗證：`RecorderTests`（假的音源、假的 `PlayingApps`：在別的裝置、在預設裝置、沒有 app、聲音恢復）；虛擬機沒有音效裝置，`Playing()` 只能確認不丟例外、回傳空的。

### 11.19 分享畫面時藏起拾音的視窗（R77，M§53）

- `WindowCapture.Apply(Window, bool hide)`：`SetWindowDisplayAffinity(hwnd, hide ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE)`（user32，`WDA_EXCLUDEFROMCAPTURE = 0x11`）。每個 `Window` 在建立時（`AppHost` 開視窗的地方）套用；設定改了時對所有開著的視窗套用。系統匣的小視窗也是。
- 設定 `hideFromScreenSharing`（settings.json），「進階 → 顯示」同 Mac 的開關和說明。
- 驗證：虛擬機截圖（`shot.sh`，用 `Graphics.CopyFromScreen`／BitBlt 時藏起來的視窗是黑的或看不到），開、關各截一次。

### 11.20 錄一段自己的聲音（R80，M§56）

- 資料同 M§56.1（`voiceprints.audio_source = 'enroll'` 那一份的人就是「我」；每人 30 份的上限不刪它）。聲紋用 Windows 自己的說話者辨識（§9）算，跟 Mac 不共用（R28.6）。
- 錄音用 `WasapiSource`（麥克風，設定裡選的那支），規則同 M§56.2；畫面在設定「說話者與詞彙」，`ContentDialog`（同時只能一個，先收起其他的）。
- DEBUG：控制通道 `enrollvoice <音檔> <名字>`、`enrolldelete`，state 的 `selfPerson`。

### 11.21 錄音島（R81.9，M§57）

- `IslandWindow`（`Shiyin.App`）：WinUI 的 `Window`，`OverlappedPresenter` 拿掉標題列和邊框、不能縮放，`IsAlwaysOnTop`；`WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`（不出現在工作列、按了不搶焦點），`SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` 一律套用（不看 R77 的設定）；Windows 11 的圓角（`DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND`）。
- 位置：前景視窗所在的螢幕（`DisplayArea.GetFromPoint`，用 `GetForegroundWindow` 的矩形中心），工作區上緣正中間往下 6 px；收起時是 160×32（邏輯像素）的膠囊，展開時 440 寬、高度照內容量，重新 `MoveAndResize`。
- 內容、出現的時機、展開 10 秒後收回、偵測會議的提醒、島打開時錄音中的提醒不送通知，規則同 M§57.2；資料從 `Recorder`（`Hint`、`MicHint`、`IdlePrompt`、`DeviceWarning`）和 `MeetingDetector` 的提醒來。偵測會議原本的 `MeetingPromptWindow` 只在島關掉時用。
- 滑過去展開：`PointerEntered`／`PointerExited`（移出 0.3 秒後收回）。滑過去的畫面在提醒那一句下面也放提醒的按鈕（「知道了」「繼續錄」…）：展開的提醒一滑過去就換成控制的畫面，不放的話提醒的按鈕永遠按不到（M§57.2 的 Mac 也是這樣，要 Mac 一起改）。即時逐字稿那一句只改文字、不重建（重建時按到一半的按鈕會按不到）。
- `OverlappedPresenter.SetBorderAndTitleBar(false, false)` 之後視窗還留著 `WS_DLGFRAME`（四周 3 px 的框，client 比視窗小 6 px）：第一次出現前改成 `WS_POPUP`、`SWP_FRAMECHANGED`；`DWMWA_BORDER_COLOR` 設成不畫。
- 「打開拾音」：打開錄音中的會議後 `SetForegroundWindow(主視窗)`（島按了不搶焦點，只靠 `Activate` 時主視窗不會到前面；剛收到點擊的是拾音，系統允許）。
- 偵測會議的提醒左上角是青瓷綠的麥克風（Mac 是 waveform）。
- 設定 `recordingIsland`（settings.json，預設 true），在「錄音與轉錄 → 提醒與快捷鍵」，說明同 Mac 但不提瀏海。
- DEBUG：控制通道 `island hover on|off`、`meetingaction <later|mute|start|continue|stop>`（按島上偵測會議的按鈕，同 Mac）、state 的 `island`（`enabled`、`visible`、`mode`、`frame`（實際像素）、`hintKey`、`prompt`、`actions`）；`--set debugIslandCapture=YES` 讓截圖拍得到（同 Mac）。
- 虛擬機驗證：`shot.sh`（UTM 拍虛擬機的畫面輸出）一定拍得到島，要看拍不拍得到用 insession 裡的 `CopyFromScreen`。滑過去要用 `mouse_event` 的相對移動（真的輸入），`SetCursorPos` 不會觸發 WinUI 的 `PointerEntered`。虛擬機沒有顯示卡加速，DWM 的圓角看不到（主視窗也是直角）。

### 11.22 人有臉、會議頁上方、人物頁（R83～R85，M§58～§60）

- 頭像：`Ui.Avatar(name, color, size, isMe)`（`Border` 圓角＝直徑的一半、釉色 18% 的底、粗體的字；取字的規則、顏色同 M§58，在 Core 的 `Avatars`：`Initials`、`PersonIndex`（同樣的 FNV-1a）、`Palette`，`Ui.Speaker`、`Ui.Person` 都用它）。尺寸照 Mac 的程式：逐字稿、待辦 18（跟著文字大小 `Ui.C`）、會議頁上方 20（M§58.2 寫 22，Mac 的程式是 20）、側欄 26、人物頁 56。用在會議頁上方、逐字稿、待辦的負責人、人物頁、側欄。標準答案 `util/avatars.json`（Mac 的 `PersonAvatar.initials`、`Color.person`、`Color.speaker` 在淺色、深色外觀下解出的 sRGB）。
- 會議頁上方：同 M§59，`MeetingSettingsMenu` 是一個 `DropDownButton`＋`MenuFlyout`（三段用 `MenuFlyoutSeparator` 和停用的標題項目隔開）。「會議設定」和文件選單沒有框（2026-11-15 照 Mac 改）：平台的 `DropDownButton` 加輕量的樣式覆寫 `Ui.Borderless`（不換 ControlTemplate，範本讀的 `Button*` 主題資源換成 subtle 那一組：平常透明、滑過去 `SubtleFillColorSecondaryBrush`，文字 `AccentTextFillColorPrimaryBrush`）。第二列是 `LeadingTrailing`（`Ui.cs`，同 Mac 的 `ViewThatFits`）：放得下時選單靠右同一列，放不下時換到下一行。資訊列本身是 `FlowPanel`（同一行裡上下置中）：資料夾、日期、長度、與會者整串太長時換行（跟 Mac 不同：Mac 的 HStack 把字縮成省略號，Windows 的橫排 `StackPanel` 會直接切掉最後一位；2026-11-16 英文巡檢，當時的定期會議＋四位英文名字和「自動」在一般的視窗寬度就超出）。
- 側欄（2026-11-15 照 M§60.2 改，拿掉 `SelectorBar`）：搜尋框下面一個平台的 `ListView`（`scopes`，同 Outlook、檔案總管的資料夾窗格；不自訂 ControlTemplate）：「所有會議（數量）」「人物（數量）」，有資料夾時一個不能選的「資料夾」標題項目、每個資料夾（數量、右鍵選單）。選到的那一列是平台的選取樣子（強調色＝青瓷綠）。下面一行是下面那一段的標題（所有會議、資料夾名稱或人物），再下面是會議或人物的 `ListView`。點所有會議、資料夾：`MainState.ShowMeetings(folder)`（回到會議模式）；點人物：`SetSidebar(People)`。垃圾桶裡、搜尋中整組不顯示。名字、數量沒變時只換選取、不重建。微軟的對照表裡 2～3 種模式是 `SelectorBar`，但這裡的三種項目（所有會議、人物、資料夾）是同一層的導覽目的地、數量不固定，照資料夾窗格的做法比較對。
- 人物頁：資料用 `AppDatabase.PeopleOverview`、`PersonMeetings`、`PersonActionItems`（同 M§60.1 的 SQL，標準答案 `db/43～48`；同一天的人照名字排用介面語言的排序，兩邊的語系不一定一樣，標準答案避開同一天）；右邊的 `PersonPage` 同 M§60.2（沒有「加到提醒事項」）。上面是不跟著捲動的標題列（同會議頁：左邊頭像 52、名字、摘要，右上角「更多」）；「我」只留細的外圈（最多 2，`AccentFillColorDefaultBrush`）和名字旁的灰字「我」。「更多」是 `DropDownButton`＋`MenuFlyout`（同會議頁，無障礙名稱「更多」）：「改名…」（`Flyout` 接在「更多」下面，名字選好）、「合併到」（子選單）、分隔線、「刪除聲音特徵…」（`ContentDialog`：主要按鈕「刪除」、預設按鈕是取消、標題和內文都寫出是哪個人）。內容跟標題列同樣的左右邊距、整欄寬，負責的待辦那張表（事項那一欄撐滿）右邊跟「更多」對齊（Windows 沒有「加到提醒事項」，對齊的是「更多」）。主視窗每次資料改了都重畫，人物頁內容一樣時留著原本的元件（轉錄的進度一直更新時捲動位置才不會跳回最上面）。「會議」那一段的英文用 Meetings（「會議」這個鍵的英文是單數的 Meeting）。視窗標題照舊是「拾音」（會議頁也是），人名在頁面的標題列。設定「說話者與詞彙」的認識的人下面加一行「也可以在側欄的「人物」管理」（R85.5）。
- 名字旁的鉛筆（R85.6、M§60.2 最後一條，2026-11-16）：名字右邊一顆平台的 `Button`＋`Ui.Borderless`（平常透明、滑過去才有底色，字和圖示是強調色的文字＝青瓷綠，同 Mac 的 borderless、celadon），內容是 `SymbolIcon(Symbol.Edit)`；`ToolTip` 和無障礙名稱都是「改名」。按了打開同一個改名的 `Flyout`（「更多 → 改名…」那一個），`ShowAt` 給位置：鉛筆是 `BottomEdgeAlignedLeft`（接在鉛筆下面），「更多」照舊 `BottomEdgeAlignedRight`；取消、儲存、Enter、改成已經有的名字時合併過去，都同「更多 → 改名…」。
- DEBUG：控制通道 `sidebar people|meetings`、`person <id>`，state 的 `sidebarMode`、`selectedPerson`、`peopleOverview`（同 Mac）。
- 兩段先列 5 條、待辦可以改刪（R85.8、R85.9，M§60.2、D271，2026-12-18，GitHub #70）：`PersonPage.PreviewCount = 5`、`showAllItems`、`showAllMeetings`（`Show` 換了人時歸 false），超過時清單下面 `WithShowAll` 的灰色文字按鈕（同 Mac 的字），按了 `window.Refresh()`；這兩個值和正在改的那條放進「內容一樣時不重建」的比對。事項那一格（`ItemCell`）：透明底的 `Grid`（事項＋右邊 `RowMore` 的「⋯」）、`ContextFlyout` 同一份選單（`FillItemMenu`：拷貝、打開這場會議、分隔線、編輯這一條、刪除這一條，停用時 `MenuLook.Reason`）、`DoubleTapped` 就地改；事項不開文字選取。就地改的框抽成 `Ui/InlineEditor.cs`（會議頁的 `NotesTabs.ItemEditor` 也用它，提示字「這一條的內容」）。`AppController.PersonItemBlockedReason`、`EditPersonActionItem`、`DeletePersonActionItem`（同 Mac：那一條的事項還是原本的才動、刪除提示怎麼復原）；測試 `AppTests.EditAndDeletePersonActionItems`。
- 移除一個人（R85.7、M§60.2，2026-11-16）：人物頁「更多」和側欄人物列的右鍵選單（`MenuFlyout`，打開時才建）用同一份 `PersonPage.MenuItems`：「改名…」（`SelectPerson` 後 `RequestRename`：那個人的頁面畫好、鉛筆 `Loaded` 之後打開鉛筆下面的改名 `Flyout`；原本「更多 → 改名…」接在「更多」下面，跟著 Mac 改成都打開鉛筆的那一個）、「合併到 ▸」、分隔線、「移除這個人…」（`Symbol.Delete`）。「更多」的 `ToolTip` 改成「改名、跟另一個名字合併（同一個人被記成兩個名字時）、移除這個人」。人物列表選到一個人時按 Delete 也是移除（`list.KeyDown`）：選的人換了只換列表的選取、不重建（原本 `ListSignature` 含「選了誰」，換人時整個重建，焦點離開列表，Delete 收不到；2026-11-16 虛擬機）。確認在主視窗（`MainWindow.ConfirmRemovePerson`，`ContentDialog`，同時只開一個）：標題「移除「X」？」、說明「會從「人物」拿掉，也會刪掉他的聲音特徵。會議裡已經帶入的名字會留著，之後的會議不會再自動認出他。」、主要按鈕「移除」、預設按鈕是取消；`DeletePerson`（同原本的刪除聲音特徵：`speakers.person_id` 變 null，會議裡的名字留著），移除的是正在看的人時回到沒選人。設定頁「認識的人」照舊叫刪除聲音特徵。四個新的鍵 Mac 的翻譯表（9c713dc）已經有，這個分支從那之前開的，英文照 Mac 的寫進 `Windows.xcstrings`（合併後兩邊相同）。DEBUG：`personremove <id>`（打開確認）、`personrenameui <id>`（同 Mac）；state 加 `confirmRemovePerson`（同 Mac）、`personRenameOpen`（改名的輸入框開著沒；Mac 沒有）。

### 11.23 會議多選、清空垃圾桶、刪除一句、分割會議（R88～R90，M§62～§64）

- **多選**（M§62）：會議列表（所有會議、資料夾、垃圾桶）的 `ListView` 用 `SelectionMode = Extended`（Ctrl 點選加入或取消、Shift 點選一次選一段、Shift＋方向鍵、Ctrl＋A，同檔案總管、Outlook）；搜尋結果、人物列表照舊 `Single`。
  - `MainState.Selection`（目前這場：會議頁、播放）和多選 `MultiSelection` 並存，規則同 M§62：列表選了兩場以上時存進多選、`Selection` 不變；只剩一場時清掉多選、選那一場；程式選了不在多選裡的會議（還原、錄音停止後跳到那場、點通知）時清掉多選；換資料夾、進出垃圾桶、搜尋時清掉；重讀列表時拿掉已經不在列表裡的（移到垃圾桶、永久刪除之後），剩不到兩場就清掉。
  - 選了兩場以上：右邊是「已選取 N 場會議」（排法同沒選會議時的置中畫面：多選的圖示、標題、說明「按住 Ctrl 點選可以加入或取消，按住 Shift 點選一次選一段。」（Windows 才有的字串）、按鈕）：`DropDownButton`「移到資料夾」（`MenuFlyout`，項目同右鍵的「移到資料夾」）、「移到垃圾桶…」；垃圾桶裡是「還原」「永久刪除…」。「移到資料夾」的項目同 Mac 的 `FolderMenu`：都在同一個資料夾時不列那個資料夾、最後是「移出「名稱」」；在不同資料夾時列全部、最後是「移出資料夾」。
  - 右鍵選單：每一列的 `MenuFlyout` 在 `Opening` 時才建：在多選裡的列是全部（「把 N 場會議移到垃圾桶…」要確認），不在多選裡只有那一列（同 M§62；WinUI 的右鍵不會改選取，同 SwiftUI 的 `contextMenu(forSelectionType:)`）。
  - 正在看的那場移到垃圾桶（R9.3、M§（垃圾桶））：`MainState.LoadLists` 重讀前記住側欄看到的順序（`Groups` 的列），重讀後 `Selection` 那場進了垃圾桶、又不是在看垃圾桶時，照 `MeetingList.NeighborAfter`（後面第一場沒被移走的、沒有就往前、都沒有是 null）換選取；`ReloadDetail` 換錄音或 `Unload`，播放跟著停。
  - 鍵盤：Ctrl+Delete（整個視窗，§11.1）對多選的全部，確認寫場數；會議列表有焦點時按 Delete 也一樣，在垃圾桶裡是「永久刪除…」（同檔案總管的資源回收筒；Mac 的 ⌘⌫ 在垃圾桶裡沒有作用）。
  - 確認對話框（`ContentDialog`，同時只能開一個，`Dialogs.Show` 排隊）寫場數：「把 N 場會議移到垃圾桶？」（可以還原，主要按鈕是預設）；「永久刪除 N 場會議？」不能還原，預設按鈕改成「取消」（WinUI 的準則；原本一場的也一起改）。
  - `AppController.MoveToFolder`、`MoveToTrash`、`Restore`、`DeletePermanently` 收多場（訊息同 M§62），一場的照舊；正在錄音的那場跳過、說明原因（R88.2）。`Restore` 多場時發 `RevealMany`：回到會議列表、選取那幾場。永久刪除前發 `ReleasingAudio`（主視窗正在播的那場先停止，放掉檔案）。
- **清空垃圾桶**（R88.3）：垃圾桶裡，列表上方「垃圾桶裡的會議 30 天後會永久刪除」那一行右邊加「清空垃圾桶…」（`Button`，垃圾桶是空的時停用）。這句說明的英文在 Windows 用短的「Deleted after 30 days」（`MeetingLanguages.Ui`）：這一格只有側欄扣掉右邊兩顆按鈕的寬度，Mac 的整句會折成四行（2026-12-28 在虛擬機看：繁體、簡體、英文都是兩行）。這一行放在 `ListView` 外面（原本是列表裡停用的項目：停用的 `ListViewItem` 裡的按鈕按不了）。`ContentDialog`：標題「永久刪除垃圾桶裡的 N 場會議？」、內文「會議紀錄、逐字稿和錄音都會刪掉，沒辦法還原。」、主要按鈕「清空垃圾桶」、預設按鈕是「取消」。`AppController.EmptyTrash()`。
- **刪除一句**（M§63、D171）：`AppDatabase.DeleteSegment`、`UndoSpeakerEdit` 同 Mac。快照多記 `deleted`，`segment`、`corrections` 的鍵照 Mac 的 Codable（段落：`id`、`meetingId`、`seq`、`start`、`end`、`text`、`lowConfidence`、`speaker`（沒有就不寫）、`kind`、`channel`（沒有就不寫）、`speakerManual`；校正建議：`id`、`meetingId`、`segmentId`、`original`、`suggestion`、`reason`、`status`、`createdAt`），同一份資料庫在 Mac、Windows 打開都能復原對方刪的句子。復原時校正建議的 id 已經有人用（`AUTOINCREMENT`，正常不會發生）就用新的 id，不讓整個復原失敗。
  - 逐字稿的右鍵選單：說話者那一組（拆成兩句…、這句是誰說的、這段連續的話…）後面加「從這裡分成兩場…」（第一句沒有）、「刪除這句」（`Symbol.Delete`）、「復原：…」（`Symbol.Undo`，從「有說話者才顯示」的那一組移出來，沒辨識說話者的會議也有）。不用確認（D171）。
  - `AppController.DeleteSegment`：擋下來的條件同 `SpeakerEditProblem`（垃圾桶裡、正在處理），訊息「正在處理這場會議，完成後才能修改逐字稿」；復原的說明「刪除一句「前 12 個字…」」（字數用 `SwiftText`，同 Mac 的字形叢集）。
- **分割會議**（M§64、D180）：
  - 確認：`Dialogs.Confirm`，標題「從 mm:ss 這句開始分成另一場會議？」、內文同 Mac（最後一句是「30 天內可以從「更多」還原。」）、主要按鈕「分成兩場」。
  - `AppController.SplitMeeting` 走編輯會議的套用（§11.40、M§81.6）：片段是整場（會議長度、錄音長度、最後一句的結尾取大的）、切點是那一句的開始（四捨五入到 0.01 秒），所以一樣能還原。錄音、資料庫、換檔、擋下來的條件、排重新整理、通知都同 §11.40；原本的 `IAudioSplitter`、`MediaFoundationSplitter`、`SplittingMeeting` 拿掉（`AppDatabase.SplitMeeting` 改成交易內也能呼叫，編輯的套用接著用）。
- **DEBUG 控制通道**（同 Mac 的名稱；會議 id 都寫在參數裡，不看目前選的）：`selectmany <id,id,…>`（等於 Ctrl 點選）、`trashmany`、`restoremany`、`purgemany <id,id,…>`（不經過確認）、`showtrash 0|1`、`confirmemptytrash`（打開確認對話框）、`emptytrash`（不經過確認）、`deletesegment <會議 id> <段落 id>`、`splitmeeting <會議 id> <段落 id>`（不經過確認）、`splitconfirm <會議 id> <段落 id>`（打開確認對話框，等於右鍵「從這裡分成兩場…」）。`state` 加 `multiSelected`、`showTrash`、`trashCount`、`confirmPurge`、`confirmEmptyTrash`、`splitMeetingRequest`、`splittingMeeting`（對話框開著時是要處理的那幾場、那一句；`splittingMeeting` 現在是正在套用編輯的那場，同 Mac）。
- 虛擬機驗證：`uia.ps1` 加 `rclick`（真的滑鼠右鍵點那個元件，打開 `ContextFlyout`，可以接著點選單的選項）、`lclick`（真的左鍵點，`DropDownButton` 用 UIA 的 Invoke 打不開選單時）、`ctrlclick`（按住 Ctrl 點，多選）、`key`（按一個鍵，例如 Delete）；虛擬機裡的輸入不會送到 Mac。要點：送鍵盤之前用 `AttachThreadInput`＋`SetForegroundWindow` 把拾音拉到前面（排程工作開的 PowerShell 會搶到前景，Ctrl 送不到拾音）；打開選單和點選項要在同一個腳本裡（下一個 PowerShell 開起來會搶焦點，選單被關掉）；in-session 的腳本丟出錯誤時只看得到 TIMEOUT。

### 11.24 心智圖放大縮小（R91，M§65）

- 倍數同 Mac：`(zoom ?? fit) × 文字大小`。`fit` 照舊（§11.10：比畫面寬時縮到放得下，最小 0.6、最大 1，在左右捲的 `ScrollViewer` 的 `SizeChanged` 算）；`zoom` 是使用者選的倍數（null 是預設），放在 `NotesTabs` 的欄位：主視窗每次資料改了都整頁重畫，放在元件上會被清掉。縮放時只改 `Viewbox` 的 `Width`、`Height`、百分比的字和按鈕的停用，不整頁重畫（同 §11.10，不用 `ZoomFactor`）。
- 心智圖上方靠右一排三個按鈕（Mac 是 borderless）：平台的 `Button` 加 `Ui.Borderless` 的輕量樣式覆寫（平常透明、滑過去 `SubtleFillColorSecondaryBrush`，不換 ControlTemplate），字和圖示用次要文字的顏色（同 Mac 的 `.secondary`；「會議設定」那種強調色的字是選單，這裡不是）：「縮小」（Segoe Fluent Icons 的 ZoomOut `E71F`）、目前的百分比（最小寬 44；按了回到預設，`ToolTip`「回到符合寬度」）、「放大」（ZoomIn `E8A3`）。一次 ±25%，對齊到 25% 的格子（預設的倍數不在格子上時，第一下就對齊），範圍 25%～300%，到頭時那一顆停用。百分比是倍數本身，不乘文字大小（同 Mac）。無障礙名稱：「縮小」「符合寬度」「放大」（同 Mac），按鈕的 `ToolTip` 是「縮小」「回到符合寬度」「放大」。
- Ctrl＋滾輪（Mac 是觸控板兩指開合，R91.2）：接在整個心智圖頁（上下捲的 `ScrollViewer`）上，不只心智圖本身（跟 Mac 不同：縮到 25% 時圖只有一小塊，2026-11-16 在虛擬機上只接在圖上時，滑鼠很難剛好在圖上）。用 `AddHandler(PointerWheelChangedEvent, …, handledEventsToo: true)`（滾輪事件可能已經被 `ScrollViewer` 標成處理過），按著 Ctrl 時累積 `MouseWheelDelta`，每 120（滑鼠滾輪的一格）±25%（同按鈕，對齊格子），`Handled = true`（整頁不會跟著上下捲）。精確式觸控板的捏合送給 app 的也是 Ctrl＋滾輪（一次的量比較小，累積到 120 才動一格）。
- 上下捲（R91.3：比畫面高時跟著整頁上下捲）：左右捲的 `ScrollViewer` 不能上下捲時，會把一般的滾輪拿去左右捲，放大後圖比畫面寬、滑鼠在圖上就捲不動整頁（2026-11-16 虛擬機）。所以 `Viewbox` 先接住滾輪：一般的滾輪標成處理過、自己捲整頁（`ChangeView`，一格 100，同瀏覽器）；Shift＋滾輪、橫向的滾輪（`IsHorizontalMouseWheel`）照舊交給左右捲；Ctrl 的標成處理過（左右捲的不要動），縮放照樣收得到（handledEventsToo）。觸控板的兩指捲動走 DirectManipulation，不經過這裡（上下的會串到整頁）。
- 回到預設（R91.3）：換一場會議、切到逐字稿或提問（`DetailView.Show`）、切回條列、按「編輯」（`NotesTabs.Page`）。匯出、複製的 PNG、SVG、PDF 用 `MindMapView.Build`，不經過縮放（同 Mac）。
- DEBUG：`state` 加 `mindMapZoom`（使用者選的倍數，null 是預設）、`mindMapScale`（畫面上用的倍數，不含文字大小）。`ps/wheel.ps1` 加第 6 個參數 `ctrl`（按住 Ctrl 捲）。

### 11.25 依人物整理的重點（R92，M§66）

2026-11-16 第一版（febacfe）把「每個人的重點」放在條列的摘要下面，匯出、心智圖、MCP 的說明也加上這一段；使用者看了 Mac 的第一版後說明要的是紀錄分頁的切換多一類「人物」、原本的摘要不用動，跟著 Mac 08758c9 改成下面這樣。

- Core 同 Mac：`MeetingNotes.People`（`Person(Name, Points)`）；解碼同 Mac 的寬鬆規則（陣列裡有不是物件的，整個 `people` 當作沒有；`name`、`points` 型別不對當作空的）；`People` 是空的時 `ToJson` 不寫（同 Mac 的 `encode`：以前的紀錄存起來、放進提示詞一字不差）。`MappingText`（改說話者名字、合併、全文取代、簡體）、`PlainText`（搜尋，MCP 的搜尋節錄也找得到）、`IsEmpty`、`JsonSchema`、`TemplateDefinition.BuiltinSectionIds`（`summary` 後面）、`SectionLabel`、內建範本「一般會議」（中英日）、`NotesPrompt`（中英日的規則、一般語言的 Output language、校稿說明）、`ReviewLinks`（`NoteSection.Person`，排序值 6）照 Mac 加上。`NotesExporter`（Markdown、純文字、HTML、Word）、`MindMap.Tree`、MCP 工具的說明跟 R92 之前一樣（R92.1）。標準答案（Mac 重新產生的）逐字比。
- 切換：編輯列左邊的 `SelectorBar` 多一個「人物」（`notesView = "people"`；`ToolTip`「把會議紀錄切換成條列、心智圖或依人物整理」）。條列、心智圖不變。切到人物時心智圖的縮放回到預設（同切回條列，§11.24）。
- 人物（`NotesTabs.PeopleNotes`，同 Mac 的 `PeopleNotes`）：上面照舊是提示條、編輯列，下面每位說話者一張（張和張間距 30，上面多 10）：
  - 一列 `Ui.Split`：左邊頭像（`Ui.Avatar` 30），右邊名字（`Ui.Heading` 18）和「說了 N 分鐘（P%）」（12、次要文字；`TimeFormat.Duration(秒, 介面語言)`，簡體介面經過 `L.Ui`），都跟著文字大小（`Ui.C`）。頭像的顏色：名字對到這場的說話者（`MeetingDetail.SpeakerIdx`：不分大小寫、去掉頭尾空白，同 Mac）時用說話者的顏色，是「我」時有外圈；對不到時照名字算（`Ui.Person`，同人物頁）。
  - 下面是重點（同其他段落的 `Items`：時間點按了播放、待確認的標記 `NoteItemRef.Person(人, 條)`、就地展開的卡片）。
  - 有負責的待辦時：「負責的待辦」（13、次要文字，上面多 4）＋`Items`：「事項（期限 日期）」（`L.F("%@（期限 %@）")`，沒有期限只寫事項）、時間點；待確認的標記連到 `NoteItemRef.ActionItems(原本的位置)`。
  - 計算放在 Services 的 `MeetingDetail.PeopleCards`（單元測試測得到）：有重點的人才有一張，順序同紀錄；`SpokenSeconds` 是正式逐字稿（`kind = final`）每位說話者 `end − start` 的總和，秒數和百分比（佔全部說話者）照 Swift 的 `rounded()`（`SwiftText.Round`）；對不到說話者、全部都是 0 時不顯示那一行；`Owns`：負責人包含去掉頭尾空白的名字（不分大小寫，同人物頁的 `PersonActionItems`，R85.3）。
  - 沒有 people 時：說話者不到兩位寫「這場會議只有一位說話者（或沒有辨識說話者），沒有依人物整理的重點。」；兩位以上寫「這場的會議紀錄還沒有每個人的重點。」和按鈕「產生每個人的重點」（平台的 `Button`，內容是 `Symbol.People`＋字，同 Mac 的 person.2；無障礙名稱同字；`ToolTip`「用整理工具依說話者整理每個人的重點；摘要、決議、待辦這些段落不會變」；這場正在處理時停用）。說明的字跟著文字大小，按鈕不跟（同其他按鈕，R59.2；Mac 的整段用 `contentFont`）。
- 只補上（R92.4）：`AppController.GeneratePeopleNotes`：擋下來的條件和訊息同「重新整理」（`ReadyForAction`、整理工具是「不整理」、整理工具還沒準備好）；排 `Summarize`，payload `JobRunner.Encode(new SummarizePayload(People: true))` = `{"draft":false,"people":true}`。`people` 是 false 時不寫：草稿的 `{"draft":true}`、自動排的 `{"draft":false}` 跟以前一字不差。`JobRunner.Summarize(peopleOnly)`：沒有紀錄時不做；範本的說明、額外指示照舊，段落只有 `people`、沒有自訂段落；簡體照舊整理完才轉；結果讀現在的紀錄（整理期間被改過也不會蓋掉）只換掉 `People`，`SaveNotes(by: null, 「補上每個人的重點」, NotesSource.Edit)`（整理工具、標題不變，舊的那一版可以「復原上一版」），不發通知。
- 編輯器（`NotesEditor`）：打開時紀錄有 people 才顯示「每個人的重點」（`showsPeople`，刪光了也留著，可以再新增），放在自訂段落後面（同 Mac；原本的編輯器不變）：同議題的編輯器，每個人一列名字欄（`TextBox`，標題字型、14，提示文字「名字」）＋右邊「刪除這個人的重點」（`Ui.IconButton(Symbol.Delete)`），下面是重點的 `ItemsEditor`；最後「新增一個人」（`Ui.Link`，同「新增議題」）。名字欄的字級照議題標題欄的 14（Mac 是 16）。
- DEBUG：`notesview list|mindmap|people`；`peoplenotes <會議 id>`（等於按「產生每個人的重點」，同 Mac）；`state` 加 `peopleCards`（選取中的會議每一張的 `index`、`name`、`speaker`、`seconds`、`percent`、`points`（幾條）、`owned`（負責的待辦原本的位置）；Mac 沒有）。`reviewexpand`、`reviewsubmit` 的段落 `person <第幾個人> <第幾條>`（同 Mac）；`editnotes <會議 id> <會議紀錄 JSON 或 JSON 檔的路徑>`（同 Mac 的 `editnotes`，存成新的一版，同按「完成」；Windows 從 SSH 傳中文的 JSON 不方便，所以也收檔案路徑）。

### 11.26 企業伺服器連不上時自動改在這台電腦轉錄（R93，M§67）

- `ServerTranscriber.Transcribe` 記「連續連不上」的開始時間（同 M§67）：`EnterpriseFailure.Unreachable`（連線被拒、逾時）、`Server` 的 `server_error`（5xx）記下第一次的時間；查狀態成功（`Status`，建工作、上傳成功後的下一圈都會查）就清掉；伺服器忙（`busy`）、登入失效（`IsSetupProblem`）也清掉（照舊等）。連續 `AutoLocalAfter`（預設 `DefaultAutoLocalAfter`，10 分鐘）就刪掉伺服器上的工作、清掉 payload 的 `remoteId`，丟 `SwitchToLocalException(automatic: true)`。快到時 `WaitForServer` 只等到那時候（無條件進位到秒、至少 1 秒，同 Mac）。
- `JobRunner.Transcribe` 照「改在這台電腦轉錄」的路（R50.5）改本機；`Automatic` 時發 `ServerFallback(meetingId)`，`AppHost` 交給 `Notifier.ServerFallback`：標題「企業伺服器連不上，已改在這台電腦轉錄」、內文是會議標題，點了打開那場（`NotificationLinks.OpenMeeting`）。轉完照常有「轉錄完成」。
- 等多久：`JobRunner.ServerAutoLocalAfter`（init）；`AppHost` 在 DEBUG 讀 `--set serverAutoLocalSeconds=20`（同 Mac 的 `-serverAutoLocalSeconds`），正式版固定 10 分鐘（R93 不做「等多久可以改」）。
- DEBUG 模擬「登入了但連不上」：`--set debugEnterpriseUnreachable=YES`（`EnterpriseServer.DebugUnreachable`，同 Mac 的 `-debugEnterpriseUnreachable`）：`Account` 是假的帳號（`debug@example.invalid`）、`IsSignedIn`、`SavedUrl` 是 `http://127.0.0.1:9`、`AccessToken` 回 `debug`；只在記憶體，不寫 settings.json、不讀認證管理員。轉錄要交給伺服器再加 `--set transcriptionEngine=server`（`--set` 都只在這次執行有效）。
- 測試：`EnterpriseTests.UnreachableTooLongSwitchesToThisComputerAutomatically`（500 `server_error`、連線被拒都會自動改，`Automatic`；使用者按的不是）、`BusyServerKeepsWaiting`（伺服器忙不算，好了照樣在伺服器轉完）、`JobRunnerReportsAutomaticFallback`。

### 11.27 詞彙表：一次加好幾個、搜尋、批次刪除（R94，M§68）

- Core 的 `GlossaryInput.Split`（同 Mac，標準答案 `util/glossary-split.json`）：換行（`\n`、`\r`；WinUI 的 `TextBox` 把換行存成 `\r`）、逗號（半形、全形）、頓號、分號（半形、全形）分開，去頭尾空白、拿掉空的和重複的（小寫後比，留第一個）。
- `AppDatabase.AddTerms`（`INSERT OR IGNORE`，回傳實際加了幾個；`term` 是 UNIQUE，一字不差的才算已經有，同 Mac）、`DeleteTerms`。`AppController.AddTerms(text)`：說明同 Mac（一個詞而且已經有時「「X」已經在詞彙表裡了」；好幾個時「已加入 N 個詞彙」或「已加入 N 個詞彙，M 個已經有了」；一個新詞不說），走 `Notice`（主視窗下方的提示），也回傳同一句。
- 設定「說話者與詞彙」（`SettingsWindow.Glossary`）：
  - 新增：`TextBox`（`Header`「新增詞彙」、提示字「產品名、人名；可以一次貼上好幾個」、`AcceptsReturn`、自動換行、最高 140（約 4 行，再多就捲動））＋「新增」（空的時候停用，對齊輸入框底部）。`AcceptsReturn` 是為了貼上好幾行（單行的 `TextBox` 貼上時只留第一行）；Enter 送出、Shift+Enter 換行（`PreviewKeyDown`，同 Mac 的 Return 送出）；按 Enter 加完焦點回到輸入框，可以接著打。跟 Mac 不同：加完的說明也寫在輸入框下面（12、次要文字，顯示一次）：設定視窗常蓋在主視窗上，看不到主視窗的提示。
  - 超過 10 個詞時「搜尋詞彙」（`TextBox`，`Header`「搜尋詞彙」、提示字「輸入要找的字」；`Contains(…, OrdinalIgnoreCase)`，同 Mac 的 caseInsensitive）。打字只重畫列表那一塊（整頁重畫時焦點會跑掉）；詞彙減到 10 個以下時清掉搜尋字（Mac 會留著看不到的搜尋字，列表還是篩過的）。
  - 列表上面一列：左邊 `HyperlinkButton`「全選」（搜尋時「全選搜到的 N 個」；列出來的都勾了變「取消勾選」），右邊「刪除勾選的 N 個…」（平台的 `Button`，有勾才出現）。每個詞一列：`CheckBox`（內容是那個詞，同 Mac 的 checkbox 樣式的 Toggle）＋右邊刪除這一個（`Ui.IconButton(Symbol.Delete)`，照舊）。勾選只換上面那一列的字，勾選框不重建（焦點不會跑掉）；勾了之後被單獨刪掉的詞不算在 N 裡（同 Mac）。搜不到時「沒有含「X」的詞彙」。勾選、搜尋字在整頁重畫（新增、刪除一個）時留著，存在 `SettingsWindow` 的欄位。
  - 確認：`ContentDialog`（設定視窗的 `XamlRoot`），標題「刪除勾選的 N 個詞彙？」（Mac 的確認也只有標題）、主要按鈕「刪除」、預設按鈕是「取消」（沒辦法還原，WinUI 準則，同 §11.23）；開著時不會再開第二個（`confirmingTerms`）。刪完清掉勾選。
- DEBUG：控制通道 `addterm <文字>`（同 Mac：`\n` 當換行，走 `AddTerms`，回傳 `message`）；state 加 `glossary`（自己的詞，照加入的順序）。

### 11.28 會議結束時倒數自動停止錄音（R95，M§69）

- 設定 `autoStopOnMeetingEnd`（settings.json，預設 true）：「錄音與轉錄 → 提醒與快捷鍵」的 `ToggleSwitch`「會議結束時自動停止錄音」，放在「偵測到線上會議時提醒錄音」下面（現在是選單「偵測到線上會議時」，§11.104），偵測會議關掉時停用（`IsEnabled`，切偵測的開關時跟著變）。偵測會議的說明換成 Mac 的新句子，從「很久沒人說話」那一組後面搬到這兩個開關下面（「不提醒：X」接在說明後面）。
- `MeetingEndCountdown`（Services，同 Mac 的 `startMeetingEndCountdown`；`AppHost.MeetingEnd`）：`Start()` 記錄音中的那場和期限（`Seconds`，預設 60），`System.Threading.Timer` 每秒 `Tick`：錄音停了或換了一場就收起（`Ended`）；到期限時收起，還在錄同一場、`MeetingDetector.MeetingAppActive`（有會議 app 在用麥克風，同 Mac 的 `meetingAppActive`）是 false 就停止。停止的動作 `AppHost` 給：先拿會議標題、`Recorder.Stop()`（同自動停止的錄音，從計時器的執行緒呼叫）、`Notifier.MeetingEndStopped`（「會議結束，已自動停止錄音」，內文是會議標題，點了打開那場）。`Cancel()` 給「繼續錄」「停止並轉錄」。`Remaining(now)` 無條件進位（同 Mac 的 `TimelineView`）。單元測試 `ServicesTests.MeetingEndCountdownStopsOnlyTheSameRecording` 直接呼叫 `Tick`。
- `App.ShowMeetingPrompt`：`Stop` 的提醒、設定開著時先 `MeetingEnd.Start()`，再交給島、通知或小視窗（同 §11.21 的分流）：
  - 錄音島：`PromptState` 多 `Deadline`；訊息跟著島的 0.5 秒計時器換成「會議好像結束了，N 秒後自動停止錄音」，只改那個 `TextBlock` 的字、不重建（重建時按到一半的「繼續錄」會按不到，同即時逐字稿那一句）；期限後 2 秒才過期（倒數收起時 `Ended` 會先收）。「繼續錄」「停止並轉錄」都 `Cancel()`。
  - 通知（島關掉）：內文「60 秒後自動停止錄音並轉錄」；通知按鈕的 `shiyin:` 網址 `continue`、`stop` 都 `Cancel()`。
  - 小視窗 `MeetingPromptWindow`（島關掉、通知也關掉）：寫同一句，也會倒數、到期限才收起（§11.104；原本 30 秒就不見，後面 30 秒按不到「繼續錄」）；兩個按鈕都 `Cancel()`。
  - `Ended`：島上、小視窗開著的「會議好像結束了」收起來。
  - 設定關掉時照舊只問、30 秒後收起來（R95.2）。
- DEBUG：`--set meetingEndCountdownSeconds=8`（同 Mac 的 `-meetingEndCountdownSeconds`）；state 加 `meetingEndCountdown`（剩幾秒，沒在倒數是 -1；同 Mac 的 `meetingprompts` 的 `countdown`）、`island.promptText`（島上現在寫的字）。模擬：`record-sim` 錄音中 `meetingapp zoom.exe on`、過幾秒 `meetingapp zoom.exe off`（停 10 秒才算結束），`meetingaction continue|stop` 等於按島上的按鈕。

### 11.29 去掉贅字的逐字稿（R96，M§70）

- 資料：migration v11（`MigrationSql.V11`，SQL 同 Mac，標準答案 `db/schema.sql`）：`clean_lines`、觸發器 `clean_lines_text`。`AppDatabase.CleanLines`、`SaveCleanLines`（這場原本的整份換掉、段落已經不在的跳過）、`LastJob(id, kind)`（輔助工作也算）。Windows 的連線一直開著外鍵（`ForeignKeys = true`），重新轉錄（`SaveTranscript` 刪段落）、刪除一句的 `ON DELETE CASCADE` 會跟著刪；拆句、編輯、接受或還原校正、用詞修正改了 `text` 時觸發器刪掉那一句（只改 `seq` 的 UPDATE 不會觸發）。
- 工作：`JobKind.Clean`（`clean`；輔助線、`UsesSummarizer`、`IsAuxiliary`：不發通知、不改會議的狀態、列表照舊是完成）。Core 的 `TranscriptCleanup`（提示詞中英日、粵語接 `transcriptNote.correction`、schema、`Format`、每次 120 句、`Validate`，同 Mac；字數用 `SwiftText.Count`（字形叢集）；標準答案 `prompts/<語言>/clean-system.txt`、`clean-prompt.txt`、`schemas/clean.json`、`formats.json` 的 clean、`util/validate-clean.json`）。`JobRunner.Clean`：沒選整理工具時失敗（「還沒設定整理工具，請到設定選擇 Claude、Codex 或 API」），每一句都存（改過的用改過的、中文會議用簡體時轉簡體；沒改的存原文；整句贅字存空字串）；失敗照一般的工作記原因。系統匣的工作寫「整理中：…」（同 Mac 選單列的 default）。
- 模型的輸出管不住（M§70、GitHub #42）：只送「[編號] 文字」、不送說話者的名字；`TranscriptCleanup.AddedCount`（同 Mac：NFKC、只看字母數字、照 `Rune` 做最長共同子序列）超過 `MaxAdded`（0）的那一句照原文；行首照抄的編號先拿掉（`StripEcho`）；5.5.3 以前存的精簡版在 `MeetingDetail.Load` 讀出來時拿掉名字（`StripEchoes`）。照標準答案 `clean-prompt.txt`、`util/validate-clean-added.json`、`util/clean-added.json` 比；`ServicesTests.CleanTranscriptSavesEveryLine` 走整個工作（提示詞沒有名字、多了名字的那句照原文）。
- `AppController.GenerateCleanTranscript(id)`：擋法和訊息同「產生每個人的重點」（`ReadyForAction`、整理工具是「不整理」、還沒準備好），已經在排或在跑的不重複排；`CleaningProgress(id)`（在不在產生、進度）。`MeetingDetail.CleanLines`、`CleanFailure`（最後一次 clean 失敗的原因，可能是空字串）。
- 畫面（`TranscriptTab`）：搜尋列在說話者篩選後面加平台的 `SelectorBar`「原文｜精簡」（同紀錄分頁的「條列｜心智圖｜人物」；無障礙名稱「逐字稿」、`ToolTip` 同 Mac 的 help；沒有逐字稿時停用；存在 settings.json 的 `transcriptView`）。
  - 精簡、有精簡版：每一句顯示 `CleanLines[id] ?? 原文`，不標校正建議、不畫搜尋的底色（都對原文）；空字串的句子不列（說話者篩選照舊）。播放跟隨、點時間點、搜尋（找原文、捲到那一句）、用詞修正、右鍵的「拷貝」（原文，同 Mac）、匯出照舊用原文；列的無障礙名稱用畫面上的字。
  - 精簡、還沒有精簡版：列表的 `Header` 放說明（次要文字、跟著文字大小，寬度就是內容欄，§11.93）、上次失敗時「上次產生精簡版失敗：原因」（琥珀色、`L.Ui`、可以選取）、按鈕「產生精簡版」（失敗過是「再試一次」；`SymbolIcon(Symbol.Filter)`＋字，Mac 是 text.badge.minus；`ToolTip`「會用整理工具的額度；長的會議要幾分鐘」；這場在處理時停用；按鈕不跟文字大小，R59.2）。產生中是 `ProgressRing`＋「正在產生精簡版 N%」（排隊、第一批還沒回來是「正在產生精簡版…」）：主視窗每秒的 `DetailView.UpdateStatus` 呼叫 `TranscriptTab.UpdateClean`，樣子變了才重建那一塊；做完、失敗時 `JobRunner.Changed` 整份重讀。
  - 編輯一句之後：主視窗本來就整份重讀，觸發器刪掉的那一句回到原文（M§70 的「只重讀幾句」是 Mac 才有的）。
- DEBUG：`cleantranscript <會議 id>`（等於按「產生精簡版」）、`transcriptview original|clean`（同 Mac）；state 加 `transcriptView`、`cleanLines`（選取的會議有幾句精簡版，0 是還沒產生）、`cleanEmpty`（幾句是空字串）、`cleanFailure`、`cleaning`（產生中的進度；Mac 沒有）。

### 11.30 會議列表的排序、分組、篩選（R97，M§71）

- 規則放在 Services 的 `MeetingList`（同 Mac 的 `MeetingListOptions.swift`，單元測試 `OrganizeTests.MeetingListSortsGroupsAndFilters`）：`MeetingSort`（dateDesc、dateAsc、title、duration）、`MeetingGrouping`（none、month、folder；以前存的 series 讀成不分組，§11.32）存在 settings.json 的 `meetingSort`、`meetingGrouping`；`MeetingFilter`（needsReview、myActionItems、personId、templateId）只在 `MainState`（記憶體），換篩選時取消多選。標題照 `NaturalComparer`（Core，原本在 Services 的資料夾排序：數字照大小、不分大小寫、照目前的語系，同 Mac 的 `localizedStandardCompare`）；長度一樣的、沒有長度的照原本的順序（穩定排序）。月份的標題「2026年11月」「November 2026」（介面語言，簡體經過 `L.Ui`）。`AppDatabase.MeetingPeople()`（`speakers.person_id`）在 `MainState.LoadLists` 跟列表一起讀。
- 列表（`MainWindow`）：側欄導覽下面原本的「所有會議」那一行換成標題列 `sectionHeader`（`Ui.Bar`）：左邊「所有會議」（或資料夾的名稱），分組時接「・依月份」，放不下時省略號；右邊「顯示方式」按鈕（平台的 `Button`＋`Flyout`，漏斗 `E71C`；無障礙名稱「顯示方式」、`ToolTip`「排序、分組、篩選會議」）。沒篩選時沒有框、灰色（`Ui.Borderless(…, Secondary)`），篩選中換成 `AccentButtonStyle`（實心青瓷綠、白色的圖示，同 Mac 的 fill、celadon）。人物模式沒有這個按鈕。標題列、篩選列、垃圾桶那一行在建構時就做好、不重建：換深淺色時（和啟動時 `Ui.SetTheme` 之後）重新給顏色（`MainWindow.restyle`）；灰色是 app 主題資源當時的那一份、青瓷綠看 `Ui.SetTheme`，不重給的話深色開 app 時漏斗是淺色的深綠、開著換成淺色時標題和 ✕ 是看不見的淺灰（2026-11-16 深色巡檢）。
- 選單（`MenuFlyout`，打開時才建，`BottomEdgeAlignedRight`）：三段用 `MenuFlyoutSeparator` 和停用的標題項目隔開（同會議頁的「會議設定」，§11.22）：「排序方式」四個 `RadioMenuFlyoutItem`（`GroupName` sort）；「分組方式」`RadioMenuFlyoutItem`（看某個資料夾時沒有「依資料夾」，打勾的是實際用的）；「篩選」：`ToggleMenuFlyoutItem`「有待確認的」「有我的待辦的」（沒有「我」時不出現），`MenuFlyoutSubItem`「有誰參加 ▸」「範本 ▸」（裡面是「不限」、分隔線、人物（我的話「名字（我）」）或範本的 `RadioMenuFlyoutItem`）；篩選中最後「清除篩選」。
- 篩選中：標題列下面一列 `filterBar`（漏斗、「篩選：有待確認、王小明 有參加」最多兩行、✕ 按鈕「清除篩選」）；篩選後沒有會議時再下面「沒有符合篩選的會議」和 `HyperlinkButton`「清除篩選」。跟 Mac 不同：都放在 `ListView` 外面（停用的 `ListViewItem` 裡的按鈕按不了，§11.23 的垃圾桶說明也是這樣）。
- 分組：每組一段，標題是不能選的 `ListViewItem`（12、粗體、次要文字，同搜尋結果的會議標題），下面是那一組的會議。多選（§11.23）照舊，Shift 點選一次選一段時跨過標題。列表的樣子（`ListSignature`）加上分組、排序：換了才整個重建。
- 垃圾桶：只能排序（R97.4）。Windows 沒有選單列（Mac 在選單列的「顯示方式」），垃圾桶上方「垃圾桶裡的會議 30 天後會永久刪除」那一行，「清空垃圾桶…」左邊多一個同樣的「顯示方式」按鈕，選單只有「排序方式」那一段（`ToolTip`「排序方式」）。
- DEBUG：`listsort <dateDesc|dateAsc|title|duration>`、`listgroup <none|month|folder>`、`listfilter <review|mine|person <id>|template <id>|clear>`（同 Mac，review、mine 是切換）、`reload`（直接改資料庫之後重讀）；state 加 `list`（`sort`、`group`、`filter`、`filterSummary`、`myName`、`ids`、`groups`，同 Mac）。

### 11.31 資料夾自動歸類（R98，M§72）

- 資料：migration v12（`MigrationSql.V12`，跟 §11.32 一起，SQL 同 Mac，標準答案 `db/schema.sql`、`db/*.json` 的 `folder_decided`、`series_id`）。`meetings` 整列寫入多了 `folder_decided`（`MeetingColumns`；`series_id` v14 起不寫，§11.32）。`folder_rules` 的 `keywords`、`people` 是 JSON 陣列，寫法同 GRDB 的 `JSONEncoder`（緊湊、斜線跳脫 `\/`），讀的時候兩種都收。`AppDatabase.FolderRules.cs`（原本叫 `AppDatabase.Series.cs`）：`FolderRules`、`SaveFolderRule`（`ON CONFLICT(folder) DO UPDATE`，條件都空時刪掉）、`MeetingsMatching`、`SetFolderDecided`、`AutoFile`（符合好幾個時照 `NaturalComparer` 排第一的）；`SetFolder` 一起設 `folder_decided = 1`；`RenameFolder` 時條件跟著改名，刪除資料夾（或新名稱已經有條件）時條件一起刪（同 Mac）。
- 規則在 Core 的 `Model/FolderRules.cs`（同 Mac 的 `Store/FolderRules.swift`）：`FolderRule.Matches`（標題包含任一個詞用 `OrdinalIgnoreCase`）、`FolderSuggester.Best`（資料夾的順序由呼叫的人給：`NaturalComparer`）；標準答案 `util/folder-rule-match.json`、`util/folder-suggest.json`。共同的詞（`MeetingSimilarity.CommonWord`，標準答案 `util/common-word.json`）照 Swift 的 Character 算字數（`SwiftText.Characters`），頭尾去掉的字元用 `Rune` 的空白、標點、符號，字母是 L、M 類（同 `CharacterSet.letters`）；完整單字的檢查（`IsWholeWord`）只看 ASCII 的字母、數字。
- 側欄：有條件的資料夾一直列著（沒有會議時 0，`Organizing.Folders`），圖示是資料夾的 `SymbolIcon` 右下角疊一個小的青瓷綠齒輪（`E713` 11 號，放在側欄底色的 13×13 小圓上，不跟資料夾的線疊在一起；Mac 是 folder.badge.gearshape，Segoe Fluent 沒有現成的），`ToolTip` 是條件（`Organizing.RuleSummary`：「自動加入：標題包含 週會、sync；陳家豪、王小明 都參加；範本：一對一」）。資料夾的右鍵：「自動加入的條件…」（有條件時「編輯自動加入的條件…」）、分隔線、重新命名…、刪除資料夾。「移到資料夾」的選單（右鍵、多選）也列出只有條件的空資料夾（同 Mac 的 `folders`）。
- 條件的編輯（`Dialogs.FolderRule`，`ContentDialog`，同 Mac 的 `FolderRuleSheet`）：標題「「X」自動加入的條件」；說明；`TextBox`「標題包含」（提示字「例如：週會、sync（任一個詞）」，用 `GlossaryInput.Split` 分）；「這些人都參加」：人物的 `CheckBox`（我的話「名字（我）」，`ScrollViewer` 最高 160）；`ComboBox`「用這個範本」（不限＋…）；`CheckBox`「現在不在資料夾裡的會議也套用（N 場）」：每改一個條件就重算 N（`MeetingsMatching`），0 場時停用。按鈕：主要「儲存」（條件都空時等於移除）、次要「移除條件」（已經有條件時；Mac 的 destructive 按鈕在左邊，`ContentDialog` 的次要按鈕在中間）、關閉「取消」。套用的會議設 `folder_decided = 1`，提示「已把 N 場會議放進「X」」。
- 自動放：`JobRunner.Transcribe` 在聲紋比對之後 `AutoFile`，`Summarize` 存好正式的紀錄後再 `AutoFile` 一次（草稿、只補每個人的重點不放）；放了就發 `JobRunner.Organized(會議, 資料夾)`，`AppController.Organized` 提示「「標題」已放進「資料夾」」（主視窗下方的提示，同 Mac 的 noticeMessage）。
- 建議（R98.3）：`Organizing.Suggestion`（不在資料夾、沒決定過、有紀錄、不在錄音中、不在垃圾桶），紀錄分頁頂端、待確認條的上面（文件有變動的提示下面）一條：資料夾加號的圖示（`E8F4`）、「這場很像「客戶」裡的會議：陳家豪、Bob 都參加（2 場）」（最多兩行）、「不用」「放進去」（強調色）；底色是淡淡的青瓷綠（淺色 8%、深色 14%，同 Mac 的 celadon 0.08）；提示列不跟著文字大小（R59.2）。
- DEBUG：`folderrule <資料夾> <JSON|JSON 檔的路徑|-> [apply]`（同 Mac；從 SSH 傳中文不方便時給檔案路徑，同 §11.25 的 `editnotes`）、`editfolderrule <資料夾>`（打開條件的編輯）、`autofile <會議 id>`（回傳 `folder`）、`foldersuggest <會議 id>`（Mac 寫到檔案，Windows 直接回傳 `folder`、`count`、`reason`、`text`）、`foldersuggestion accept|dismiss <會議 id>`；state 的 `folderRules`、`folderRuleDialog`（編輯開著時是哪個資料夾；Mac 沒有）。

### 11.32 定期會議（R99，M§73；2026-11-17 拿掉，D177）

- 使用者：「不需要定期會議這概念了」「做成一般資料夾概念即可」。同 Mac（df5ef9a）整個拿掉，原本的做法在 git 歷史（`git show f133362:docs/design-windows.md` 的 §11.32）。同一群人固定開的會用資料夾放，要自動放進去用資料夾的自動加入條件（§11.31：標題、人物、範本）。
- 拿掉的：Core 的 `MeetingSeries`、`MeetingTime`、`SeriesCandidate`、`SeriesDetector`（找可能的定期會議、自動加入的判斷、名稱和頻率的文字）、`PreviousMeeting`、`SeriesTasks`；`MeetingNotes.FollowUps`（`FollowUp`、`FollowUpStatus`）、`NotesContext.Previous`、`NotesPrompt.PreviousBlock`、匯出的「上次的待辦」；`FolderRule.SeriesId`、`Meeting.SeriesId`；Data 的 `Series`、`CreateSeries`、`RenameSeries`、`DeleteSeries`、`SetSeries`、`SeriesMeetings`、`PreviousSeriesMeeting`、`AutoJoinSeries`、`RejectSeries`、`SeriesOpenItems`；Services 的 `MeetingGrouping.Series`（以前存的 `series` 讀成不分組）、`Organizing.SeriesInputs`／`CommonSeries`／`Regulars`／`JoinSuggestion`、`SeriesJoinSuggestion`、`RenameTarget.Series`、`SidebarCollapse.SeriesKey`、`AppController` 的定期會議動作、轉錄完的自動加入、整理時接上一場；App 的側欄「發現 N 組可能的定期會議」和定期會議的列（↻ 標記）、確認彈窗（`Dialogs.SeriesSuggestions`）、系列頁（`Views/SeriesPage`；裡面的 `FlowPanel` 會議頁的資訊列還在用，搬到 `Ui/Ui.cs`）、資訊列的「↻ 名稱」、紀錄分頁的建議加入和「上次的待辦」、右鍵的「加到定期會議 ▸」「移出「X」」、資料夾條件的「屬於定期會議」、拖到定期會議、使用說明那兩條；DEBUG 的 `seriesnew`、`seriesdeleteui`、`seriessuggest`、`seriessuggestion`、`seriescandidates`、`seriescreate`、`seriesreject`、`seriesjoin`、`seriesfilter`、`seriesrename`、`seriesdelete`、`autojoin`、`seriessheet`、`seriesopenitems`、`previousmeeting`，state 的 `series`、`seriesCandidates`、`seriesFilter`、`seriesDialog`、`confirmDeleteSeries`、`folderRules` 的 `seriesId`。
- 留著的（資料夾的建議 §11.31 用）：`MeetingSimilarity`（同 Mac 改名：`SamePeople`、`Core`、`CommonWord` 和它用的 `IsWholeWord`、`WithoutNumbers`、`Clean`、`IsSignificant`）；Core 的 `Series.cs` 改名 `FolderRules.cs`，Data 的 `AppDatabase.Series.cs` 改名 `AppDatabase.FolderRules.cs`（條件、自動放、`MeetingPeople`）。
- migration v14（同 Mac 的 v14）：`RunMigration` 先把每個 `series`（`ORDER BY id`，名稱頭尾的空白去掉，空的跳過）換成同名資料夾：`INSERT OR IGNORE INTO folders`（已經有就合在一起）、`series_id` 是它而 `folder` 是空的會議設成這個名字、`folder_decided = 1`（已經在別的資料夾的不動）；再跑 `MigrationSql.V14`：`folder_rules.series_id` 都設 null、`keywords`、`people` 都是 `'[]'` 且 `template_id` 是 null 的刪掉、`meetings.series_id` 都設 null、清空 `series` 和 `series_rejected`。表、欄位留著不用（拿掉有外鍵的欄位要重建整張 `meetings`，不值得）；會議整列寫入（`MeetingColumns`）不再寫 `series_id`、存條件時一律寫 null。換掉的名稱記在 `AppDatabase.MigratedSeries`（id → 名稱，只有跑 v14 的那一次有），`AppHost` 開資料庫後交給 `SidebarCollapse.ReplaceSeriesKeys`：settings.json 的 `sidebarExpanded`、`sidebarOrder` 裡的 `series:<id>` 換成 `folder:<名稱>`，換完跟原本的重複時留前面的、找不到的拿掉（展開的照 Ordinal 排序存，排序的照原本的順序；同 Mac 的 `AppDatabase.replaceSeriesKeys`，Mac 在 migration 裡直接改 UserDefaults，Windows 的 Data 碰不到設定所以交給 Services）。
- 會議紀錄的 `followUps`：以前存的照樣留在資料庫的 JSON 裡，解碼時略過、`ToJson` 不寫，重新整理或編輯存回去時就沒了；整理工具還回 `followUps` 也不存。`JsonSchema`、提示詞、匯出跟 4.8.1 一樣（加上 people）。
- 標準答案（Mac 重跑）：拿掉 `util/series-*`、`meeting-time`、`followups-validate`、`export/*/notes-followups.*`、`prompts/*/summarize-followups.txt`；`series-common-word` 改名 `util/common-word.json`；`folder-rule-match` 沒有 `seriesId`（6 個）；`schemas/notes.json` 沒有 `followUps`；`llm/mac-requests.jsonl` 重錄。
- 測試：`OrganizeTests.CommonWordMatchesMac`、`FolderRulesAndSuggestionsMatchMac`、`MigrationV14TurnsSeriesIntoFolders`（暫存的資料庫退回 v13 塞定期會議、拒絕的組、條件，重開後換成資料夾、條件、series 清空、`MigratedSeries`，再開一次是空的；settings.json 的鍵換掉）、`OldFollowUpsAreDropped`；`ServicesTests.SummarizeFilesIntoFolderWithoutFollowUps`（提示詞沒有上一場、整理工具回的 followUps 不存、整理完照條件放進資料夾發 `Organized`）；側欄、拖曳、重新命名、列表的測試拿掉定期會議的部分。
- 驗證：虛擬機用舊版建的有定期會議的資料（或 SQL 塞一筆 series）開新版：側欄是同名資料夾、會議在裡面（已經在別的資料夾的不動），展開、順序照舊；右鍵、顯示方式的分組、資料夾條件都沒有定期會議。

### 11.33 每一種東西都能直接改、刪（R100，M§74）

- 三條路、同一份選單（同 M§74）：右鍵（`ContextFlyout`）、列右邊的「⋯」、頁面的「更多」都呼叫同一個填選單的函式，打開時才建（人、資料夾可能改了）：側欄的會議 `FillRowMenu`（一場時第一項「重新命名…」＋分隔線，再來移到資料夾、移到垃圾桶；垃圾桶裡還原、永久刪除…）、資料夾 `FillFolderMenu`（自動加入的條件…、重新命名…、分隔線、刪除資料夾…；R101 起重新命名在條件前面，§11.34；R101 加過的最上面「只看這個資料夾」fa12d60 拿掉）、人物 `PersonPage.MenuItems`（重新命名…、合併到 ▸、分隔線、移除這個人…）、人物頁的會議列（打開這場會議）。
- 「⋯」（`Ui/RowMore`，同 Mac 的 `RowMenuButton`）：`Ui.Borderless` 的按鈕、`E712`（More）、次要文字的顏色，`ToolTip` 和無障礙名稱「更多動作」；`Flyout` 是同一份選單。滑鼠進出那一列（`PointerEntered`／`PointerExited`）、那一列選到（`SelectorItem.IsSelectedProperty` 的變化）或選單開著時顯示，沒顯示時透明、不能按、不能 Tab（照樣佔位，列的寬度不跳）。資料夾的「⋯」跟數量疊在同一格，顯示時數量透明（同 Mac 的 `FolderRow`）。會議列、人物列放在最右邊一欄；人物頁的會議列放在列右邊的內距裡；紀錄的條目接在時間點、待確認的標記後面（同 `Ui.Inline` 的 trailing，短的時候緊接在文字後面）。
- 鍵盤（側欄）：照選到、亮起來的東西（`MainWindow.SidebarRename`、`SidebarDelete`，同 Mac 的 `sidebarReturn`、`sidebarDelete`）。重新命名是 Enter 或 F2（Windows 的慣例，檔案總管、Outlook 的資料夾都是 F2；Mac 是 Return）。會議列表（`list.KeyDown`）：人物模式選到人 → 重新命名／移除；選到一場會議（不是多選）→ 重新命名（R102 起都是重新命名的對話框，§11.35）；多選時 Delete 一起移到垃圾桶；沒選會議而在看資料夾 → 重新命名或刪除它；垃圾桶裡 Delete 是永久刪除。側欄上面的資料夾那幾列有焦點時照那一列，不是右邊選的會議（Windows 的側欄是兩個清單，Mac 是一個）；R101 起那幾列點了是在原地展開（§11.34），按鍵在那一列自己處理：F2 重新命名、Delete 刪除，Enter 是展開收起。Ctrl＋Delete 照舊是整個視窗的移到垃圾桶。
- 會議的重新命名（`RenameMeetingUi`）：原本是選那場、打開「編輯」的 `ContentDialog`（標題、日期、與會者）；R102 起是重新命名的對話框（§11.35）。
- 刪除資料夾的確認改到主視窗（`ConfirmDeleteFolder`，`Dialogs.Confirm`；R106 起是 §11.39 的確認，紅底、Enter 是確認）：「刪除資料夾「X」？」說明「裡面的 N 場會議會留著，移到「不在資料夾」。自動加入的條件也會刪掉。」（沒有會議時只有後半句）、按鈕「刪除資料夾」。原本資料夾右鍵的「刪除…（會議會保留）」直接刪，改成先確認（同 Mac）。正在看那個資料夾時刪掉後回到所有會議。
- 人物頁：名字旁的鉛筆 `ToolTip` 改「重新命名」；摘要下面一排 `Ui.Borderless`：「合併到」（`DropDownButton`，`Symbol.People`，沒有別人時不放，`ToolTip`「同一個人被記成兩個名字時，合併成一個」）、「移除這個人…」（`Symbol.Delete`、`Ui.Danger` 的紅字）。右上角的「更多」照舊。
- 按鈕吃掉右鍵的問題（Mac a8a59e8）：WinUI 的右鍵選單是 `ContextFlyout`，掛在按鈕本身就出得來；人物頁的會議列、說話者的名字都掛在按鈕上，側欄的資料夾列是 `ListViewItem`（不是按鈕），掛在整列。
- 會議頁上方的說話者：沒有自動帶入的名字改成 `HyperlinkButton`（頭像＋名字），點了打開重新命名的 `Flyout`（名字選好、Enter 儲存，`RenameSpeaker`），`ToolTip`「重新命名「X」，整場的逐字稿和會議紀錄都會跟著改」；右鍵：重新命名…、合併到 ▸（其他說話者，`MergeSpeaker`）。自動帶入的名字點了照舊是「是別人／不是他」的選單，右鍵同上。
- 紀錄的條目（條列的摘要、決議、待辦的事項、未決問題、議題的要點、自訂段落；人物的重點）：不開文字選取（同 Mac a8a59e8：`IsTextSelectionEnabled` 開著時，字上的右鍵是系統的文字選單、按兩下只選到一個詞，自己的選單和就地改都出不來），要拷貝用右鍵的「拷貝」；整行（含行尾空白）都收得到右鍵、按兩下：列的 `Panel` 背景設成透明（沒有背景的 `Panel` 空白處點不到），待辦的事項外面再包一層撐滿那一欄的 `Grid`。問答照舊可以選取。按兩下就地改（`AddHandler(DoubleTappedEvent, …, handledEventsToo: true)`）；改的時候是 `TextBox`（Enter 儲存、Esc 取消、「取消」「儲存」，下面小字「Enter 儲存、Esc 取消」，Mac 寫 Return）。右鍵：拷貝、從這裡播放（有時間點、有錄音時）、分隔線、編輯這一條、刪除這一條（沒辦法改時停用：垃圾桶裡、錄這場、正在處理、開著編輯器）。存檔走 `NoteItemEditing.Save`（§11.100）、`AppController.DeleteNoteItem`（Core 的 `NoteItemEdits.TextAt`、`WithText`、`Removing`，同 Mac 的 `text(at:)`、`setText`、`remove`；`SaveEditedNotes` 留一個版本）。刪除不確認，提示「已刪除一條紀錄，可以按紀錄分頁「編輯」旁的「復原上一版」還原」（Windows 才有的句子：Windows 沒有選單列，復原在「編輯」旁邊）。主視窗每次資料改了都整頁重畫，正在改的那一條、打到一半的字記在 `NoteItemEditing`。
- 重點標記（逐字稿「我的筆記」那一列的「重點標記 N」）：每個標記一個子選單：跳到這裡、重新命名…（R102 起是重新命名的對話框，說明「mm:ss 的標記」，§11.35）、分隔線、刪除。`AppDatabase.RenameBookmark`。
- 按 Enter 存檔、輸入框被拿掉時，焦點落到視窗的第一個元件（錄音按鈕）；`SplitButton` 放開 Enter、空白鍵就執行（不管在哪裡按下），放開的 Enter 就開始錄音（2026-11-16 虛擬機上就地改紀錄時發生）。錄音、匯出這兩個 `SplitButton` 用 `Ui.IgnoreStrayKeyUp`：`PreviewKeyDown` 記下按下的鍵，放開的 Enter、空白鍵沒有在這個按鈕上按下過就標成處理過。逐字稿的就地改等原本按 Enter 存檔的地方也一起受惠。
- 設定：詞彙每一列加鉛筆（「修改「X」」）、按兩下詞改字（兩下點擊各切換一次勾選，剛好切回原本的；`CheckBox` 自己處理指標、不發 `DoubleTapped`，掛在字上或 `handledEventsToo` 都收不到，改成用 `PointerPressed`／`PointerReleased`（`handledEventsToo`）看兩次按下的間隔 ≤ 500 毫秒，第二次放開後才進入修改）、整列（背景透明）右鍵重新命名…、刪除；改的時候是 `TextBox`（Enter 儲存、Esc 取消）。`AppDatabase.RenameTerm`（同 Mac：改成已經有的詞時合併、刪掉這一個）。範本列表右鍵：複製、設為預設範本（已經是預設時停用）、刪除（自訂的才有）。名字放在撐滿的那一欄、太長時省略號（英文「General meeting (copy)」會把「Default」擠出列表）；複製內建範本（右鍵和下面的按鈕）用畫面上的內容，簡體介面複製出簡體（同 Mac「複製」按鈕的 draft；Mac 的右鍵「複製」直接拿繁體的定義，2026-11-16 回報）。認識的人：「改名」改叫「重新命名」，垃圾桶的 `ToolTip`「移除「X」（會議裡的名字留著）」、移除前確認（用詞同人物頁，預設按鈕是取消）、右鍵重新命名…、移除這個人…。
- 使用說明（`OtherWindows` 的「找會議、播放」）加兩條（原本三條，定期會議那一條 D177 拿掉）：顯示方式和自動加入的條件、直接改刪（Windows 寫「漏斗按鈕」「Enter 或 F2」「按兩下」「紀錄分頁「編輯」旁的「復原上一版」」）；人物那一條改成同 Mac 的新說法。
- 介面文字：Mac 的鍵在 c2e2be0 才加，這個分支從那之前開的，英文照 Mac 的寫進 `Windows.xcstrings`（合併後兩邊相同）；Windows 才有的：「Enter 儲存、Esc 取消」、「已刪除一條紀錄，…「復原上一版」還原」和使用說明的四條。
- DEBUG（同 Mac 的名稱）：`renamemeetingui <id>`、`folderdeleteui <名稱>`（打開確認）、`sidebarkey return|delete`（等於在會議列表按 Enter、Delete，回傳 `handled`）、`noteitem editui|edit|delete|cancel <section> <i> [<j>] [文字]`、`bookmarkrename <id> <名稱>`、`bookmarkrenameui <id>`、`termrename <id> <詞>`；state 加 `confirmDeleteFolder`、`editingNoteItem`、`bookmarks`（選取中的會議的標記；Mac 沒有）。
- 測試：`AppTests.EditAndDeleteThingsInPlace`（就地改：待辦只改事項、時間點不變、留版本、空的和沒改的不存；刪除一條的提示、復原上一版拿回來；標記重新命名；詞改字、改成已經有的詞時合併）。

### 11.34 側欄的段落、資料夾可以收合，側欄和選單的樣子，下面只放其他會議（R101，M§75、D175）

- 狀態：Services 的 `SidebarCollapse`（同 Mac 的 `Store/SidebarCollapse.swift`）讀寫 settings.json 的 `sidebarCollapsed`（收起來的段落：`folders`、`meetings`、`people`、`group:<分組 id>`，分組 id 同 Mac 的 `month-2026-11`、`folder-客戶`）和 `sidebarExpanded`（在原地展開的列：`folder:<名稱>`；以前的 `series:<id>` 在 migration v14 換成同名資料夾的鍵，§11.32），字串陣列、照 Ordinal 排序，值真的變了才寫。資料夾改名、刪除資料夾時由 `AppController.RenameFolder`／`DeleteFolder` 跟著改鍵（Mac 在 AppModel；Windows 的這幾個動作都在 AppController，對話框、確認、控制通道都走這裡）。主視窗聽 `Settings.Changed` 的這兩個鍵重畫（控制通道改的也一樣）。
- 用了哪些元件：Windows 的側欄是兩個 `ListView`（上面的導覽 `scopes`：所有會議、人物、資料夾那一段；下面的會議列表 `list`），中間是標題列（§11.30）。**不用 `TreeView`、`Expander`**：TreeView 的子節點是可以選的節點，選到展開的那場就把目前的範圍（所有會議／資料夾）的選取換掉，跟「下面的列表不換」衝突；Expander 不能放進 ListView 的一列，上下鍵也不能從一段走到下一段。所以照 Mac 自己畫，放在原本的清單裡。ListViewItem 本來就有滑過時一塊圓角的淡底、跟選取那一塊一樣大（R101.4 要的樣子，Mac 要自己畫 `sidebarHover`），不用另外做。
- `Ui/SidebarItem`（`ListViewItem` 的子類別）：段落標題、資料夾的列、展開的會議、「顯示全部 N 場」、分組的標題都是這個。上下鍵走得到、滑過有底色，但點了不會變成選取：左鍵、觸控按下時不交給 ListViewItem（`OnPointerPressed`／`OnPointerReleased` 自己處理、自己拿焦點，從列裡的按鈕來的、右鍵照舊）——交給它的話會先選到這一列，清單把選取還原時焦點跳回選到的那一列、整個清單捲走（2026-11-16 虛擬機：點下面的資料夾展開的會議，上面捲回最上面）；上下鍵選到時清單馬上把選取還原（`scopes`；`list` 是 Extended，拿掉被選到的標題，只選到標題時還原原本選的會議，Shift 點選跨過標題時照舊選那一段）。動作只在點一下（`Tapped`，`handledEventsToo`；從「⋯」來的不算）、Enter／空白鍵（`PreviewKeyDown`，焦點在這一列本身時）、UI Automation 的 Invoke 時做：自己的 AutomationPeer（`ListViewItemAutomationPeer` 加 `IInvokeProvider`，可以收合的多 `IExpandCollapseProvider`；ListView 的項目 peer 把不認得的 pattern 交給容器的 peer，虛擬機上 `uia.sh click` 用 Invoke 按得到）。原本停用的標題項目（資料夾、分組的每一組）換成這個：停用的項目不能點、不能有焦點。
- 段落標題（資料夾、分組的每一組）：標題（14 號、不加粗、次要文字的顏色：跟列一樣大的灰字）後面一個小箭頭（Segoe Fluent 的 `E70D` 展開／`E76C` 收起，10 號，第三層文字的顏色），收起來時一直顯示，展開時只在滑過、有鍵盤焦點時出現（opacity，位置留著；R101.1）；滑過去沒有底色（`ListViewItemBackgroundPointerOver`／`Pressed` 換成透明；對比主題時照平台，不然反白的字落在透明的底上看不見）。點標題、Enter、空白鍵切換；收起時那一段只剩標題。無障礙名稱是標題，`ItemStatus`「已展開」「已收起」，`HeadingLevel` 2，`ToolTip`「收起這一段」「展開這一段」。
- 會議列表的標題列（`sectionHeader`）：左邊的名稱換成沒有框的按鈕（`Ui.Borderless`、次要文字，滑過去沒有底色、只出現箭頭，對比主題時照平台的按鈕）：名稱、後面同樣的箭頭（`Ui.Inline`：短的時候箭頭緊接在字後面，長的時候名稱省略號、箭頭留著），點了切換 `meetings`（人物模式是「人物」、`people`）；右邊的「顯示方式」不動。Windows 的兩個是分開的按鈕，沒有 Mac 段落標題併成一個元件、選單打不開的問題（M§75），所以標題是一般的按鈕（名稱是標題、`ItemStatus`）。收起時篩選列、篩選後空的提示、列表（人物模式是人物列表）都不顯示；垃圾桶、搜尋結果不收合。
- 「資料夾」一段（R101.3）：資料夾（照拖曳排的順序，§11.36）；R104 起一直顯示，標題右邊「+」（§11.37）。
- 資料夾的列（`FolderRow`，R101.2）：點整列（Enter、空白鍵、UI Automation 的 Invoke）是在原地展開、收起，不換下面的列表；沒有箭頭，圖示就是狀態：收起時關著的資料夾（Segoe Fluent 的 Folder `E8B7`）、展開時打開的資料夾（FolderOpen `E838`），20 號（跟所有會議、人物的 `SymbolIcon` 同寬，圖示照舊對齊）。有自動加入條件的資料夾右下角一個小齒輪（`E713` 11 號，M§72），標記放在側欄底色的 13×13 小圓上、青瓷綠（墊底色，資料夾的線不會穿過標記；Mac 是挖空。已知：滑過、選到時列的底色跟小圓的底色不一樣，看得出一個小圓），關著、打開兩種圖示都有。無障礙：名稱「客戶」，`ItemStatus`「已展開、8 場」（右邊不放場數，§11.34 的單色），ExpandCollapse。只看某個資料夾（「顯示全部」）時那一列照舊是選到的樣子：`SyncScopeSelection` 照 `FolderFilter` 選它（程式選的不還原）。鍵盤：F2 重新命名、Delete 刪除（先確認，R100）、→ 展開、← 收起（TreeView 的習慣）；Enter 是展開收起（這一列是按鈕；原本 §11.33 的 Enter 重新命名改成只有 F2）。資料夾的選單沒有「只看這個資料夾」（fa12d60 拿掉，使用者：「不用只看這個」），只看一個資料夾從展開後的「顯示全部」。
- 展開的內容：那個資料夾最近 5 場（`SidebarCollapse.PeekRows`：記憶體裡的會議列表，資料庫照 `meeting_date DESC, id DESC` 讀出來，不含垃圾桶），每場一列：前面留圖示的空位（名稱跟資料夾名稱對齊）、標題 13 號一行（太長省略號），`ToolTip` 是「日期・標題」，無障礙名稱是標題。點了 `MainState.OpenFromSidebar`：人物模式換回會議、選那場，下面的列表不換；人物模式換回會議時上面的選取換成「所有會議」，清單會把焦點帶過去，所以焦點留回這一列（接著按 Enter 才是重新命名這場）。選到的那場：一塊灰底、字照常（85e6998 起，同下面列表選到的樣子；原本青瓷綠粗體）——不能用平台的選取：上面清單的選取是目前的範圍，同一場也在下面的列表，兩邊都亮起來會像多選（同 Mac 的理由），所以用 `SidebarItem.Backplate` 自己畫（下面「單色」）。對比主題時字不自己給顏色（跟著列的前景色：滑過去是反白的底，反白顏色的字會看不見），改成粗體加一圈反白顏色的細框（同逐字稿目前的段落，§11.3）。選到的那場換了只改字的樣子、不重建（`SyncScopeSelection`）。右鍵、「⋯」同會議列表（`FillRowMenu`，只這一場、不管多選，同 Mac 的 `MeetingMenuItems(ids: [id])`）。鍵盤：焦點在展開的會議時 Enter／F2：選到的那場重新命名（同會議列表），還沒選到的打開它；Delete：選到的那場移到垃圾桶（先確認），還沒選到的不處理。超過 5 場時最後一列「顯示全部 N 場」（次要文字）：下面的列表只看這個資料夾（`ShowMeetings`）。沒有會議時（空的資料夾：有自動加入條件的、新增的，§11.37）一列次要文字的「沒有會議」（停用的項目，不能選、不能有焦點）。
- 展開的會議的狀態（R101.7，M§75）：錄音中、排隊、轉錄（有百分比）、整理、失敗時標題下面多一行 12 號的狀態（字和顏色同下面的會議列表：錄音中、失敗紅字，其他琥珀色；對比主題跟著列的前景色），錄音中圖示的位置放 7 點的紅點；完成、待確認、取消不寫，那一行收起來。`SetPeekStatus` 值變了才改，`UpdateRows`（每秒）最前面呼叫，人物模式也會更新。狀態不放進 `scopesSignature`：每秒在變，放進去整段側欄會一直重建、焦點會掉。無障礙名稱有狀態時是「標題，狀態」。虛擬機驗過（2026-12-01）：`record-sim` 的那場移進展開的資料夾，那一列有紅點和「錄音中」，停止後依序是「消除回音中」「轉錄中 39%…77%」「排隊中」（等整理），做完只剩標題。
- 下面的列表（R101.6，`SidebarCollapse.ShowsOthersOnly`、`MainState.ListShowsOthersOnly`）：不在垃圾桶、沒看某個資料夾、沒篩選、不是依資料夾分組（存的分組方式），而且至少有一場會議在資料夾裡時，`FilteredMeetings` 只留不在資料夾的會議，標題「其他會議」；空的時候一行次要文字的「不在資料夾裡的會議會列在這裡」（停用的項目）。其他情況照舊（標題「所有會議」或資料夾的名稱）。`SelectedMeetings`、多選、Ctrl+Delete 都照 `FilteredMeetings`：從展開的會議打開資料夾裡的一場時它不在下面的列表，鍵盤由那一列自己處理（上一條）。
- 選單（R101.4）：側欄和物件的選單（會議 `FillRowMenu`、移到資料夾、資料夾、人物、人物頁裡的會議、紀錄的條目、重點標記、設定的詞彙和認識的人）每一項有圖示（`MenuFlyoutItem.Icon`，跟字同色）：重新命名 `Symbol.Edit`、移到資料夾 `Folder`、移出 `Remove`、新資料夾 `NewFolder`、自動加入的條件 `Setting`、打開（打開這場會議）Segoe Fluent 的 OpenInNewWindow `E8A7`、還原 `Undo`、拷貝 `Copy`、從這裡播放 `Play`、合併到 `People`、刪除 `Delete`、移除這個人 BlockContact `E8F8`；資料夾名稱、人名這些選項不放圖示。刪除、移除這類（移到垃圾桶、永久刪除、刪除資料夾、移除這個人、刪除這一條、刪除這句、重點標記和詞彙和範本的刪除、清除問答紀錄）用 `Ui.DangerItem`：紅字紅圖示（`Ui.Danger`，`MenuFlyoutItemForeground`／`PointerOver`／`Pressed` 一起換，滑過去也是紅的）；本來沒有圖示的選單（提問的「⋯」）只有紅字。對比主題時不上紅色，照平台的顏色（§11.3：滑過去是反白的底）。「⋯」本來就是沒有圈的三個點（`E712`）。
- 收合、展開會重建清單（樣子的比對加上收合的狀態、展開的會議的標題、「其他會議」）；重建前記下兩個清單捲到哪裡，排好版後捲回來（不然展開下面的資料夾時那一列被捲走）；用鍵盤收合時焦點回到同一列（每一列的 `AutomationId`：`section:folders`、`scope:folder:客戶`、`peek:folder:客戶:42`、`group:month-2026-11`…，清單重建後找回來 `Focus`）。
- 上面的導覽（`scopes`）最高是側欄的 60%，超過時自己捲動：原本放在 Auto 高度的列、不能捲，資料夾多或展開了好幾個時會把下面的會議列表擠掉、超出的部分被切掉。
- 程式帶你去某場會議（`MainState.Reveal`：錄音開始、會議連結、通知、問所有會議的出處、控制通道的 `select`；搜尋結果點進去）時 `ExpandToShow`：在下面的列表就展開 `meetings` 和那一組；在資料夾裡（下面的列表沒有）就展開 `folders` 和那個資料夾（同 Mac）。
- 顏色照 §11.3：標題、箭頭、資料夾圖示是文字的顏色（對比主題時 `FollowForeground` 清掉，跟著列的前景色）；小標記的圓底是側欄的底色（對比主題時是視窗底色，`FollowForeground` 跳過有底色的一小塊）。
- 單色（85e6998，R101.4，同 M§75「單色」）：`Ui/SidebarLook`。
  - 圖示跟字同色：資料夾的小標記（齒輪）不再是青瓷綠，跟著列的字。
  - 選到的列一塊灰色圓角底、字照常，滑過一塊更淡的灰：`SidebarLook.Row` 在建列時（範本套上之前）覆寫這一列的資源：`ListViewItemBackgroundPointerOver`／`Pressed` 是字色 6%，`ListViewItemBackgroundSelected`／`SelectedPointerOver`／`SelectedPressed` 是 11%，`ListViewItemSelectionIndicator*Brush` 透明（拿掉左邊那條強調色的線），`CornerRadius` 8（同 Mac 的 `sidebarHover(selected:)`）。用在所有會議、人物、資料夾、展開的會議、「顯示全部」、下面的會議、人物、搜尋結果。「所有會議」選到也不畫（`showSelected: false`；人物模式時「人物」亮）。
  - 不在清單選取裡的列要自己畫底（展開的會議選到時的灰底、拖東西進來時的青瓷綠，§11.36）：`SidebarItem.Backplate(brush)`。平常的狀態畫的是 `ListViewItem.Background`，滑過、選到的狀態是 `ListViewItemPresenter` 的 `PointerOverBackground`、`SelectedBackground`、`SelectedPointerOverBackground`，兩邊都要換，換完切一次視覺狀態（`GoToState` 到另一個再回來）才會重畫。踩到的（2026-11-17 虛擬機）：只改 presenter 的 `Background` 畫面沒變；只改 `ListViewItem.Background` 的話滑過時（拖曳經過也算滑過）被滑過的灰蓋掉；`ClearValue` 拿掉之後畫面停在原本的顏色，要切一次狀態。範本套上之後才有 presenter，`Loaded` 時套一次、再排一個低優先順序的再套一次。
  - 右邊不放場數，滑過或選到時「⋯」；無障礙的值（`ItemStatus`）唸得到：資料夾「已展開、4 場」，所有會議「47 場」，人物「2 人」。
  - 段落標題、會議列表的標題（「其他會議」）14 號灰字、不加粗（上面「段落標題」）。
  - 段落標題右邊的小按鈕（7fb4224，使用者：「目前的有夠醜」）：`SidebarLook.HeaderIcon`：細線的圖示 15 號（Segoe Fluent 的字形只有一種粗細）、次要文字的顏色、26×24 的點擊範圍、圓角 6，滑過變成文字的顏色加字色 8% 的底，右邊留 6 跟列的「⋯」對齊。「資料夾」的「+」（`E710`）和會議列表、垃圾桶的「顯示方式」都用它；「顯示方式」從有圈的漏斗（`E71C`）改成 Equalizer（`E9E9`，橫的三條滑桿，同 Mac 的 `slider.horizontal.3`），篩選中是強調色的字（原本是實心的強調色按鈕）。
  - 對比主題照平台的系統色（不覆寫；「所有會議」選到時底透明、字是文字的顏色），小按鈕照 `Ui.Borderless`。
- 使用說明（「找會議、播放」）三條同 Mac 的新說法（資料夾點一下展開、展開後點「顯示全部」只看這個資料夾（fa12d60 起，原本是右鍵的「只看這個資料夾」）、其他會議；「側欄太長時可以收起來」），整理那一條 Windows 照舊寫「漏斗按鈕」、沒有選單列。
- DEBUG（同 Mac）：`sidebarsection <folders|meetings|people|group:…> on|off`（on 是展開）、`sidebarexpand <folder:名稱> on|off`、`folder <會議 id> <資料夾|->`（移到資料夾，同 Mac）；state 的 `sidebarCollapsed`、`sidebarExpanded`（陣列）；`list.ids` 是「其他會議」時只有其他會議。
- 測試：`OrganizeTests.SidebarCollapseKeys`（鍵、預設展開／收起、值沒變不寫、資料夾改名、展開的會議的順序、ExpandToShow 兩種情況、其他會議的條件）、`AppTests.SidebarKeysFollowFolderRenameAndDelete`（資料夾改名鍵跟著改、刪除資料夾時拿掉、段落的收合不受影響）。

### 11.35 重新命名的對話框（R102，M§76）

- 狀態、規則在 Services（`Renaming.cs`，同 Mac 的 `Store/RenameTarget.swift`）：`RenameTarget`（record：`Meeting(id)`、`Folder(名稱)`、`NewFolder(會議 id)`、`Person(id)`、`Bookmark(id)`；`Key` 同 Mac 的 `"\(self)"`：`meeting(42)`、`folder("客戶")`、`newFolder([1, 2])`）；`Renaming.CanSave`（名字空白、沒改不能存，新資料夾有字就能建立）、`Renaming.Conflict`（資料夾同名、人物同名大小寫不分時是合併）；`AppController.CurrentName`（從資料庫讀：沒取過標題的會議是檔名；人物、標記不靠畫面上的列表，Mac 驗收時人物列表沒打開過、輸入框是空的）、`CommitRename`（走原本的動作）。
- 對話框 `Dialogs.Rename`（`RenameDialog.cs`）。樣子同 M§76 的 `RenameSheet`（R102.1）：
  - 內容寬 392（`ContentDialog` 自己的內距 24）：上面一列是大標題（`Ui.DialogTitle`，22 號粗體：重新命名會議／資料夾／這個人／標記、新資料夾）和右上角的 ✕（`SidebarLook.HeaderIcon` 的 `E711`，`ToolTip` 和無障礙名稱「取消」（R106 起「關閉」、不能 Tab，§11.39），等於取消），標題下面一行灰字說明（14 號、`Ui.Secondary`，文字同 Mac：會議「保持簡短、容易辨識。日期和與會者在會議頁的「編輯」改。」、資料夾「資料夾裡的會議都會跟著改。」、新資料夾「例如專案名稱或客戶名稱。這場會議會移進新資料夾。」（好幾場時「這 N 場會議」）、「+」的新資料夾「例如專案名稱或客戶名稱。」、人物「所有會議裡的這個人都會跟著改。」、標記「12:34 的標記」）；再來是輸入框；右下兩顆圓角按鈕「取消」「儲存」（新資料夾「建立並移入」、「+」是「建立」）。
  - 輸入框（`RenameBox`）：細框、沒有強調色的焦點線：覆寫 `TextControlBorderBrush`（字色 25%）、`PointerOver`（40%）、`Focused`（75%），`TextControlBorderThemeThickness` 1、`Focused` 1.5（原本是底下一條 2 的強調色），底色字色 4%，圓角 10、字 15、內距 12×8。`PlaceholderText` 和無障礙名稱：資料夾名稱、名字、名稱。
  - 按鈕（`PillButton`，同 Mac 的 `SheetPillButtonStyle`）：圓角 10、高 34、最寬 68 起、左右 18。主要按鈕是字的顏色當底、視窗底色的字（淺色黑底白字、深色白底黑字），滑過 85%、按下 75%、停用 35%（覆寫 `ButtonBackground*`、`ButtonForeground*`、`ButtonBorderBrush*`）；取消是字色 6% 的底加 18% 的細框。
  - 為什麼不用 `ContentDialog` 內建的標題和按鈕：內建的兩顆按鈕撐滿一整排、主要按鈕在左邊、底下一條灰色的按鈕區，樣式只能整組換。所以標題、按鈕都放在內容裡，`PrimaryButtonText`、`CloseButtonText` 不設；按鈕區（範本裡的 `CommandSpace`，沒有按鈕時照樣是一條灰色的空白）在 `Opened` 時從視覺樹找出來收起。Enter（輸入框的 `KeyDown`）存、Esc（內容的 `KeyDown`）和 ✕、取消是 `Hide`，存了沒有自己記（`ShowAsync` 的結果都是 None）。
  - 名字空白、沒改時主要按鈕停用（Enter 也不會存）；輸入時說明即時換成合併的提醒：「已經有「X」，儲存後會合併成一個。」（從會議的選單建的新資料夾「…，會議會移進那個資料夾。」；「+」的新資料夾「已經有「X」。」而且「建立」停用，§11.37）。
  - 焦點：`ContentDialog` 打開後會把焦點給第一個能按的元件（右上角的 ✕，2026-11-17 虛擬機：F2 打開後焦點在 ✕、名字沒選起來），所以在 `Opened` 之後排一個低優先順序的工作讓輸入框拿到焦點、全選。關掉後焦點回到原本那一列（`MainWindow.RenameAndRefocus`：`ContentDialog` 自己還原時落到視窗的第一個元件、錄音按鈕；存了之後清單可能重建，等下一次重畫、排好版再找：原本的元件還在清單裡就用它，不然是清單選到的那一列、側欄同一個 AutomationId 的列）。這樣接著按 F2、Delete、方向鍵都對。
  - 對比主題：輸入框、按鈕都不覆寫（照平台的系統色；主要按鈕是 `AccentButtonStyle`）。
  - 同時只開一個（`Dialogs.RenamingTarget` 有值時其他重新命名不理；`ContentDialog` 同時只能一個，§11.2.1）。
- 會議列表的 Enter：`ListView` 自己會把列上的 Enter 標成處理過（2026-11-16 虛擬機：F2 打得開重新命名、Enter 沒反應，§11.33 寫的 Enter 一直沒作用），所以 `list` 的按鍵改用 `AddHandler(KeyDownEvent, …, handledEventsToo: true)`，只管焦點在列本身時（列裡的「⋯」按 Enter 是打開選單）。
- 儲存：會議 `UpdateInfo`（只改標題，日期、與會者照舊；改了會鎖住標題，整理時不再取名）、資料夾 `RenameFolder`（正在看那個資料夾時先換篩選，重讀時才不會回到所有會議；展開、排序的鍵跟著改）、新資料夾 `MoveToFolder`（「+」的空資料夾是 `CreateFolder`，§11.37）、人物 `RenamePerson`（同名時合併；人物模式時選改完的那個人）、標記 `RenameBookmark`。
- 用到的地方（原本各自的 `TextBox` 對話框、人物頁的 `Flyout` 都換成這一個）：會議（側欄右鍵、「⋯」、列表的 Enter／F2、展開的會議的 Enter／F2；§11.33 原本是打開會議頁的「編輯」，Mac 原本也是）、資料夾（右鍵、「⋯」、那一列的 F2、看資料夾時列表的 Enter／F2）、新資料夾（「移到資料夾 ▸ 新資料夾…」、多選的「移到資料夾」）、人物（人物頁名字旁的鉛筆、「更多」、側欄右鍵、Enter／F2）、重點標記（「重點標記 N」每個標記的子選單）。會議頁的「編輯」（標題、日期、與會者一起改）照舊。設定「認識的人」的重新命名照舊（設定是另一個視窗；Mac 也是在設定頁就地改）。
- DEBUG：`renameui <meeting|folder|person|bookmark|newfolder> <id、名稱或會議 id,…>`（同 Mac）；`renamemeetingui`、`personrenameui`、`bookmarkrenameui` 照舊、打開同一個對話框；state 的 `renameTarget`（沒開是空字串；取代 `renameMeetingRequest`、`renamingBookmark`、`personRenameOpen`，同 Mac）。
- 測試：`OrganizeTests.RenameRules`（能不能存、合併的名字、鍵）、`AppTests.RenameDialogReadsAndCommits`（目前的名字、會議沒改不存和鎖住標題、新資料夾、資料夾改名排序的鍵、人物合併、標記、空白不存）。

### 11.36 拖曳（R103，M§77）

- 拖的東西：會議（`DataPackage` 的自訂格式 `com.weiwei.shiyin.meeting-ids`，逗號分開的 id）、資料夾（`com.weiwei.shiyin.sidebar-item`，鍵 `folder:名稱`，同 `sidebarExpanded`）、檔案總管的檔案（`StorageItems`）。沒有放純文字：拖到記事本、檔案總管不會變成一段字。拖的內容同時記在主視窗（`draggingMeetings`、`draggingItem`）：`DragOver` 要知道是不是拖到自己上面（排序），`DataPackageView` 的資料只能非同步讀；放下、拖曳結束（`DropCompleted`、`DragItemsCompleted`）時清掉。是不是自己拖的看兩樣都有（記下的內容和 `DataView.Contains(格式)`）。
- 拖的來源：
  - 下面的會議列表：`ListView.CanDragItems`（只在會議列表；垃圾桶、搜尋結果、人物列表不能拖）、`DragItemsStarting`：拖的是選到的列時 ListView 本身就帶整個多選（R103.1），只有一場時再照多選補齊（`SidebarDrag.DragIds`，同 Mac 的 `dragIDs`）；沒有會議（分組的標題）就取消。項目直接是 `ListViewItem` 時 `e.Items` 裡是它的 `Content`（同 `scopes` 的 `ClickedItem`），要從 `list.Items` 找回那一列拿 `Tag`（2026-11-17 虛擬機：一開始照 `ListViewItem` 找，找不到就取消，會議一直拖不動）。可以拖曳時清單的選取在放開時才決定（按住 Ctrl 點選多選，Ctrl 要按到放開之後）。
  - 上面的資料夾、展開的會議：是 `SidebarItem`，左鍵按下不交給 ListViewItem（§11.34：交給它會選到這一列、清單捲走），ListView 自己的拖曳不會開始（同 Mac：List 裡沒有 tag 的列不能拖）。`SidebarItem.DragData` 有值時，按住左鍵移動超過 4（系統的拖曳門檻 SM_CXDRAG）就 `StartDragAsync`，`DragStarting` 填資料；沒移動就是原本的點一下（`Tapped`：展開、打開）。拖的圖是系統用那一列的樣子產生的（Mac 是名稱的圓角標籤）。
  - 不用 `CanReorderItems`：ListView 自己的重新排序會把段落標題、展開的會議、所有會議、人物都一起排，也只能排、不能「放進去」；排序只在「資料夾」那一段，自己算位置。
- 放的地方（`AllowDrop`；`DragOver` 設 `AcceptedOperation` 和說明文字 `DragUIOverride.Caption`，處理了就 `Handled`，不然往上到整個視窗的「拖檔案進來匯入」，R3.1）：
  - 資料夾列：會議 → `MoveToFolder`（說明「移到「客戶」」）；檔案 → 匯入到這個資料夾（`MainWindow.ImportInto`，同 Mac 的 `importDropped`：參考文件類的不收，全部是參考文件時說「參考文件請拖到會議頁，會加進那場會議」；逐字稿、封包直接匯入到那裡，錄音、影片跳原本的匯入對話框、資料夾先設好；說明「匯入到「客戶」」，`Copy`）；別的資料夾 → 排序。
  - 會議列表的標題列（`sectionHeader` 整條，`AppController.DropOnListHeader`，同 Mac 的 `dropOnListHeader`）：在看資料夾＝移進那個資料夾、「其他會議」＝移出資料夾（說明「移出資料夾」；都不在資料夾裡時「這場會議沒有在任何資料夾裡」）。看所有會議、人物、垃圾桶時不收（`SidebarDrag.HeaderAccepts`）。
  - 側欄下面的「垃圾桶（N）」：會議 → `MoveToTrash`（不確認，同 Mac 的 ⌘⌫ 和 Windows 右鍵的一場；可以還原，提示照舊）。
  - 拖到自己上面（排序）不能放。
- 回饋（R103.4）：會議、檔案拖到資料夾上時，那一列整塊青瓷綠 18% 的底（`SidebarItem.Backplate`，§11.34 的單色：拖曳經過時列是滑過的狀態，只改 `ListViewItem.Background` 會被滑過的灰蓋掉），圖示換成打開的資料夾；排序時看放開的位置在那一列的上半或下半，在上緣或下緣一條 2 的青瓷綠線（列的內容外面一層 `Grid`，`VerticalContentAlignment = Stretch`，線用負的邊距伸到整列；上緣的線常被系統拖曳的圖蓋住，下緣的看得到）。拖到列表的標題、垃圾桶時字換成青瓷綠。拖曳的說明文字（`DragUIOverride.Caption`）：「移到「客戶」」「匯入到「客戶」」「移出資料夾」「移到垃圾桶」（Windows 才有：檔案總管也是這樣說，Mac 沒有說明文字）；排序時不放說明和圖示。對比主題：淡淡的底看不出來（`Ui.Tint` 是透明的），改成一圈 2 的反白顏色的框（`ListViewItem.BorderBrush`），線、字是反白的顏色；拖曳經過的列本來就是平台滑過的反白底，看得出放在哪裡。
- 同時只亮一個地方（`ShowDropRow`、`ClearDropTargets`）：列的 `DragLeave` 不一定來（2026-11-17 虛擬機：拖過去經過的資料夾一直是青瓷綠、排序的線留在經過的列），所以記下亮著的那一列，換到別列、標題、垃圾桶時把前一個收掉；整個視窗的 `DragOver`（拖到沒有收東西的地方）、`DragLeave`、放下、拖曳結束時全部收掉。
- 排序（`SidebarDrag`，Services，同 Mac 的 `sidebarFolderItems`、`moveSidebarItem`）：settings.json 的 `sidebarOrder`（字串陣列，照順序、不排序；鍵同 `sidebarExpanded`）；`Sorted`：有在 `sidebarOrder` 的照它，沒有的（新的）排在後面、照名稱。放開時把拖的那個移到目標的前面或後面，整段的順序寫回（值沒變不寫）。資料夾改名（改成已經有的資料夾、合併時拿掉舊的，留那個的位置）、刪除資料夾時 `AppController` 跟著改。主視窗聽 `Settings.Changed` 的 `sidebarOrder` 重畫（樣子的比對加上順序）。
- 鍵盤、輔助使用：Mac 的 VoiceOver 有「往上移」「往下移」的自訂動作，UI Automation 沒有對應的東西，所以資料夾列有焦點時 Alt+↑／Alt+↓ 往上、往下移一格（焦點留在那一列；到頭了不動），無障礙說明（`HelpText`）是「按 Alt+↑、Alt+↓ 可以往上移、往下移」，螢幕閱讀器會念。
- DEBUG（同 Mac）：`importinto <資料夾> <檔案>`（等於從檔案總管把檔案拖到資料夾）；state 的 `sidebarOrder`（「資料夾」那一段實際的順序）、`showImportSheet`（匯入的對話框開著沒）。拖曳只能用真的滑鼠：`uia.sh drag <視窗> <來源> <目標> [top|center|bottom] [停留秒數]`（`mouse_event` 按下、絕對座標的移動（`SetCursorPos` 只搬游標，WinUI 的指標事件收不到）、先慢慢移過拖曳的門檻、分段移到目標、停一下（每 0.3 秒動 1 像素讓 `DragOver` 一直來）、放開；停留時可以 `shot.sh` 截拖曳中的樣子；清單裡沒捲到的項目先捲進畫面，還是沒有位置就不拖，不然會按在桌面的角落）。檔案總管的檔案也是同一個指令：來源寫「視窗標題::檔名」（`ShiyinDrop*::a.srt`），先把檔案總管拉到前面，拾音的側欄要露在外面。`uia.sh focus <視窗> <名稱>` 用 UI Automation 給鍵盤焦點（測 Alt+↑↓、F2），`uia.sh focused <視窗>` 看焦點在哪，`key` 多了 `alt`。
- 測試：`OrganizeTests.SidebarOrderMovesAndFollowsRename`（新的排最後、前面後面、往上往下移到頭了不動、改名換鍵和合併、刪除、拖的會議、標題收不收）、`AppTests.DropOnListHeaderMovesMeetings`。

### 11.37 新增空的資料夾（R104，M§78、D176）

- 資料：Shiyin.Data 的 migration v13（`folders` 表）、`CreateFolder`、`FolderNames`，`SetFolder`、`RenameFolder` 跟著改（fa12d60 跟 Mac 一起做，標準答案的 schema 一致）。
- 側欄的資料夾是資料夾表、會議的資料夾、自動加入條件三者的聯集（`Organizing.Folders(meetings, rules, names)`、`MainState.Folders`；`FolderNames` 跟列表一起讀），沒有會議的是 0 場；會議都移走了資料夾還在，要自己刪除（刪除時資料夾表那一列也拿掉）。正在看的資料夾不見了（刪除、改名）才回到所有會議。「移到資料夾」的選單、新資料夾的同名檢查、拖曳排序都照這個聯集。
- 「資料夾」那一段一直顯示；標題右邊「+」（`SidebarLook.HeaderIcon` 的 `E710`，`ToolTip`、無障礙名稱「新資料夾」；點按鈕不會收合，`SidebarItem` 不管從按鈕來的點擊）打開 §11.35 的對話框（`RenameTarget.NewFolder([])`）：標題「新資料夾」、說明「例如專案名稱或客戶名稱。」、主要按鈕「建立」；名字跟已經有的資料夾一樣時說明「已經有「X」。」、「建立」停用（`Renaming.CanSave` 的 conflict）。建立走 `AppController.CreateFolder`（同名的不建，提示「已建立資料夾「X」」），新的資料夾排在「資料夾」那一段的最後（§11.36 的排序）。沒有任何資料夾時，段落裡一行次要文字「按 + 新增資料夾」（停用的項目）。Windows 沒有選單列（Mac 的「檔案 → 新資料夾…」⇧⌘N 沒有對應）。
- DEBUG（同 Mac）：`foldernew <名稱>`；state 的 `folders`（名稱、場數，同 Mac）。
- 測試：`OrganizeTests.OrganizingHelpers`（資料夾表的名字也列出來、不重複）、`OrganizeTests.RenameRules`（「+」同名不能建）、`AppTests.RenameDialogReadsAndCommits`（「+」建立、提示、同名不建、會議都移走了還在）。

### 11.38 選單的樣子（R105，M§79）

- 用什麼做（評估後）：**平台的 `MenuFlyout` 加輕量的樣式覆寫**（`Ui/MenuLook`），不像 Mac 自己畫面板。Mac 自己畫是因為 macOS 的 NSMenu 換不了樣子（圓角、列高、底色、圖示顏色都固定）；WinUI 的 MenuFlyout 本來就是圓角面板、Segoe Fluent 的細線圖示（`Icon`）、右邊灰色的快捷鍵提示（`KeyboardAcceleratorTextOverride`，範本裡的 `KeyboardAcceleratorTextBlock`）、子選單的「›」（`E974`）、滑過一塊圓角底，子選單開在右邊（滑鼠移過去的延遲照系統的選單延遲），↑↓→←、Enter、Esc、點外面和切到別的 app 就關、UI Automation（`uia.sh rclick` 照樣按得到）、對比主題都由平台處理；差的只是尺寸和顏色，都有主題資源或屬性可以換（`MenuFlyoutPresenterStyle`、項目的 `Resources`、`CornerRadius`、`MinHeight`），不用換 ControlTemplate。自己用 `Popup` 畫的話鍵盤、焦點、無障礙、對比主題、螢幕邊緣、子選單的斜移都要自己做（winui-design 的「自己做元件」要全部做到），沒有必要。
- 樣子（數字照 M§79）：
  - 面板：`MenuFlyoutPresenterStyle`（`MenuLook.Presenter`，照深淺色快取：Style 用過之後不能改）圓角 14、不透明的底（淺色白；深色 #323232：Mac 是 white 0.17＝#2B2B2B，但 Windows 的側欄就是 #2B2B2B，開在側欄上只剩細框分得出來；平台是壓克力）、字色 10% 的細框、內距 1,3（加上每一項平台的外距 4,2，四邊各 5，同 Mac 的 padding 5）、最窄 200。陰影照平台。子選單的面板 WinUI 會套同一個 Style（MenuFlyoutSubItem 把 MenuFlyout 的 MenuFlyoutPresenterStyle 帶給子選單的面板）。
  - 每一項（`MenuFlyoutItem`、`MenuFlyoutSubItem`）：`MinHeight` 36（減掉平台上下各 2 的外距，滑過的底 32；平台用滑鼠打開時約 29）、圓角 8、滑過字色 9% 的底（按下 12%、子選單打開時 9%），鍵盤選到的是平台的焦點框（圓角跟著是 8）。字 14、圖示 16（平台的 Viewbox）照平台。快捷鍵提示、「›」是次要文字的顏色（紅色那一項的快捷鍵也是灰的，同 Mac）。左右的內距照平台（滑鼠打開時 11，範本的 NarrowPadding 動畫寫死的 StaticResource，覆寫不到；Mac 是 9）。
  - 分隔線：字色 10%、上下 4、左右縮進 8（`Padding` 8,4；平台是 -4,1，伸到項目外面）。
  - 刪除、移除這類照 §11.34 的 `Ui.DangerItem`（紅字紅圖示，滑過也是紅的）。
- 右邊的快捷鍵提示（`MenuLook.Hint`）：只是提示、不註冊快捷鍵（ContextFlyout 裡的 KeyboardAccelerator 在選單關著時也會生效，每一列都註冊一次會搶同一個鍵；同 Mac 不註冊的理由）。寫 Windows 的鍵（§11.33 的側欄鍵盤）：重新命名…「F2」（會議、資料夾、人物；會議、人物 Enter 也可以，但 F2 是 Windows 的慣例）、移到垃圾桶／把 N 場會議移到垃圾桶…／永久刪除…／刪除資料夾…／移除這個人…「Delete」。Mac 只標會議的重新命名、移到垃圾桶和人物的重新命名（↩、⌘⌫）；Windows 的資料夾列也有 F2、Delete，一起標。人物頁右上角的「更多」（同一份項目，`PersonPage.MenuItems(sidebar: false)`）不標：焦點不在側欄時 F2、Delete 沒作用。
- 用在哪裡（R105.1）：`RowMore.Button`／`RowMore.Context`（側欄的資料夾、展開的會議、人物，人物頁裡的會議，會議紀錄的每一條）和會議列表的右鍵（`MainWindow.RowMenu`）：打開時（`Opening`）填完內容後 `MenuLook.Apply`，建的時候也先套一次（面板在第一次打開前就建好）。工具列和頁面的「更多」、逐字稿的右鍵、錄音按鈕、顯示方式、設定的選單照舊是平台的樣子（R105.2）。
- 「⋯」打開的位置：`BottomEdgeAlignedLeft`（選單左上角對齊「⋯」的左下，同 Mac；原本 BottomEdgeAlignedRight），放不下時平台會換邊。右鍵照平台開在游標的位置。
- 對比主題：不覆寫（`MenuLook.Apply` 直接回傳），照平台的系統色（§11.3：滑過去是反白的底，自己的灰色會看不見）。
- 驗證：虛擬機 `uia.sh menukeys <視窗> <列> <鍵…> [right|more]`（真的滑鼠右鍵或點列右邊的「⋯」打開，同一個程序接著按鍵：下一個 PowerShell 會搶到焦點、選單被關掉），截圖（深色、淺色、高對比）。

### 11.39 彈窗、確認、就地編輯的共用樣子（R106，M§80）

- 元件在 `Ui/Sheet.cs`（同 Mac 的 `Views/SheetStyle.swift`），從 §11.35 的重新命名對話框抽出來（重新命名的樣子不變）：
  - `Sheet.Header(標題, 關閉, 說明, 右邊的小字)`：大標題（22 號粗體）、標題下面一行灰字說明（`Sheet.Subtitle`，14 號、次要文字、會換行）、標題列右邊的小字（「第 1 組，共 2 組」，13 號次要文字）、右上角 ✕（`SidebarLook.HeaderIcon` 的 `E711`，`ToolTip` 和無障礙名稱「關閉」，同 Mac；§11.35 原本是「取消」）。✕ 不能 Tab：`ContentDialog` 打開時會把焦點給第一個能 Tab 的元件（§11.35 踩過：焦點在 ✕），同 Mac 的 ✕ 沒有焦點，鍵盤用 Esc。
  - `Sheet.Field(TextBox, compact)`：§11.35 的 `RenameBox` 搬過來：字色 4% 的底、25% 的細框、滑過 40%、有焦點 75% 1.5（覆寫 `TextControlBorderBrush*`、`TextControlBorderThemeThickness*`；原本是底下一條 2 的強調色），圓角 10、字 15、內距 12×8。compact（就地編輯）圓角 8、內距 9×5，字照原本（會議內容跟著文字大小）。多行的、唯讀的也一樣。`Sheet.TextField(字, placeholder)` 建一個新的（placeholder 也是無障礙名稱）。
  - `Sheet.Combo(ComboBox)`：選單式的欄位（同 Mac 的 `SheetMenuField`）：同一種框（`ComboBoxBackground*`、`ComboBoxBorderBrush*`、`ComboBoxBorderThemeThickness`），圓角 10、字 15、高 38、撐滿欄寬；有鍵盤焦點時左邊那一小條（範本的 `Pill`，原本強調色）換成字色 75%。下拉的清單照平台。
  - `Sheet.Date(CalendarDatePicker)`：同一種框（`CalendarDatePicker*`），右邊的日曆圖示、打開的月曆照平台（Mac 要自己把沒有框的日期欄位放進框裡，Windows 的 CalendarDatePicker 本來就是一個框）。
  - `Sheet.Label`、`Sheet.Labeled(標籤, 欄位)`：欄位上面的灰色小標籤（13 號、次要文字，間距 6；欄位沒有無障礙名稱時用標籤的字）。原本用控制項的 `Header`（14 號主色字）都拿掉。`Sheet.Pair`：兩個欄位排一列、各一半（同 Mac 的 HStack 兩欄）。`Sheet.Box`：同一種框的一塊（勾選清單、好幾個檔時「依各檔案的檔名或修改日期」）。
  - `Sheet.Pill(字, Kind, compact)`：§11.35 的 `PillButton` 搬過來，多一種刪除類：`Primary` 字色當底、視窗底色的字（淺色黑底白字、深色白底黑字），`Destructive` 紅底白字（#C42B1C，Windows 的 critical 紅，深淺色同一個：`Ui.Danger` 深色模式是淡紅，配白字看不清；白字對比 5.9:1），兩種都是滑過 85%、按下 75%、停用 35%；`Secondary` 字色 6% 的底加 18% 的細框。圓角 10、高 34、最窄 68、左右 18；compact（就地編輯）圓角 8、高 26、最窄 52、左右 12、字 13。`Sheet.DangerText`：次要按鈕紅字（資料夾條件的「移除條件」）。`Sheet.Buttons(左邊, 右邊…)`：按鈕列，左邊一顆（「分享…」「移除條件」）、其他靠右，間距 10。
  - 對比主題：框、按鈕都不覆寫（照平台的系統色；主要、刪除類是 `AccentButtonStyle`），`Sheet.Box` 是一圈文字顏色的細框（§11.3）。
- `SheetDialog`：照這個樣子的 `ContentDialog`（§11.35 的做法搬過來）：內建的標題、按鈕都不用，內容寬 392（Mac 的 sheetChrome 440 減掉 ContentDialog 兩邊的 24）或 432（Mac 480），按鈕區（`CommandSpace`）在 `Opened` 時收起來。`ContentDialogMinHeight` 改 0（平台最小 184，一行說明的確認底下會多一塊空白）。
  - 深淺色：`RequestedTheme` 照主視窗（`Ui.IsDark`）。開著拾音時換了 Windows 的深淺色，ContentDialog 照樣是開 app 時的顏色（2026-11-17 虛擬機：換成深色後對話框是淺色的底、字是照深色給的白字）。對比主題時不設。
  - 焦點：打開後給 `Focus`（輸入框全選，`SelectOnFocus` 是 false 時不選）：排一個低優先順序的工作，350 毫秒後還不在它上面（使用者還沒按鍵）再給一次；而且 `Focus` 的 `TabIndex` 設 0。ContentDialog 打開後自己會把焦點給「第一個」能 Tab 的元件，有時候比排的工作晚（2026-11-17 虛擬機：清空垃圾桶的確認焦點落在「取消」，Enter 變成取消）。
  - 焦點留在對話框裡（`FocusManager.GettingFocus`）：選單裡的項目打開對話框時，選單晚一點關掉、把焦點還給對話框後面的「⋯」（2026-11-17 虛擬機：之後的 Enter、Esc 都送到側欄，對話框關不掉）。焦點要跑到主視窗裡的元件時，原本在對話框裡就留在原地，不然給 `Focus`／`Primary`；下拉選單、月曆在對話框自己的 popup 裡，不管。
  - Enter（ContentDialog 的 `PreviewKeyDown`，往下傳的時候就接住）：焦點不在按鈕（勾選框不算）、選單式的欄位、日期、多行的輸入框上時做 `Submit`；`Primary` 停用時不做（同 Mac 的 `.defaultAction` 停用時按 Return 沒反應）。不能等內容的 `KeyDown`：ContentDialog 自己也收 Enter（沒有內建按鈕時關掉、結果是 None），剛打開、視窗剛拿回前景、焦點還沒進到內容裡時按 Enter 就被它關掉了（2026-11-17 虛擬機：刪除資料夾的確認按 Enter 沒刪）。
  - Esc（內容的 `KeyDown`）、✕：`Escape`，沒給是關掉。`ContentDialog` 自己也會收 Esc（焦點不在內容裡時）：`Closing` 不是自己關的就取消、改做 `Escape`（目前沒有用到；D177 拿掉的可能的定期會議用過：Esc 是「略過」，不是關掉）。
  - 同時只開一個（`Dialogs.Show` 的 Gate，§11.2.1）。開著時 `Dialogs.OpenSheet` 是標題（DEBUG 的 state `sheet`）。
  - 標題列自己排兩欄（不用 `Ui.Bar`：左邊空的那一欄照樣多一段間距，標題會比欄位往右縮 12）。
- 確認（R106.2）：`Dialogs.Confirm(標題, 說明, 確認的字, destructive)` 改成 SheetDialog：標題、說明、✕，右下「取消」（次要）、確認（刪除類紅底，其他主要按鈕），寬 392、間距 22。打開時焦點在確認的按鈕（`Programmatic`：Enter 直接按它；Tab 到「取消」再 Enter 是取消）。**改了**：原本刪除類的預設按鈕是「取消」（不小心按 Enter 不會刪），R106.2 改成 Enter 是確認、Esc 是取消（同 Mac 的 `.defaultAction`）。
  - 刪除類（紅底）：刪除資料夾、移除這個人、移到垃圾桶（原本不是刪除類，同 Mac 改成紅底）、永久刪除、清空垃圾桶。分成兩場不是刪除類（原本是，同 Mac 改成主要按鈕；「分開後沒辦法合併回來」寫在說明）。麥克風權限的「打開設定」也走這裡（主要按鈕）。
  - Windows 的確認本來就是各自 `await`（`MainWindow.ConfirmPurge`、`ConfirmDeleteFolder`…；移到垃圾桶 R160.3 起不確認），不用 Mac 的 `activeConfirmation`（Mac 是 SwiftUI 一個 `.sheet(item:)` 從狀態組出來）；DEBUG 的狀態（`confirmPurge`、`confirmDeleteFolder`…）照舊。
  - 錯誤、錄音的提醒（`Dialogs.Alert`）照舊是系統的對話框（同 Mac 的 `.alert`）；設定視窗、更新、結束拾音的對話框照舊（R106 沒列）。
- 其他彈窗（R106.1、R106.3，同 Mac 的版面）：
  - 匯入（寬 432）：「匯入錄音」（好幾個「匯入 N 個錄音檔」）、檔名（灰字，前面 `E8D6` 的聲音圖示）、標題（一個檔時）、會議日期｜大約幾個人、與會者、範本｜會議語言，「取消」「匯入並開始轉錄」。
  - 匯出（寬 432）：「匯出「X」」、項目｜格式、包含時間點和包含說話者同一列（逐字稿時）、說明（還沒有會議紀錄時琥珀色）；左下「分享…」（次要；原本是 ContentDialog 的第二顆按鈕），右下「取消」「存檔…」。打開時焦點在「存檔…」（欄位都是選單式的，選單有焦點時 Enter 是打開它）。
  - 重新辨識說話者：說明放在標題下面、大約幾個人（寬 220）、灰字的提醒，「取消」「開始」。打開時焦點在「開始」（同匯出）。
  - 拆成兩句（Windows 才有的對話框，Mac 是就地拆）：說明「在文字裡點一下要拆開的地方」、唯讀的文字放進同一種框（有焦點時框變亮，打開時焦點在文字上、不全選）、預覽、後半句是，「取消」「拆開」（沒點在中間時停用）。
  - 編輯會議資訊（R106.3）：標題改「編輯會議資訊」（原本「編輯」）、說明「標題、日期、與會者。」，標題（打開時全選）、會議日期、與會者，「取消」「儲存」。Windows 本來就是對話框（Mac 原本是小視窗）。
  - 用詞修正（寬 432）：說明、錯誤寫法｜正確寫法（打開時錯誤寫法全選）、加進詞彙表、結果（青瓷綠，取代之後才出現），「取消」（取代過後是「完成」）「全部取代」（錯誤寫法空白或跟正確寫法一樣時停用；原本按了沒反應）。
  - 資料夾的自動加入條件（寬 432）：說明、標題包含、這些人都參加（同一種框裡的勾選清單，最高 140）、用這個範本、套用；左下「移除條件」（紅字的次要按鈕，有條件時；原本是第二顆按鈕），右下「取消」「儲存」。
  - 同一個輸入框換到新的容器（D177 拿掉的可能的定期會議，換一組時用過）：先從舊的那一欄拿下來，它還掛在舊的欄裡、`Parent` 卻是 null，要自己記著那一欄；直接放進新的欄 WinUI 丟 0x800F1000（2026-11-17 虛擬機：略過第一組後第二組只剩標題）。
  - 重新命名（§11.35）改用共用的元件（`SheetDialog`、`Sheet.TextField`、`Sheet.Pill`），樣子、行為不變，✕ 的名稱改「關閉」。
- 就地編輯（R106.4）：
  - 逐字稿改句子：同一種框（不是 compact 的框，字照會議內容的文字大小，同 Mac 的 `.sheet`），「取消」「儲存」compact。
  - 說話者改名的小視窗（逐字稿點說話者、會議頁上方的說話者）：標題「說話者名字」18 號粗體、輸入框（`Sheet.TextField`）、「不是他」「合併到…」「復原：…」次要、「儲存」主要（同 Mac 的小視窗用一般大小的按鈕），寬 320。
  - 紀錄的條目、待確認的回答（「是誰？」「正確的是…」「你的回答」）和「全部略過」「收合」「送出」、編輯會議紀錄（每個欄位、標題 18 號粗體、「取消」「完成」）：compact。
  - 提問的輸入列（這場會議、所有會議共用 `AskTab.InputBar`）：同一種框（一般大小）、「提問」主要按鈕。
- 頁面的提示條、空白頁的按鈕照舊（R106.5）。
- DEBUG：`dialogui <export|rediarize|editinfo|replace|split|purge> <會議 id[,…]> [段落 id 或錯誤寫法]`（同 Mac 的 `exportui`、`preview editinfo|replace|rediarize`；確認的其他幾種照舊用 `folderdeleteui`、`personremove`、`confirmemptytrash`、`splitconfirm`，資料夾條件 `editfolderrule`、匯入 `importinto`、重新命名 `renameui`），state 的 `sheet`（開著的對話框的標題，沒開是空字串）。
- 驗證：虛擬機 `uia.sh` 打開每一種、截圖（深色、淺色、高對比），按 Enter／Esc（`uia.sh key`）、✕（`uia.sh click … 關閉`），看 state 的 `sheet` 和對應的狀態；從右鍵選單的項目打開（`uia.sh rclick … <項目>`、`menukeys … 28,0D`）再按 Enter／Esc；開著拾音時換深淺色再打開。

### 11.40 編輯會議：裁切、刪掉一段、分成兩場、合併兩場（R107，M§81、D178～D183）

- **共用的邏輯**跟 Mac 同一套，標準答案比對（§4）：
  - `Shiyin.Core/Model/EditPlan.cs`（片段、`Map`、`Snap`、`MapSentence`、`Source`、`Split`、`Keeping`、`RemapUserNotes`）、`MeetingNotes.MappingTimes`：`util/edit-plan.json`。
  - `Shiyin.Data/AppDatabase.Edits.cs`：migration v15（`meeting_edits`）、`ApplyEdit`、`RestoreEdit`、快照、合併時說話者的對法（人物 → 名字 → 聲紋，門檻是 `VoiceprintThreshold`：Windows 的聲紋模型不同，§9）、搜尋索引重建、30 天：`db/49～61`、`schema.sql`。比對時 `meeting_edits.snapshot` 寫成 `<snapshot>`、`edited_at` 是時間欄位（同 Mac 的 dumpTable）。
  - 快照的 JSON 照 Mac 的 `EditSnapshot`（Codable 的鍵、沒有值的選填欄位不寫、Data 是 base64、斜線跳脫）：同一份資料庫在 Mac、Windows 都能還原對方編輯的會議。
  - 編輯之後的工作（R107.12、M§81.1、§81.3、D282）：`ForgetTranscriptions` 在套用、還原的同一個交易裡清掉這場轉錄工作的 payload，`EditOutcome.ServerJobs`、`RestoreOutcome.ServerJobs` 由 `AppController.RemoveServerJobs` 請伺服器刪掉；還原刪掉快照 `lastJobId` 之後的工作，舊的快照照 `created_at`；轉錄沒成功的錄音在分出去、合併後的那場也記一個（`FailedTranscription`、`RepeatFailure`；套用前的說明看 `HasFailedTranscription`）：`db/77～97`。
- **錄音**（`IAudioEditor`：Windows 是 Platform 的 `MediaFoundationAudioEditor`，測試用 Services 的 `AudioEdit.WavOnly`）：
  - 只有一場、錄音是 WAV：`AudioEdit.ComposeWav` 照位元組接（`fmt ` 區段原樣，`data` 照片段的 `floor(秒 × 取樣率)` 切，格式、聲道、位元數不變，逐個取樣相同；其他區段不帶）。同原本的 WAV 分割（§11.23）。片段超出錄音的部分當成沒有（同 Mac 的 composeWAV）。
  - 其他（m4a、匯入的 mp3、影片，或合併）：Media Foundation 解碼（`MediaFoundationPcmReader`，同 `MediaFoundationDecoder.OpenReader`），`PlanPcmStream` 照片段依序讀：取樣率取高的（NAudio 的 WdlResampler 換）、聲道取多的（最多 2，少的複製過去），沒有錄音、錄音比片段短的地方補安靜，長度一定是每段 `round(長度 × 取樣率)` 的和；壓成 AAC 的 m4a：取樣率不是 44.1／48 kHz 時升到 48 kHz（同壓縮、分割），位元率照來源的平均取 96～192 kbps 最接近的（WAV 的來源算 96）。檔名換成 `<id>.m4a`（D172）。
  - 測試（Mac 上）的 `WavOnly` 合併時寫成 16 位元的 WAV（Media Foundation 只有 Windows 有），其他格式說不支援。
  - 換檔（R107.13、D283、D288；`AppController.EditAudio.cs`、`RecordingFiles.cs`）。被開著的檔案搬不動，app 也可能停在任何一步，所以順序是：先發 `ReleasingAudio`（主視窗停止播放）→ 編輯好的錄音放進 `audio\`（`Stage`）→ 現在的在原地改名移開（`SetAside`）→ 都成功才改資料庫 → 照資料庫現在的樣子把檔案放到對的地方（`SettleAudio`）→ `AudioReplaced`（主視窗重新載入播放器；沒換成也發，播放器剛才放掉了）。
    - 換到一半的檔名是 `<會議 id>.<副檔名>.<記號>.<種類>`，種類：`edited` 編輯好的、`split` 分成兩場時後面那一場的、`editing` 移開的。記號是這次之前、上一次編輯的時間（`edited_at` 的數字，沒編輯過是 `0`）：資料庫現在的跟它不一樣，就是這次已經記進去了。所以每次編輯的 `edited_at` 都要不同（同一秒再編輯往後推一秒，`AppDatabase.Later`）。
    - 放的規則（`RecoverEditedAudio`；啟動時在清垃圾桶之前，每次編輯、還原的前後，永久刪除會議之前）：編輯好的，記進資料庫了就換上去，沒有就不要了；移開的，沒記進資料庫就放回原位，記了的、可能是編輯前那份就收進 `audio\edits\`，確定用不到才刪；`audio\edits\` 裡沒有快照的是還原好了還沒搬回來，搬回去。搬不動、認不出是哪一場的留到下一次。正在套用時不能從別的地方叫（會把剛移開的放回去）。
    - 剛放掉的檔案可能還被系統開著、防毒正在掃：搬、刪遇到 IOException 每 0.2 秒再試、最多 2 秒（同 §11.23）。
    - 編輯好的放不進去、現在的移不開（被別的程式開著）：說「編輯會議失敗：錄音檔正在使用中，等一下再試一次」，資料庫沒有動到。資料庫改好了才放不上去的：「已編輯…」後面接「。錄音檔正在使用中，下次打開拾音時會換好」，因為太長沒轉錄的（R174.3）這次不自己轉（還沒有檔案可以轉），換好之後按「開始轉錄」。
    - 還沒放好的那場（`AudioUnsettled`）：不能再編輯、還原；雲端紀錄不傳，別台的內容、錄音也先不換（§11.72）。之後放好了標成要上傳（`MarkAudioChanged`）：先傳過的那次用的是舊的錄音。
    - 上一次沒做成、編輯好的（`.edited`、`.split`）還刪不掉時（防毒、備份正開著），那場先不能編輯、還原（`HasDiscarded`，同樣說「錄音檔正在使用中，等一下再試一次」）：檔名的記號是「這次編輯之前的」，再編輯一次之後資料庫的記號變了，它會被當成這次分出去的，放開後蓋掉更早分出去那場的錄音。測試 `LeftoverOfAFailedSplitIsNotTakenForThisEdit`（6.4.2 發版前的審查找到的）。
    - 分出去的那場還在等錄音時，原本那場先不永久刪除（`HoldsSplitAudio`；手動刪的說「錄音檔正在使用中，等一下再試一次」，垃圾桶到期的下次啟動再刪，別台刪掉的下一輪同步再刪）：照它的編輯紀錄才認得出那份錄音是誰的，刪了的話下次就被當成用不到的清掉。兩場一起刪的不用等。
    - 編輯前的那份（`IsOriginal`）不刪：第一次編輯移開的一定是；之後的看紀錄記的那份在不在（6.4.0 以前先改資料庫再搬，搬不動時原始錄音還在原位；啟動時先收進 `audio\edits\`，`CollectOriginals`）。之後重新轉錄壓縮過、副檔名跟紀錄記的不同，先用 `SetEditAudio` 改紀錄和快照再收（`KeepAs`）。雲端換上別台的錄音時（`Retire`）也照這個判斷。
    - 讀錄音檔、會開很久的（雲端紀錄上傳：m4a 傳的就是原檔，長的要好幾分鐘）用 `LocalFiles.OpenShared`（`FileShare.Read | FileShare.Delete`；`File.OpenRead` 不讓別人改名）：照樣編輯得了，那場傳完還是要上傳，下一輪傳新的。
    - 合併時複製參考文件的原始檔（`documents\<新 id>\<檔名>`）。
  - 還原：先找編輯前的錄音（`OriginalAudio`：`audio\edits\`；不在時看 `audio\` 裡的是不是，檔名跟編輯後的不同、或長度是編輯前的），找不到就說「還原失敗：找不到編輯前的錄音」、不還原，現在也沒有錄音檔的照樣還原逐字稿；編輯前的還移在一邊、收不進去（被別的程式開著）時說正在使用中。現在的錄音一樣先移開才改資料庫，編輯前的搬回來之後才刪；要放回去的位置還有別的檔（編輯過的 wav 壓縮成 m4a 之後沒刪掉）也先移開，不靠長度分辨（剪掉的不到一兩秒、會議沒有記長度時分不出來，會配到剪過的）。編輯後加進來的參考文件連檔案刪掉。
  - 30 天：`AppController.PurgeExpiredEdits`，啟動時（清垃圾桶之後）和永久刪除會議之後跑：最後編輯超過 30 天的刪掉快照和錄音（錄音刪不掉時快照也留著，下次再刪）；還沒放好的、編輯前的這份是那場（或分出去的那場）唯一的錄音時留著（`OnlyRecording`）。`audio\edits\` 裡沒人用的檔一起刪（會議永久刪除了的；會議還在的不刪）。
  - 驗證（2026-12-25 虛擬機，真的把檔案開著、真的把程式關掉）：錄音被開著時編輯、分成兩場、還原都說原因、什麼都沒改，放掉之後都做得成；編輯好的搬不上去時提示下次會換好、那場不能再編輯，重開就換好、還原得回來；分成兩場做到一半在四個時間點關掉程式，重開後不是原本的樣子就是兩場都對。
- **擋下來、訊息、排重新整理**同 M§81.5（`AppController.EditProblem`、`ApplyingEdit`；排哪幾場看 `EditOutcome.Resummarize`）：正在錄音、有排隊或進行中的工作（`HasActiveJobs` 或 `RunningJob`）、在垃圾桶裡、另一場正在套用時說原因；會議不見了不說。正在套用的那場也不能重新轉錄、重新整理（`ReadyForAction`，同 Mac）：會用舊的錄音跑完，把編輯後的逐字稿蓋回去。
- **編輯畫面是主視窗上的覆蓋層**（`Views/MeetingEditView.cs`、`Views/EditTimeline.cs`），不是 ContentDialog，也不是另一個視窗：
  - ContentDialog 同時只能開一個（§11.2.1），編輯畫面裡還要開套用、放棄的確認和選會議的彈窗；ContentDialog 開在覆蓋層上面，照常用 `Dialogs.Confirm`、`SheetDialog`。
  - 另一個視窗：WinUI 3 沒有附屬在主視窗上的模態視窗（`OverlappedPresenter.IsModal` 要自己用 Win32 設擁有者），主視窗還能點，會有 D183 說的衝突（同一場會議在主視窗被改名、移到垃圾桶、開始整理）；深淺色、文字大小、截圖都要另外處理。覆蓋層跟 Mac 的 sheet 一樣：蓋住整個主視窗，這段時間這場會議不會有其他操作。
  - 做法：`MainWindow` 的內容改成外層 Grid（原本的 root ＋ `editorLayer`）。覆蓋層是半透明的黑（淺色 35%、深色 55%），吃掉滑鼠；中間的卡片圓角 12、內距 24、細框和 `ThemeShadow`，淺色白、深色 #2B2B2B，大小跟著視窗（寬 720～1100、高 520～900，上下留 24、左右 48，視窗小的時候留 16 的邊）。卡片裡是一個 `ScrollViewer`（`MeetingEditView.Host`）：卡片夠高時跟沒有捲動一樣（內容的高度＝卡片），太矮時內容撐到逐字稿至少留 112、整張卡片上下捲，「取消」「套用…」不會被切掉（150% 縮放的 1080p 筆電視窗內容只有 640 左右高；2026-11-17 虛擬機 150%：逐字稿剩 0、下面的按鈕被切掉一半）。內容的高度在 `LayoutUpdated` 算（逐字稿以外每一列的 `DesiredSize` 加上 112，值變了才設），逐字稿照樣虛擬化。對比主題時卡片一圈字的顏色的框（12% 的灰框在變暗的主視窗上看不出邊）。`TabFocusNavigation = Cycle`：Tab 不會跑到後面的主視窗。開著時主視窗的快捷鍵（`root.KeyboardAccelerators`：Ctrl+Delete、Ctrl+R…）停用；root 的空白鍵播放、文字大小的按鍵在 root 底下，覆蓋層收不到，不用另外擋。打開時停止主視窗的播放、存好逐字稿的草稿，焦點給時間軸。
  - **開著時不重建會議頁**：`MainWindow.Refresh` 照樣更新側欄，右邊的會議頁先不重建（`detailStale`），關掉時補一次。覆蓋層底下重建的分頁列（`SelectorBar`：紀錄／逐字稿／提問、原文／精簡）會畫到覆蓋層上面、跟著每次重建跳來跳去（2026-11-17 虛擬機：下載模型時每個進度都 `MarkDirty` → 重讀會議 → 重建會議頁，使用者看到分頁列在時間軸上閃；拿掉卡片的 `ThemeShadow`、`Translation` 照樣會，不是陰影造成的）。文字大小改了也是關掉時才重建。
  - 開著時換深淺色、對比主題：用同一份編輯狀態（`MeetingEditor`：把手、刪掉的段落、選取、切點、合併、縮放、讀好的波形、選了的句子）重建畫面（`MeetingEditView.Rebuilt`），焦點給時間軸。畫面的顏色是建的時候決定的（平台的按鈕、`Sheet.Pill` 在對比主題另有一套），只重畫時間軸的話說明文字、按鈕會留在舊的顏色。讀到一半的波形由新的畫面接手（`peaksCancel` 共用）。
  - 排法同 Mac：標題「編輯會議」＋灰字（「標題・原本 58:10」，合併時加「（合併「X」00:59）」）、✕；時間軸；播放列（試聽、播放頭的時間、說明、說話者的圖例最多 4 位、縮放）；動作列（`Sheet.Pill` compact：設成開頭、設成結尾、刪掉選取的範圍、在這裡分成兩場／拿掉切點、合併另一場…／取消合併、合併時多「對調先後」（M§81.4、R107.11：`MeetingEditor.SwapMergeOrder`，同 Mac 的 `swapMergeOrder`；DEBUG 的 `editorstate swap`），放不下時換行）；逐字稿；摘要和「取消」「套用…」。
- **時間軸**（`EditTimeline`）：`ScrollViewer`（只有左右）裡一條 Canvas。上面一列標籤（開頭、結尾青瓷綠，切點琥珀色；合併時多一行每一場的名字），中間 132 高的軌道，下面刻度（間隔至少 70 點一格）。
  - 軌道由下往上：議題帶、波形、標記重點的菱形、裁掉的兩端（變暗）、刪掉的段落（變暗、斜線、虛線邊）、選取（藍色，淺色 #007AFF、深色 #0A84FF：把手是青瓷綠）、合併的分隔線、切點（琥珀色虛線）；再上面一層是按得到的東西：刪掉的段落中間的「刪掉 03:35・恢復」（窄的時候「↶ 恢復」或只有圖示）、切點的剪刀（按一下拿掉）、選取的長度、開頭和結尾的把手、播放頭。
  - 波形依說話者著色：每 3 點一條，同一個說話者、留不留同一組的長條放在一個 `Path`（`GeometryGroup`），只畫看得到的那一段前後各多一個畫面（2 小時的會議放大 40 倍有幾萬點寬，全部畫成元件太慢），捲動超出時再畫。峰值：`IAudioDecoder` 讀成 16 kHz 單聲道，每 0.05 秒一個（Mac 讀 8 kHz），背景讀，讀好前顯示「正在讀取錄音…」和句子的色塊。
  - 把手、播放頭在一層不重建的 Canvas 裡只搬位置（拖曳中重畫時拿下來再放回去，滑鼠的捕捉和焦點會不見）。其他東西（把手、刪掉的段落、選取、切點、縮放、合併）變了才整個重畫，試聽中每 0.05 秒只搬播放頭。
  - 把手、時間軸的表面是 `Adjustable`（`ContentControl` 加自己的 AutomationPeer，UI Automation 是 Slider 類型，名稱「開頭」「結尾」「播放位置」）：RangeValue 是秒數（UIA 的 SetValue 也能調，虛擬機驗證用），Value 是時間的字「00:12」（朗讀程式唸這個，不然唸「12.4」這種秒數；SetValue 吃「01:30」或秒數），說明（HelpText）是「00:12，剩下 02:15」「00:30／03:00」。唸出來的字變了才發 `PropertyChanged`（Value、RangeValue），按 ← → 時朗讀程式唸新的時間。刪掉的段落的按鈕名稱「刪掉的段落 12:00 到 18:50，按一下恢復」，切點的剪刀「切點 02:00，按一下拿掉」。把手的游標是左右箭頭，兩邊各多 4 點也抓得到。
  - 焦點：時間軸的表面拿到焦點時外面一圈框（另一層，不佔位置、不重畫）：用鍵盤（Tab 進來、按了 ← →）是 2 點字的顏色，滑鼠點、打開時程式給的焦點是 1 點淡灰（滑鼠用的人不用一直看到粗框；原本一律 1 點 35% 的灰，鍵盤用的人看不太出來）。把手拿到焦點時外框從 1 點 30% 的黑變成 2 點字的顏色。
  - 對比主題（2026-11-17 虛擬機「水生」「沙漠」巡檢，§11.3）：時間軸是視窗底色加一圈字的顏色的框；裁掉、刪掉的地方不蓋半透明的一層（系統色疊出來的就不是系統色），那裡的波形、議題、標記改用停用的字的顏色，刪掉的段落是停用的字的斜線、字的顏色的虛線邊；議題帶沒有底色、一圈框；選取沒有底色、2 點反白顏色的框，「選取 00:15」是反白的底配反白的字；把手是反白的顏色、握把是反白的字、焦點時外框字的顏色；剪刀的圓是字的顏色、圖示是視窗底色；「恢復」照平台的按鈕（原本自己的白底配上對比主題的白字，看不到字）；合併時每場的名字是 `Ui.Tinted` 的框；試聽鈕照平台的按鈕（有框）。
  - 滑鼠：在波形上拖曳（超過 4 點）選一段，點一下移播放頭、逐字稿捲到那一句；把手拖曳。縮放：播放列的放大鏡和滑桿（1～40 倍，對數），在時間軸上按住 Ctrl 滾滾輪（以游標為中心；Mac 是觸控板捏合，Windows 的精確式觸控板捏合也是送 Ctrl＋滾輪）；不用 Ctrl＋、Ctrl－（整個 app 的文字大小）。縮放後播放頭留在畫面中間，試聽中、放大時播放頭跟著捲。
- **鍵盤**（R107.9）：焦點在時間軸上 ← → 移播放頭 1 秒（Shift 10 秒）、Delete／Backspace 刪掉選取的範圍；把手上 ← → 0.1 秒（Shift 1 秒）。整個編輯畫面（`PreviewKeyDown`）：空白鍵試聽、Enter 套用、Esc 取消，焦點在按鈕上時空白鍵、Enter 照按鈕自己的（Esc 照樣是取消），在輸入框時不攔。逐字稿選了句子時 Delete 刪掉那幾句（都刪掉了就恢復；Windows 才有，清單選好幾項按 Delete 是 Windows 的習慣）。
- **逐字稿**：`ListView`（虛擬化，同 §11.2 的寫法），`SelectionMode = Extended`：Ctrl、Shift 點選是 Windows 的多選（Mac 是 ⌘、⇧），點一下（沒按 Ctrl、Shift）從那句播放。每一列：時間（青瓷綠）、說話者（顏色點、名字）、文字（最多兩行；刪掉、裁掉的變灰、刪除線），滑過或選到的那列右邊一顆 compact 按鈕（刪掉／恢復／從這句開始／到這句結束），播放到的那句淡淡的底，試聽中跟著捲。右鍵（打開時才建，對象是選取的那幾句，同 Mac）：從這裡播放、刪掉這句／這 N 句、恢復這句／這 N 句、從這句開始（設成開頭）、到這句結束（設成結尾）、從這句分成兩場。列的無障礙名稱是時間、說話者、文字，刪掉的加「（刪掉）」。說明改寫「按住 Ctrl、Shift 選好幾句」（Windows 才有的字串）。列的範本（`DataTemplate` 的 `ContentControl`）`IsTabStop=False`：不然 Tab 在列和下一個按鈕中間多停一個看不到、沒有名字的地方（UI Automation 只讀到視窗的 InputSite；主視窗逐字稿分頁的範本同樣改掉）。刪掉句子後（按鈕、右鍵、Delete）編輯狀態清掉選取（同 Mac），清單的選取也一起拿掉，不然看起來還選著、再按 Delete 沒反應。對比主題：列裡的字跟著列的前景色（`Ui.FollowForeground`，選到的列是反白的底配反白的字；原本青瓷綠的時間在反白的底上看不見），說話者的點不畫（都是字的顏色），播放到的那句是一圈反白顏色的框。動作列「設成開頭」「設成結尾」的直線用 `PathIcon`，跟著按鈕的字色（停用、對比主題）。
- **試聽**（`EditPreview`、Platform 的 `EditPreviewSource`）：Mac 用 AVMutableComposition 把片段接成一條；Windows 用 `MediaStreamSource`（同 `MixedAudioSource`）＋`PlanPcmStream` 依序讀片段，交給 `MediaPlayer`。混成單聲道、取樣率取高的（最高 48 kHz）、每次 0.1 秒 16 位元 PCM；時間是新時間軸上的秒數，0.05 秒一次照 `EditPlan.Source` 換回時間軸的播放頭。播放頭在刪掉、裁掉的地方時從下一個留下的地方開始（`PreviewStart`，同 Mac）。改了把手、刪掉的段落、切點、合併時先停止；移播放頭時從新的位置接著播。沒有可以出聲的裝置時不播、也不交給 `MediaPlayer`（同 `Player`，§2：交過去要停幾秒才知道播不出來）。DEBUG 的 `--set debugMutePreview=YES` 不出聲、不用 `MediaPlayer`，照真的時間走（虛擬機沒有音效裝置，`MediaPlayer` 不會前進；同 Mac 的 `-debugMutePreview`）。
- **合併另一場**（`Dialogs.MergePicker`，`SheetDialog` 寬 472＝Mac 的 520 減兩邊）：標題、說明、搜尋欄位（打開時焦點在這裡）、`ListView`（高 300）分「前後三天」「更早或更晚」兩段（段落標題是停用的項目），每一場是標題、「日期・長度・資料夾」，選到的那場右邊打勾，會議語言不同時多一行琥珀色的「兩場的會議語言不同，合併後照這場的語言整理」；「取消」「合併」（沒選時停用），Enter、雙擊也是合併。選了之後時間軸接上另一場（同 Mac：這場的裁切變成刪掉的段落、把手在整條的兩端），「取消合併」回到只有這場。
- **確認**：`Dialogs.Confirm` 的說明是「・」開頭的好幾行時畫成條列（點一欄、文字一欄，換行對齊在點的後面，同 Mac 的 ConfirmSheet）。套用（「套用這些改動？」，主要按鈕「套用」）、放棄（「放棄這些改動？」，紅底「放棄」）、還原（「還原成編輯前的樣子？」，主要按鈕「還原」）。
- **入口**（R107.1）：會議列表的右鍵和「⋯」（`MainWindow.EditMenuItems`）：「重新命名…」下面「編輯會議…」（剪刀），編輯過的會議再多「還原成編輯前的樣子…」，右邊灰字「還有 N 天」（`MenuLook.Hint`）。會議頁的「更多」：「重新處理」下面同樣兩項。**跟 Mac 不同**：Mac 工具列的選單建立一次就不更新，所以「還原」一直在、沒編輯過時按了說明；Windows 的「更多」每次打開時重建（`Opening`），沒編輯過的不列「還原」（同設計稿）。
- **會議頁上方**：`ApplyingEdit` 是這場時狀態列是轉圈和「正在套用編輯…」（`StatusKey` 加這個狀態，換成別的時才重建）。
- **DEBUG 控制通道**（同 Mac 的名稱，§15.3）：`editmeeting <會議 id> keep=<開始>-<結束>[,…] [split=<秒>] [merge=<會議 id>[:<開始>-<結束>,…]]`（不經過畫面和確認）、`restoreedit <會議 id>`、`confirmrestoreedit <會議 id>`（打開還原的確認）、`editage <會議 id> <天數>`（把最後編輯的時間改早，接著清一次過期的）、`openedit <會議 id>`、`editorstate start= end= del= sel= cut= playhead= zoom= merge= lines= play apply cancel`（直接改打開的編輯畫面；`apply`、`cancel` 等於按「套用…」「取消」，會打開確認）。`state` 加 `applyingEdit`、`editingMeeting`、`editor`（把手、刪掉的段落、選取、切點、片段、試聽的時間、波形讀好了沒）、`meetingEdit`（選取中的會議的快照：錄音、剩幾天、分出去、合併進來的會議）、`mergePickerOpen`、`confirmRestoreEdit`。
- 驗證：Mac 上 `dotnet test`（標準答案；`MeetingEditTests` 的裁切加刪段、合併、裁切加分成兩場的套用和還原逐欄比對、錄音逐個取樣比對、30 天清除、擋下來、`PlanPcmStream` 的換取樣率和補安靜、編輯畫面的狀態和說明文字）；虛擬機用控制通道、UI Automation、真的滑鼠和鍵盤（`uia.sh`）操作，截圖淺色、深色、英文。`uia.ps1` 多了 `dragat <視窗> <名稱> <橫向的位置 0～1> <往右幾個像素> [ctrl|shift]`（真的滑鼠在元件裡按下、橫著拖、放開；0 是點一下：拖把手、在波形上選一段、點波形移播放頭）、`range <視窗> <名稱> [值]`（讀、設 RangeValue）、`key` 的 `shift`。2026-11-17 輔助使用巡檢：150%（桌面 1352×908，主視窗最小時的卡片）、對比主題「水生」「沙漠」、只用鍵盤（Tab 一圈、空白鍵、← →、Shift、Delete、Enter、Esc，逐字稿 ↓、Shift+↓、Delete）、UI Automation 的名稱、值和說明；開著時換對比主題、深淺色；下載模型時打開編輯畫面、試聽、拖曳選取，連拍確認分頁列不會跑到上面。
- 跟 Mac 不同、還沒在真的 Windows 電腦上確認的：試聽真的出聲音時跳過刪掉的段落聽起來對不對（虛擬機沒有音效裝置，用 `debugMutePreview` 的時鐘驗播放頭）；精確式觸控板的捏合（虛擬機只送得出 Ctrl＋滾輪）；朗讀程式真的唸出把手、播放位置（UI Automation 讀得到名稱、時間、說明，但虛擬機裡用 UIAutomationClient 聽不到 PropertyChanged，連平台的 Slider 也聽不到，按 ← → 時唸不唸新的時間要真的開朗讀程式聽）；分頁列畫到覆蓋層上面在真的顯示卡上會不會發生（虛擬機是軟體繪圖；不重建會議頁之後兩邊都不會再觸發）。時間軸的縮放滑桿唸的是對數的值（平台的 Slider），沒改。

### 11.41 設定：左邊導覽八項（R108.7、R181.7，M§82、M§150.6、D184）

- **版面**：`NavigationView`（`PaneDisplayMode = Left`，拿掉收合鈕、上一頁、內建的「設定」，`OpenPaneLength` 248），八項分三組，組和組之間 `NavigationViewItemSeparator`（Mac 是組和組之間空一點）。右邊：上面是那一頁的名稱（24 號粗體，不跟著捲，同 Windows 設定），下面捲動的內容（左右 28 的邊，靠上：只有一張卡片的頁面不會被拉到視窗底）。代號、順序、分組、名稱、搜尋的關鍵字在 `Shiyin.Services/SettingsPages.cs`（測試讀 Mac 的 `SettingsView.swift` 比對代號和分組）。
- **每一頁**（只有一段的頁面不放段落標題，同 Mac）：

| 頁（代號） | 內容 |
|---|---|
| 整理工具（provider） | 選哪一個、API key、模型、轉錄完成後自動整理 |
| 範本（templates） | 範本 |
| 錄音（recording） | 錄音來源、麥克風、提醒與快捷鍵 |
| 轉錄（transcription） | 正式轉錄、即時逐字稿、語言、說話者（記住聲音、我的聲音、認識的人） |
| 模型與空間（models） | 模型清單（含顯示卡加速的元件）、從網址匯入（用過才有）、儲存空間 |
| 一般（general） | 顯示（介面語言、文字大小、分享畫面時藏起）、更新（目前版本、檢查更新、關於拾音）、疑難排解（重新顯示首次使用引導、重建搜尋索引、回報問題…）、匿名使用統計 |
| AI 工具（ai）、帳號（enterprise） | 讓 AI 工具讀取會議；拾音雲端、公司的伺服器 |

- **圖示**：Segoe Fluent Icons 的字（整理工具 E8BD Message、範本 E8A5 Document、錄音 E720 Microphone、轉錄 E9D9 Diagnostic、模型與空間 EDA2 HardDrive、一般 E713 Setting、AI 工具 EA86 Puzzle、帳號 E77B Contact），上 Mac 那一項的顏色，**沒有底色方塊**：Windows 11 的設定是彩色的圖示加文字，WinUI 的 `NavigationViewItem` 本來也是一個圖示加文字；Mac 的彩色方塊是 macOS 系統設定的樣子。淺色調深、深色調亮，在導覽的底色上對比 3.8:1 以上（Mac 的橘、青、綠直接放在淺色底上不到 3:1）。對比主題時不上色，跟著項目的文字顏色。開著設定時換深淺色、對比主題：圖示重新上色、這一頁重畫（原本設定開著時換主題，自己的顏色要重開視窗才換）。
- **底色**：導覽是主視窗側欄的顏色（`Ui.SidebarBackground`，淺色 #F7F7F7、深色 #2B2B2B），右邊是 NavigationView 自己的內容層（左上角圓角、細框），卡片照舊。
- **搜尋**（R108.4）：`NavigationView.AutoSuggestBox`（導覽上方，無障礙名稱「搜尋設定」，沒有建議清單）。打字時只留名稱或關鍵字對得上的項目（`SettingsPages.Find`，不分大小寫），分隔線只留在兩組看得到的項目中間；只剩一項時直接選它；Enter 選第一項。關鍵字同 Mac，只列 Windows 有的項目：Mac 才有的系統錄音權限、說話者辨識的模型、環境檢查不列；Windows 才有的介面語言、顯示卡加速、回報問題、關於拾音加上。選到的那一項被篩掉、再出現時，NavigationView 的選取條不見了（2026-11-17 虛擬機），排好之後重新選一次。
- **鍵盤**：導覽 `SelectionFollowsFocus`：↑ ↓ 換頁（同 Windows 設定、Mac 的側欄；預設只移焦點，要再按 Enter 或空白鍵）。打開設定時焦點在搜尋框，Tab 到選到的那一項、再 Tab 到那一頁的內容。打開時、從別的地方指定頁面時，導覽捲到看得到選到的那一項（`StartBringIntoView`：150% 縮放、視窗矮的時候最下面那一項在捲動範圍外）。導覽每一項的 UI Automation 名稱是頁名。
- **對比主題**（2026-11-17「水生」「沙漠」十一頁巡檢）：範本清單選到的那一列「預設」跟著列的前景色（`Ui.FollowForeground`；次要文字的顏色在反白的底上看不見），其他照 §11.3。
- **重畫**（`Show`）：同一頁重畫（按了頁裡的按鈕、模型下載好了、登入狀態、換深淺色）只換內容，停在原來的捲動位置、焦點給新的同一顆（`RepaintFocus`，§11.91）；換頁才是新的、從最上面開始。6.6.2 以前按了頁裡的按鈕會跳回最上面、游標跑到「搜尋設定」（2026-12-30 虛擬機）。
- **打字的欄位不整頁重畫**：「OpenAI 相容 API」的網址、模型邊打邊存，跟著變的（還沒準備好的原因、API key 的提醒、模型的「選擇」、送到哪裡的說明、上次測試的結果）就地改。原本離開網址那一格才存、整頁重畫：剛點的那一格、那顆按鈕被拆掉，貼上的 key 進到「搜尋設定」、Tab 出不了網址那一格。離開才就地改也不行：上面的紅字收起來，正在按的「測試整理工具」往上跳，那一下沒按到。「網址要以 http:// 或 https:// 開頭」離開那一格才說（還在打的不算錯），改對了馬上收起來。
- 驗證（2026-12-30，虛擬機，真的滑鼠、按鍵）：打完網址點「API key」、按 Tab，字都進到 API key；填完模型直接點「測試整理工具」，第一下就有反應；範本頁捲到下面按「新增自訂段落」停在原位、直接打新的名稱；錄音來源用 ↑↓ 換、範本清單用 ↑↓ 換，焦點都在原來的地方；設定在背景時換深淺色，前面的視窗沒有換。
- **記住頁面**（R108.5）：`settings.json` 的 `settingsPage`（鍵、值同 Mac 的 UserDefaults），換頁就記（值變了才寫）；併掉的那幾頁的代號開到併進去的那一頁（R181.7，`SettingsPages.Resolve`）；其他不認得的是整理工具。
- **視窗**：900×660（Mac 820×620），最小 720×500（同 Mac）、可以拉大。比 Mac 大：字 14（Mac 13），同樣的內容要比較高；導覽 248 比 Mac 的側欄 220 寬（上面有搜尋框）。每一項的排法見 §11.101。最小的時候範本的編輯欄很窄（範本清單固定 200 寬），照樣能用。
- **跟 Mac 不同的地方**：
  - 一般多了介面語言（D57）、回報問題…、關於拾音（Windows 沒有選單列）；沒有環境檢查、更新網址（Windows 本來就沒有）。錄音多了「麥克風權限設定」（R181.11）。模型與空間沒有「第二版留下的檔案」。
  - 從別的地方打開設定時指定頁面（`App.ShowSettings(頁面)`）：會議頁的「設定整理工具」「打開設定」打開整理工具（公司的伺服器沒登入時打開企業伺服器，`SummarizerProblem.SettingsPage`）；企業伺服器的加入連結、瀏覽器登入完回來打開企業伺服器（原本是進階）。設定會記住上次的頁面，不指定的話會停在別頁。Mac 的 `openSettings()` 不能指定頁面，目前停在上次那頁。
  - 說明文字、使用說明裡的舊頁名（「設定 → 錄音與轉錄」「進階 → 企業伺服器」）照 R108.6 不改，同 Mac。
- **DEBUG**：`open settings [頁面]`（代號、0～7、以前的 `speakers`／`names`／`status`／`advanced`／`storage` 當別名；沒給頁面時停在上次那頁）、`closewindow settings`、`settingssearch [文字]`（等於在搜尋框打字，沒給文字是清掉；回傳留下的頁面）；state 的 `settingsPage`（開著時目前的頁面）、`settingsSearch`、`settingsVisible`（導覽看得到的頁面）、`settingsPageStored`（settings.json 記住的）。
- 驗證：Mac 上 `dotnet test`（`SettingsPagesTests`：代號和分組同 Mac、搜尋「麥克風」「API key」「快捷鍵」各只剩一頁、英文的名稱和搜尋、關鍵字都是設定視窗裡的字、舊頁名、記住的頁面寫進 settings.json）；虛擬機用 UI Automation 和真的滑鼠點導覽換頁、`uia.sh set 設定 '搜尋設定#1' <字>` 搜尋（同名的「搜尋設定」有三個元件，`#1` 是輸入框）、`uia.sh close` 關掉再按主視窗的齒輪、重開 app 停在上次那頁，`snapwin.ps1 place` 拉大、縮到比最小還小，淺色、深色、英文截圖。2026-11-17 輔助使用巡檢：150%、對比主題「水生」（十一頁）「沙漠」、只用鍵盤（搜尋框 Tab 到導覽、↑ ↓ 換頁、Tab 進內容、搜尋「轉錄」按 Enter 選第一項）、導覽的 UI Automation 名稱；停在「檢查與更新」關掉重開，頁面不會被 ↑ ↓ 換頁改掉、導覽捲到那一項。

### 11.42 會議中的畫面：截圖、照片對到時間點（R109.12，M§83、D186～D190、D173）

**Core 之外都還沒做**：Windows 不能截圖、貼上、回看，也不把圖片送去整理；下面是要做時的設計。使用說明不寫這個功能（2026-12-22 拿掉寫了卻沒有的「截圖」和 Ctrl+Shift+S）。

- **Core**（跟 Mac 逐字相同，標準答案比對）：migration `v16` 的 SQL 照抄（`MigrationSql.V16`）；`MeetingDocument.At`、`MeetingDetail.Screens`；提示詞的畫面區塊、長度、系統提示詞的規則、提問的規則（M§83.5）；匯出的 md、HTML（M§83.6）；`EditPlan` 的 `at`（M§83.7）；MCP 的 `get_transcript`、`get_meeting_notes`；封包的 `documents.json` 的 `at`。標準答案用 Mac 產生的 `*-screens`、`util/edit-plan.json`、`mcp/calls.json`、`export/`。
- **截圖**（Platform 的 `ScreenShot.cs`，D173）：`Windows.Graphics.Capture`。游標所在的螢幕（`GetCursorPos` → `MonitorFromPoint`）→ `IGraphicsCaptureItemInterop.CreateForMonitor` → `Direct3D11CaptureFramePool.CreateFreeThreaded` 取第一個畫面 → `SoftwareBitmap` → JPEG（`BitmapEncoder`，長邊最多 2560、品質 0.85）。`IsCursorCaptureEnabled = false`、`IsBorderRequired = false`（Windows 11 不閃黃框）。拾音自己的視窗：錄音島本來就是 `WDA_EXCLUDEFROMCAPTURE`；截圖前把其他開著的視窗也設成排除，截完照 R77 的設定改回來。沒有權限詢問（Windows 不需要）。`GraphicsCaptureSession.IsSupported()` 是 false 時改用 GDI 的 `BitBlt`（排除的視窗一樣不會進去）。
- **入口**：`RegisterHotKey` 第 3 組 Ctrl+Alt+Shift+S（只在錄音中註冊，`MOD_NOREPEAT`；被佔走時設定頁寫原因，同 §12）、設定 `screenshotHotKey`（併進「全域快捷鍵」那個開關，R181.4）；錄音島展開的「截圖」；錄音畫面的「截圖」和 Ctrl+Shift+S。回饋：提示音、錄音島展開 1.5 秒顯示縮圖和「已截圖 12:34」。
- **貼上、拖進來**：`Clipboard.GetContent()` 的 `StandardDataFormats.Bitmap` 或 `StorageItems` 裡的圖片檔；「我的筆記」的 `TextBox` 攔 `Paste`：剪貼簿沒有文字、有圖片時加畫面（`e.Handled = true`），有文字照舊。拖進錄音畫面的 `DragOver`／`Drop` 收圖片；拖進主視窗其他地方照舊是參考文件（§11.8）。
- **讀字**：`WindowsOcr`（§11.8 的語言順序），在背景做，完成後更新 `pages`、搜尋索引。heic 用 `BitmapDecoder` 讀（要裝 HEIF 延伸模組；讀不了時說「這台電腦讀不了 HEIC，請先轉成 JPEG 或 PNG」）。
- **回看**：逐字稿的 `ScreenRow`（縮圖寬 200、時間、第一行字），點了用預覽的 `ContentDialog`（大圖、← → 換張、Esc 關；同時只能一個對話框，先收起舊的）、跳播；時間軸的小圖示；右鍵、「⋯」（`FillRowMenu` 同一種選單）、鍵盤（Enter 放大、Delete 刪除、Ctrl+C 複製圖片）；「用預設程式打開」走 `ShellExecute`；改時間用共用的彈窗（§11.39）。
- **整理送圖片**：C# 的各家整理工具多 `images` 參數，請求跟 Mac 的 `mac-requests.jsonl` 比對（Claude Code 的 `stream-json` 走 stdin、`ArgumentList`；Codex 的 `--image`；Anthropic、OpenAI、Gemini 的 JSON；OpenAI 相容 API 看 `compatibleSendsImages`）。
- **匯出**：md 旁邊的圖片資料夾同 Mac；PDF 用同一份 HTML（`data:` 圖片）給 WebView2；`DocxWriter` 的 `img` 轉成 `ImagePart` 和 `w:drawing`（寬度最多版面寬，等比例）。
- **DEBUG 控制通道**：`screenadd <檔案> [秒數]`、`screenshot`、`screenmove <id> <秒數>`、`screendelete <id>`；`--set debugFakeScreenshot=<png>`；`state` 多 `screens`。
- **驗證**：`dotnet test`（標準答案、`ScreenTests` 用假的截圖和假的剪貼簿）；虛擬機用控制通道和 UI Automation 走一遍錄音中截圖、貼上、回看、刪除、改時間、匯出打開看。要真的 Windows 電腦：真的 Teams、Zoom 分享畫面時按 Ctrl+Alt+Shift+S，截到的是分享的畫面、沒有拾音的視窗；兩個螢幕時截的是游標那個；150% 縮放時圖片的解析度對。

### 11.43 定時停止錄音（R110，M§84、D191）

- **Core**：`StopTimer`（`Shiyin.Core`，同 Mac 的 `StopTimer`）：`Presets`、`Next`、`Parse`、`Label`、`Remaining`、`DefaultTime`，規則、字跟 Mac 相同；單元測試 `StopTimerTests` 用 M§84 的例子（沒有標準答案：時間的字串由各自的程式產生，兩邊寫同樣的例子）。
- **錄音**：`Recorder.StopAt`（本機時間的 `DateTime?`）、`SetStopTimer(DateTime?)`（錄音中才有作用，觸發 `Changed`）；`Tick`（每 0.05 秒）先看 `StopAt`，到了就停止、`Result.Scheduled = true`，暫停中也停；停止時清掉。`AppController.TimerStopped`（會議 id、標題）→ `Notifier.TimerStopped`（「已到設定的時間，自動停止錄音」、內文是會議標題，點了打開那場；同 `MeetingEndStopped`）。
- **時間到先倒數 30 秒**（R110.3、D192）：`Recorder.StopCountdown`（本機時間）、`StopTimerDue` 事件（背景執行緒）、`ContinueAfterStopTimer()`，規則同 Mac；`--set stopTimerCountdownSeconds=8`（DEBUG）。提醒照 §11.28 的分流：錄音島（`PromptState` 的 `Deadline`，訊息跟著島的計時器換秒數，按鈕「繼續錄」「停止並轉錄」）、島關掉時的通知（按鈕的 `shiyin:` 網址）、通知也關掉時的小視窗（`MeetingPromptWindow`，秒數跟著倒數）；錄音畫面的提示列、系統匣的選單也寫「已到設定的時間，N 秒後停止錄音」和兩個按鈕。按鈕、選單改定時、錄音停了，都收起定時停止的提醒（會議的提醒不動）。
- **錄音畫面**：計時右邊一個 `DropDownButton`（同麥克風那個的樣子，碼錶圖示 `\uE916` 加「定時停止」，設定了寫「15:30 停止」；無障礙名稱設定了時是「15:30 自動停止錄音」；滑過提示寫還有多久，字變了才重設），放在計時那一組（不會被截掉；音量條那欄照舊先截），`MenuFlyout` 打開時才列（`StopTimerMenu.Items`，系統匣共用）：設定了時不能按的「15:30 自動停止錄音」、分隔線、五個選項、「指定時間…」、設定了時分隔線和「取消定時停止」。
- **系統匣**：錄音中的選單在「停止」下面加子選單「定時停止」（`MenuFlyoutSubItem`，同一份內容）；設定了時子選單的標題寫「15:30 自動停止錄音」。Windows 沒有「檔案」選單，入口是錄音畫面和系統匣（鍵盤：Tab 到錄音畫面的下拉按鈕）。
- **錄音島**：滑過去的畫面在最新一句下面加一行「15:30 自動停止錄音」（次要文字）。
- **指定時間…**：`Dialogs.PickStopTime`，共用的彈窗（§11.39；同時只能一個 `ContentDialog`，先收起舊的；從系統匣按時先 `ShowMain`）：「設定」用 `MeetingLanguages.Ui("設定", "Set")`（別處的「設定」是名詞）；標題、說明行、欄位「停止的時間」、「取消」「設定」同 Mac；`TextBox.TextChanged` 更新說明行和「設定」能不能按，說明行每秒照目前時間更新；錄音停了就收起。
- **DEBUG**：控制通道 `stoptimer <秒數|off>`；`state` 的 `recorder.stopTimer`（`remaining`，沒設定是 -1；`label`；`countdown`，沒在倒數是 -1）；`meetingaction continue|stop` 等於按島上的按鈕。
- **驗證**：`dotnet test`（`StopTimerTests`、`Recorder` 到時間停止的測試）；虛擬機 `record-sim` 錄音中 `stoptimer 20` → 停止、轉錄、通知；UI Automation 打開錄音畫面的下拉選單選「30 分鐘後」→ 寫「HH:mm 停止」、「取消定時停止」；「指定時間…」輸入錯的、對的時間；系統匣的子選單；島滑過去的那一行。

### 11.44 逐字稿搜尋：上一個、下一個（R111，M§85）

- 搜尋列在 `matchLabel` 右邊加兩顆無邊框的小按鈕（`` ChevronUp、`` ChevronDown），有搜尋字時才顯示，沒有符合的段落時停用；ToolTip「上一個（Shift+Enter）」「下一個（Enter）」，無障礙名稱「上一個」「下一個」。
- `Step(int delta)`：游標繞回（同 Mac），更新「N／M 段」、重畫看得到的列（目前那一段的底色換了）、捲過去。搜尋框的 Enter：按著 Shift 是上一個。F3、Shift+F3 是主視窗的加速鍵（同 Ctrl+F），在逐字稿分頁才有作用。
- 目前那一段：搜尋到的字底色的透明度 90 → 170（其他段落照舊）；對比主題照舊用系統的反白色。
- 使用說明的快捷鍵：Ctrl+F 下面加「F3／Shift+F3：搜尋逐字稿時跳到下一個、上一個（也可以按 Enter、Shift+Enter）」。
- **驗證**：虛擬機示範資料搜尋常見字，UI Automation 按兩顆按鈕、Enter、Shift+Enter、F3，看「N／M 段」和捲動。

### 11.45 範本編輯器（R112，M§86）

- 輸入框原本就是 `TextBox.Header` 在上，不用改；多行的三個（用途說明、要寫什麼、額外指示）`MinHeight` 約 3 行、`MaxHeight` 約 6 行，超過捲動，`PlaceholderText` 寫同 Mac 的例子。
- **內建範本**：編輯區最上面一塊 `Ui.Card`：鎖的圖示（`\uE72E`）、同 Mac 的說明（會換行）、按鈕「複製一份來改」（`CreateTemplate(template)`）；最下面那行說明拿掉。
- **自訂段落**：標題「自訂段落」下面一行次要文字（同 Mac 的 footer，含後半句的「待辦」提示）；每一個是一塊（`Ui.Card`）：「段落名稱」TextBox（Header）、「要寫什麼」TextBox（Header、多行）、右上角刪除（工具提示「移除這個段落」）。沒有自訂段落時一行次要文字「還沒有自訂段落。」
- 範本頁原本就跟著視窗高度捲動，不用改。
- 加一段之後焦點在新的「段落名稱」（捲到看得到），用鍵盤移除的到補上來的那一段（沒有了是「新增自訂段落」），§11.91。
- 沒按「儲存」的修改也會存（R112.8，規則同 M§86）：`FlushTemplate`，在 `PageContent`（換範本、換頁、設為預設、換深淺色都會重建這一頁）、`Closed`、`CreateTemplate` 之前、結束拾音時叫。
- **驗證**：虛擬機開設定的範本頁：內建範本的說明和「複製一份來改」、自訂範本兩個段落；中文、簡體、英文截圖。

### 11.46 議題帶：新範本預設有議題、滑過的卡片（R113，M§87、D193）

- 新範本（`CreateTemplate(null, null)`）的段落加 `topics`；「要產生的段落」的勾選下面一行次要文字（同 Mac 的 footer）。
- 議題帶每一段的 `ToolTip` 改成卡片的內容（`ToolTip.Content` 放 StackPanel，`MaxWidth` 300）：同 Mac 的名稱（粗體，`FontWeights.Bold`）、時間、說話者、最多 8 條重點、「還有 N 條，在「紀錄」分頁的這個議題裡」、「點一下從這裡播放」。WinUI 的工具提示本來就是滑過一下出現、移開收起，不另外做浮動視窗。無障礙名稱照舊。
- `TopicBand.Show` 多傳紀錄、逐字稿、說話者名稱（`MindMap.ShownTopic`、說話者的重疊秒數同 Mac）。`MeetingLanguages.UiList`：`UiNames` 改用它。
- **驗證**：`dotnet test`；虛擬機示範資料滑過議題帶（UI Automation 讀不到工具提示，用 `shot.sh` 截圖）。

### 11.47 再找不確定的地方（R114，M§88、D194）

- **Core**：`NotesPrompt.MoreReview`、`Labels` 的 `Asked`、`MoreReviewInstructions`，跟 Mac 一字不差（標準答案 `prompts/<語言>/review-more.txt`，`PromptTests`）。
- **工作**：`SummarizePayload(Review: true)`，`JobRunner.Encode` 只在 true 時寫 `review`；`Summarize(…, review:)` 同 Mac：範本只剩說明和額外指示、提示詞、濾掉問過的、接在現在的紀錄後面、`SaveNotes(… "再找不確定的地方", NotesSource.Edit)`、`MoreReviewFound` 事件（會議 id、題數）。`AppDatabase.AskedReviewQuestions` 同 Mac。
- **AppController.FindMoreReview**：檢查、提示同 Mac；`MoreReviewFound`：N > 0 時提示並展開待確認，0 時「沒有找到其他不確定的地方」。`ReviewFinished`（會議 id 的集合）同 Mac 的規則。
- **畫面**：「更多 → 重新處理」加「再找不確定的地方」；紀錄頂部處理完的那一行（勾、文字、按鈕、✕），樣子同資料夾建議。
- **驗證**：`dotnet test`（`PromptTests`、payload 的 JSON、`AskedReviewQuestions`、接在後面和濾掉問過的）；虛擬機接 `fake-llm-server.py` 按一次。

### 11.48 版本紀錄：看以前的版本、改用某一版（R115，M§89、D195）

- **資料**：`MigrationSql.V17`（兩句 ALTER）；`Meeting.NotesTemplate`、`NotesVersion.TemplateId`、`NotesHistoryEntry`；`SaveNotes(…, template)`、`UndoNotes`、編輯會議的兩處、`NotesHistory`、`UseNotesVersion` 同 Mac（資料庫標準答案逐欄比）。`JobRunner.Summarize` 給 `template?.Id`。
- **畫面**：紀錄分頁的編輯列多「版本紀錄」（`DropDownButton`＋`MenuFlyout`，打開時才列；每一項 `ToggleMenuFlyoutItem`，正在顯示的那一項打勾，文字「範本名稱・怎麼來的」（怎麼來的在簡體介面經過 `L.Ui`），目前的加「（目前）」，時間放在文字後面灰字不好做，寫在同一行用「　」隔開）。看以前的版本：`MainState.ViewingNotes`，紀錄分頁、播放條用 `MeetingDetail` 的副本（紀錄換成那一版、待確認的對應清空），頂部的說明條同 Mac（同資料夾建議的樣子），編輯停用、復原不顯示；換會議、紀錄變了就回到目前的。
- **驗證**：`dotnet test`（資料庫標準答案、`NotesHistory` 的順序和說明、`UseNotesVersion` 換範本）；虛擬機示範資料換範本重新整理、打開版本紀錄、看舊版本、改用。

### 11.49 錄音中單獨暫停麥克風（R116，M§90、D198）

- **錄音**：`RecordingWriter.SetMicMuted`、`Recorder.MicPaused`／`SetMicPaused` 同 Mac（麥克風那一聲道寫 0、不算進收音提醒和沒人說話的判斷；繼續時重設麥克風最近的音量）。
- **畫面**：錄音畫面的麥克風圖示變成按鈕（`Button`，暫停時圖示換成斜線的麥克風 `\uE720`→`\uF781`、音量條換成「麥克風已暫停」）；麥克風選單第一項；錄音島展開時的麥克風；系統匣選單「暫停麥克風」；Ctrl+Shift+M。
- **驗證**：`dotnet test`（寫檔：暫停的那段麥克風是 0、電腦聲音照常、秒數不變）；虛擬機 `record-sim` 錄音中按麥克風圖示、錄音島、系統匣，停止後看 WAV。
- **一開始先暫停（R116.8、M§90.3）**：`AppSettings.MicPausedAtStart`（`micPausedAtStart`）；`Recorder.Begin` 在 `IsRecording = true` 之後、`sources.Count == 2` 時 `SetMicPaused(true)`，麥克風聲道在音源開始前就 `SetMicMuted(true)`、只啟動一個時再打開（同 M§90.3）；`AppHost` 的 `Recorder.Started` 裡 `MicPaused` 時 `Notifier.Notice`（提示文字同 Mac，快捷鍵寫 Ctrl+Alt+Shift+M）；設定「錄音」的錄音來源、麥克風下面一個開關。驗證：`RecorderTests.MicPausedAtStartSetting`、`MicPausedAtStartCoversFirstSamples`（音源一啟動就送聲音）；虛擬機 `--set micPausedAtStart=true` 開，`record-sim` 雙聲道看 `state`、提示和錄音畫面的「麥克風已暫停」截圖。

### 11.50 詞彙表匯出、匯入（R117，M§91、D199）

- **格式**：`GlossaryFile`（`Shiyin.Core/Notes/Templates.cs`）同 Mac 的 `export`、`Decode`、`TermsFromFile`；Big5 用 `CodePagesEncodingProvider` 的 950。標準答案 `util/glossary-file.json`。
- **AppController**：`ExportGlossary(path)`、`ImportGlossary(path)`，提示文字同 Mac。
- **畫面**：設定「詞彙表」新增詞彙的欄位下面一列「從檔案匯入…」「匯出…」（`HyperlinkButton`）；`FileOpenPicker`（.txt、.csv、.tsv）、`FileSavePicker`（預設檔名「拾音詞彙表」、.txt）。沒有詞時「匯出…」停用、工具提示「還沒有詞彙可以匯出」。
- **驗證**：`dotnet test`（標準答案）；虛擬機用控制通道 `glossaryexport`、`glossaryimport` 走一次，設定頁截圖；挑選器打開看一次（取消）。

### 11.51 資料夾用 id 辨識（R118，M§92、D200）

§11.31、§11.34～§11.37 裡「資料夾就是名字」的部分（`folder:<名稱>` 的鍵、`RenameFolder(old, new)` 換鍵、三者的聯集、`FolderNames`）由這一節取代，看得到的行為不變。

- **資料**：`MigrationSql.V18` 同 Mac §92.1 那一段 SQL（逐字相同，含註解那一行；內建的 SQLite 是 SQLitePCLRaw 2.1.13 的 e_sqlite3 3.53.3，支援 `ALTER TABLE … DROP COLUMN`）。`RunMigration` 的 v18 跑完讀 `SELECT id, name FROM folders`，名字 → id 的對照放在 `AppDatabase.MigratedFolders`（只有跑 v18 的那一次有，同 v14 的 `MigratedSeries`）；`AppHost` 開資料庫後先 `ReplaceSeriesKeys`（同一次升級跑了 v14 時換出來的 `folder:<名稱>`）再 `SidebarCollapse.ReplaceFolderKeys`：settings.json 的 `sidebarExpanded`、`sidebarOrder` 的 `folder:<名稱>` → `folderid:<id>`，`sidebarCollapsed` 的 `group:folder-<名稱>` → `group:folder-<id>`、`group:folder-` → `group:folder-none`；找不到的名字留著、換完重複的留前面的、值沒變不寫，對照是空的不呼叫。只給測試用的入口：`internal AppDatabase(path, backupsDir, documentsRoot, migrateUntil)`（migration 只跑到那一版，`Shiyin.Data` 對 `Shiyin.Tests` 開 `InternalsVisibleTo`）。
- **資料庫**（同 Mac §92.2）：`Meeting.FolderId`（`long?`，欄位 `folder_id`）；`Folder(Id, Name, CreatedAt)` 紀錄；`Folders()`（依 id）、`CreateFolder(name)`（已經有就回傳那個 id）、`FolderName(id)`（封包、MCP、提示用；找不到是空字串）、`SetFolder(ids, long?)`、`RenameFolder(id, name)`（回傳留下的 id）、`DeleteFolder(id)`；`FolderRule.FolderId`、`FolderRules()` 依 `folder_id`、`SaveFolderRule` 的 `ON CONFLICT(folder_id)`、`AutoFile` 回傳 id（照名字排第一的）。`FolderSuggester.Input(id, folderId, folder 名字, title, people)`、`FolderSuggestion(folderId, folder 名字, …)`。
- **Services**：`AppController.MoveToFolder(ids, long?)`、`MoveToNewFolder(ids, 名字)`（從會議的選單建的新資料夾；同名的已經有就移進那一個）、`CreateFolder` 回傳 id、`RenameFolder(id, 名字)` 回傳留下的 id（合併時拿掉原本那個的展開、排序的鍵）、`DeleteFolder(id)`；`CommitRename` 回傳資料夾改名後留下的 id（對話框看的是原本那個時換過去）；`CommonFolderOf` 回傳 `CommonFolder(long? FolderId)`（null 是不一樣）；`ImportOptions.FolderId`、匯入、錄音的資料夾參數都是 `long?`；`JobRunner.Organized` 帶 id，提示的名字問 `AppDatabase.FolderName`。`Organizing.Folders(meetings, folders)` 回傳 `(Id, Name, Count)`，只看資料夾表（每個資料夾都在表裡）。`MeetingList.Groups` 依資料夾分組時組的 id 是 `folder-<id>`、不在資料夾是 `folder-none`（同 Mac），組的先後照名字（呼叫的人給 `folderName`）。`SidebarCollapse.FolderKey(id)` 是 `folderid:<id>`、`FolderId(key)` 反過來；`SidebarCollapse.RenameFolder`、`SidebarDrag.RenameFolder` 拿掉（鍵是 id，改名不用搬）。`RenameTarget.Folder(long Id)`，`Key` 是 `folder(3)`；`Renaming.Conflict` 的資料夾是 `(Id, Name)`，只跟別的資料夾比（區分大小寫）。
- **App**：`MainState.FolderList`（`Folders()`）、`Folders`（`(Id, Name, Count)`，依名稱）、`FolderName(id)`、`RuleFor(id)`、`FolderFilter`、`CurrentFolder` 是 `long?`；`Dialogs.EditingFolderRule`、`MainWindow.DeletingFolder` 是 id。側欄的列 `Scope(bool People, long? Folder)`，資料夾那一列的 AutomationId 是 `scope:folderid:<id>`（展開的會議 `peek:folderid:<id>:<會議 id>`、「顯示全部」`showall:folderid:<id>`；原本是名字）。拖的資料夾（`com.weiwei.shiyin.sidebar-item`）是 `folderid:<id>`。
- **對外**（§92.4）：封包匯出時 `ExportBundle.FolderName` 寫名字，匯入時用名字 `CreateFolder`（封包沒帶時放進目前的資料夾）；MCP 的 `list_meetings` 用名字比（`folder_id IN (SELECT id FROM folders WHERE name = ?)`）、輸出名字；跨會議提問「目前的資料夾」用 id。控制通道照舊收名字：`renameui folder`、`folderdeleteui`、`editfolderrule` 只找已經有的（找不到回 `error`）；`folder`、`folderrule`、`importinto` 沒有就建（同以前移進不存在的資料夾時會出現）；`sidebarexpand folder:<名稱>` 換成那個資料夾的 `folderid:<id>`（也收 `folderid:<id>`）。state 的 `folders`、`folderRules`、`autofile`、`foldersuggest` 照舊輸出名字、另外多 `folderId`；`confirmDeleteFolder`、`folderRuleDialog` 是名字；`renameTarget` 是 `folder(<id>)`（同 Mac）；`sidebarExpanded`、`sidebarOrder` 是 `folderid:<id>`。
- **測試**：`OrganizeTests.MigrationV18MatchesMac`（`db/migrate-v18.json`）、`ReplaceFolderKeysWithIds`、`FolderIdsCreateRenameMergeDelete`（同名、大小寫、合併時條件的兩種情況、垃圾桶裡的會議、刪除）、`MigrationV14TurnsSeriesIntoFolders`（改成從 v13 的結構接著跑 v14～v18）、`FolderRulesInDatabase`、列表、側欄、重新命名的測試改成 id；`AppTests.SidebarKeysFollowFolderRenameAndDelete`（合併拿掉鍵、留下的照舊位置）、`RenameDialogReadsAndCommits`；`ServicesTests.PackageRoundTrip`（封包寫名字、匯入到新的資料庫建出同名資料夾）；標準答案的會議寫入前先 `CreateFolder`（`Golden.WithFolder`，同 Mac 的 GoldenDump）。
- **驗證**：`dotnet test`（標準答案 `db/schema.sql`、`db/*.json`、`db/migrate-v18.json`、`util/folder-suggest.json`）；虛擬機：舊版的資料開新版（側欄展開、排序的狀態接上）、改名、合併、刪除、拖曳、自動加入、匯入封包各走一次，側欄截圖。

### 11.53 匯出的進度和取消（R120，M§94、D206）

- 進度：`AppController.Export(…, CancellationToken cancel, IProgress<double>? progress)`；`IExportPlatform.Audio` 多一個 progress。
  - m4a：壓縮讀的是 `Cancellable`（包著重新取樣的音源），每讀一段就用讀到的位置 ÷ 原檔長度回報。匯入的 mp3、mp4 這類先解碼成暫存的 WAV 再壓縮：解碼、寫暫存檔算 0～40%，壓縮 40～100%。
  - wav：解碼（`MediaFoundationDecoder.Decode`）沒有中間的進度：開始 2%、解碼完 70%、寫完 100%；每一步之間看取消。跟 Mac 不同（Mac 解碼時一路往前）：要回報得改 `IAudioDecoder`，解碼 1 小時的錄音通常十幾秒，先不做。
  - 封包：錄音放進 zip 時自己一段一段複製（`entry.Open()`，每 1 MB），照已經寫的位元組 ÷ 總大小回報，每一段看取消。zip 記的修改時間只能是 1980～2107 年，錄音的修改時間超出時記成 1980-01-01（同 .NET 的 `CreateEntryFromFile`；直接設會丟 `ArgumentOutOfRangeException`）。
- 取消：`OperationCanceledException` 不顯示錯誤；刪掉寫到一半的檔案（`.tmp` 和輸出檔）。存檔時選了取代的原本那份：開始前記下修改時間和大小，取消時沒變就是還沒被換掉（m4a、封包寫暫存檔、最後才換），留著；刪不掉（`IOException`、`UnauthorizedAccessException`）也還是取消，不變成錯誤。
- 畫面：存檔、分享時對話框已經關了，側欄下方（同匯入、模型下載、更新下載那一塊，`BuildFooter`）常駐一條：
  - 「正在匯出 <檔名>… 45%」、右邊「取消」、下面進度條（還沒回報前是不定進度）。字和「取消」放在兩欄的 Grid（字拿剩下的寬度）：檔名長的時候字變成「…」，「取消」一直在右邊，不會被擠出側欄，也不會跟著百分比移動。
  - 這一條在開始匯出時建一次，之後只換字、進度：`BuildFooter` 每次重建其他提示，這一條也重建的話，字和進度條還在舊的 Row 裡，放進新的會丟 0x800F1000（同錄音的音量條、提問的輸入框），整個側欄下方會變空白、那次 `Refresh` 中斷。
  - 按了「取消」：字換成「正在取消…」、進度條換成不定進度、「取消」停用，等匯出真的停下來才拿掉這一條。做完換成提示「已匯出 …」，取消了什麼都不顯示。
- 規則在 `Shiyin.Services` 的 `ExportProgress`（畫面在 `MainWindow`，規則測得到）：
  - 同時只匯出一個：還有一個在跑（含取消中）時 `TryStart` 回傳 null。匯出對話框打開前、存檔面板選好後各看一次，提示「正在匯出 <檔名>，完成或取消後再匯出。」、不開始。
  - 每一次有自己的編號：進度、取消、結束都帶編號，上一次晚到的回報、結束不會動到這一次。
  - 百分比只往前；變了 1% 以上、或離上次超過 0.2 秒才更新畫面。
  - `MainWindow.StartExport` 回傳 `ExportHandle`（`IProgress<double>`：進度排回 UI 執行緒；`Dispose`：拿掉那一條），匯出對話框用 `using` 包住。
- 測試：`ServicesTests.PackageProgressAndCancel`（封包的進度一路往前、取消時檔案刪掉）、`PackageClampsOddAudioTimestamp`（1975、2110 年記成 1980-01-01，範圍內照原本的時間）、`ExportProgressRules`（第二個擋下來、晚到的進度和結束不算、只往前、更新的間隔、取消中）；`AppTests.ExportCancelKeepsReplacedFile`（沒有原本的檔案時取消不留東西；原本就有的取消後內容不變；沒取消照常換掉）。
- 驗證（要真的 Windows 或虛擬機）：1 小時的錄音匯出 m4a、wav、封包、匯入的 mp3 轉 m4a，看側欄那一條的百分比一路往前；匯出中點別場會議、讓背景工作跑（`Refresh`），那一條和下面的「垃圾桶」「匯入」都還在；長檔名「取消」還在右邊；按「取消」看到「正在取消…」後消失、沒有留下檔案；取代原本的檔案時取消，原本的還在；匯出中再按 Ctrl+E 看到提示。

### 11.54 整理工具：Antigravity（agy CLI）（R121，M§95、D204）

行為同 M§95；以下是 Windows 的做法和不一樣的地方。

- **找 agy**（`WindowsToolLocator.Agy`）：官方安裝程式放在 `%LOCALAPPDATA%\agy\bin\agy.exe`，沒有再找 PATH（加上 `%USERPROFILE%\.local\bin`、WinGet 的 Links）裡的 `agy.exe`；只找 exe，不經過 .cmd（§10）。子程序的 PATH 前面補上 agy 的資料夾。有沒有裝同另外兩個 CLI 快取 30 秒（`CachedToolCheck`、`CachedCliDetector`）；自動選整理工具的順序是 claude、codex、agy（`AppHost.Detect`，R121.3）。
- **判斷**：`LLMProvider.CliName()`（`claude`、`codex`、`agy`）、`IsCli()`、`CliProductName()` 同 Mac 的 `cliName`、`isCLI`、`cliProductName`，取代設定頁、引導、`SummarizerProblem`、失敗橫幅、`CliLogin` 裡原本的「Claude 或 Codex」判斷。
- **呼叫**（`Shiyin.LLM/Backends.cs` 的 `AgyCli`）：參數、stdin、結果、錯誤的分法同 M§95.1、§95.3；參數用 `ArgumentList`。stdin 那一行用 `JsonObject.ToJsonString()`，中文寫成 `\uXXXX`，標準輸入只有 ASCII。暫存資料夾是 `SHIYIN_HOME\tmp\<guid>\`，`schema.json`、`settings.json`（UTF-8，沒有 BOM）放在裡面，agy 的工作目錄是空的 `workspace\`，用完整個刪掉。結果從最後一行往前找 `event` 是 `result` 的那一行（行尾的 `\r` 不影響）；`structured_output` 只收 JSON 物件或陣列，是字串、null 時改從 `response` 取第一個完整的 JSON 物件（`FirstJsonObject`，同 M§95.1：agy 1.6.4 的 `response` 常是兩份接在一起）。`AgyCli.SessionSettings` 跟 Mac 一字不差（測試讀 Mac 的 `CLIBackends.swift` 比對）。
- **對話紀錄**（M§95.4）：刪 `%USERPROFILE%\.gemini\antigravity-cli\conversations\<id>.db` 和 `brain\<id>\`。id 要是 8-4-4-4-12 的 UUID（`Guid.TryParseExact(id, "D")`：大括號、沒有連字號的寫法都不算，路徑裡不會出現 `..`、`\`）。資料夾是 `LLMClient.AgyDataDirectory`，測試換成暫存資料夾，不碰家目錄。agy 在 Windows 上是不是存在同一個相對位置，還沒在真的 Windows 看過；位置不對時只是刪不到（同 Mac「agy 改了存放方式時什麼都不做」）。
- **登入狀態**（`CliLogin.Check`）：`agy login --status` 的結束代碼，舊版沒有這個指令時看 `agy models` 的（同 M§95.3，§11.99）；看不出來當作準備好（D112）。
- **登入**：`Shell.OpenLoginTerminal(agy, [])`，同 §10 開 Windows Terminal（`wt.exe -- agy.exe`），沒有就 `cmd.exe /k`。說明用通知（`Notifier.Notice`）顯示，文字同 Mac 的 `AntigravityCLI.loginIntro`（「拾音：正在打開 Antigravity CLI。照畫面在瀏覽器登入，完成後輸入 /quit 離開，再回到拾音按「重試」或「測試整理工具」。」）。Windows Terminal 的分頁在 agy 結束時關掉。第一次開 agy 問要不要信任的資料夾：Windows Terminal 是它預設的起始資料夾（使用者資料夾），`cmd.exe` 是拾音自己的工作目錄。
- **介面**：設定頁（選單的「沒有安裝」、狀態那一列、登入按鈕、「選擇」列 `agy models` 的代號、隱私說明）、引導（選 Gemini 時裝了 agy 排在 Gemini API 前面）、失敗橫幅的登入按鈕、`SummarizerProblem` 的訊息和按鈕同 Mac。「這台 Mac」換成「這台電腦」的三條在 `Windows.xcstrings`，其他用 Mac 的翻譯。Windows 沒有環境檢查、使用說明的那兩條（M§95.5）。設定的搜尋多「Antigravity」。
- **圖片**：Windows 的整理工具還沒送會議中的畫面（§11.42、SC4）；做的時候 Antigravity 不送（R121.5）。
- **統計**：`summarizer`、`summarizeErrorProviders` 多 `antigravity`（R121.8），鍵同 Mac。
- **DEBUG**：`--set debugNoCli=YES` 也當成沒有 agy；`debugOnlyDesktopCli` 時找不到 agy（沒有桌面版附的）；`state` 的 `tools.agy`、`summarizer` 的 `loggedIn.antigravity`；`loginrefresh` 也查 agy。
- **驗證**：`dotnet test`（`LLMTests.AgySettingsArgumentsAndMessage`、`AgyParsesTheResultLine`、`AgyModelsAreTheSlugs`、`AgyRemovesOnlyThisConversation`、`AgyCliRunsLikeTheMac`（假的 agy 腳本：參數、stdin、工作目錄、刪對話、各種錯誤、模型清單）、`AgyNotInstalled`；`ServicesTests.AntigravityIsACliLikeTheOthers`；`UsageStatsTests`、`SettingsPagesTests`）。要真的 Windows（虛擬機）：官方安裝程式裝的位置、`agy models` 的輸出和沒登入時的訊息、登入（Windows Terminal 開 agy、瀏覽器登入、授權碼貼回）、整理一場、對話檔和 brain 資料夾真的刪掉、`--settings` 的拒絕規則在 Windows 一樣擋得住（要它建檔、執行指令）、設定頁和引導的畫面。

### 11.55 先轉錄這場（R122，M§96、D205）

- **資料**：`MigrationSql.V19` 同 Mac §96.1（`ALTER TABLE jobs ADD COLUMN priority INTEGER NOT NULL DEFAULT 0`，逐字相同）；`Job.Priority`。`AppDatabase`：`ClaimNext` 改成 `ORDER BY priority DESC, id`（`QueuedSql(lane)` 共用）、`TranscriptionQueue()`、`PrioritizeTranscription(meetingIds)`、`RequeueRunning`／`ReleaseRunning` 放回排隊的設成「排隊中的 `MAX(priority)` + 1」，規則同 Mac。
- **Services**：`AppController.TranscribeQueue()`（排隊中 `transcribe` 的會議 id，照順序）、`PrioritizeTargets(queue, ids)`（static，同 Mac 的 `prioritizeTargets`）、`PrioritizeTranscription(ids, announce)`（`Changed(null)`、`Runner.Wake()`；`announce` 時 `Notice` 同 Mac 的兩句）。
- **App**：`MainState.TranscribeQueue`（`LoadLists` 時讀）、`QueuePosition(id)`。右鍵和「⋯」（`FillRowMenu`，多選時是整組、資料夾展開的會議只那一場）：有目標時第一項「先轉錄這場」／「先轉錄這 N 場」／「先轉錄其中排隊的 N 場」（`Symbol.Up`），後面一條分隔線；字由 `MainWindow.PrioritizeTitle(ids)` 決定，「已選取 N 場會議」的按鈕列（`MultiSelectionPane`）最前面也放同一個按鈕（重建的條件加上這個字）。會議頁狀態列（`StatusBanner`，最近的工作是轉錄時）：位置 0「排隊等待轉錄，下一個就輪到這場」＋「取消」；n ≥ 1「排隊等待轉錄，前面還有 N 場在排隊」＋「先轉錄這場」「取消」；找不到時「排隊等待轉錄」。`StatusKey` 加上位置，排第幾變了才重建那一條。
- **控制通道**：`prioritize <會議 id>[,…]`（同選單）；state 多 `transcribeQueue`。
- **測試**：標準答案 `db/schema.sql`、`db/31a`～`31i`（`DatabaseTests` 的 `prioritizeTranscription`、`transcriptionQueue`）；`AppTests.PrioritizeTranscriptionMovesQueuedMeetingsAhead`（目標的判斷、提示、新排的在最後、結束時執行中的放回最前面）。
- **驗證**：`dotnet test`；虛擬機匯入幾個檔案，用控制通道 `prioritize`、UI Automation 打開右鍵選單和會議頁的按鈕按一次，看 state 的 `transcribeQueue` 和轉錄的先後，重開照舊；淺色、深色截圖。

### 11.56 消除喇叭的回音（R123，M§97、D207）

- **Core**：`Shiyin.Transcribe.EchoCanceller`（`src/Shiyin.Core/Transcribe/EchoCanceller.cs`）是 Mac `EchoCanceller` 的同一套算法，常數、門檻、步驟逐項相同（GCC-PHAT 在 8 kHz、分段直線、Kaiser sinc 對齊、分塊頻域 Kalman 濾波、每個頻帶不比原本大聲、預習 30 秒、換段前後 2 秒不學、處理區間外照原本的麥克風）。FFT 是自己寫的 radix-2（`RealFft`：用一半長度的複數 FFT 算實數 FFT，頻譜格式同 numpy 的 rfft／irfft），沒有多帶套件。
  - `IStereoSource`：依序讀 16 kHz 的雙聲道；`Process(open, output, cancel)` 叫 `open` 三次（找時間差、預習、濾波），有回音時用 `WavWriter` 寫 16-bit 雙聲道 WAV；`Process(mic, reference)` 給測試。
- **Services**：`TranscriptionOptions.EchoCancel`（`channels == "both"` 就做，沒有設定；以前存的 `echoCancellation` 不讀，R181.1）。`TranscriptionPipeline.Run` 先 `Stage("消除回音")`、在 `MakeTempDirectory()`（工作佇列給 `Paths.MakeTempDirectory`）做 `echo-free.wav`，有回音時後面都讀它；做不出來只寫 log（`echo cancellation failed: <例外類型>`）照原本的錄音轉錄，取消照樣丟 `OperationCanceledException`。log 只寫有沒有回音、視窗數、段數、秒數。
  - `IAudioDecoder.OpenStereo(path)`：不是雙聲道時 null。`WavDecoder`（16 kHz 的 WAV，`EchoCanceller.WavStereo`）；`MediaFoundationDecoder`：WAV 走 `WavDecoder`，其他（壓縮成 m4a 的錄音）Media Foundation 讀浮點、左右聲道各一個 `StreamResampler`。
- **App**：設定「轉錄」在「轉錄時辨識說話者」後面加開關「轉錄前消除喇叭的回音」和說明（同 Mac）；設定搜尋的關鍵字加上「轉錄前消除喇叭的回音」「回音」。
- **測試**：標準答案 `pipeline/echo-cancel.json`（`PipelineTests.EchoCancel`：同一段合成訊號，有沒有回音、視窗數相同，找到的視窗差 1 以內，段的位置差 1 秒以內、斜率 0.5 ppm、截距 1 個取樣點以內，處理區間差 1 秒以內，每秒音量差 1.5 dB 以內；扣得很乾淨（−60 dB 以下）的秒數只看兩邊都低於 −45 dB）。
  - 2026-11-27 在 Mac 上用 M§97.5 的模擬資料跑 C# 版：時間差、指標跟 Mac 相同，輸出跟 Mac 差 −84～−88 dB（16 位元量化的程度）；Release 建置 11 分鐘的錄音約 3.5 秒。
- **DEBUG**：`record-sim <音檔> <倍速> 3`：雙聲道的音檔左邊送麥克風、右邊送電腦聲音（`FileSource` 的 `stereo`，同一個讀檔迴圈），同 Mac。
- **驗證**：`dotnet test`；虛擬機用 `record-sim` 錄一場雙聲道（M§97.5 的 `zh-echo-laptop`）、讓工作佇列轉錄，看 log 的 `echo cancellation: echo found`、逐字稿；設定頁的開關；關掉開關再轉錄時沒有那一行。
  - 2026-11-27 虛擬機（DEBUG、快速辨識）：`echo found, 323/328 windows, 2 segments, 13.9s`，錯字率 8.3%；`--set echoCancellation=NO` 再錄一次 10.5%（log 沒有那一行）。設定頁的開關、說明、`settingssearch 回音` 找到「轉錄」頁（開關 12/31 拿掉了，R181.1）。

### 11.57 轉錄時先放跟這場會議有關的詞（R124，M§98、D208）

- **Core**：`GlossaryOrder.Rank(terms, context)`／`Occurs(term, text)`（`Shiyin.Core/Transcribe/GlossaryOrder.cs`），規則同 Mac §98.1：只轉 ASCII 的大小寫（不用 `ToLowerInvariant`）、`IndexOf(…, StringComparison.Ordinal)` 找、頭尾是 ASCII 英數字時檢查前後一個字元。`WhisperRules.FittingTermCount(glossary, language)` 同 Mac 的 `fittingTermCount`。
- **Data**：`AppDatabase.GlossaryContext(meetingId)`，取的文字和之前的會議同 Mac §98.2（同一段 SQL）。
- **Services**：`JobRunner.TranscriptionGlossary(meeting)`：0、1 個詞直接回傳；否則排過，log 只寫數字。`TranscriptionOptions.Current` 用它，猜說話者、校正、整理照舊用 `GlossaryTerms()`。
- **App**：詞彙那一頁（原本在設定）最下面，放不下時兩行（「共 %lld 個詞，轉錄一次只放得下約 %lld 個，會先放跟那場會議有關的詞。」、「沒有相關的詞時的轉錄提示：%@」），放得下時照舊。
- **控制通道**：`glossaryorder <會議 id>`，回傳的內容同 Mac §98.5（控制通道直接回 JSON，不寫檔）。
- **測試**：標準答案 `util/glossary-order.json`（`UtilTests`）、`db/62`～`64`（`DatabaseTests` 加 `setFolder`、`appendLiveSegment`、`transcriptionGlossary`）。
- **驗證**：`dotnet test`；虛擬機詞彙表放 60 個詞、兩場同資料夾的會議，控制通道 `glossaryorder` 看順序；設定頁截圖（放不下、放得下）。

### 11.58 透過企業伺服器分享會議（R125，M§99、D209～D212）

- **Data**：`MigrationSql.V21` 同 Mac 的 `meetingSharesSQL`（逐字相同：`meetings.shared_from`、`meeting_shares`）、`MigrationSql.V22` 同 Mac 的 `sharedIdSQL`（`meetings.shared_id`）；`AppDatabase.Shares.cs` 的 `RecordShare`、`ShareIds`、`ForgetShare`、`MeetingsFromShare`；分享者、分享 id 由 `MeetingPackage.Import` 跟會議一起寫；`Meeting.SharedFrom`、`SharedId` 跟著整列寫入（同 Mac 的 GRDB 記錄）。
- **再匯入**（M§99.4）：之前匯入的那份還在時問取代或另存（`Dialogs.ChooseReimport`，字同 Mac），取代＝新的匯入成功後把舊的移到垃圾桶；控制通道 `shareimport <分享 id> replace|copy`。下載檔名帶版本、版本號變了從頭下載、封包讀不出來刪掉、忙的時候先說，同 Mac。`MainWindow.ImportShared`、`OpenShareLink` 是 async void，沒預期的例外在裡面接住顯示（WinUI 不會交給 UnhandledException）。
- **統計**：`UsageStats` 的 `shares`（shared、imported、stopped、linkImported），同 M§30.4。
- **用 email 寄出**（M§99.4、R125.11、D225）：分享對話框的同一頁、同樣的字；附件、郵件內文由 `AppController.EmailAttachments`／`EmailDraft` 做（跟 Mac 同檔名、同內文）。開新郵件用 Simple MAPI `MAPISendMailW`（`MAPI_DIALOG | MAPI_LOGON_UI`，在 STA 的背景執行緒）：傳統 Outlook、Thunderbird 這類會開新郵件；回傳不是成功也不是使用者取消時改開 Windows 的分享視窗（`Share.Files`，選 Outlook 或郵件）。先看登錄有沒有支援 Simple MAPI 的預設郵件程式（`Software\Clients\Mail` 的預設值、那個程式有 `DLLPath`／`DLLPathEx`，HKCU 先、HKLM 後）：沒有時直接開分享視窗——直接呼叫的話 Windows 會先跳自己的「沒有相關的電子郵件程式可以執行要求的動作」，按掉才輪到分享視窗（虛擬機實測，只有新版 Outlook 的電腦就是這樣）。分享視窗要拾音在前景才開得出來（使用者按按鈕時本來就是；UI Automation 的 Invoke 不會把視窗拉到前面，測試用 `uia.sh lclick`）。控制通道 `shareemail <會議 id> <pdf,docx,shiyin>`（不開郵件 app，回傳主旨、內文、附件）。
- **Services**：`EnterpriseShares`（同 Mac 的同名檔）：純函式 `CreateBody`、`ParseSharing`、`Positive`、`AsBool`（true／false，數字 0、1 也算，同 Mac 的 `NSNumber as? Bool`）、`ParseMeeting`／`Contents`／`Person`／`Recipients`（500 截斷）／`Link`／`Detail`／`SharedWithMe`／`Summary`、`ParseShareLink`；API 同 M§99.2，8 MB 續傳上傳（400 從頭傳一次）、Range 下載。`EnterpriseServer` 加：`EnterpriseInfo`／`EnterpriseAccount` 的 `Sharing`（帳號 JSON 存 `sharing`，公司開了才有）、`Call` 的 `expireOnForbidden`（分享的 403 不當成登入失效）、`CallRaw`（位元組、攤平的標頭，含 Content-Range）、`SendRaw`（不帶 token：用公開連結打開的分享）。
  - `AppController.Shares.cs`（同 Mac 的 Store/Shares.swift）：`ShareMeeting`（回傳沒加進名單的信箱；取消、失敗時 `DELETE` 半套的分享）、`UpdateShareContents`、名單、連結、期限、`StopSharing`、`RefreshSharedWithMe`（看過的版本存 `settings.json` 的 `seenShares`）、`ImportShared`／`ImportShare`（下載到 `tmp/shared-<id>.shiyin`，下載到一半的留著接著下載）、`HideShared`、`ShareSummary`；`CancelShare`。事件 `SharesChanged`（只重畫）、`SharedMeetingArrived`（通知）、`SharedItemGone`。第一次分享的說明記在 `shareNoticeShown`。統計（M§99.4 最後一條）同 Mac 還沒做（SH4）。
- **App**：
  - 分享對話框（`ShareDialog`，照 Sheet 的樣子，內容寬 472）：三種樣子、按鈕、字同 Mac 的 ShareSheet。同時只能開一個 `ContentDialog`：第一次分享的說明、停止分享的確認在同一個對話框裡換頁；開著時的錯誤寫在對話框裡（`MainWindow.ShowError` 轉過去）。信箱欄位 Enter 或逗號變成一顆（欄位空的時 Enter 是「分享」），打字停 0.25 秒問員工名單；重建時焦點留在原本那一顆（`SheetDialog.Repaint`，§11.91）。上傳的進度就地換數字、不整塊重畫（`UpdateInPlace`）：上傳時還可以打下一個人的名字，每 1% 重畫一次的話打字會斷，注音組到一半的字也會不見。
  - 會議頁：標題旁「編輯」後面「分享」（垃圾桶、錄音中的不放；滑過說明改成「傳給同事、建立連結，或存成 .shiyin 檔案傳給別人」，Windows 沒有 AirDrop）；資訊列在資料夾後面寫「已分享給 N 人・連結」（點了打開對話框）、「來自 X 的分享」。打開會議頁時問一次伺服器（沒分享過不連網）。會議的右鍵、「⋯」、「更多」在「編輯會議…」後面加「分享…」。
  - 側欄「與我分享」：資料夾那一段下面，有東西時才出現（可以收起，鍵 `shared`）；每列圖示、標題、分享者・日期，沒匯入過或已更新的有圓點；點了右邊預覽（同 Mac 的 SharedPreview），右鍵和「⋯」：匯入（再匯入一次）、從清單移除。
  - 查新的分享：打開主視窗、主視窗回到前景（`Activated`）、每 15 分鐘；登入、登出、換帳號之後馬上查一次、不送通知（`EnterpriseServer.Changed` → `AppController.SharedAccountChanged`：帳號、登入了沒真的變了才打伺服器，同 `CloudRecords`、`Announcements`）；新的送 Toast，點了是 `shiyin:open?share=<id>`（`NotificationLinks.Link.OpenShare`）打開那一列。`shiyin:share?…`（`shiyin://share/?…` 也認得）走 §12.1 的單一執行個體，確認用 `Dialogs.Confirm`（同 Mac 的文字）。
  - 設定「企業伺服器」：公司開了分享時加分享的隱私說明（同 Mac）。
- **控制通道**（`ControlPipe.Shares.cs`，同 Mac §99.6，直接回 JSON；要等網路的等做完才回）：`share <會議 id> <JSON> [nowait]`（nowait 馬上回，結果用 `shareresult`）、`sharecancel`、`shareinfo <會議 id>`、`shareupdate <會議 id>`、`sharestop <會議 id>`、`sharedwithme`、`shareselect <分享 id>`、`shareimport <分享 id>`（回傳匯入的會議 id）、`shareopen <shiyin://share?…>`（會跳確認）、`shareopensheet <會議 id>`、`shareui add <信箱,…>|share|close`（對話框裡填信箱、按「分享」、關掉）；`state` 加 `shareDialog`（樣子：file／loading／new／shared／confirm:標題）、`selectedShared`、`sharedWithMe`、`shareBusy`、`shareProgress`。
- **測試**：標準答案 `server/shares.json`（`EnterpriseTests.SharesMatchMac`）、`db/*`；`EnterpriseTests.Shares.cs` 的假伺服器照 M§99.2：分享（409 接著傳、不帶錄音和筆記的封包）、名單（公司以外的放回欄位）、連結、期限、更新版本、停止分享、取消時刪掉半套、與我分享（只通知一次、更新過再通知）、匯入（shared_from、回報版本、tmp 清掉）、公開連結沒登入也能拿摘要和下載、只有公司的連結說明要先登入、公司關掉分享（403）不登出、不合理的回應；`NotificationLinksTests.OpensSharedMeeting`。
- **驗證**：`dotnet test`；虛擬機登入開發用的伺服器，收 Mac 分享的會議、匯入；分享一場給 Mac；UI Automation 點分享對話框、側欄右鍵；淺色、深色截圖。連結在 Mac 的瀏覽器打開（虛擬機沒有瀏覽器）。

### 11.59 詞彙表的群組和排序（R126，M§100、D213）

- **Data**：`MigrationSql.V20` 同 Mac §100.1（逐字相同）；`AppDatabase` 的函式同名、規則相同。
- **Core**：`GlossaryOrder.Rank(terms, context, groups)` 加同一組的那一層（M§100.2）。
- **Services**：`AppController` 的建立、改名、刪除群組、`SetGroup`、`AddTerms(text, group)`、`ImportGlossary(path, group)`、`ExportGlossary(path, terms)`；`JobRunner.TranscriptionGlossary` 帶群組。排序存 `settings.json` 的 `glossarySort`。
- **App**：詞彙那一頁（原本在設定，現在在側欄，§11.62）：群組那一列（`ItemsRepeater`／換行的 `WrapPanel` 做的膠囊按鈕，右鍵 `MenuFlyout`：重新命名…、刪除群組…）、選到群組時的那一行、排序的 `ComboBox`、每個詞後面的群組、右鍵「加到群組」（`MenuFlyoutSubItem`＋`ToggleMenuFlyoutItem`）、勾選那一列的「加到群組」「從「X」移出」；新增、改名用 `RenameDialog`（加兩種目標），刪除用 `ContentDialog`（同時只開一個）。字同 Mac。
- **控制通道**：`glossarygroup`、`glossaryfilter`、`glossarysort`，同 Mac §100.4。
- **測試**：標準答案 `db/65`～、`util/glossary-order.json`（`DatabaseTests` 加群組的步驟）。
- **驗證**：`dotnet test`；虛擬機用控制通道建群組、篩選、排序，UI Automation 打開右鍵選單，設定頁截圖。

### 11.60 紀錄：卡片、時間點靠右（R127，M§101、D215）

- **App**：紀錄分頁的每一段放進 `Border`（`Ui.NotesCard`：圓角 12、內距 16×12 跟著文字大小，底和框用 `ThemeResources` 的 `CardBackgroundFillColorDefaultBrush`、`CardStrokeColorDefaultBrush`，對比主題沒有底、文字顏色的細框）；條目是四欄的 `Grid`（內容 `*`、「？」、時間點 `Auto` 靠右（`MinWidth` 44×文字大小，沒有時間點的列留同樣的寬）、滑過才出現的「⋯」），不再有前面的「•」；待辦四欄（負責人、事項、期限、時間點），「？」和「⋯」在事項那一欄的最後，時間點那一欄右邊補「⋯」的寬加欄距（34），跟條目的時間點上下對齊；議題整段一張卡片、議題之間一條線，名稱那一行時間點靠右（同樣補 34）；「人物」每人一張卡片。段落標題小一號（`ContentTitle` 16，議題名稱 15）。`Border` 的框線佔內容寬度（CLAUDE.md 的坑），內距要算進去。
- **正在播放的那一條**：`Player.Anchor`（同 Mac 的 `anchor`），時間點按鈕傳條目的 `NoteItemRef.Anchor`（議題名稱是 `topic:N`）；`Seek(seconds, play, anchor)` 以外的跳轉（播放條、議題帶、逐字稿、鍵盤）、換錄音清掉。那一列淡淡的青瓷綠底（10%，同 Mac 的實作；對比主題是反白顏色的細框）、時間點 `AccentTextFillColorPrimaryBrush`；其他時間點 `TextFillColorSecondaryBrush`（滑過一般字色）。`Player.AnchorChanged` 時紀錄分頁就地換那兩列的樣子（`NotesTabs.UpdateAnchor`），不整頁重畫：重畫會捲回最上面。逐字稿正在播放的那一段的時間點同樣用強調色；即時逐字稿、提問的出處、人物頁待辦的時間點一律灰色；心智圖、編輯錄音的時間不變（同 Mac）。
- **控制通道**：`seekitem <秒> <anchor>`、`state` 的 `player.anchor`（同 Mac）。
- **驗證**：虛擬機的示範資料截紀錄（條列、人物、議題、待辦）淺色、深色、英文、150%、對比主題（夜空）；`seek` 之後截那一列。

### 11.61 會議頁上方安靜一點（R128，M§102、D216）

- **App**：上方的分頁（原本的 `SelectorBar`，鍵盤、UI Automation 的選取照舊）用輕量的樣式覆寫改成文字按鈕的樣子（`Ui.QuietTabs`）：選到的淡灰底（字色 9%）、字照常的顏色，底線（pill）透明，沒選到的灰字、滑過 5% 的底；「條列／心智圖／人物」、逐字稿的「原文／精簡」、問所有會議的範圍、引導的「你平常用哪個 AI？」也用同一個。對比主題時照平台的樣子（開著 app 換成對比主題時拿掉覆寫）。工具列的「匯出」（`SplitButton`，`Ui.QuietSplit`）、「更多」改成透明底、灰字灰圖示，滑過淡底；「匯出」照舊圖示加文字和箭頭，「更多」照舊圖示加文字。標題旁的「編輯」「分享」換成灰色的圖示按鈕（`Ui.QuietIcon`：`Edit` E70F、`AddFriend` E8FA（同 Mac 的 person.badge.plus：「匯出」已經是分享的箭頭），`ToolTipService` 說明，`AutomationProperties.Name` 是原本的字）；與會者的名字灰字（跟著按鈕的字色，滑過一般字色）、說話者顏色只在頭像；兩個選單灰字。
- **待確認**：拿掉整條的 `Expander`，「條列／心智圖／人物」那一列右邊加「待確認 N」的按鈕（琥珀色的「？」E9CE＋灰字＋小箭頭 E70D／E70E；`AutomationProperties.Name`「待確認 N 題」、`ItemStatus`「已展開／已收起」），點了在下面展開（同一份 `ReviewTab.Embedded`，放在 `Ui.NotesCard` 裡），再點收起；看以前的版本時、沒有待確認時不顯示。
- **編輯列**：版本紀錄（History E81C，按下打開選單）、復原上一版（Undo E7A7）、編輯（Edit E70F）只放灰色圖示（工具提示、`AutomationProperties.Name`）；停用時是停用的字色。
- **強調色盤點**：`Ui.Link`（`HyperlinkButton`）、`Ui.Borderless` 的預設字色從強調色改成 `TextFillColorPrimaryBrush`（連結滑過 `Secondary`），整個 app 的文字按鈕、連結都跟著改；人物頁的鉛筆改成同一種灰色圖示；引導第一步的圖示改灰色；使用說明的待確認、鉛筆的說法照 Mac 改。保留（狀態）：正在播放（時間點、逐字稿那一段、播放條）、錄音中、拖曳可以放的地方、篩選中、完成的打勾、已登入、已下載、我的頭像外圈、新的分享、引導的進度、提示條的淡底、心智圖的時間；強調色的實心按鈕（`AccentButtonStyle`）是平台的主要按鈕，不在這次盤點。
- **控制通道**：`tab review` 展開待確認（同 Mac）。
- **驗證**：虛擬機截有待確認、沒有、看舊版本、垃圾桶各一張；淺色、深色、英文、150%、夜空；只用鍵盤（Tab 到「待確認 N」按 Enter 展開）、UI Automation 的名稱。

### 11.62 詞彙表放在側欄（R129，M§103、D217）

- **App**：側欄最上面一組加「詞彙」（同「所有會議」「人物」那種列，`Dictionary` 字形 E82D（同設定頁的圖示），無障礙的值「N 個詞」，`SidebarMode.Glossary`，下面的列表照舊是會議），選到時右邊是 `GlossaryPage`（`Views/GlossaryPage.cs`：標題「詞彙表」、說明，最寬 820、靠左，整頁一起捲）：把設定「詞彙表」頁的內容搬成一個類別（`GlossaryEditor`，不是 XAML 的 `UserControl`，D59），兩邊共用的程式只剩這一份；主視窗重畫時資料（詞、群組、組員、建議、公司的詞、排序、篩選、深淺色）沒變就不重建（不然輸入框打到一半的字、焦點會不見）。群組的新增、改名改用照 Sheet 樣子的對話框（`SheetDialog`），刪除群組、刪除勾選用 `Dialogs.Confirm`（開在主視窗上，同時只開一個）；鉛筆、垃圾桶改成灰色圖示、連結一般字色（R128.6）。設定沒有詞彙表這一頁（R181.11）；`App.ShowGlossary`（主視窗拿到前景、搜尋中先清掉、選到「詞彙」）。帶到詞彙表的地方：使用說明加 Mac 的那一條（Windows 的逐字稿、引導沒有帶到設定頁詞彙表的提示）。Ctrl+F 在這一頁搜尋詞彙（詞少、沒有搜尋框時是新增的輸入框）；Delete 有勾選時刪勾選的（這一頁、側欄的 Delete 都是）。看著詞彙表時列表沒有選到的，點哪一場（包括原本那場）都回到會議；側欄的 Enter、F2、Ctrl+Delete 不動看不到的那場。
- **控制通道**：`sidebar glossary`、`openglossary`；`state` 的 `sidebarMode`（`glossary`）；`glossaryfilter`、`glossarysort`、`glossarygroup` 改成重畫主視窗的這一頁。
- **驗證**：虛擬機截主視窗的詞彙頁（淺色、深色、英文）、設定頁只剩入口；§11.59 的群組、勾選、匯入匯出在新的頁面用 UI Automation 再按一次。

### 11.63 聲紋不會被帶歪（R130，M§104、D218）

- **Data**：`MigrationSql.V23` 同 Mac §104.1（逐字相同）；`LearnVoiceprint(..., learn)`、`SetMeetingVoice`、`PersonMeetings` 的 `UsesVoice`、`CanUseVoice`、`PeopleOverview` 的 `VoiceMeetings` 同 Mac 的規則。Windows 的聲紋模型跟 Mac 不同（R28.6），規則一樣。`SpeakerName.LearnVoice` 跟著整列寫入（`InsertSpeakerRow`）：重新轉錄保留名字時一起保留、分割會議、合併會議接在後面的說話者照抄；重新辨識說話者、說話者的「復原」回到 1（同 Mac：說話者的復原快照沒有這一欄），重新辨識說話者之後沿用名字重新學聲紋時，舊的說話者裡同名（不分大小寫）而且 `LearnVoice` 是 false 的照樣不學（`JobRunner`，同 Mac 的 b226d3a）；編輯錄音的快照（`Snapshot`）寫 `learnVoice`（同 Mac 的 `SpeakerName` 用 JSONEncoder 寫出來的樣子），還原時讀回來，沒有這個鍵的舊快照當成 1。
- **Services**：`MeetingDetail.SpeakerVoice`（`SpeakerVoiceState(Learnable, Learn)`，同 Mac 的 `speakerVoice`）；`AppController.RenameSpeaker(..., learnVoice)`：null 照這位說話者上次的選擇，套用猜到的名字、待確認回答傳 true（R130.3）；`SetMeetingVoice(personId, meeting, on)` 做完 `Notice` 一行。
- **App**：會議頁上方說話者的改名彈窗（`DetailView.SpeakerRenameFlyout`）、逐字稿的說話者名字（`TranscriptTab.RenameFlyout`）加 `CheckBox`「用這段聲音認得他」和下面一行說明（`Views/LearnVoiceToggle.cs`），顯示條件同 Mac（打字時跟著變）；會議頁上方名字沒改、只改勾選也存；逐字稿的那一個顯示勾選時上面的說明換成不提聲音的那一句（同 Mac 的 `RenameSpeakerForm`）。人物頁的會議列表加 `waveform` 對應的字形（`Microphone` E720，沒有的列透明佔位，「說了幾分鐘」那一欄才對齊）和右鍵／「⋯」的兩項（「不要用」用 `MicOff` EC54）；人物頁上方那一句。
- **控制通道**（`ControlPipe.Polish.cs`）：`speaker <會議 id> <說話者> <名字> [learn=0|1]`（Windows 原本沒有這個指令，這次加上）、`meetingvoice`、`personmeetings <人的 id>`（直接回 JSON），同 Mac §104.4。
- **測試**：標準答案 `db/`（`DatabaseTests` 加步驟）。
- **驗證**：`dotnet test`；虛擬機用控制通道改名不學、人物頁關開，截改名對話框和人物頁。

### 11.64 問所有會議寫出查了什麼（R133，M§107）

- **Services**：`AskAll` 多一個 `Action<AskPhase>`（在背景的執行緒呼叫，畫面排回 UI 執行緒），進度分兩段（`AskPhase.Keywords`、`Answering(Words, Count)`）；回答已經存了 `keywords`、`meetingIds`（同 Mac）。
- **App**：問所有會議的視窗每一題的回答上方一行灰字（`AskTab.QuestionCard` 給了 `meetingOf` 才有，單場的提問不顯示）：「用「A」「B」找到」＋可以點的「N 場會議」（底線、小箭頭，`HyperlinkButton`，名稱、`ItemStatus` 已展開／已收起），就地展開清單（日期、標題，點了打開主視窗那場、停在紀錄），字同 Mac；關鍵詞最多 5 個（`AskTab.WordList`）；不在主視窗會議列表（垃圾桶、已刪）的不列，都不在了寫「找到的會議都已經刪除」。原本回答下面的「參考了 N 場會議」拿掉。問的時候那一行照 `AskPhase` 換字（「正在想要找什麼…」→「用…找到 N 場會議，正在用 X 整理回答…」）。範圍的分頁同 §11.61 的文字按鈕樣子。
- **驗證**：`dotnet test`（解析已有的標準答案不變）；虛擬機接 `fake-llm-server.py` 問一題，截過程兩段和回答上方那一行。

### 11.65 用郵件分享時預先填好（R134，M§108）

- **App**：`Share.File(window, path, title, description, text)`：`DataRequest.Data.Properties.Title` 是「<會議名稱>（<日期>）」、`Description` 一句、`SetText` 放 R134.1 的內文；字跟 Mac 一樣（介面語言）。匯出視窗按「分享」時照匯出的內容組。
- **驗證**：`dotnet build`；虛擬機打開分享視窗看標題（郵件 app 要登入帳號，沒有的話只看分享視窗上的標題和說明）。

### 11.66 從網址匯入（R135，M§99.4；2026-12-08 前叫「從連結匯入」）

- **Services**：`EnterpriseShares.ParsePastedLink(text, allowLocalHttp)`、`Resolve(PastedLink)` 照 M§99.4（同樣的規則、同樣的錯誤）；解析的結果比對標準答案的 `pastedLinks`。
- **App**：`ImportLinkDialog`（`ContentDialog`，同其他彈窗的樣子）：網址的 `TextBox`、說明行、預覽卡，主要按鈕「匯入」在 `ready` 之前停用；`TextChanged` 0.4 秒後解析（新的字取消上一次）。按「匯入」關掉對話框再接 `ImportShare`（再匯入的問題同「與我分享」）。入口：側欄下面「匯入」旁的選單、主視窗的 Ctrl+Shift+O。
- **驗證**：`dotnet test`（標準答案）；虛擬機貼 Mac 分享的公開連結、公司連結（登入後）各匯入一次。

### 11.67 帳號、分享的權限（R136、R137，M§109）

- **Core**：`ServerNames`（`Localization/ServerNames.cs`）：拿不到 `EnterpriseServer` 的地方（整理工具的名稱 `LLMProvider.Enterprise.Label()`／`ShortLabel()`、`SummarizerProblem.Message`、`EnterpriseException.Of` 沒給 `cloud` 時）照存著的帳號換字，App 啟動時接上 `IsCloud`，沒接（測試、shiyin-mcp）當成公司。`CloudQuota`（`Model/CloudQuota.cs`）：403 `quota_exceeded` 的解析和 R136.7 的字（轉錄、整理都用，所以放 Core）；電腦數超過方案（`limit: "devices"`）的 `url` 是 `DevicesPage`，`AccountSignIn` 記在那一列、`Row`／`AccountRows` 放「管理已登入的電腦…」（R136.3、M§109.2）；換 token 帶的 `deviceKey`（M§36.2、D272）由 `EnterpriseServer.DeviceSeed` 算，App 給登錄檔的 `MachineGuid`（64 位元的檢視，讀不到時用設定 `deviceKeySeed` 的隨機值）；`DateText.ServerDay` 是伺服器時間換成這台電腦的日期（同 Mac 的 `ShareDate.day`）。
- **Services**：
  - `EnterpriseInfo.Cloud`、`EnterpriseAccount.Cloud`（照 info 的 `cloud` 記進 settings.json 的帳號）、`EnterpriseServer.Kind`（`EnterpriseKind.None／Company／Cloud`）、`IsCloud`、`Named(company, cloud)`、`DisplayName`（「拾音雲端」或「企業伺服器（公司名）」）。錯誤訊息照登入的是哪一種（或正在連的是不是雲端的網址：登入雲端時還沒有帳號）換字。
  - `CloudService`（`CloudService.cs`）：`Released`（還沒開放，`false`）、`DefaultUrl`（`https://shiyin-api.weibuilds.com`）、設定的鍵 `cloudWorkspace`、`accountPromptShown`；`EnterpriseServer.CloudDebugUrl`（DEBUG 的 `--set cloudServerURL=<網址>`，AppHost 給，同 Mac 的 `-cloudServerURL`）打開雲端並指定網址，`CloudAvailable`、`CloudUrl`。
  - `CloudAccount.Parse`（`GET /api/v1/account`，規則同 Mac、比對標準答案 `server/cloud.json`）；`EnterpriseServer.CloudAccount`（只放記憶體）、`RefreshCloudAccount(force)`（雲端才問，30 秒內不重拿，內容變了才觸發 `Changed`）、`SelectWorkspace(id)`。
  - 送給雲端的請求帶 `X-Shiyin-Workspace`（`Call`／`CallRaw`，還有整理：`IEnterpriseAccess.Workspace`、`OpenAICompatibleApi.Headers`、公司的模型清單）；403 `workspace_forbidden` 時清掉選的工作區、不帶標頭再送一次（`Call` 在 `CallCore`，整理在 `EnterpriseApi.GenerateJson`：`LLMException.ServerKind`）。登入另一台、登出時清掉工作區和帳號資料。
  - `EnterpriseServer.Failure`：403 只有 `forbidden` 才是 `Forbidden`（`ExpiresLogin`，D221）；沒有 kind 的 401、403 是路上擋下的，當成 `server_error`、登入留著（D299）；`quota_exceeded` 是 `EnterpriseFailure.QuotaExceeded`（帶 `Quota`，不是設定問題也不是暫時的）；`workspace_forbidden`、`password_required`、`wrong_password`、`view_only` 是一般的 `Server` 錯誤。`CallCore` 只在 `ExpiresLogin` 時登出。再送一次的內容先讀成位元組（原本第二次送出時拿的是已經放掉的內容）。
  - 轉錄（`ServerTranscriber`）：額度用完停著等（`QuotaRetry` 預設 60 秒再問），`ServerNote.Quota` 讓畫面多「升級方案…」；排隊、前面有人時照方案（R167，同 Mac §36.3）：付費「訂閱優先，前面還有 N 場」，免費 `ServerNote.Upgrade` 讓畫面多「訂閱優先轉錄…」（照狀態的 `prioritized`，舊的雲端看 `CloudAccount.PlanId`）；等待、排隊、轉錄的階段名稱雲端另一句（`MeetingStatus.IsWaitingForServer` 認兩種）。整理：`ApiRequest.ServerError` 收到 `quota_exceeded` 是 `LLMErrorKind.Quota`（`LLMError.quota`，不是設定問題、統計算 `limited`）。
  - `ServerUse`：轉錄、整理用伺服器的開關（`accountLocalEngine`、`accountPreviousProvider` 記住登入前的設定，取消時改回去，鍵同 Mac）；`AfterSignIn`：公司照 R49.3 預設都用公司的，雲端轉錄留在這台電腦、整理不動，拿一次帳號資料。
  - 分享：`Sharing.LinkAccess`、`ViewOnly`、`AllowedAccess`（舊的伺服器：company，`publicLinks` 時加 public）、`SupportsViewOnly`，存帳號時照原樣記；`Detail`／`SharedItem`／`Summary` 的 `ViewOnly`；`ShareLink.Password`（只在記憶體，`LinkRequest` 帶 `X-Shiyin-Share-Password`）、`WebUrl`（`/s/<代碼>`，名單上的人 `/shares/<id>`）；`CreateBody(…, viewOnly)`（true 才帶）、`SetLink(id, access, password)`、`SetViewOnly`、`Resolve(pasted, password)`；`AccessLabel`、`ValidPassword`（4～64 個字形叢集）、`GeneratePassword`（8 個字，不用 0／O、1／l）。`AppController`：`ShareMeeting(…, password, viewOnly)`、`SetShareLink(…, password)`（成功時提示「已設定連結的密碼」）、`SetShareViewOnly`、`ResolvePastedLink(pasted, password)`、`NeedsPassword(e)`；只能看的分享 `ImportShared` 不匯入。
  - `X-Shiyin-Share-Password` 的值是密碼的 UTF-8 百分比編碼（`SharePasswordHeader` = `Uri.EscapeDataString`，同 Mac，M§109.2），伺服器解碼再比對；`NoRedirectClient` 的 `RequestHeaderEncodingSelector` 用 UTF-8 只是保險。
  - 分享對話框只在這場的分享資料、上傳進度變了才重畫（`rendered` 對 `Snapshot`）：別的分享變了（app 回到前景時與我分享重新整理）也整個重畫的話，密碼欄位會重建。密碼欄位重建時密碼等 `Loaded` 才填回（建立時塞的初始值載入後會被清掉），顯示與否記在 `passwordVisible`；「產生」直接記下密碼、換按鈕的狀態，不靠 `PasswordChanged`（2026-11-29 虛擬機：按「產生」後密碼不見、「儲存」不能按）。
- **App**：
  - `AccountViews.cs`：`AccountSignIn`（登入中、各列的錯誤放在這裡：Windows 的登入頁用瀏覽器打開，登入完從 `shiyin://auth` 回來，`App.EnterpriseSignedIn` 交給 `Finished`；「取消」叫 `EnterpriseServer.CancelSignIn` 忘掉這次的 state，之後才回來的不算）、`AccountChooser`（三列一樣大：拾音雲端／公司的伺服器（網址欄位、Enter＝登入）／只用這台電腦；登入後是「已登入 <信箱>（雲端加 · <方案> 方案）」＋轉錄選單＋登出；雲端沒開放時沒有雲端那一列；文字同 Mac）、`AccountDialog`（舊用戶的對話框，SheetDialog，「先不要」／「完成」）、`AccountSettings`（設定的「帳號」：沒登入是選擇器＋一行說明；公司是原本那一頁；雲端是帳號、工作區、方案＋升級方案、這個月的用量和重算日、兩個開關、隱私說明、管理帳號、登出）。
  - 從設定頁（或加入連結）開始的登入完照舊打開設定的「帳號」、提示「已登入企業伺服器」／「已登入拾音雲端」；從引導、對話框開始的回到那裡，失敗的原因寫在那一列。
  - 引導：雲端開放時四步（歡迎 → 帳號 → 整理工具 → 準備好了），整理工具多「拾音雲端」排第一（登入了雲端、雲端有提供整理時），選了照樣測一次；完成時記成跳過舊用戶的對話框。舊用戶：`App.PromptAccountIfNeeded`（啟動、錄完音時判斷，規則同 Mac）。
  - 設定：側欄的「企業伺服器」改名「帳號」（圖示換成 Contact）；整理工具的選項、正式轉錄的選項用 `DisplayName`；整理工具的說明、通知、回報問題、使用說明的隱私段落雲端另一句（Windows 的說話者也在伺服器辨識，隱私說明照 Windows 的實際寫）。
  - 會議頁：轉錄停著等額度時多「升級方案…」，整理失敗是 `LLMError.quota` 時多「升級方案…」。
  - 分享對話框：「誰打得開」照 `AllowedAccess`（沒有允許的就不顯示連結）；選密碼時 `PasswordBox`（眼睛切換顯示、「產生」），4 個字以上「分享」「建立連結」才能按（打字時只換按鈕的狀態，不重畫整個對話框）；已經是密碼連結時「已設密碼」＋「改密碼…」（按「儲存」才送）；「只能看，不能下載或匯入」；說明、確認的字雲端另一句。
  - 收到的人：與我分享的預覽、右鍵、「⋯」在只能看時換成「在網頁上看」；從網址匯入的預覽寫原因、主要按鈕換成「在網頁上看」；`password_required` 時換成密碼欄位（Enter 或「確定」），`wrong_password` 寫「密碼不對，再試一次。」；`shiyin:share` 碰到密碼連結、只能看的分享改開「從網址匯入」。
  - DEBUG 控制通道（`ControlPipe.Shares.cs`）：`account`、`accountprompt [reset]`、`cloudaccount`、`workspace <id>`、`accountsignin cloud|company [網址]`、`accountcancel`、`open account`；`share` 的 `password`、`viewOnly`，`sharelink <會議 id> <權限|none> [密碼]`、`shareviewonly <會議 id> on|off`、`importlinkpassword <密碼>`、`shareui link …|viewonly …|state`；`state` 加 `account`、`enterprise.kind`。
- **驗證**：`dotnet test`（標準答案 `server/cloud.json`、`server/shares.json`；假伺服器的帳號、工作區、額度、密碼連結、只能看，`EnterpriseTests.Cloud.cs`、`EnterpriseTests.Shares.cs`）；虛擬機接 Mac 上跑的 `fake-cloud-server.py`（`ssh -R` 讓虛擬機連 `127.0.0.1:<埠>`，`--set cloudServerURL=http://127.0.0.1:<埠>`；DEBUG 只接受本機的 http）走一次引導、舊用戶的對話框、設定、分享、從網址匯入（2026-11-29 走過）。虛擬機沒有瀏覽器：按「登入或註冊」後用 `enterprise pending` 拿網址、在 Mac 上走完登入頁，回呼用 `openlink` 交回。

## 12. 系統整合
- 整理的請求帶哪一場、哪一種工作（R136.11、M§109.7）：`Shiyin.LLM/LLMClient.cs` 的 `LLMUse.Begin`（`AsyncLocal`），`JobRunner` 的整理、校正、猜說話者、精簡，`Asking`、連線測試在送出前 `using`；企業伺服器、拾音雲端的後端加 `X-Shiyin-Purpose`、`X-Shiyin-Meeting`。

### 12.1 單一執行個體、開檔

- `AppInstance.FindOrRegisterForKey`：第二次啟動把參數（要開的檔案）轉給已經開著的拾音再結束。
- 安裝時在 `HKCU\Software\Classes` 註冊 `.shiyin` 的預設程式、音訊和影片的「開啟檔案」清單（Velopack 安裝、解除安裝的 hook）。

### 12.2 通知（R11.2、R19.4）

- 用 Windows 本身的 `ToastNotificationManager`（D62），不用 Windows App SDK 的 AppNotification：AppNotification 依賴 Windows App SDK 的 Singleton 套件，自帶部署、沒打包的 app 註冊時就失敗（`Register()` 回 0x8007007E）。
- 通知用的 AppUserModelID `Weiwei.Shiyin` 登錄在 `HKCU\Software\Classes\AppUserModelId\Weiwei.Shiyin`（`DisplayName` 依 Windows 語言是「拾音」或「Shiyin」、`IconUri` 是安裝資料夾裡的 `Assets\Shiyin.png`），每次啟動都寫一次（路徑變了也跟著改）；不改程序本身的 AppUserModelID（工作列跟 Velopack 的捷徑同一組）。
- 內容：完成、失敗、偵測會議（按鈕「開始錄音」「不要再提醒這個 app」；「停止並轉錄」「繼續錄」）。點通知、按按鈕都是 `shiyin:` 網址（`HKCU\Software\Classes\shiyin`，`URL Protocol`），Windows 會用網址當參數開拾音，第二個拾音把參數轉給已經開著的那個（§12.1）後結束；拾音沒開時就直接開起來處理。
  - `shiyin:open?meeting=<id>`：打開那場會議。
  - `shiyin:prompt?action=start|mute|stop|continue&app=<id>&token=<權杖>`：權杖是每次啟動隨機產生、只放記憶體，對不上時（網頁裡的連結、上次啟動留下的舊通知）只打開主視窗，不開始錄音、不停止錄音。
- 看通知有沒有被關掉：先讀 `ToastNotifier.Setting`；它丟出例外時（剛登錄 AppUserModelID 的那次啟動會）改看 Windows 存使用者設定的登錄（`PushNotifications` 的 `ToastEnabled`、`Notifications\Settings\Weiwei.Shiyin` 的 `Enabled`）。關掉時偵測會議改用 §11.1 的小視窗（同 Mac 的退路）。測試時要從「設定 → 系統 → 通知」關，直接改登錄不會馬上生效（通知平台有自己的狀態）。
- 解除安裝時（Velopack 的 hook）刪掉 AppUserModelID、`shiyin:` 的登錄，清掉通知中心裡拾音的通知。
- exe 的路徑要固定：Velopack 的 `current\` 資料夾每次更新都是同一個路徑。

### 12.3 全域快捷鍵（R11.3、R19.5）

`RegisterHotKey`：Ctrl+Alt+Shift+R 開始或停止錄音、Ctrl+Alt+Shift+B 標記重點（只在錄音中註冊）；`MOD_NOREPEAT`。不用 Win 鍵（Win+Alt+R 是 Xbox Game Bar 的錄影，Win 的組合多半被系統佔用）。被別的 app 佔走時回 `ERROR_HOTKEY_ALREADY_REGISTERED`，設定頁列出是哪幾組（等於 Mac 的獨佔註冊）：`GlobalHotKeys.Conflicts` 試著註冊，沒在錄音也知道；試成功的，現在該註冊著的留著、其他馬上放掉（同 Mac，M§150.3）。哪幾組註冊著看 `state` 的 `hotKeys`。

### 12.4 偵測會議（R19.4、R184.11，D309）

- 照 Mac 每 2 秒看一次（`Shiyin.Platform.Windows/MicrophoneUsage.cs`，計時器在 `Services/MeetingDetector.cs`），兩個來源合起來，拾音自己不算。一個讀不到，另一個照用，log 只記一次。
  - **正在收音的工作階段**（`Capturing`）：每個啟用中的收音裝置，`IAudioSessionManager2` 列出的工作階段裡狀態是 Active 的。
  - **麥克風使用紀錄**（`Recorded`）：`HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone`。封裝的 app 用套件家族名稱當子鍵（新版 Teams 是 `MSTeams_8wekyb3d8bbwe`），桌面 app 在 `NonPackaged\` 下、路徑的 `\` 換成 `#`（例如 `C:#…#Zoom.exe`）；`LastUsedTimeStop = 0` 表示正在用。程式當掉、強制關機時這個 0 會留著，所以還要那個程式現在有在跑、而且在 `LastUsedTimeStart` 之前就打開了才算。
- 收音的程序是哪個 app（`RunningApps.AppOf`，純邏輯，Mac 上測得到）：先看它的套件家族名稱、再看執行檔名稱，不在名單裡就往上找打開它的程式（`msedgewebview2.exe` 是新版 Teams、Webex 裡的網頁在收音，外掛程序也是）。
- 同一個 app 有好幾個名字的（Teams 的套件和執行檔、新舊版的 Webex）一律用名單的第一個（`MeetingDetector.Known`）：兩個來源給的名字不一樣，不能當成兩個 app 問兩次。「不要再提醒」以前存的是另一個名字也認得。
- DEBUG：`micusage [次數]` 把兩個來源分開列；給次數就連續看，回報每次幾毫秒、控制代碼和記憶體多了多少。
- 驗證（2027-01-01，虛擬機加一張 QEMU 的假音效卡，用一支改名成會議 app 的小程式真的收音）：`zoom.exe` 兩個來源都看得到；`ms-teams.exe` 打開的 `msedgewebview2.exe` 收音只有工作階段看得到、算成 Teams；不認識的程式不算；強制結束、沒在跑、後來才打開的程式，紀錄寫著使用中也不算；真的收音走完倒數 → 自動開始 → 不到 1 分鐘放垃圾桶。看一次 1.8 毫秒，連看 1,600 次控制代碼、記憶體沒有一直長。
- app 清單（`MeetingDetector.MeetingApps`、`Browsers`，小寫比對；封裝的 app 比對套件家族名稱的前綴）：zoom.exe、新版 Teams（`msteams_8wekyb3d8bbwe`、ms-teams.exe）、舊版 teams.exe、Webex（ciscocollabhost.exe、webex.exe、atmgr.exe）、slack.exe、line.exe、discord.exe；瀏覽器 chrome.exe、msedge.exe、firefox.exe、brave.exe、Arc（`thebrowsercompany.arc`）、opera.exe、vivaldi.exe，顯示成「Chrome（可能是 Google Meet）」。真的電腦上還沒確認（tasks 的「偵測會議」）。
- 時間規則同 M§21.7：用麥克風 5 秒提醒開始、停 10 秒提醒停止；不要再提醒的清單存在設定。

### 12.5 API key（R27 R21）

- 認證管理員的一般認證，目標名稱 `com.weiwei.shiyin.apikey/<anthropic|openai|gemini|openaiCompatible>`，`CRED_PERSIST_LOCAL_MACHINE`（不跟著帳號漫遊到其他電腦）。
- 同一個 Windows 使用者的程式都讀得到，**不會跳出存取確認**，所以 R21.2、R21.3 處理的情況在 Windows 不存在。照樣只在用到時讀、記在記憶體；存、刪時一起更新；存不進去時說明原因。
- 不寫進檔案、資料庫、log（N6）。

### 12.6 剪貼簿、分享、存檔對話框（R7.3、R7.5）

- 複製富文字：剪貼簿同時放純文字和 HTML（Word、Outlook、Notion 都吃 HTML）；不放 RTF（D54）。
- 分享（R7.5）：`IDataTransferManagerInterop.ShowShareUIForWindow` 打開 Windows 的分享視窗。
- 開檔、存檔：WinUI 的 FileOpenPicker／FileSavePicker（用視窗代號初始化）。

### 12.7 回報問題（R19.7）

`Shiyin.Platform.Windows/SystemInfo.cs`：Windows 版本和 build（登錄 `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion` 的 CurrentBuild、UBR、EditionID、DisplayVersion，build 22000 以上是 Windows 11；加上系統架構）、CPU 名稱（登錄的 ProcessorNameString）、記憶體（`GlobalMemoryStatusEx`）、顯示卡（顯示卡驅動的登錄 `DriverDesc`，不用 DXGI）、whisper 用的顯示卡（shim 的 `shiyin_gpu_device`：ggml 第一個 GPU 裝置的名稱和說明，例如 `CUDA0 (NVIDIA GeForce RTX 3060)`、`Vulkan0 (AMD Radeon 780M Graphics)`；沒有就是「CPU」），其他同 M§21.9。

最近失敗的工作的錯誤種類（`jobs.error_kind`，`ErrorSummary.LogSummary`，R54.4）：整理工具是 `LLMError.<種類>`（同 Mac）；轉錄是 `WhisperError.modelMissing`、`loadFailed`、`failed(<whisper 的錯誤代碼>)`、`cancelled`、`empty`、`qwenFailed(<HTTP 狀態>)`；Windows 系統元件的錯誤（`ExternalException`：COM、Media Foundation、Win32）寫型別和 HRESULT（`COMException 0xC00D36C4`）；其他寫型別名稱。都不含訊息（訊息可能有逐字稿）。Mac 是 `<domain> <code>`，不改（R26.5）。

### 12.8 設定

`SHIYIN_HOME\settings.json`，鍵名跟 Mac 的 UserDefaults 相同（`llmProvider`、`transcriptionEngine`…）。寫入時先寫暫存檔再取代，避免寫到一半。DEBUG 可以用啟動參數覆蓋單一設定（`--set llmProvider=none`），只在這次執行有效，同 Mac 的 `-llmProvider none`。

### 12.9 log

`logs\shiyin-<日期>.log`，保留 7 天；不寫逐字稿和會議紀錄的內容、不寫 key（同 Mac 的規則）。

### 12.10 匿名使用統計（R40.7，M§30）

累計什麼、什麼時候送、送出的格式、`usage.json` 的內容和保留規則都同 M§30.1～30.4。不同的地方：

- 程式：`Shiyin.Services/UsageStats.cs`（有鎖，任何執行緒都能呼叫）。AppHost 建一個，交給 `JobRunner`、`AppController`、`AskService` 的 `Usage` 屬性和 `Importer.ImportFile` 的參數；沒給（測試）就不累計。掛的位置照 M§30.1 的表：`JobRunner.Execute`（工作結束）、`JobRunner.Transcribe`、`AppController.RecordingFinished`、`Importer.ImportFile`、`AskService` 存問答之後。
- 開關：`settings.json` 的 `usageStats`（預設開，同 Mac 的鍵名）。
- 統計網址：打包時寫進 app。`pack.ps1` 讀環境變數 `SHIYIN_USAGE_URL`，用 `"-p:ShiyinUsageUrl=…"` 傳給 `dotnet publish`，`Shiyin.App.csproj` 把它寫成組件的 `AssemblyMetadata("ShiyinUsageURL", …)`；`release-windows.yml` 的打包步驟帶 GitHub 的 repository variable（跟 Mac 同一個）。沒帶就是不送統計的版本。DEBUG 版不讀組件裡的網址，只在控制通道的 `usageurl` 設在記憶體時累計和送（同 M§30.7）。
- `app.os`：`Windows 11 24H2 (26100.4652)`（名稱、DisplayVersion、build.UBR，不跟著介面語言）；`app.chip`：登錄的 ProcessorNameString（同 §12.7）；`app.uiLanguage`：拾音實際用的介面語言，`zh-Hant` 或 `en`（同 Mac 的寫法）。`app` 的字串超過 64 字就截斷（後台只收 64 字以內，被拒的那一天就丟了；Snapdragon 的 CPU 名稱接近這個長度）。
- 送出：用 AppHost 的 HttpClient，每個請求 20 秒逾時；啟動 60 秒後、之後每小時（同 M§30.3）。
- 設定 → 進階的最下面（「其他」之後）一張卡片：「匿名使用統計」和「詳細…」；按下去是對話框（ContentDialog）：開關、說明、「重設匿名 ID」、「完成」（不顯示 JSON）。使用說明「資料與隱私」加一條。文字和行為同 M§30.5，只在有統計網址時顯示（DEBUG 一律顯示）。
- DEBUG 控制通道：`usageurl <網址|off>`、`usage <輸出.json>`、`usageage <天數>`、`usagesend`，同 Mac 的 shiyinctl。虛擬機裡驗證時，假後台（`scripts/dev/fake-usage-server.py`）開在 Mac 上，用 `ssh -R` 讓虛擬機連 `http://127.0.0.1:<埠>`（同 §14.2 測更新）。

### 12.11 企業伺服器（R49～R52，M§36）

- API、流程、錯誤分類、隱私說明同 M§36。程式：`Shiyin.Services/EnterpriseServer.cs`（info、登入、換 token、HTTP、`ISecretStore`）、`Shiyin.Services/ServerTranscriber.cs`（寫 16-bit WAV、建工作、續傳、等結果、解析結果）、`Shiyin.LLM` 的 `EnterpriseApi`（包 OpenAI 相容那一個，key 換成 access token；LLM 專案不能參照 Services，用 `IEnterpriseAccess` 介面拿 token）。都在 net10.0，Mac 上 `dotnet test`（`EnterpriseTests` 用測試裡的假伺服器）。
- HTTP：企業伺服器的請求用自己的 HttpClient（`EnterpriseServer.NoRedirectClient()`，`AppHost.EnterpriseHttp`），`AllowAutoRedirect = false`，收到 3xx 當成錯誤（M§36.2、D126）；整理（`EnterpriseApi`）用同一個（`IEnterpriseAccess.Http`）。`AppHost.Http`（下載模型、更新）照舊跟著轉址。伺服器的回應型別不對（例如 `apiVersion` 是字串）不能讓 `GetValue` 丟出 `InvalidOperationException`：`FetchInfo`、換 token 當成「不是拾音的企業伺服器」，錯誤的 `kind`、`message` 不是字串就當成沒有。
- 登入：設定頁按「登入」→ `BeginSignIn` 檢查網址 → `Launcher.LaunchUriAsync` 用預設瀏覽器打開 `/login`，`redirect_uri` 是 `shiyin://auth`。回來的網址走已經登錄的 `shiyin:` 網址（§12.2）：第二個拾音把網址轉給開著的那個（§12.1），`App.OpenLinks` 看到 `shiyin://auth` 就交給 `AppHost.CompleteEnterpriseSignIn`（不是通知的網址）。`state` 只放記憶體、10 分鐘有效，對不上就忽略。登入完套用預設（轉錄、整理都用企業伺服器，R49.3）、打開設定的「進階」、顯示「已登入企業伺服器」。
- token：認證管理員 `com.weiwei.shiyin.apikey/enterpriseServer`（同 §12.5，DEBUG 沒加 debugRealKeychain 時只放記憶體），網址、帳號存 `settings.json` 的 `enterpriseServerURL`、`enterpriseServerAccount`。啟動參數 `--set` 覆蓋的值登出時只清記憶體（`AppSettings` 本來就這樣）。
- 說話者辨識也交給伺服器（D122）：建工作時 `diarize` 都是 true（R181.1）；結果的 `speakers`、`voices`（伺服器跟 Windows 同一個 ERes2Net 模型）、`diarizationQuality` 直接存進資料庫、比對聲紋，跟本機轉錄一樣。這台電腦不用說話者辨識的模型。
- 伺服器上的工作的生命週期（同 M§36.3，2026-12-01）：
  - 逐字稿存好才刪：`ServerTranscriber.Transcribe` 拿到結果時不刪、不清 payload 的 `remoteId`（`Result.RemoteId`），`JobRunner.Transcribe` 在 `SaveTranscript` 成功後才清 payload、`ServerTranscriber.Remove`（不等它）。存之前 app 結束的話，重開後直接再拿結果，不用重傳重轉。拿到結果後工作被取消（`IsStillRunning` 是 false）不存逐字稿、伺服器上那份也刪。
  - 重建有上限：伺服器上的工作不見了（狀態是取消、過期、不認得的字，或回 `not_found`）會重新建一個、從頭上傳，連續超過 `MaxRecreations`（2）次算失敗（「企業伺服器一直沒有留住這場的轉錄工作」；只去拿的改在這台電腦轉）；狀態走到 `queued`、`running` 就歸零。
  - 收齊了還是上傳中（同 M§36.2，2026-12-18）：`Upload` 在 `HEAD` 的位置 ≥ 檔案大小時不送、回 null，迴圈隔 `PollSettled`（3 秒）再問；連續超過 `MaxSettledPolls`（40）次就刪掉、當成工作不見了重建（算進上面的重建次數），真的有送的一輪歸零。測試 `SettledUploadThatStaysUploadingIsRecreated`（假伺服器的 `StuckUploads`）。
  - 登出改回本機：`EnterpriseServer.IsSignedOut`（沒有帳號；登入失效不算、`DebugUnreachable` 不算）時丟 `SwitchToLocalException`，迴圈開頭和等伺服器的每一秒都看。登入失效照舊停著等重新登入（R49.4）。
- 選企業伺服器時：`JobRunner.PrepareTranscription` 不等模型、不自動下載（R50.7）；有 NVIDIA 顯示卡也不自動下載加速元件（`GpuAcceleration.Start` 看到 `transcriptionEngine=server` 就跳過，`gpuPackOffered` 不設，之後換回本機引擎時下次開啟再判斷）。快速辨識的模型照樣下載（即時逐字稿要用）。按「改在這台電腦轉錄」時才開始下載 Breeze、說話者辨識的模型，還沒好就先用快速辨識（D35）。
- 畫面：設定的「進階」最上面一組「企業伺服器」（同 M§36.3）；「錄音與轉錄」的正式轉錄多「企業伺服器（公司名稱）」；整理工具的選單在登入了、公司有提供整理時多「公司（<公司名稱>）」（M§36.3、D124；伺服器自己的錯誤只顯示伺服器的訊息，R51.6、`OpenAICompatibleApi.PlainServerErrors`），登入只在進階；選了沒有模型欄、key 欄，只顯示公司設定的模型（不只一個時是下拉選單「公司的預設」＋後台設定的名稱）。啟動、打開整理工具頁時 `EnterpriseServer.RefreshInfo` 重新讀伺服器的資訊。會議頁的狀態列：伺服器負責的那段時間有「改在這台電腦轉錄」，在等伺服器時只顯示原因（不顯示百分比）。
- 加入連結（R49.7）：`shiyin://join?server=…` 跟 `shiyin://auth` 一樣從 `App.OpenLinks` 進來（`EnterpriseServer.IsJoin`），打開設定的「進階」，`SettingsWindow.ConfirmJoin` 讀 info 後用對話框問「加入 <主機> 的企業伺服器？」（`Uri.IdnHost`：國際化網域顯示成 punycode），內文寫伺服器自稱的名稱，加入就照設定頁的「登入」（瀏覽器 → `shiyin://auth`）；登入的是別台時不先登出，`CompleteSignIn` 成功才換掉舊的（M§36.2）。`ConfirmJoin`、設定頁的「登入」「登出」是 `async void`：接住所有例外（log 只寫型別）、顯示訊息，加入連結再怎麼怪都不能讓 app 當掉；`AppHost.CompleteEnterpriseSignIn` 也一樣。公司詞彙表（R53）：`CompanyGlossary` 存在 `SHIYIN_HOME\enterprise-glossary.json`，`EnterpriseServer.RefreshInfo` 和登入完成時一起更新、登出時刪；`JobRunner` 的四個地方用合併後的詞；「說話者與詞彙」頁多一段「公司的詞彙」。
- DEBUG 控制通道：`enterprise login <網址> <信箱>`（伺服器開發用的登入，不經過瀏覽器，登入後套用預設）、`enterprise logout`、`enterprise expire`、`enterprise local <會議 id>`；`state` 的 `enterprise`、`transcriptionEngine`、`provider` 和轉錄的 `server`。虛擬機裡驗證時，伺服器開在 Mac 上，用 `ssh -R` 讓虛擬機連 `http://127.0.0.1:<埠>`（同 §14.2）。

## 13. 匯出與封包

- md、txt、srt、vtt、HTML：翻 `IO/Exporters.swift` 的文字產生部分，跟標準答案逐位元組相同（§4）。
- **docx**：DocumentFormat.OpenXml，把 Core 匯出的 HTML（標籤固定：h1～h3、p、ul/li、table、b、span.time）轉成 Word 原生的標題、項目符號、表格（`Services/Export/DocxWriter.cs`），字型見 §11.3；待辦表格的負責人、期限欄不拆行（同 Mac 的 `fitShortColumns`）。HTML 只是中間格式，Word 裡沒有 HTML（不用 altChunk）；用 OpenXml 的 schema 檢查零錯誤。
- **PDF**：WebView2 打開標準答案裡同一份 HTML（字型換成 §11.3 的 Windows 字型），`PrintToPdfAsync`，A4、邊界 56 pt。
- docx、PDF 不能跟 Mac 逐位元組比（Mac 是 NSAttributedString、NSTextView 排的，見 M§21.13）：比抽出來的文字、表格結構、頁數。Mac 上用 PDFKit 的小腳本抽 PDF 的文字。
- **docx 跟 Mac 的差別**（同一個 .shiyin 匯出的 Word 抽出每一段的文字比）：文字和順序相同，會議紀錄差在兩個地方，都是 Mac 的 NSAttributedString 的寫法，Windows 不跟：
  - 待辦表格：Mac 的 Word 沒有表格（`w:tbl`），每一格變成一段；Windows 是真的表格
  - 沒有內容的主題（`<ul></ul>`）：Mac 多一行只有項目符號的空白項目；Windows 不輸出
- **m4a**：Media Foundation 的 AAC 編碼器只接受 44.1 或 48 kHz、96～192 kbps，16 kHz 的錄音要先升頻，每小時約 43 MB（Mac 約 10～30 MB）。寫進 R27 的 R9.4。
- **wav**：16 kHz 單聲道。
- **.shiyin**：`System.IO.Compression`，zip 根目錄放 manifest.json、meeting.json、transcript.json、audio.*（同 `IO/Package.swift`）。匯入時檢查路徑（不能有 `..`、絕對路徑、符號連結，R18.10）。

## 14. 安裝、簽章、更新、發布

### 14.1 安裝檔（R27 R10.1）

- Velopack（`vpk pack`，`scripts/windows/pack.ps1`）：`Shiyin-<版本>-win-x64-Setup.exe`、`Shiyin-<版本>-win-arm64-Setup.exe`，各自一個更新頻道（`win-x64`、`win-arm64`）。裝在 `%LOCALAPPDATA%\ShiyinApp`、不用系統管理員，自帶 .NET 和 Windows App SDK。發行者是 `juinwei7`（同 LICENSE）。
- 名稱依介面語言（R27 R12.3，D63）：中文是「拾音」，其他是「Shiyin」（設定裡選的介面語言，沒選時跟著 Windows）。
  - 開始功能表、桌面的捷徑由 app 的安裝 hook 自己建（`Shortcuts.cs`，打包時 `--shortcuts None`），帶 Velopack 的 AppUserModelID `velopack.ShiyinApp`；更新 hook 和每次啟動時，換了語言就把現有的捷徑改名（使用者刪掉的不建回來）；解除安裝時兩種名稱都刪。
  - 「設定 → 應用程式」裡的名稱：Velopack 在安裝 hook 之後才寫登錄，所以在每次啟動時改（裝好後第一次打開就對）。檔案類型（.shiyin）的名稱也在啟動時跟著換。
  - 安裝程式自己的視窗標題固定是「拾音」（Velopack 不能依語言換，只顯示幾秒）。
- 打包要帶 `Shiyin.pri`（app 的資源表，少了它 XAML 一載入就當掉）：不打包的 WinUI app 要開 `EnableMsixTooling`，publish 才會帶它（只在 Windows 上開，Mac 的編譯檢查不產生 .pri）。`pack.ps1` 檢查 `Shiyin.pri`、`Third-Party Licenses.txt`、只有一份 `onnxruntime.dll`。
- `scripts/windows/*.ps1` 存成有 BOM 的 UTF-8：Windows 內建的 PowerShell 5.1 把沒有 BOM 的檔案當成系統的編碼（中文 Windows 是 Big5），中文字串會壞掉、整個腳本解析失敗。
- 解除安裝不刪 `%LOCALAPPDATA%\Shiyin`（錄音、資料庫、模型、設定），拿掉檔案關聯、`shiyin:` 網址、通知的登錄。Velopack 會在移除後幾秒才刪掉安裝資料夾，移除後馬上重裝的話，剛裝好的檔案可能被刪掉（測試時移除後等 20 秒）。
- 安裝說明（中、英）放在官網和 Release 說明：
  - SmartScreen「Windows 已保護您的電腦」→「其他資訊」→「仍要執行」
  - **Smart App Control** 開著時沒有簽章的 app 會被直接擋下、沒有「仍要執行」可以按（多半是新安裝的 Windows 11 才開著）。說明要寫清楚：可以關掉 Smart App Control（2026-04 起關掉後可以再打開，逐步推出），或等有正式簽章的版本
- 正式簽章：還沒有，發布的版本沒有 Authenticode 簽章。
  - SignPath Foundation 的免費簽章很可能申請不過：條款不收有商業雙重授權的專案（2026-12-29 看過），貢獻授權（`CONTRIBUTING.md`）保留了用別的授權發布。原本寫「OSI 認可的授權都可以申請」不對。
  - 不上 Microsoft Store、先不買憑證（2026-12-30 使用者決定）：Store 重新簽、不跳警告，但更新要等審核，使用者不想綁在上面；個人憑證一年要兩百歐元左右，剛開始一樣要累積信譽。改成官網的安裝檔固定在一版、之後靠 app 自己更新（D301）。
  - 付費憑證（新的憑證一樣要累積信譽才不跳）、Azure Artifact Signing（個人帳號只限美國、加拿大）不做。

### 14.2 更新（R27 R10.6、R10.7，D50）

- 詢問更新的視窗只列更新內容的前 4 項、其餘寫「還有 N 項」（4.1 起）：`Shiyin.Core/Text/ReleaseNotes.cs` 跟 Mac 的 `ReleaseNotes.swift` 同一套取段落、取條目的規則，標準答案 `util/release-notes.json`。
- Velopack 只檢查自己 feed 裡的 SHA-256，不驗是誰發的。所以另外加一把**更新金鑰**（ECDSA P-256）：
  - `scripts/windows/update-key.cs keygen` 建一次，私鑰放 GitHub secrets（要使用者同意，同 Mac 的 `export-signing-cert.sh`），公鑰貼進 `AppHost.cs` 的 `UpdateKey.Public`
  - 2026-10-22 使用者建好了：私鑰在 GitHub secrets 的 `SHIYIN_UPDATE_KEY`，備份在使用者的登入鑰匙圈（服務 `com.weiwei.shiyin.update-key`、帳號 `SHIYIN_UPDATE_KEY`，內容是 PEM 的 base64）。兩邊都弄丟就簽不了新版，已經安裝的人只能自己下載安裝檔
  - CI 打包後簽「版本、架構、每個套件檔的 SHA-256」，簽章檔跟 Release 一起上傳
  - app 內建公鑰；下載新版後、套用前驗證簽章、版本比目前新、套件的 SHA-256 相符，不符就刪掉下載的檔案、拒絕更新
  - 等於 Mac 的「新版要跟目前的 app 同一個簽章身分」（M§12）
- 有 Authenticode 簽章之後，加檢查「新版的簽署者跟目前的相同」。
- 下載的進度（4.7.1，R10.6、M§12）：Velopack 的下載回呼給百分比（`State.Downloading(Percent)`），沒有位元組數，所以只寫百分比。主視窗側欄底部（同模型下載）「正在下載更新 45%」加進度條；設定「進階」的更新那一行寫「正在下載更新 45%…」加進度條。下載中結束拾音（`App.Quit`）先問「更新還在下載，要結束拾音嗎？」。設定頁下載中只換百分比、不整行重畫（重畫會讓焦點掉到下面的開關）；按了「下載並更新到」那顆按鈕消失時，焦點移到這一行的進度條。在設定頁開始下載時，主視窗還開著的詢問（`App.AskToUpdate` 的 ContentDialog）收起來：同時只能開一個 ContentDialog，開著的話結束時的確認出不來（`_ = Quit()` 的例外被吞掉，什麼都沒發生；2026-11-11 在虛擬機上看到）。下載中再按不會重下載一次（`Updater.Install` 看到 Downloading、Installing 直接回來）
- 檢查時機、錄音或工作中不能更新、資料庫自動遷移同 M§12。Windows 的麥克風權限跟著「桌面 app」整體，不綁 app 的版本，更新後不用重新允許（R10.7，要在有麥克風的電腦上確認）。沒有更新金鑰的 DEBUG 版不檢查。
- 背景下載好、結束時套用（R169、M§142.6）：自動檢查找到新版時照 `Updater.Decide`（同 Mac 的 `Updater.action`，沒有「不能寫入」）在背景下載、驗證 → `State.Ready`；`ReadyToRestart` 事件跳「拾音 X 準備好了」（`App.AskToRestart`，「重新開啟並更新」／「稍後」），`AskToInstall` 跳原本的「可以更新了」（計量付費連線、手動檢查遇到錄音中）。結束時 `App.Quit` 存好、停好工作之後 `Updater.ApplyOnExit` → Velopack 的 `WaitExitThenApplyUpdates(asset, silent: true, restart: false)`；「重新開啟並更新」是原本的 `ApplyUpdatesAndRestart`。主視窗側欄底部的進度、結束時的「更新還在下載」只給使用者按的（`DownloadInForeground`）。計量付費連線：`NetworkInformation.GetInternetConnectionProfile().GetConnectionCost()` 是 `Fixed`、`Variable`，或漫遊、超過上限。下載好、驗證過的版本另外記（`StagedVersion`，同 Mac 的 `staged`）；套用時（結束、重開）`VelopackUpdates.Downloaded` 找那一版的檔案：剛下載的 `pending`，之後檢查換掉了的話用 Velopack 的 `UpdatePendingRestart`，版本不對就不套用（不會套到還沒驗證的）。「準備好了」問不成（主視窗還沒準備好、另一個更新詢問開著）時記在 `pendingRestartOffer`，`ShowMain` 時再問。Velopack 啟動時自動套用關掉（`SetAutoApplyOnStartup(false)`）：背景下載完、還沒驗證簽章時結束的話，下次打開會套用沒驗證過的更新檔（第二次 code review）。驗證過的版本記在設定 `updateStagedVersion`。Windows 關機、登出時拾音直接被結束，不會經過「結束拾音」（Mac 的 `applicationWillTerminate` 關機時也會跑，第五次 code review）：下次打開時主視窗出來之前 `Updater.ApplyLeftoverAtStartup` 先套用並重開（`App.Open`，只在主要的那個程序；同一版只試一次，記在 `updateStartupApplied`，套用失敗、重開還是舊版的話不再試；結束時交給 Velopack 套用（`ApplyOnExit`）也記，結束後馬上又打開時不會在第一個 Update.exe 還在等的時候再套用一次，第十三次 code review）。打開檔案、`shiyin://` 連結、點通知開的（`App.LaunchedToOpenSomething`：有參數、啟動類型不是 Launch、讀不到設定時轉過來的）不在這時套用：Velopack 重開時不帶參數，要打開的東西會不見，這次照舊結束時套用（第七次 code review）；沒套用的由 `Updater.Restore` 找回來（更新檔還在、比目前新），結束時照樣套用；下載更新的版本時 Velopack 可能把之前的更新檔清掉，失敗後 `HasDownloaded` 看不到就忘掉、不再說準備好了。「詢問」只在 `AskToUpdate` 跳出對話框時記一次。檢查逾時（HttpClient 的 `TaskCanceledException`）算檢查失敗，只有呼叫的人取消的才不算（不然停在「正在檢查」、背景的迴圈一直等）；背景的迴圈的旗標和版本一起鎖（`backgroundGate`），結束前再看一次有沒有更新的版本（第十四次 code review）。`Stage` 用旗標（`stageRunning`，`Interlocked`）確保同時只有一個下載：背景的迴圈在執行緒池、按鈕在 UI 執行緒，看狀態再設狀態不是一步（第十二次 code review；Mac 都在 MainActor 上）。主視窗收在系統匣（`AppWindow.IsVisible` 是 false，關掉只是藏起來、`XamlRoot` 還在）時「準備好了」也先存著，打開主視窗時再問（不然對話框開在看不到的視窗上，之後開始錄音再打開主視窗，對話框蓋在會議上，第十八次 code review）。主視窗收著時存著的「準備好了」打開時已經在錄音、轉錄的話先不問（`HoldReadyPrompt` → `OfferWhenIdle`）；結束時打開主視窗問要不要結束的（`ShowMain(offerPending: false)`）不順便問，對話框問不成時留著下次再問（第十五次 code review）。「準備好了」同時只等一個（`offerCancel`，同 Mac 的 `offerTask`），等完再看一次問過了沒，同一版不問兩次；「重新開啟並更新」時那一版的更新檔被 Velopack 清掉了就忘掉、提示「新版的更新檔不在了，下次檢查更新時會重新下載」（第六次 code review）。Velopack 套用時會結束從 `current` 跑的程式，包括 AI 工具開著的 `shiyin-mcp.exe`（`McpSetup.ServerPath` 在 `current` 裡）：AI 工具要重新開啟才連得到拾音。以前按「下載並更新」也一樣，一版只發生一次，現在只是改在結束拾音時；Mac 的 MCP 伺服器是另一個程序跑 app 裡的執行檔，換掉 bundle 不影響它。結束後幾秒內又打開拾音（第四、二十次 code review）：Velopack 套用時會把新打開的也結束掉（它只等原本的程序結束，接著結束 `current` 裡所有的程式），剛開始的錄音會斷。新打開的拾音在 `Main` 一開始（任何畫面出來之前）看這一份的 Update.exe 有沒有在跑（`PendingApply.HandOff`），有的話把 Update.exe 複製到暫存資料夾（`%TEMP%\Shiyin-reopen\<pid>\`；Velopack 套用時結束的是整個安裝資料夾 `ShiyinApp` 裡的程式，放在那裡的 Update.exe 也會被結束，虛擬機上實際發生過），交給它的 `start --rootDir <ShiyinApp> --waitPid <套用的那個> -- <參數>` 等套完再打開新版，自己馬上結束；Velopack 套完重開的那一次（有 `VELOPACK_RESTART`）不交。跟 Mac 不一樣的是 Mac 這次不換、照舊打開舊版，Windows 是等幾秒打開新版。單元測試：`NewVersionActions`、`BackgroundUpdateIsReadyThenAppliedOnExit`、`MeteredNetworkAsksFirst`、`BackgroundUpdateWaitsForRecording`、`StagedUpdateSurvivesNewerVersion`、`StagedUpdateForgottenWhenPackageIsGone`、`StagedUpdateRestoredAfterCrash`、`PromotedDownloadIsNotPausedByRecording`、`BackgroundWaitTakesNewestVersionAndRetriesAfterQuit`、`ManualDownloadWaitsUntilNotBusyToAsk`、`LeftoverUpdateAppliedAtStartupOnce`、`ReadyOfferedOnceAndMissingPackageReported`、`InstallTakesOverBackgroundDownload`、`ManualCheckJoinsDownloadStartedDuringCheck`、`ReadyPromptHeldWhileBusy`、`ReopenAfterExitApplyDoesNotApplyAgain`、`CheckTimeoutIsAFailure`、`BackgroundWaitAsksWhenNetworkBecomesMetered`。
- 沒有網路不試、斷線不算失敗（R169.11、M§142.2、D295）：`IUpdatePlatform.IsOffline`（`Updates.cs`）：沒有任何「連上、不是 Loopback／Tunnel」的網路介面才算沒有網路。寧可漏判、不能誤判（誤判的電腦永遠不會自動更新）：不用 `GetInternetConnectionProfile()`／連線層級（公司網路擋掉 Windows 的網際網路探測時會一直說沒有）；不看預設閘道（`Shiyin.Core` 的 `NetworkStatus` 那一套是給「目前沒有網路」的說法用的，撥接、行動網卡、只走代理的網路可能沒有閘道）。**限制**：裝了 WSL、Hyper-V、虛擬機軟體的電腦虛擬網卡一直連著，關了 Wi-Fi 也算有網路，那些電腦照原本的做（照樣試、照樣記）。自己列舉介面、不用 `GetIsNetworkAvailable()`：它讀不到時自己回「沒有」；讀不到當成有網路。`RunAutomaticChecks` 該檢查時先 `CheckAutomatically`，沒有網路就不檢查、每分鐘再看（`OfflinePoll`）；`Background` 的迴圈下載前沒有網路就等（`Poll`）；自動檢查、背景下載失敗的時候沒有網路、而且是連線類的例外（`IsNetworkPause`：`HttpRequestException`、逾時、`HttpIOException`、裡面是 `SocketException` 的 `IOException`；磁碟滿了那種 `IOException`、`UpdateException` 照樣算）就不叫 `onEvent`、紀錄寫「paused」，重試照舊。「skipped: offline」只在剛發現沒有網路時寫一行（紀錄是寫檔的）。手動的不看。跟 Mac 一樣：網路剛回來的那一次先不檢查（`CheckAutomatically` 回 false，`OfflinePoll` 後再看）、背景下載多等一輪 `Poll` 再回頭全部重看。跟 Mac 不同：不看「睡著過」、沒有「剛醒來先等」（匿名統計裡 Windows 的更新失敗 12/25～27 每天 0～4 次、檢查失敗 4～8 次，沒有 Mac 那樣的暴增；可能是因為 .NET 在 Windows 上的計時器本來就不算睡眠的時間，`Task.Delay` 的一小時是醒著的一小時——沒有實測，要是屬實，每天只開一下的 Windows 電腦也要好幾天才自動檢查一次，tasks AU2）。驗證：`OfflineIsNotAnUpdateFailure`（含 `RunAutomaticChecks` 的迴圈：`FirstCheckDelay`、`OfflinePoll` 改短）；虛擬機上用同一條規則問，有網路時回「有」（2026-12-28）。真的斷網沒驗成：排程把虛擬機的網路卡關掉再開，開回來後網路沒有恢復、SSH 連不進去，重開機又卡在韌體的「Start boot option」，強制關掉再開才好——不要在虛擬機上關網路卡；tasks AU3。
- 測試更新：`pack.ps1 -UpdateTest` 建的版本（編譯時加 `UPDATE_TEST`，發布的版本不會有）改從環境變數 `SHIYIN_UPDATE_SOURCE`（Velopack 的 SimpleWebSource，更新說明也從這裡讀）、`SHIYIN_UPDATE_PUBLIC_KEY` 讀更新來源和公鑰。用測試金鑰打包兩個版本，Mac 上開本機伺服器、`ssh -R` 讓虛擬機連進來。

### 14.3 GitHub Releases（D51）

- Windows 用自己的 tag：`win-vX.Y.Z`（Mac 的工作流程只認 `v*`，不會被觸發）。
- 版號跟 Mac 的功能版本對齊：第一版 4.0.0（`win-v4.0.0`）跟 Mac 4.0.0 一起發布、功能相同（D52）；之後只修 Windows 的問題時加第三碼。
- **Windows 的 release 一律用 `--latest=false`**：Mac 的更新網址是 `releases/latest/download/shiyin-update.json`，Windows 的 release 變成 latest 時，Mac 的 app 內更新會找不到檔案（R27 R13.2）。之後 Mac 發新版時照樣變成 latest。
- Windows 的更新來源（Velopack 的 GithubSource 讀 GitHub 的 release 清單）要能跳過沒有 Windows 檔案的 Mac release：只有 Mac 的 release 時顯示「已是最新版本」、沒有錯誤。
- **release 清單讀 100 筆**（D94）：Velopack 的 GithubSource 只讀最新的 10 筆（`releases?per_page=10&page=1`）。Windows 使用者一段時間沒開、這期間 Mac 發了 10 版以上，Windows 的新版就不在這 10 筆裡，顯示「已是最新版本」，要等下一個 Windows 版發布才看得到。`Services/WindowsReleaseSource.cs` 繼承 GithubSource、只換掉讀清單的那一步：讀 100 筆（GitHub 一次最多），只留有 Velopack 更新說明（`releases.*.json`）的最新 10 個，找新版、下載照 Velopack 原本的做法。測試：12 個 Mac 版之後才有 1 個 Windows 版的清單找得到（`ServicesTests.ReleaseSourceFindsWindowsBehindManyMacReleases`）。
- 新的工作流程 `.github/workflows/release-windows.yml`：推 `win-v*` 時在 `windows-latest`（x64）、`windows-11-arm`（ARM64）建置，跑測試、whisper 從固定 commit 建（檢查沒有匯入 VC++ 的 DLL、印出每個 DLL 的 SHA-256）、`vpk pack`、簽更新金鑰、建立**草稿**的 Release。手動執行只產出 artifact（同 Mac）。
- **先草稿、檢查過再公開**（D300，2026-12-30）：6.6.2 的 x64 安裝檔用瀏覽器下載時被 Microsoft Defender 當成木馬移除（`Trojan:Win32/Wacatac.B!ml`，雲端的機器學習判的，誤判），發布之後使用者回報才知道。草稿外面看不到、app 也更新不到，檢查的和公開的是同一份檔案。`scripts/windows/release-draft.sh`，虛擬機先開著：
  - `check <版本>`：下載草稿的兩個安裝檔、兩個更新包，對過 GitHub 上的 SHA-256，在虛擬機檢查，每個檔案都要查到結果才算。官網固定給新用戶的兩個安裝檔（D301）每次一起查：特徵碼會變，哪天它被擋，新用戶就裝不起來。它被擋時分開講、結束代碼 1，這次要發的版本照樣算檢查過。`scan <資料夾>` 只檢查資料夾裡的檔案（例如手動執行產出的）。
  - 檢查（`vm/ps/download-check.ps1`）：直接掃描查不出來，要走瀏覽器下載完呼叫的附件檢查（`IAttachmentExecute`）。Defender 自己先覺得可疑的檔案才會去問微軟的雲端（`MPLog` 有一行 `SDN:Issuing SDN query`）：6.6.2 的 x64 安裝檔每次都問、每次都中，通過的那些都沒有問。更新包用掃描（附件檢查不會真的查）。虛擬機平常關著，先把特徵碼更新到最新（久沒開時要三、四分鐘），超過一天的不算。每次先驗對照（確定會被擋的 6.1.0 x64 安裝檔；6.6.2 的送微軟更正了，不能當對照），檢查前後都要連得到雲端，不然那次不算：剛開機、連不到時什麼檔都會「通過」。原檔放在 Defender 排除的 `C:\src`、要檢查時才複製到外面：直接放外面的話，更新特徵碼的時候對照就被收走了。對照哪天不再被擋，換別的（腳本開頭的 `CONTROL`）。
  - `publish <版本>`：檔案跟檢查過的一樣才公開；公開前後的 latest 要一樣，不一樣就改回去；等官網重新部署（「新功能」換成新版，下載還是固定的那一版，D301）。
  - 更新包沒通過：不公開、草稿留著（要送微軟更正的就是這一份，更正之後可以直接公開）。只有安裝檔沒通過：照樣公開，`publish` 先把它從草稿拿掉（`check` 另外留一份在 `~/Library/Caches/ShiyinBuild-win/release/blocked/`，要送微軟更正），新用戶裝的是官網固定的那一版（D301）。固定的就是這一版時安裝檔也要通過。
  - 公開後隔幾小時再跑一次 `check`：特徵碼更新之後判法可能不一樣。
- Release 說明的格式同 Mac（docs/website.md §7），標題改成「拾音 Windows X.Y.Z：…」「Shiyin for Windows X.Y.Z: …」。

### 14.4 官網

`site/src/releases.mjs` 依 tag 分兩組（`docs/website.md` §7）：`v*` 是 Mac（規則不變，最新的 release 一定要有 DMG）、`win-v*` 是 Windows（官網固定給的那一版要有兩個 Setup.exe，其他版本可以沒有，D301）；下載區、`/download/windows`、更新紀錄、下載次數分開算。試建置用 `node site/build.mjs --releases <檔案>` 拿兩種 release 混在一起的 JSON。

## 15. 驗證環境與 DEBUG 控制通道

### 15.1 四個驗證的地方

| 地方 | 用來驗證 |
|---|---|
| Mac：`dotnet test`、`Shiyin.Eval` | 標準答案、資料庫、整理工具（假伺服器）、轉錄和說話者辨識的評估（用 Mac 上的評估資料和使用者的錄音） |
| 虛擬機（Windows 11 ARM64） | 畫面、錄音、系統整合、安裝、x64 版（模擬執行，只看功能） |
| CI：`windows-latest`（x64）、`windows-11-arm`（ARM64），公開 repo 免費 | 每次推送跑測試；真的 x64 CPU 的轉錄速度；無聲安裝、更新；Vulkan 用軟體實作（lavapipe）確認結果正確 |
| 使用者的 Windows 電腦（`[~]`） | 真的顯示卡、筆電麥克風、藍牙、Teams／Zoom 會議、SmartScreen 和 Smart App Control 的實際體驗 |

評估資料在 Mac 的 `~/Library/Caches/ShiyinSpike/`：`eval32/`（AMI、日文、合成會議）、`aishell4/`、`Datasets/ami_public_1.6.2`（AMI 的標註）。

`dotnet test` 的規矩（2026-12-01 整理，`tests/Shiyin.Tests/TestSupport.cs`）：
- 等背景的事（工作佇列、錄音、下載、假伺服器收到請求）用 `Eventually(條件, 秒數)`，不自己寫迴圈：逾時就是這個測試失敗、訊息寫出等的是什麼。
- 會等伺服器的測試（`EnterpriseTests`、`LLMTests`）每個測試一個 30 秒的 `Deadline`，所有收 `CancellationToken` 的呼叫都帶它（`ServerTranscriber` 遇到伺服器忙、登入失效是設計成一直等）；`EnterpriseTests` 的 HttpClient 每個請求最多 30 秒。假伺服器不回應時測試在 30 秒內失敗，不會卡到 CI 的上限。
- `ModelStore` 一律給完整的清單 `OfflineModels(自己要換的)`：清單裡沒有的模型會用正式的網址，一碰到自動下載就真的連 huggingface.co（原本「改在這台電腦轉錄」的測試會在背景下載 Breeze 和說話者辨識的模型）。
- 只在某些系統跑的測試用 `Assert.Skip(原因)`，不要直接 `return`（會算成通過）。
- 測試裡開的 `AppDatabase` 要關（`using`，或類別的 `Dispose`）：Windows 上開著的檔案刪不掉，暫存資料夾會留著。

### 15.2 虛擬機

工具在 `scripts/windows/vm/`；金鑰、IP、密碼、Windows 的 ISO 放在 `$SHIYIN_VM`（預設 `~/Library/Caches/ShiyinBuild-win/vm`），不進 repo。

- **UTM**（免費，2026-10-21 使用者決定；原本規劃的 Parallels 要付費）。Windows 11 ARM64 專業版 zh-TW，4 核、4 GB（6 GB 時 Mac 的 swap 到 16 GB，調低），共用網路（192.168.64.x）。虛擬機的磁碟檔最多約 25 GB；`diskguard.sh` 在背景跑，Mac 剩不到 10 GB 就停掉虛擬機。
- 建置環境：
  - Windows 的 ISO：微軟下載頁擋自動下載，用 UUP dump 的 convert 腳本在 Mac 上做（26100.1、不含更新）。
  - 全自動安裝：`make-payload.sh` 做第二張光碟（`payload/autounattend.xml`：略過 TPM 檢查、本機帳號 `shiyin`、自動登入；`payload/shiyin-setup.ps1`：virtio 驅動程式、OpenSSH Server 和金鑰、不睡眠不鎖定、關掉自動更新、長路徑、原始碼資料夾不即時掃毒）。UTM 用 AppleScript 建虛擬機（`make new virtual machine`，再逐項 `update configuration`）。
  - 裝在虛擬機裡：.NET 10 SDK（`~\.dotnet`）、`dotnet-dump`、WebView2 執行階段（UUP 做的映像檔沒有）、VC++ 執行階段 ARM64（官方 whisper.cpp 的 DLL 要）。沒有 Visual Studio Build Tools：whisper 用官方 b5454 的 Windows ARM64 版（`GGML_BACKEND_DL`，§8）放在 `C:\xfer\whisper-arm64`，`shiyin_whisper.dll` 在 Mac 上用 zig 交叉編譯（`aarch64-windows-gnu`）。正式發布的 DLL 由 CI 用 `build-whisper.ps1` 建（靜態連結執行階段）。
  - 當掉時：WER LocalDumps 把 `Shiyin.exe` 的 dump（完整的、留最新 2 份）寫到 `C:\dumps`，用 `dotnet-dump analyze` 看（`clrstack -all`、`pe`）；WinUI、CoreCLR 裡面停在哪，把 dump 拿回 Mac 用 `vm/dump-stack.py` 看（`0xc000027b` 會列出裡面存的錯誤）。DEBUG 版另外把每個例外記在 `%TEMP%\shiyin-exceptions.log`（含呼叫堆疊）。懷疑是用到已經還掉的記憶體（代碼 `0xc0000409`、`0xc0000005`，偶爾才一次）：用 `GlobalFlag` 讓還掉的記憶體馬上被塗掉，碰到一次就會當在原地（做法在 §11.106）。
- 從 Mac 操作：`sync.sh` 把工作目錄（git 追蹤和還沒加的檔案）同步到 `C:\src`（不用共用資料夾：桌面有 iCloud）；`ssh.sh`、`run.sh` 在 SSH 的工作階段跑 PowerShell（建置、測試）；`ps/rebuild.ps1` 重建 DEBUG 版；`ctl.sh` 送控制通道的指令。Mac 上的本機伺服器（假的整理工具、更新檔）用 `ssh -R <埠>:127.0.0.1:<埠>` 讓虛擬機從 127.0.0.1 連過來。
- 虛擬機**沒有音效裝置**：WASAPI 的錄音、換裝置、播放的聲音都測不到，錄音用 `record-sim`；真的麥克風、電腦聲音要使用者的電腦（W0.3）。
- 要驗「有程式在用麥克風」、真的錄音走一遍時，暫時加一張沒有聲音的假音效卡（驗 R184 用的）：
  - 虛擬機先關機，用 AppleScript 把 UTM 的 `qemu additional arguments` 設成六個字串：`-audiodev`、`none,id=fakesnd`、`-device`、`intel-hda`、`-device`、`hda-duplex,audiodev=fakesnd`（一個參數一個字串，合在一起不會動），再 `update configuration`。麥克風的名稱是「Line In (High Definition Audio Device)」，收到的都是靜音。測完一樣先關機、設回空的。
  - 假的會議 app：`scripts/windows/miccap.cs`，改名成 `zoom.exe`、`ms-teams.exe` 就會被當成那個 app；Teams 的網頁由 `msedgewebview2.exe` 收音，用 `spawn` 擺。拾音看到什麼用 `micusage` 看（§12.4）。
  - 測完刪掉 `HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone\NonPackaged` 裡這些程式的紀錄，不然之後會被當成用過麥克風的 app。
- 磁碟：虛擬機裡刪檔案不會讓 Mac 上的磁碟檔變小，刪完要 `Optimize-Volume -DriveLetter C -ReTrim`。
- 停虛擬機用 `utmctl stop --request "Shiyin Windows"`（請 Windows 自己關機）：`utmctl stop` 預設是強制斷電，還沒寫回磁碟的登錄檔、檔案的改動會不見（2026-11-16 對比主題巡檢：改回原本的佈景主題、刪掉測試資料夾後強制斷電，重開機又是「夜空」、資料夾還在）。
- 使用者在用拾音錄會議時（Mac 的 `audio/recording/` 有檔案）不開虛擬機、不跑重的工作。UTM 的視窗會出現在使用者的螢幕上（不會搶前景）。

### 15.3 控制通道

- DEBUG 版開 named pipe `\\.\pipe\shiyin-debug`（`Debug/ControlPipe.cs`）；`shiyinctl.exe <指令> <參數…>`（`Shiyin.Ctl`）把結果的 JSON 印到標準輸出（Mac 是寫成檔案；從 SSH 用時直接讀輸出比較方便）。named pipe 不分工作階段，從 SSH 也連得到桌面上的拾音。
- 指令：`state`、`select`、`tab`、`open`（`open settings [頁面]`，§11.41）、`closewindow`（`main`、`settings`）、`settingssearch`、`quit`、`record-sim`、`recordstop`、`recordpause`、`recordstall`、`recordinterrupt`、`recordlang`、`import`、`export`、`purge`、`rediarize`、`language`、`llmprovider`、`llmkey`、`llmurl`、`modelurl`、`model`、`hotkey`、`meetingapp`、`metrics`。名稱和參數跟 Mac 的 `Debug/DebugControl.swift` 相同（例如 `export <項目> <格式> <路徑> [times] [speakers] [會議 id]`、`import [lang=ja] <檔案…>`），Mac 的測試方法可以直接照用。
- `playerclock on|off`：假的播放，不出聲、不用 MediaPlayer，照真的時間走；`seek <秒> [play]`、`toggle` 照用。`state` 的 `follow`：`playing`（正在播的那一句的 id）、`shown`（看不看得到，沒列在清單裡是 null）、`away`（「回到播放位置」出現了沒）。
- 評估（`transcribe-eval`、`voiceprint-eval`、`detect-eval`、`diarize-eval`、`fast-eval`、`live-eval`）不在 app 裡，用 `Shiyin.Eval` 命令列在 Mac 或 Windows 上跑，輸出格式跟 Mac 相同，例如用 `scripts/dev/asr-score.swift` 算錯字率（R28.4）。

### 15.4 真的畫面：排程工作和 UI Automation

從 SSH 啟動的程式不會出現在登入的桌面，UI Automation 也碰不到桌面。所以用排程工作在桌面的工作階段執行 PowerShell（`ps/in-session.ps1`：註冊「互動式登入」的工作、等它跑完、讀回輸出）。

- `insession.sh`：把標準輸入的 PowerShell 放到桌面跑，例如 `ps/start-app.ps1` 在桌面開 DEBUG 版（資料在 `C:\ShiyinTest`）。
- `uia.sh <動作> <視窗> <名稱>`（`ps/uia.ps1`，Windows 內建的 UIAutomationClient）：`windows`、`dump`、`click`（Invoke／Toggle／選取／展開）、`open`（會打開選單的按鈕，交給另一個程序按，不然會等到選單關掉）、`menu`、`choose`（下拉選單）、`set`（輸入框）、`close`、`menukeys`（真的滑鼠打開右鍵或「⋯」的選單、同一個程序接著按鍵，§11.38）。同名的元件能按的排前面，`名稱#2` 指定第幾個。拖曳用 `drag`（真的滑鼠，也能從檔案總管拖檔案進來，§11.36）、`dragat`（元件裡橫著拖，§11.40），雙擊用 `dclick`（真的滑鼠，就地編輯紀錄、待辦，§11.22），鍵盤焦點用 `focus`、`focused`，RangeValue 用 `range`。SplitButton 的箭頭、DropDownButton、子選單用 `ps/expand.ps1 <視窗> <名稱> [項目] [子選單的項目或 ?]`（ExpandCollapsePattern；`uia.ps1` 的 `click`、`menu` 用 Invoke，會按到 SplitButton 主要的動作），放在 `insession.sh` 裡跑。
- `real.sh <腳本.ps1> [秒]`：腳本前面先帶上 `ps/real.ps1`，裡面是真的滑鼠、按鍵（含按住不放）、觸控和讀 state 的函式。UI Automation 的 Invoke 直接叫元件動作，不經過焦點、捕捉、加速鍵；選取、按鍵、捲動要用這個才驗得到。
- `shot.sh <檔案>`：在 Mac 上用 `screencapture -l` 截 UTM 的視窗（整個虛擬機的畫面）。
- UI Automation 做不到時（開著選單、存檔對話框時 UI Automation 會卡住）：用 UTM 的 AppleScript `input scan code` 送按鍵，只會送進虛擬機，不會到 Mac 前景的 app。
- 系統的視窗（SmartScreen、系統匣）不屬於拾音：直接從桌面的根元件找（例如系統匣在 `Shell_TrayWnd`，隱藏的圖示先按「顯示隱藏的圖示」）。
- `ps/tray-menu.ps1 [選項] [子選單的項目或 ?]`：右鍵系統匣的拾音圖示、按選單裡的一項；子選單（`MenuFlyoutSubItem`）用虛擬機的滑鼠按一下才展開（UIA 的 Expand 會把整個選單關掉，只移游標也不會展開），`?` 只列出項目。主視窗開著時先 `closewindow main`：主視窗裡同名的元件（錄音畫面的定時停止按鈕）會先被找到。Windows 的「通知建議」（要不要關掉拾音的通知）會蓋住隱藏圖示的面板，右鍵會打到它：按「現在不要執行此動作」，不要按「關閉」（2026-11-23）。

## 16. 決策紀錄（接著 design.md 的 D41）

| # | 決策 | 不採用的方案與原因 |
|---|---|---|
| D42 | Windows 版用 C# .NET＋WinUI 3 另外寫，Mac 版不動 | Swift on Windows：可以搬 Model、Store、Notes 的程式，但沒有 SwiftUI，介面要用 swift-winrt 接 WinUI，工具鏈和 GRDB 在 Windows 都不成熟。Tauri、Electron 兩邊共用：等於 Mac 3.6 整個重寫，原生的體驗和已經驗收的東西都要重來。WPF：成熟但外觀是舊的 Windows；WinUI 3 是現在的原生元件。取捨：兩份程式要各自維護，靠 §4 的標準答案保持一致（使用者 2026-10-20 決定） |
| D43 | 兩邊一致靠 Mac 產生的標準答案比對，不共用提示詞檔案 | 把提示詞搬到共用的文字檔：要改 Mac 3.6 讀提示詞的方式，而且組合提示詞的邏輯兩邊還是各寫一份，終究要比對組出來的結果。從 Swift 原始碼自動轉成 C#：插值和條件太多，轉不穩 |
| D44 | 即時逐字稿用 sherpa-onnx 的 SenseVoice＋VAD，一直重新辨識正在講的那句當暫定文字（T-W5 的結果見 §7） | Windows 內建的語音辨識：舊的 Windows.Media.SpeechRecognition 連續聽寫要連網或品質差；新的 Windows AI 語音辨識是實驗性、一定要打包成 MSIX、只有英文。串流的 zipformer、paraformer：輸出簡體、沒有日文。whisper 小模型邊錄邊辨識：延遲大、CPU 吃重，還會跟正式轉錄搶資源（同 D1）。雲端語音服務：違反第 4 節（轉錄不連網） |
| D45 | 「macOS 內建」換成「快速辨識」（SenseVoice） | 拿掉這個選項：第一場會議要等 1.7 GB 下載（D35 的理由）；即時逐字稿本來就要這個模型，不用多下載 |
| D46 | whisper.cpp 自己從 Mac 同一版建，P/Invoke | Whisper.net：包的 whisper.cpp 比較舊、同一段錄音結果會跟 Mac 不一樣（R28.4）；語言偵測只給最高的那一個，拿不到中英日三個機率（R16 的門檻要用）；Vulkan 版只有 x64。執行 whisper-cli 子程序：進度、取消、token 機率都要從文字輸出解析 |
| D47 | 說話者辨識用 sherpa-onnx（分群改成自己做，見 D58） | 把 FluidAudio 的流程（pyannote community-1＋VBx）整個搬到 ONNX：community-1 沒有官方 ONNX 版，要自己轉模型。pyannote（Python）：違反 D2。取捨：模型和 Mac 不同，聲紋不能共用、門檻要重新調（R28.6）；「至少 N 人」、聲紋、分不準的判斷要自己補（§9） |
| D48 | 資料放 `%LOCALAPPDATA%\Shiyin`，設定放在裡面的 settings.json | 登錄（Registry）：換 `SHIYIN_HOME` 時設定還是同一份，測試會改到正式的設定（Mac 的 UserDefaults 就踩過）。`%APPDATA%`（漫遊）：錄音和模型很大，不該跟著帳號漫遊 |
| D49 | API key 存在認證管理員 | DPAPI 加密後存檔案：N6 規定 key 不寫進檔案。WinRT 的 PasswordVault：底層也是認證管理員，不打包的 app 用起來比較麻煩 |
| D50 | 用 Velopack 安裝和更新，加上自己的更新金鑰（ECDSA）驗證發布者 | MSIX：自簽的 MSIX 要先用系統管理員把憑證裝進「受信任的人」，一般使用者裝不起來。Inno Setup 加自己寫更新器：要自己處理替換、重開、解除安裝，Velopack 都有，還有差異更新。只靠自簽的 Authenticode 比對簽署者：做得到（`CERT_E_UNTRUSTEDROOT` 表示簽章完整只是不受信任），但對 SmartScreen、Smart App Control 沒有幫助，還要多保管一張憑證；更新金鑰的驗證只要幾行標準的密碼學程式。Microsoft Store：要開發者帳號和審核，之後再說 |
| D51 | Windows 的 release 用 `win-v*` tag，不設成 latest | 同一個 release 放兩邊的檔案、版號一樣：兩邊一定要同時發布，但 Windows 修自己的問題、Mac 加新功能的時間不會一樣。Windows 的 release 標成 prerelease：官網、Velopack 預設都會略過它，使用者看不到也更新不到。另外開一個 repo：星星、issue、官網的資料來源都要分開。取捨：官網的 `releases.mjs` 要改成認兩種 tag，而且要在第一個 Windows release 之前改好 |
| D52 | Windows 的版號對齊 Mac 的功能版本，第一版 4.0.0（跟 Mac 一起發布） | 從 1.0.0 開始：使用者看不出 Windows 版有哪些 Mac 的功能 |
| D53 | 驗證用排程工作在桌面跑 PowerShell 的 UI Automation，加上 named pipe 的控制通道（§15.4；原本規劃的桌面代理 app 用不到） | 在使用者的電腦上送鍵盤事件：會送進使用者正在用的 app，不行。WinAppDriver：微軟已經不維護。從 SSH 直接開 app：不會出現在桌面，截不到圖 |
| D54 | 複製富文字只放純文字和 HTML | 再放 RTF：要自己從 HTML 產生 RTF；Windows 上常用的貼上目標都吃 HTML |
| D55 | 偵測會議讀隱私設定的麥克風使用紀錄（ConsentStore）（2027-01-01 起加上收音的工作階段，D309） | audio session 清單（IAudioSessionManager2）：要一個一個裝置列，瀏覽器和 WebView2 用另一個程序收音，容易漏。取捨：ConsentStore 沒有官方文件，Windows 改版時可能變；它是系統「麥克風使用中」指示的資料來源，改了也比較容易發現 |
| D56 | whisper 外面包一層小的 C shim | 在 C# 宣告整個 `whisper_full_params`：傳值、1 byte 的 bool、巢狀 struct 和 callback，對錯了不會報錯、只會結果怪；每次升級 whisper.cpp 都要重新對一次 struct |
| D57 | 介面語言在設定裡可以另外選 | 只跟著 Windows：Windows 沒有替不打包的桌面 app 個別設定語言的地方（Mac 有），英文 Windows 上想用中文介面的人就沒辦法 |
| D58 | sherpa-onnx 只切段落（固定 30 群），每 3 秒的小段用 3D-Speaker 算聲紋，減掉整場平均後自己做凝聚式分群（§9） | sherpa-onnx 原本的門檻分群：中文會議（AISHELL-4）把 6 人併成 1～3 人，門檻怎麼調都不行（整場的聲紋太像）。WeSpeaker（英文 VoxCeleb）的聲紋：減掉平均後 AMI 還好，AISHELL-4 同一人、不同人的相似度重疊太多（第 10 百分位 0.03 對第 90 百分位 0.33；3D-Speaker 是 0.17 對 0.09）。VBx：要 PLDA 模型、參數多，這個做法在 AMI、AISHELL-4 已經跟 Mac 一樣好。取捨：聲紋模型比 WeSpeaker 大（40 MB 對 26 MB）；聲紋比對、分不準的門檻跟 Mac 不同（0.6、0.37） |
| D59 | WinUI 的畫面全部用 C# 建，不用 XAML 檔 | XAML：排版看得比較清楚，但 XAML 編譯器（XamlCompiler.exe）只能在 Windows 跑，Mac 上連編譯檢查都不行，每改一次畫面都要進虛擬機。取捨：程式比較長、沒有設計工具的預覽；用 `Ui.cs` 的小工具把常用的寫法縮短，畫面一律在虛擬機截圖確認 |
| D60 | 不碰畫面的 app 邏輯放在 `Shiyin.Services`（net10.0），平台的部分是介面 | 寫在 App 的 ViewModel 裡：Mac 上測不了，錄音、工作佇列、匯入、更新這些最容易出錯的流程都要進虛擬機才能測。取捨：多一層介面（`IAudioDecoder`、`IAudioSource`、`IExportPlatform`、`IUpdatePlatform`…）；換來在 Mac 上用模擬的音源、假的引擎和本機伺服器跑完整的流程 |
| D61 | 快速辨識、即時逐字稿用原版 SenseVoice-Small（2024-07-17），VAD 門檻 0.35，送進 VAD 前自動增益（§7） | 2025-09-09 版（原本選的，比較新）是用粵語語料微調過的：日文的假名幾乎都不見（國會聽證、FLEURS 錯字率約 80%，原版 16～28%），英文 AMI WER 60%（原版 40%），只有中文合成會議稍好（8.8% 對 9.2%）。VAD 用預設門檻 0.5、不放大：遠距收音的 AISHELL-4 只抓到兩成的時間，錯字率 84%；門檻 0.35 加自動增益是 26%，其他錄音也沒有變差（門檻 0.35 單獨讓 FLEURS 從 19.9% 降到 15.8%）。固定放大 15～20 dB 對 AISHELL-4 也有用，但大聲的錄音（國會聽證的第 90 百分位已經 −20 dBFS）再放大會超過 0 dBFS 被削掉。取捨：自動增益在很安靜的房間會把背景放大（最多 24 dB），靠 VAD 擋；音量變化很大的會議，增益要幾秒才跟上 |
| D62 | 通知用 Windows 本身的 ToastNotificationManager＋登錄的 AppUserModelID，按鈕用 `shiyin:` 網址加權杖（§12.2） | Windows App SDK 的 AppNotification：自帶部署、沒打包的 app 不能用（依賴 Singleton 套件）。不自帶 Windows App SDK、改用框架套件：要另外裝執行階段，安裝檔要系統管理員或多一步。COM 啟動器（INotificationActivationCallback）：按按鈕時不用開第二個程序，但要登錄 CLSID、實作 COM 伺服器，程式多很多。取捨：每按一次按鈕會短暫多開一個程序（轉送完就結束）；網址可能被網頁觸發，所以會改變狀態的動作要權杖 |
| D63 | 開始功能表、桌面的捷徑由 app 的安裝 hook 自己建，名稱依介面語言（§14.1） | 用 Velopack 建的捷徑：名稱是打包時固定的 `--packTitle`，英文 Windows 也是「拾音」。名稱寫成「拾音 Shiyin」：兩種語言都找得到，但「應用程式」清單、捷徑都多一串字。`desktop.ini` 的 LocalizedFileNames 依語言顯示：要在 exe 放多語言的字串資源（MUI），還要改開始功能表資料夾裡共用的 `desktop.ini`。取捨：建立、改名、刪除捷徑要自己處理（`Shortcuts.cs`）；安裝程式自己的視窗標題還是固定的「拾音」 |
| D64 | NVIDIA 顯示卡加速由 app 另外下載 whisper.cpp 官方的 CUDA 版（R27 R4.6、§8） | 直接放進安裝檔：x64 的安裝檔從約 100 MB 變成約 750 MB（ggml-cuda 570 MB、cuBLASLt 474 MB），沒有 NVIDIA 顯示卡的人也要下載。官方的 CUDA 11.8 版：壓縮檔沒有附 cuBLAS，要另外從 NVIDIA 下載。自己建 Vulkan 版（設計原本的做法，所有顯示卡都能用）：官方沒有 Windows 的 Vulkan 檔案，要 CI 裝 Vulkan SDK 建，還沒做；做好之後 AMD、Intel 的顯示卡用 Vulkan，NVIDIA 再比較 CUDA 和 Vulkan 的速度決定要不要留這個下載。取捨：下載 685 MB、佔 1.1 GB；只支援 NVIDIA；CUDA 12.4 要 527 版以後的驅動（太舊時用 CPU）；要第一次用 whisper 之前下載好才用得上，不然要重新開啟。後續：AMD 的顯示卡改用拾音自己建的 Vulkan 版（D127），Intel 還沒開，NVIDIA 照舊用 CUDA |
| D93 | Windows 的短句再確認用說話者辨識的同一個聲紋模型，跟每位說話者的聲紋比，像另一位 0.25 以上才改（§9；Mac 用另一個帶前後文的模型、跟長句的平均比、0.15，D92） | 照搬 Mac 的長句平均、0.15：Windows 的模型只聽得到這一句，AMI 沒重疊的句子改錯 5 句，使用者的訪談有 4 句改得跟 Mac 相反。像 Mac 帶前後文算：sherpa-onnx 的聲紋模型沒有遮罩的輸入（Mac 的 wespeaker_v2 有），只能把前後的聲音一起算，會混進別人的聲音（沒有試）。不做：完整逐字稿還是有進步（AMI 94.9% → 95.5%、AISHELL-4 96.6% → 97.1%），也沒有變差。取捨：使用者回報的那一句在 Windows 改不回來（兩位的分數只差 0.09）；說話者辨識多約 10～20% 的時間 |
| D94 | Windows 找新版時自己讀 GitHub 的 release 清單（100 筆），其他照 Velopack 的 GithubSource（§14.3） | 照用 GithubSource：只讀最新的 10 筆，Mac 連發 10 版後 Windows 使用者看不到新版。固定網址的 feed（SimpleWebSource）：每次發布要另外更新一個固定的 release 或網站上的檔案，官網的 release 清單也要跳過它，多一個會出錯的地方。分 Mac、Windows 兩個 repo：星星、issue、下載數分散（D51）。取捨：Mac 在一次 Windows 發布之間發了 100 版以上才會再漏，到時候改成往下翻頁 |
| D95 | Windows 的 Qwen3-ASR 用 llama.cpp 官方的 `llama-server.exe` 當子程序（HTTP），不做 shim DLL（§8.4） | 同程序載入 llama 的 DLL：跟 whisper 同名的 ggml DLL，載入器只認名稱，兩個版本不能並存；side-by-side manifest 可以但複雜、出錯時只會靜默用錯版本。自己建 llama.cpp 把 DLL 改名：每次升級要重建 cpu／cuda 兩種後端兩種架構，CI 時間和出錯的地方都多。用跟 llama 同版的 ggml 重建 whisper：whisper 固定在 d1be6fd 才跟 Mac 結果一致（R28.4）。取捨：多一個程序、每次轉錄多幾秒啟動（Mac 也是每次載入模型）、音訊要 base64 走 localhost（15 秒一段約 0.6 MB，可忽略）、要自己管子程序的生命週期（Job Object） |
| D127 | AMD 顯示卡用 Vulkan：拾音自己在 CI 建 whisper 的 Vulkan 版、放在 prerelease，app 偵測到 AMD 才下載；Qwen 用 llama.cpp 官方的 Vulkan 版（R4.7、§8、§8.4；2026-10-29 使用者要求） | 放進 x64 的安裝檔（§8 原本的寫法）：沒有 AMD 的人也要下載，使用者要「只有部分電腦要的元件讓 app 自己下載」。ROCm／HIP：Windows 的 HIP SDK 只支援部分獨顯，Radeon 內顯（拾音的使用者裡有 780M、860M）多半不支援，元件也大很多。DirectML、ONNX：whisper.cpp 沒有，要換引擎，結果跟 Mac 不一致（R28.4）。直接用 llama.cpp 官方的 ggml-vulkan.dll：ggml 版本不同（b11840 對 whisper 的 d1be6fd），不能混用。Intel 也一起開：還沒量過內顯會不會比 CPU 快。取捨：要在 CI 裝 Vulkan SDK、自己放檔案；沒有顯示卡的 CI 只能用 lavapipe 確認算得對，真的速度要使用者的 AMD 電腦 |
| D129 | Windows 的電腦聲音改錄預設輸出裝置（endpoint loopback），跟著預設裝置換（R54、§6；2026-10-28 GitHub issue #2） | 照舊用 process loopback 排除拾音自己：新版 Teams（ms-teams.exe）的聲音收到的全是 0，開始、收音都回報成功（排除和只錄某個程序兩種模式都一樣；Microsoft 的 ApplicationLoopback 範例 microsoft/Windows-classic-samples#414、OBS 的應用程式音訊擷取一樣）。process loopback 為主，偵測到「自己收到靜音、輸出裝置卻有聲音」才改錄整個裝置：Teams 跟別的聲音同時在播時偵測不到，還要一直讀每個裝置的音量、切換時兩邊銜接。process loopback 和 endpoint loopback 一起錄再混：別的 app 的聲音兩邊都有，會疊兩次。取捨：錄音中在拾音裡播放錄音會錄進去（Mac 排除自己，R54.3）；Teams 的喇叭指定了不是預設的裝置時錄不到。後續：issue #2 的回報者 Windows 預設的輸出和 Teams 的喇叭是同一台裝置，R54 就錄得到（2026-10-29 回覆）；「也錄 Teams 指定的裝置」先不做，有人回報再做（§6） |
| D138 | Intel 內顯不等實機量過就開，第一次正式轉錄時用同一段錄音讓顯示卡和 CPU 各轉一次，文字幾乎一樣、顯示卡又比較快才用（R4.8、§8；2026-11-04 使用者決定不等實機） | 等實機量過再開：手邊沒有 Intel 的 Windows 筆電，Intel 是 Windows 使用者的 3/4，統計裡多數 Intel 筆電轉錄比錄音還慢。直接全開：ggml-vulkan 在某些 Intel 內顯、驅動上算錯或比 CPU 慢時，使用者看不出來，只會覺得逐字稿變差或變慢。只比語言偵測的機率（CI 的 lavapipe 那樣）：快，但只跑到編碼器和一步解碼，解碼器算錯看不出來，也量不到真的轉錄速度。換 OpenVINO：whisper.cpp 的 OpenVINO 只加速編碼器、要另外轉模型，結果跟 Mac 對不上（R28.4）。取捨：每台 Intel 電腦第一次正式轉錄多花 1～2 分鐘，還沒檢查時啟動多約 1 秒（先載入一次 Vulkan 版，載入就當掉時才不會每次都當）；顯示卡要快到 CPU 的 8 成以內才用（偏保守，只快一點點時寧可用 CPU）；判斷不了時下一場再試 |
| D172 | Windows 分割會議時，WAV 直接切位元組，其他格式都重新壓成 m4a（AAC），匯入的 mp3、mp4 這類檔案分割後原本那場也換成 m4a（§11.23） | 照 Mac 用原本的格式寫回去：Media Foundation 沒有通用的「照原檔設定寫回去」，mp3、flac、mp4（影片）要各找編碼器，有些 Windows（N 版、沒裝延伸模組）沒有；Mac 的 AVAudioFile 也寫不了 mp3。不重新壓縮、照時間切 m4a 的封包：AAC 的音框有前後相依（priming），切點附近會有雜音或少一小段，還要自己寫 MP4 容器。WAV 也走 Media Foundation：要解碼再寫，格式（浮點、24 位元、WAVE_FORMAT_EXTENSIBLE）可能變，還比較慢。取捨：重新壓縮會再損失一點音質（位元率照原檔取最接近的）；mp4 影片分割後只剩聲音（拾音本來就只播聲音）；切的時間跟錄音的長度成正比（一小時的 m4a 約十幾秒，期間 `SplittingMeeting` 擋住重複分割） |
| D173 | Windows 截圖用 `Windows.Graphics.Capture`，不能用時才用 GDI 的 `BitBlt`（§11.42） | 只用 `BitBlt`：硬體加速的視窗（Teams 的視訊、瀏覽器播的影片、有版權保護的內容）常常截成一片黑。`Windows.Graphics.Capture` 的挑選視窗（`GraphicsCapturePicker`）：每次都要選，做不到一鍵截 |
| D300 | Windows 版先建成草稿，同一份檔案檢查過不會被 Microsoft Defender 擋才公開（§14.3；2026-12-30） | 照舊推 tag 就公開：被擋的時候新用戶裝不起來，要等人回報才知道。發布前先手動建一次來檢查：每次建出來的檔案不一樣，檢查過的不是使用者下載的那一份。換打包方式直到不被判：是在躲偵測，下一版還是會碰到，微軟更正、正式的簽章才治本。取捨：每次發 Windows 版多一步，要開虛擬機（約五分鐘） |
| D301 | 官網的 Windows 安裝檔固定在一個檢查過的版本，換大版號才換，其他版本靠 app 自己更新（website.md §7；2026-12-30） | 每版都換：12 月發了二十多版，沒簽章的檔案每一版的信譽都從零開始，SmartScreen 一直擋、Defender 每版都可能誤判。只給一個小的線上安裝程式：沒簽章又會去下載執行別的程式，更像木馬，還要另外寫。買憑證：個人的一年要兩百歐元左右，剛開始一樣要累積信譽，之後再看。Microsoft Store：更新要等審核，使用者不想綁在上面。取捨：新用戶第一次打開的是舊一點的版本；固定的那一版有嚴重的問題時要換掉、重新累積 |
| D309 | 偵測會議看兩個來源：收音裝置上的工作階段、麥克風使用紀錄，哪一個說有就算（R184.11、§12.4；2027-01-01，改 D55） | 只看使用紀錄（D55）：沒有官方文件，有人回報 2026 年 10 月的更新之後 Windows 11 不再寫它，那些電腦完全偵測不到會議（手邊的 24H2 還會寫）；程式當掉時「使用中」會一直留著，自動開始錄音會錄到沒有會議的時間。只看工作階段：獨佔模式的、經過虛擬音效裝置的不一定列得出來，兩個都看比較不會漏。瀏覽器、WebView2 用另一個程序收音（D55 的顧慮）：往上找打開它的程式就對得到。取捨：每 2 秒多列一次收音裝置 |
| D310 | 主執行緒在換畫面的那一小段時間請 .NET 不做完整回收，最多半秒（§11.106；2027-01-01） | 工具列沒變就不重做：只少一個按鈕，會議頁上方那一排、選單按鈕、進度環還是每次換新的。不用 `SplitButton`、`DropDownButton`、`ProgressRing`：到處都在用，要自己重畫一套。上傳的緩衝重複使用：只少一個來源，轉錄、讀大檔一樣會引發。升級 WinUI：2026-12-31 的原始碼這一段還是一樣。一直開著「不做完整回收」：記憶體會一直長 |

### 11.68 詞彙頁：清單為主（R138，M§110）

- `Views/GlossaryPage.cs`：`GlossaryPage` 只剩外層的 `ScrollViewer`（最寬 1040、內距 28／24），內容都在 `GlossaryEditor`（資料的簽名沒變就不重建，同 §11.62）。
  - 頁首：「詞彙」（`MeetingLanguages.Ui("詞彙", "Glossary")`，26、heading level 1）、灰字「N 個詞」、「⋯」（`Ui.QuietIcon` E712，`Button.Flyout` 的 `MenuFlyout`，打開時才填：從檔案匯入…、匯出…／匯出「X」…、看著群組時重新命名群組…、刪除群組…）；下面一行 `GlossaryPage.Description`（改短，同 Mac，設定頁共用）。
  - 找或新增：`Sheet.TextField`（同彈窗的輸入框），`AcceptsReturn`（貼上好幾行），Enter 送出、Shift+Enter 換行、Esc 清空；無障礙名稱「找詞或新增」（設定頁的搜尋關鍵字也從「新增詞彙」改成這個）。打字只重畫清單、群組那一排和框下面那一行（`AppController.GlossaryFindHint`），不整頁重建。Enter 是 `AppController.SubmitGlossaryFind`（同 Mac 的 `submitGlossaryFind`：只加一個或都已經有時選到，一次加好幾個時不選、只捲到第一個；提示字寫「Enter」，Mac 寫「Return」）。
  - 群組那一排（`toolbarHost`，選取變了只換這一塊）：`Ui.Bar(null, 左, 右)`；左是選了兩個以上時「已選 N 個」、`DropDownButton`「加到群組」、從「X」移出、紅字「刪除…」、「取消」；有群組時膠囊（同 §11.59，右鍵改名、刪除）加最後一顆「＋」（E710）；沒有群組時「新增群組…」（還沒有詞時不放）。右是排序的 `DropDownButton`（透明底、沒有框，`RadioMenuFlyoutItem`）。
  - 清單：`ListView`（`Extended`：點選、Ctrl／Shift 點選、方向鍵、Ctrl+A 照平台），`ItemsPanel` 換成 `ItemsWrapGrid`（`Orientation=Vertical`），包在 `Ui.Card`（內距 6）裡。自動分欄同 Mac：卡片的寬度每 190 一欄（1～4 欄），`MaximumRowsOrColumns = ceil(詞數 / 欄數)`、`ItemWidth = 寬度 / 欄數`、`ItemHeight` 32，所以先由上往下排滿一欄再換下一欄（同字典）；寬度變了（`SizeChanged`）重算。外層整頁一起捲，清單自己的 `ScrollViewer` 關掉（不然滾輪被清單吃掉）。格子（`ItemContainerStyle`：沒有最小高度、左右內距 10／4）是 `Grid`（`Tag` 是詞的 id）：一個 `TextBlock`（詞 14、接著 `Run` 灰色 12 的群組名，一行、太長從尾巴截，滑鼠提示是完整的字）、「⋯」（滑過或選到那一格才看得到：`Opacity`、`IsHitTestVisible`，位置照留）；格子之間沒有分隔線，選取、滑過的樣子照 `ListViewItem`（平台的淡底）。右鍵 `ContextFlyout` 同「⋯」（`FillTermMenu`：選了好幾個而且右鍵的在裡面時是整組：加到群組、從「X」移出、刪除 N 個…）。雙擊（`DoubleTapped` 往上找 `Tag`）、F2、Enter 就地改：那一格整格是 `Sheet.TextField`，不放取消／儲存按鈕，Enter 存、Esc 取消、失去焦點也存。Delete 一個直接刪、好幾個 `Dialogs.Confirm`（「刪除 N 個詞彙？」）；Esc 取消選取。選取只算列在清單上的（篩選掉的留著、不算）。
  - 方向鍵：`ItemsWrapGrid`（直的排）的鍵盤導覽在虛擬機實測跟 Mac 一樣：↑↓ 照順序換（到一欄的底接下一欄的第一個，例如 Redmine → bucket），←→ 到隔壁欄的同一列，Shift 加選、Ctrl+A 照平台。所以不用自己接管方向鍵（橫排的 GridView 會變成先橫後直，跟 Mac 的字典順序不同，沒有用）。清單沒有焦點時 Esc 照主視窗原本的行為回到「所有會議」。
  - 建議加入：`Ui.Card`（跟字同色），標題「建議加入」和一行灰字。公司的詞彙、轉錄提示同原本。
- **控制通道**：`glossaryselect <詞,…>`、`glossaryfind <字>`、`glossaryfindsubmit`；`state` 多 `glossarySelection`、`glossaryFind`、`glossaryFindHint`。

### 11.69 問會議的回答：結論、重點、來源（R139，M§111）

- `Shiyin.Core/Notes/AskPrompt.cs`：同 Mac 一字不差（標準答案 `prompts/*/ask-*`、`keywords-*`、`schemas/ask-*`、`keywords.json`）：`Answer` 多 `Points`、`DateFrom`、`DateTo`（舊存檔沒有），`JsonString` 照鍵排序寫；`TodayLine`（`DateText.Weekday`）、`Today`（DEBUG 的 `--set debugToday=2026-11-29` 在 `AppHost` 換掉）；文件規則的編號 `NextRuleNumber`；`Validate` 去重、換重點的序號；`ActionLine`、`DateRange`、`HistoryText`。
- `Shiyin.Services/Asking.cs`：追問帶 `HistoryText`；問所有會議抽 `dateFrom`、`dateTo`，`Blocks` 先放那段期間的會議（新到舊）再補關鍵字搜到的，會議資料多待辦；找不到時有日期範圍就寫「A～B 沒有會議，也找不到…」。
- 畫面（`Views/NotesTabs.cs` 的 `AskTab.QuestionCard`）：`Shiyin.Core/Notes/AskAnswerContent.cs`（同 Mac 的 `AnswerContent`：結論、重點、照會議分組去重的來源、舊存檔切「- 」列點、「【會議 N】」換標題、①～⑳）；卡片是問題、結論、「重點」（`•`、一句、右邊灰色的序號連結）、「來源」（會議名字 · 日期，點了打開那場；下面「① 12:30 原文」，點了打開那場跳到那一刻；參考文件的是迴紋針），最下面「查了什麼」（`SearchTrail` 多日期範圍）。範圍的 `SelectorBar` 原本就是 `Ui.QuietTabs`（不塗強調色），不動。
- 測試：`AskStructureTests`（去重換序號、舊問答、會議編號換標題、日期範圍）。

### 11.70 麥克風暫停的全域快捷鍵、逐字稿標示（R116.6、R116.7，M§90.1、§90.2）

- 快捷鍵（M§90.1）：`HotKey.Mic`（3）、Ctrl+Alt+Shift+M；同 Ctrl+Alt+Shift+B 在錄音開始時註冊（設定 `micHotKey`，預設開，設定頁跟其他快捷鍵同一個開關，R181.4）、停止時取消（`AppHost.ApplyHotKeys` → `GlobalHotKeys.Apply`）。`AppHost` 收到 `Pressed` 時：錄音中而且 `CanPauseMic` → `SetMicPaused(!MicPaused)`；只有一個音源不做事。不出聲（M D243：電腦聲音錄的是整個輸出裝置，提示音會直接錄進去；原本的 `MessageBeep` 拿掉了）。視窗裡原本的 Ctrl+Shift+M 照舊。
- 系統匣：錄音中、`MicPaused` 時圖示換成 `Assets/MicPaused.ico`（青瓷綠圓角方塊上白色斜線的麥克風，跟 app 圖示同一個樣子，淺色、深色工作列都看得到；`scripts/windows/make-mic-paused-icon.py` 產生，16～256 八個尺寸），繼續或停止時換回 `Shiyin.ico`；只在狀態變了時 `SetIcon`。提示文字多「拾音：錄音中 00:12，麥克風已暫停」（收音提醒、沒人說話的優先）。
- 資料（M§90.2）：`MicPause(Start, End?)`（`Shiyin.Model`）；migration v24 的 SQL 跟 Mac 的 `micPausesSQL` 一字不差（`MigrationSql.V24`）；`SetMicPauses`（整場換掉，沒有 End 的存成 Start）、`MicPauses`（照 start 排）。`Recorder.MicPauses`：`SetMicPaused` 時加一筆或補上最後一筆的 End（`Elapsed`），開始錄音清空，停止時還開著的那筆到錄音長度、放進 `Result.MicPauses`；`RecordingFinished` 存進資料庫（存不進去不影響錄音）。`ApplyEdit`（這場和合併進來的）、`SplitMeeting` 刪掉那場的標示。`MeetingDetail.MicPauses` 載入時讀。
- 畫面：`MicPausePlacement.Place`（Core，同 Mac）；`MicPauseRow.Make`：時間欄寫開始時間（灰、靠右），接 `MicOffGlyph`（`\uF781`）和灰字「到 00:17 麥克風暫停中，只錄電腦聲音」／還沒繼續「麥克風暫停中，只錄電腦聲音」。逐字稿分頁的清單項目是段落（虛擬化的 ListView），暫停那一列跟它後面那一段放在同一個項目裡（最後的放在最後一段的項目），時間欄寬 58、間距 14、左右內距 10 跟段落對齊；只放在原文（精簡不放）。錄音畫面的即時逐字稿每次更新把暫停那幾列拿掉、照時間插回句子之間（時段沒變就用同一個元件），寬 52、間距 12。
- DEBUG：`hotkey mic`（等於在別的 app 按 Ctrl+Alt+Shift+M，經過同一個處理）；`state` 的 `recorder` 多 `micPauses`、`trayMicPaused`（系統匣是不是斜線麥克風）。

### 11.71 拾音雲端還沒開放時照樣讓使用者選帳號（R136.8，M§109.3）

- 同 Mac：引導一律有「帳號」那一步（`OtherWindows.Onboarding` 的 `pages` 固定四步）、舊用戶照樣跳一次對話框、設定的「帳號」頁照樣列出（`AccountChooser.Build` 一律放 `CloudRow`）。
- `CloudRow`：雲端沒開放時 `Row(…, enabled: false)`（圖示、標題和說明 `Opacity = 0.45`），右邊 `Sheet.Pill("即將推出", compact: true)`、`IsEnabled = false`、`AutomationProperties.HelpText`「拾音雲端還沒開放」。
- 對話框（`AccountDialog.Show`）的說明：雲端沒開放時「可以登入公司架好的拾音伺服器；拾音雲端即將推出。不登入也照舊能用所有本機的功能。」英文在 `Windows.xcstrings` 另外寫一條（Mac 的英文寫「this Mac」，Windows 寫「this PC」）。
- 要不要跳（`CloudService.ShouldPromptAccount(onboarded, shown, sawCloud, cloudAvailable)`，有測試）：完成過引導，而且還沒跳過、或跳的時候雲端還沒開放現在開放了。`App.MarkAccountPrompt(host)` 記 `accountPromptShown` 和 `accountPromptCloud`（settings.json），跳對話框時、走完引導時都叫。
- 啟動時跳對話框改成等主視窗有 `XamlRoot` 再等一秒才開（`ShowAccountPromptWhenReady`，最多等 15 秒；等不到或開始錄音就把 `accountPromptShown` 改回 false）。原本是一秒的計時器直接開：剛啟動時 `XamlRoot` 還是 null，`AccountDialog.Show` 直接返回，記了「跳過了」卻什麼都沒跳（2026-11-30 虛擬機驗證時發現，log 寫 `account prompt: window ready after … ms`）。之前虛擬機驗舊用戶的對話框是用 `accountprompt` 指令在啟動後打開，沒走到這條路。
- 控制通道：`account` 多 `promptCloud`；`accountprompt reset` 也清 `accountPromptCloud`。
- 驗證（2026-11-30 虛擬機）：新的資料夾走引導到帳號那一步（雲端停用）；完成過引導的資料夾：雲端沒開放第一次跳（說明是即將推出那句）、再開不跳；`--set cloudServerURL=` 開放後再跳一次（`promptCloud` 變 true）、再開不跳；設定的帳號頁雲端停用；英文介面的對話框。



### 11.72 雲端紀錄（R144，M§117）

- 資料：migration v25 跟 Mac 一字不差（`MigrationSql.V25`）；`AppDatabase.Cloud.cs` 照 Mac 的 `AppDatabase+Cloud` 一個方法一個方法寫（名字 `CloudStateOf`、`CloudMeetingOf`、`MeetingIdByCloudId`、`CloudAudioPendingOf` 避開 C# 的型別名稱）。
- 同步：`Shiyin.Services/CloudRecords.cs`，一輪的順序、兩台都改了（以最後為準，design §117.4）、刪除、資料夾、上傳下載同 Mac。Mac 的 `@MainActor` 換成背景執行緒＋`SemaphoreSlim`：同時要同步的排隊、依序跑（叫了 `Sync()` 就等到自己那一輪做完；Mac 是正在跑時記一下、跑完再一輪）。狀態變了發 `StateChanged`，畫面 `Post` 後重畫。`AppController.Changed` → 30 秒後同步（同 Mac 的 `reload()`）。
- 錄音：Windows 錄完本來就壓成 m4a（48 kHz、96 kbps，一小時約 43 MB，§13），雲端直接傳這個檔；還是 WAV 的用同一個壓縮器；匯入的 mp3、影片用編輯錄音的 Media Foundation（`AudioEditor.Compose` 整段）轉成 m4a。聲道數從檔案讀（Windows 的 `Meeting.Channels` 是 mic／both 這種文字）。Mac 傳的 16 kHz AAC 在 Windows 照樣解得開。下載好的錄音先發 `ReleasingAudio`（播放器放開舊檔，Windows 開著的檔案不能取代）再搬檔、發 `AudioReplaced`。
- 封包：`MeetingPackage.Export(…, includeAudio: false)`、`MeetingPackage.Apply`（讀封包、檢查的部分跟匯入共用 `Unpack`）。Windows 不錄會議中的畫面，但 Mac 錄的畫面要留著時間點：`documents.json` 的 `at` 照讀照寫（`PackageJson.DocumentInfo.At`，沒有就不寫這個鍵，同 Mac），存成 `documents.at`（`AddDocument(…, at)`），匯出時 `ExportBundle.Screens`（`Db.Screens`，照時間排）跟文件一起放；套用時文件、畫面整份換掉。畫面不列在參考文件裡（`Db.Documents` 只拿 `at IS NULL` 的）。套用時封包的語言跟這台不同就當成選過的（`manual`）、清掉 `detected_from`（同 M§138.3，2026-12-18；測試 `LanguageChangedOnAnotherDeviceCountsAsChosen`）。
- 交易（M§117.3）：`AppDatabase.Write` 可以重入，同一條執行緒已經在交易裡再叫 `Write`、`Read` 就併進外面那個交易（`Transaction(…)` 把好幾個方法湊成一個）。`MeetingPackage.Import(…, inTransaction)`、`Apply(…, also)` 連同資料夾、垃圾桶、雲端的版本在同一個交易裡寫；文件的原始檔在交易裡放好（退回時清掉）、舊的等交易成功才刪（`DeleteDocumentRow`）。編輯器開著（`CloudRecords.Editing`：主視窗回答正在看的那場的會議紀錄編輯器、逐字稿的一段在不在改、「拆成兩句」的對話框開著沒；只改一條的會跟上新的版本，不用等）時先不套用，cursor 不往前存，存了之後（`Changed`）、下一輪再來。雲端的資料夾清單整份沒了（revision 0）時這台的資料夾留著、重新傳上去。
- 錄音跟著贏的那一份、沒有的不蓋掉有的、錄音換掉時停掉這台的轉錄（M§117.3、§117.4，D286、D287，2026-12-25）同 Mac：`CloudMeeting.Replaces`、`KeepLocalVersion(…, remoteAudioSha)`、`MeetingPackage.Applied`、`MeetingPackage.Fill`（還沒有逐字稿的這台先補再傳）、`JobRunner.Stop`；還在等下載時不能重新轉錄、辨識說話者（`AudioOutdated`），推的時候先讀內容版本再打包。Windows 多一條：正在套用編輯、錄音還沒換好的那場（`Settling`，§11.40）不傳，別台的內容、錄音也先不換；編輯會議的畫面開著也算在編輯（`Cloud.Editing`，原本漏掉，Mac 有）。
- 開關和這個帳號每場的同步狀態記在記憶體（`RefreshCounts` 讀一次，跟原本一樣就不發 `StateChanged`）：畫面重算（側欄底部、會議頁、選單）不查資料庫（M§118.3）。`AppController.Changed` 每次來都重讀一次（trigger 標了要上傳，雲朵跟著變）。`EnterpriseServer.Changed`（`AccountChanged`）也重讀，但只有帳號、登入了沒變了才馬上同步（同 Mac 只在登入、登出、換帳號時同步）：登入過期本身也會發 `Changed`，過期了還同步會一直再過期（2026-12-05 修，測試 `ExpiredLoginDoesNotSyncAgainAndAgain`）。
- 介面：`CloudRecordsViews.cs`。帳號頁（公司、雲端兩種）多一段開關、狀態、「在網頁上看」、「刪除雲端上的紀錄…」、說明；第一次打開的對話框開在設定視窗上（`SheetDialog`、`Dialogs.Confirm`、`Dialogs.Alert` 改收任何 `Window`）。側欄底部、會議頁第二列的雲朵（下拉選單是那一項）、`EditMenuItems`（右鍵、「⋯」、會議頁的「更多」共用）、永久刪除和清空垃圾桶的說明，字同 Mac。
  - 狀態那一列用 `Ui.Split`，「N 場沒辦法同步：原因　重試」「目前的方案沒有雲端紀錄…　升級方案…」用 `Note`：字拿剩下的寬度、會換行，按鈕照自己的大小（2026-12-30）。原本是 `Ui.Bar`，字放在照內容寬度的那一欄，伺服器給的原因長一點就被切掉、把按鈕擠出去。
- 某一場失敗（M§117.3，D302）同 Mac：`CloudRecords.StopsRound`、`CarryOn`、`RoundFailures.cs`。磁碟滿了（`ComputerTrouble`）看任何例外的 `HResult`：把錄音轉成 AAC 時丟的是 `COMException`，不是 `IOException`。測試在 `EnterpriseTests.BrokenRecords.cs`。
- 控制通道：`cloud enable [all]|disable|sync|state|resolve <id> remote|local|both|add <id>|exclude <id>|wipe|title <id> <標題>|segment <id> <第幾段> <文字>|folder <id> <名稱>`（同 Mac，結果直接回 JSON）。
- 測試（`EnterpriseTests.Records.cs`）：trigger 只標真的改過、上傳中又改、兩台都改了以最後為準、刪除、只存之後的；兩台 Windows 透過假伺服器（記憶體裡的 `/records`）互相同步：新增（含錄音、資料夾、說話者）、改了只傳文字、永久刪除。
- 驗證（2026-12-01 虛擬機）：`ssh -R 8791` 接 Mac 上的本機公司伺服器，跟 Mac DEBUG 版同一個帳號。Windows 拉下 Mac 的兩場（錄音大小一樣、16 kHz 的 AAC 播得出長度）；Windows 改標題和一段逐字稿 → 伺服器只收 866 bytes（沒重傳錄音）、網頁版和 Mac 都看到。帳號頁的開關：關掉、再打開跳出說明（開在設定視窗上）、按「取消」回到關著、按「打開」打開並同步。深色的會議頁、雲朵的選單（「不再同步這場…」）看過。開關在 UI Automation 的名稱是「把會議存到雲端 開啟／關閉」（`Ui.Toggle` 把狀態接在後面）。
- 拾音雲端的方案沒有空間（R144.10、M§117.5.1）：`CloudAccount.Records`（位元組）、`RecordsExpiresAt`、`RecordsUrl`、`PlanHasNoRecords`；帳號頁、側欄、同步的做法和字同 Mac。測試 `CloudPlanWithoutRecordsDoesNotUpload`（上限 0 不上傳、升級後接著傳）。

### 11.73 動態、公告（R146，M§123）

- 資料：`Shiyin.Services/ActivityLog.cs`（動態、合併、存讀、顯示的字、時間）、`Announcements.cs`（伺服器回應的檢查、拿公告的時機），`activity.json` 的格式、檢查、合併的規則同 Mac（同一份 `shared/fixtures/announcements.json` 跑測試）：鍵照字母排、日期寫 UTC 帶毫秒（`2026-12-02T02:44:56.123Z`），讀的時候只收有時間和時區的 ISO 8601（`DateTimeOffset.TryParse` 會收只有日期的，不用）；時間在記憶體裡就截到毫秒，存讀前後一樣。錄音存好是在背景執行緒寫的，動態裡面上鎖，改了發 `Changed`。
- 寫入照 Mac 的時機：`Notifier` 的轉錄、整理完成／失敗、草稿、分享、伺服器改本機（送 toast 之前寫，通知關掉也寫）；`AppController.RecordingFinished` 排了轉錄之後（`Activity` 由 AppHost 給，測試沒給就不寫）。會議結束的倒數停止錄音前 AppHost 先設 `AppController.MeetingEndStopped`，錄音存好時寫原因 `meetingEnd`（同 Mac 的 `meetingEndStopped`）。
- 拿公告（`AppHost.Announcements`）：主視窗建好時、主視窗 `Activated`、`DispatcherQueueTimer` 每 15 分鐘，60 秒內不重拿；`EnterpriseServer.Changed` 時看（伺服器 key、登入了沒）有沒有變，變了馬上拿（登入、登出、換伺服器、登入失效後重新登入），沒登入時拿掉公告（同 Mac）。新的跳 toast（`Notifier.Announcement`，一次最多 3 則），`shiyin:open?activity=<id>`：點了打開主視窗和動態、展開那一則，順便重拿一次。不推播（D233）。
- 介面（`ActivityViews.cs` 的 `ActivityBell`）：側欄上方那一排（錄音、提問、設定）設定鈕的右邊多一顆鈴鐺（樣子同設定鈕，Segoe Fluent Icons `` Ringer），有新的時右上角一個 7 的紅點（`Ui.Danger`），UI Automation 的狀態「有新的動態」。鈴鐺不放進會重建的那一排（錄音狀態一變那一排就重建，Flyout 開著時按鈕不能被拿掉），錄音中也在（停止鈕的右邊）。點了開 `Flyout`（寬 380、清單最高 460，整個約 520，`BottomEdgeAlignedLeft`）：頂部「動態」＋「全部清除」（灰字，沒有時停用）；每一列同 Mac（圖示 15、標題（新的粗體，最多兩行）、說明（灰字，最多兩行，錄音完成三行）、右邊時間），列的上半是一顆沒有框的按鈕（滑過淡底、Tab、Enter）；右鍵 `MenuFlyout`（`RowMore.Context`）：打開、打開連結、刪除；點會議類的收起動態、打開那場（分享的打開「與我分享」那一場），點公告在原地展開（維護時間、全文可以選取、「打開連結」）。開著時動態變了就重建清單。
- 圖示（Mac 的 SF Symbols → Segoe Fluent Icons）：錄音完成 waveform → `E9D9` Diagnostic（引導的「錄下來」同一個）、轉錄完成 text.quote → `E8E4` AlignLeft、草稿和整理好 doc.text → `E8A5` Document、失敗 exclamationmark.triangle → `E7BA` Warning、伺服器改本機 icloud.slash → `EC9C` CloudNotSynced、分享 person.2 → `E716` People、公告一般 megaphone → `E789` Megaphone、維護 wrench.and.screwdriver → `E90F` Repair、重要 exclamationmark.circle → `E783` Error；選單的「打開」`E8A7`、「打開連結」`E774` Globe（同「在網頁上看」）。
- 時間：「剛剛」、今天的「N 分鐘前」「N 小時前」（沿用雲端紀錄的字，英文是「N min ago」；Mac 用系統的相對時間，英文是「N minutes ago」）、「昨天」、今年的「12/1」、更早的「2025/12/1」（英文 12/1/2025）。維護時間「12/5 22:00～12/6 02:00」（英文「12/5, 22:00」）。
- 控制通道（`ControlPipe.Activity.cs`）：`activity [輸出.json]`（直接回 JSON，給了路徑也寫檔：`hasUnseen`、`open`、`lastSeen`、`items`）、`activity open|close`、`announcements fetch`（拿完再回，同 Mac）。
- 測試：`ActivityTests.cs`（同 Mac 的 ActivityLogTests：共用的測試資料、合併、存讀、看過、壞檔、保留、顯示的字；另外 Mac 寫的檔讀得懂、寫出來的格式）；`EnterpriseTests.Announcements.cs`（假伺服器：舊的伺服器 404、新的最多跳 3 則、60 秒內不重拿、撤掉的拿掉、伺服器錯誤不動、登出拿掉）；`NotificationLinksTests` 的 `shiyin:open?activity=`。
- 驗證（2026-12-02 虛擬機）：`ssh -R 8795` 接 Mac 上的假雲端（`--announcements`）：登入後拿到兩則公告、鈴鐺紅點；`record-sim` 錄一段 → 錄音完成、轉錄完成進動態；真的滑鼠點鈴鐺打開清單（`uia.sh menukeys`），Tab 到公告按 Enter 原地展開（維護時間、全文、「打開連結」）、選單鍵打開右鍵選單（公告是打開連結、刪除）、刪除一則、Enter 打開會議並關掉清單；主視窗藏起來時用通知的連結（`openlink shiyin:open?activity=…`）打開主視窗和清單、展開那一則；深色、淺色、英文截圖看過。用程式打開清單時第一個焦點在「全部清除」（鍵盤操作才有焦點框）；選單鍵打開的右鍵選單在那一列的上方。

### 11.74 從使用統計看到的三項改進（R148～R150，M§125）

- 用拾音雲端整理（R148、M§125.1）：`NotesTabs.cs` 的預留位置在 `NeedsProviderSetup`、雲端開放、沒登入公司時，一排兩個按鈕「用拾音雲端整理」「設定整理工具」＋一行灰字；`AccountSignIn.Busy == Cloud` 而且是從這裡開始的時候，那一排換成「在瀏覽器登入中…」和「取消」，`Error(Cloud)` 有值時下面一行原因。確認用 `Dialogs.Confirm`（不是破壞性的樣子），標題、條列、按鈕的字同 Mac。
  - 登入：`AccountSignIn.Origin` 多 `CloudOffer`，`StartCloudOffer(host, meetingId)` 記下要整理的會議再走原本的 `Start`（預設瀏覽器 → `shiyin://auth`）。`Program.EnterpriseSignedIn` 收到 `CloudOffer`：成功、伺服器提供整理（`Info.Llm`）就 `AppController.UseCloudSummarizer(meetingId)`（整理工具寫成企業伺服器、`Runner.Wake`、排這場的整理），回到主視窗；`Llm` 是 false 時那一列寫「拾音雲端目前不能整理會議紀錄」；失敗時原因寫在預留位置，不打開設定。已經登入雲端的直接 `UseCloudSummarizer`。
  - 控制通道：`cloudoffer <會議 id> [信箱]`（同 Mac：選那場、打開確認；有信箱時用開發用的登入，不開瀏覽器）。確認對話框用 `dialogui` 按。
  - 測試：`UseCloudSummarizer` 只在登入雲端時改設定、排一個整理工作；沒登入、登入公司時什麼都不改。
- 更新的統計（R149、M§125.2）：`UsageStats` 的字典加 `("updates", ["prompted", "later", "started", "failed", "checkFailed"])`、`UpdateEvent(key)`。`prompted`：`Program.AskToUpdate` 真的打開對話框時；`later`：對話框不是按「下載並更新」；`started`：`Updater.Install` 開始（已經在下載的不算）；`failed`：`Install` 的 `catch`（「已取消更新」不算）；`checkFailed`：`Check` 的 `catch`。`Updater` 收一個 `Action<string>? onEvent`（`AppHost` 接到 `UsageStats`），不直接碰統計。測試：`UsageStats` 的格式跟 Mac 一樣（`updates` 十個鍵）；`Updater` 的假平台：檢查失敗、安裝失敗各記一次。
  - 失敗的原因（2026-12-09，R149.4）：`failed` 之後接著送 `Updater.FailureKey(e)`（`failedBusy`、`failedDownload`、`failedSignature`、`failedOther`；鍵同 Mac）。`UpdateException` 帶 `UpdateFailure`：錄音轉錄整理中 `Busy`、更新金鑰不符 `Signature`、SHA-256 不符 `Download`，其他的 `UpdateException` 是 `Other`；`HttpRequestException`、`IOException`、HttpClient 逾時（沒有人取消的 `OperationCanceledException`）算下載。Windows 裝在 `%LOCALAPPDATA%`，沒有 `failedPermission`（送 0）。
  - `Install` 的 `catch` 接所有例外：原本只接 `UpdateException`、`HttpRequestException`、`IOException`、`OperationCanceledException`，Velopack 自己的例外會跑出去（呼叫的人是 `_ = …` 丟掉的），狀態停在「正在下載」、這次執行都不能再更新、統計也沒記。取消看 `cancel.IsCancellationRequested`：逾時不再顯示「已取消更新」。
- API 的重試（R150、M§125.3）：`Shiyin.LLM/ApiRequest.cs` 同 Mac：HTTP 重試最多 3 次，等 `RetryDelays`（`static TimeSpan[]`，預設 5、15、30 秒；測試改成 0）的第 n 個，`retry-after` 取大的、最多 `MaxRetryAfterSeconds`（改成 60）；`RetryableStatuses` 加 529；網路錯誤照舊一次。公司的伺服器、拾音雲端（`PlainServerErrors`）傳 `maxBusyRetries: 1`；有 `kind` 的伺服器錯誤不重試（同 Mac）。測試（假的 `HttpMessageHandler`）：503 三次後成功、四次失敗、529 重試、沒有額度的 429 不重試、公司的只重試一次、有 kind 的不重試，請求數同 Mac 的測試。
- 精簡逐字稿（M§70）：`TranscriptCleanup.Context` 多 `Simplified`（`JobRunner` 照 `settings.SimplifiedChinese`），簡體的會議比較時不分繁簡（同 Mac）；讀出來時拿掉照抄的名字，每個說話者的兩種寫法只算一次（`MeetingDetail`）。

### 11.75 共用資料夾、本機只留最近的錄音（R151、R152，M§126、§127）

- 資料同 Mac：`MigrationSql.V28`（`folders.shared`、`shared_others`、`meetings.audio_used_at`，逐字相同）；`Folder` 多 `CloudId`、`Shared`、`SharedOthers`。共用資料夾的本機資料在 `AppDatabase.SharedFolders.cs`（`ApplySharedFolders`、`CreateOwnFolder`、`MarkFolderShared`、`SharedFolderCloudId`…，SQL 同 Mac）；`CloudFolders()` 排除 `shared = 2`。
- API（`Shiyin.Services/SharedFolders.cs`）：`List`（404 `module_off` 回 null）、`Create`、`Update`（改名、加人、移除）、`Stop`、`Leave`（404 也算成功）；400 `unknown_member` 丟 `UnknownMembersException`（帶 `emails`）。`EnterpriseServer.Failure` 的 403 `not_member`、`not_owner` 是 `Server`（不登出，同 D221）；帳號多 `SharedFolders`（info 的 `sharedFolders.enabled`）。
- 同步（`CloudRecords`）：`PushDeletes` → `PullShared`（公司的伺服器、帳號有 `SharedFolders` 才拿；拿的時候這台剛好共用、停止、離開、改名了〔`SharedEdit()` 前後各一次〕就不套用、再一輪）→ `PullFolders`（共用的不照自己的清單改名、不刪；新建自己的資料夾用 `CreateOwnFolder`）→ `Pull` → `PushFolders` → `Push`（所在資料夾是共用的帶 `sharedFolder`；403 `not_member` 這場留著、其他照傳、再一輪）。「再一輪」是 `Sync` 結束時 `Task.Run(Sync)`（同 Mac 的 `again`）。不再共用的 `SharedFolderStopped`（名稱）→ `AppHost` 發 app 裡的提示和系統通知各一次。上一次 `GET shared` 的成員、場數在 `Cloud.Shared`（共用、改名、加人、移除之後 `RememberShared` 換成伺服器回的那一筆）。
- 操作（`AppController.SharedFolders.cs`）：`ShareFolder`（409 `exists` 時 `RenewFolderCloudId` 換 id 再建一次，同 M§126.2）、`AddSharedFolderMembers`、`RemoveSharedFolderMember`（失敗時丟出，視窗寫出來）、`StopSharingFolder`、`LeaveSharedFolder`（失敗時 `Error`）、`RenameSharedFolder`（先 `PATCH`、成功才改這台）；`RenameFolder` 照共用的身分轉過去（我加入的不改）。`MoveToFolder` 移進共用資料夾、同事還看不到時叫主視窗的 `SharedMovePrompt`（測試、MCP 沒有就照樣移）；自動加入（條件、整理後放進去）的提示後面接 `SharedFolderHint`。
- 共用的視窗（`SharedFolderDialog`，照 Sheet 的樣子、寬 460；同時只開一個 `ContentDialog`：停止共用、離開的確認、打開雲端紀錄〔`CloudRecordsUi.Enable` 改成公開、回傳打開了沒〕都在視窗關掉之後才開，打開後回到共用的視窗）：還沒共用（雲端紀錄沒打開時說明＋「打開雲端紀錄…」）、我建立的（成員、每個人右邊的 ✕、加人、「你放了 N 場、同事放了 M 場・在網頁上看」、「停止共用…」）、我加入的（成員、「離開…」）。選人是新的 `ColleagueEmailsField`（同 Mac：打名字或信箱、Enter 或逗號變成一顆、顆粒上是名字、只打名字而名單剛好一個人時用那個人；分享視窗的那一組沒動）。Enter：輸入框有字時變成一顆，空著時是主要按鈕。打開時的焦點給輸入框（共用、加人）或「完成」（成員）：ContentDialog 自己給的是第一個能 Tab 的元件，會是成員的 ✕。重畫時一直留著的輸入框、「完成」先從上一次的欄位拿下來再放（WinUI 的元件只能有一個上層）。重畫走 `SheetDialog.Repaint`（§11.91）：焦點留在原本那一顆，等伺服器的時候按 Esc 照樣關得掉。
- 移進共用資料夾的說明（`SharedFolderDialog.MovePrompt`）：「取消」「照樣移過去」「存到雲端並移過去／打開雲端紀錄…」；兩句說明中間英文加空格。
- 側欄：共用資料夾名稱旁邊灰色的 People（`E716`，11 號），滑過去「共用資料夾・<誰> 建立的・N 位成員」（有條件時下一行接條件），無障礙的狀態「共用資料夾、N 場」；右鍵、「⋯」同 Mac 的 `folderMenu`（「在網頁上看」`E774`、「停止共用…」`E8D8`、「離開…」`F3B1`）。Windows 沒有選單列，第三條路是鍵盤：F2 一般和我建立的重新命名、我加入的打開共用設定；Delete 一般的刪除、我建立的刪除（確認多「也會停止共用，成員看不到了。」，停止成功才刪）、我加入的「離開…」。在原地展開時最上面一行「還有 N 場是同事放的・在網頁上看」（`SidebarItem`，點了用預設瀏覽器打開）；只看這個資料夾時列表最上面同一行（`sharedOthersBar`）。兩個地方都用 `RowOrStack`（`Ui.cs`）：一行放得下橫排、中間「・」，放不下分成上下兩行、不畫「・」（同 Mac；英文在預設寬度的側欄就放不下，原本橫排的連結會被切掉）；在原地展開的那一列兩行時上下各多留 4（`StackedPadding`，不然頂到上下兩列）。`RowOrStack` 不設 Clip（連結按鈕的鍵盤焦點框畫在按鈕外面，會被切掉；兩行時分隔點用 `Opacity` 0 藏）、要放在寬度有限的地方（上一層給無限寬時量不出放不下）。`sharedOthersBar`「值變了才重建」的值要含 `Ui.ThemeKey`：字和連結拿的是建的時候的筆刷，看著共用資料夾時換深淺色不重建會留著舊主題的顏色。2026-12-28 虛擬機：英文兩種都是兩行、中文兩種都是一行，淺色、深色都看過；看著共用資料夾時切淺色再切回深色，兩個地方的字都跟著換；用 Tab 走到連結，英文（兩行）、中文（一行）的焦點框四邊都完整。
- 重新命名的對話框：改成別的資料夾的名字而任一個是共用的時候說明「已經有「X」。共用資料夾不能跟別的資料夾合併，換一個名字。」、不能存；我建立的說明換成「共用資料夾的成員看到的名稱也會跟著改。」。
- 英文：Mac 的字裡寫「this Mac」的那幾條（停止共用的通知、離開、移進去的說明、停止共用的確認），`Windows.xcstrings` 換成「this PC」；本機只留最近的錄音那時候漏掉的「刪除雲端上的紀錄」的確認一起改。
- 本機只留最近的錄音（M§127）：移走時錄音檔先改名成 `.offloading` 再改資料庫；資料庫寫不進去（丟 `SqliteException`）、改不成都移回來，上一次中途結束留下的 `.offloading` 下一輪開始時先移回來（code review 2026-12-07；原本丟例外時檔案留在 `.offloading`、資料庫還指著原本的路徑，那場在這台等於沒有錄音）。設定 `localAudioDays`（settings.json，0 是關、7／30／90）。`AppController.OffloadLocalAudio`（`Shiyin.Services/LocalAudio.cs`）跟公司的資料保留同一個計時（`AppHost.Start`：10 秒後、之後每 6 小時），打開、改了天數時也跑；條件同 Mac（`AppDatabase.OffloadCandidates`、`SetCloudAudioOffloaded`、`RequestCloudAudio`、`TouchAudio` 的 SQL 一樣；會議日期照這台的日期比），再排除有工作的、錄音中、套用編輯中、主視窗說在用的（`AudioInUse`：編輯畫面開著、正在播）。Windows 的播放器開著檔案時刪不掉：先 `ReleasingAudio` 放掉。錄音檔先改名移開（`.offloading`，`MoveWithRetry`），移不開（被別的程式開著）就這一輪不動這場，`SetCloudAudioOffloaded` 不成（這之間又改了）就移回來、會議頁重讀，成了才刪（Mac 在同一個交易裡刪檔、刪不掉整筆退回；Windows 的刪除要等播放器放掉檔案、要重試，不能放在交易裡）。開始播放的記錄同 Mac：同一場一小時內記過的不再寫資料庫。
- 會議頁播放條那一列（`DetailView`）：`pending` 是「正在從雲端下載錄音…」，那一輪沒同步成功時換成「要連上網路才能下載錄音」、只有這場失敗時換成「錄音下載失敗」＋「再試一次」（`CloudRecordsUi.AudioProblem`；`RetrySkipped`；一場失敗、按了「再試一次」馬上發 `StateChanged`，一輪結束時階段、沒辦法同步的場數跟上次通知畫面時不一樣也發：`CloudRecords.NotifyIfChanged`，原本離線失敗不會通知畫面）；`offloaded` 是雲朵（`E753`）＋「錄音在雲端，這台電腦沒有留」＋「下載」（`DownloadCloudAudio`）；這個帳號沒登入、雲端紀錄關著時只寫「錄音在雲端，登入同一個帳號、打開同步才能下載」。說明的字限寬 520 換行（英文比較長）。
- 要用到錄音的動作同 Mac 的 `cloudAudioProblem`（`CloudAudioProblem`：先開始下載、說明「錄音在雲端，正在下載，好了再試一次」，這次不做）：`RequestEditMeeting`、`ApplyMeetingEdit`（合併進來的那場）、`Retranscribe`、`RediarizeProblem`、轉錄失敗的「重試」（`Retry`，工作是 transcribe、compress、rediarize 時）和「改在這台電腦轉錄」（`RetryLocally`）；`CloudRecords.Exclude`（不再同步這場）改成先下載、不刪雲端。
- 編輯畫面選要合併的那場時就擋（`MeetingEditView.Merge`，不等套用：套用時才擋的話編輯畫面已經關了，做的都白做）。主視窗的提示條在編輯畫面底下看不到，用對話框（`Dialogs.Alert`，標題「合併另一場會議」；選會議的對話框已經關了，同時只有一個 `ContentDialog`）。控制通道的 `editorstate merge=` 走同一條。
- 匯出視窗：沒有「錄音」那一項，下面一列「這場的錄音在雲端，下載回來才能匯出錄音」＋「下載」；下載回來（`AudioReplaced`）這一列收掉，「錄音」馬上插進選項原本的位置（`Dialogs.Export` 的 `AudioArrived`；選好的項目、格式不動，選單正開著也一樣；這個下拉選單不用 `Ui.Combo`：它記著一開始的選項，多了一項之後選最後的「整場會議」會超出範圍）。分享視窗（`ShareDialog`，還沒分享的那一頁）：「錄音」是灰的，底下一列「這場的錄音在雲端，下載回來才能一起分享錄音」＋「下載」，下載回來重畫、「錄音」可以選。
  - 兩個視窗的這一列共用 `CloudRecordsUi.AudioRow`（說明＋按鈕用 `BannerPanel`；下載中的那一列最低 32，跟有按鈕時一樣高，按下去視窗不會跳）。按了換成「正在從雲端下載錄音…」；沒下載成是原因＋「再試一次」（`AudioProblem`，字同會議頁）。接 `CloudRecords.StateChanged`，`AudioState` 變了才重畫（同步中一直在發）。這個帳號沒登入、雲端紀錄關著時只寫說明。原本匯出視窗按了「下載」只停用按鈕，下載好也要關掉重開才能選。
- 帳號頁雲端紀錄那一段（`CloudRecordsUi.AddLocalAudio`，雲端紀錄打開時）：開關一列、天數一列（`ComboBox`；開關、天數就地變，不整頁重畫，整頁重畫會捲回頂端）、有只在雲端的錄音時一列（場數、照長度和聲道估的大小、「全部下載」）、說明（公司有規定錄音保留天數才加那一句）。「刪除雲端上的紀錄…」的確認加「這台電腦有 N 場的錄音只在雲端…」和「其他電腦只留在雲端的錄音也會一起刪除。」（英文兩句中間加空格）。
- `audio_used_at`：`Player.Played`（`Toggle`、`Seek(play: true)` 開始播時）→ `TouchAudio`（一天最多寫一次）；`CloudRecords.DownloadAudio` 下載完一定寫（Windows 的下載不走 `SetCloudAudioFile`，那一個也照 Mac 寫）。
- 控制通道（名稱同 Mac）：`localaudio <天數>`（寫進這次 `SHIYIN_HOME` 的 settings.json）、`offloadnow [往後幾天]`（直接回 `removed`）、`requestaudio <會議 id>`；`cloud state` 每場多 `audioUsedAt`。
- 控制通道（名稱同 Mac 的 `sharedfolder`，直接回 JSON，要等伺服器的等做完才回）：`state`、`sync`、`ui|share|add|remove|stop|leave|stopui|leaveui <資料夾> …`、`move <會議 id> <資料夾>`、`rawput <雲端 id> <共用資料夾 id>`、`rawpatch <共用資料夾 id> <名稱>`（結果帶 `signedIn`，看 403 不登出）。
- 驗證：同 M§126.4、§127（虛擬機當 B；假雲端 `--records` 接 `--set cloudServerURL=`）。`dotnet test`：`LocalAudioTests`（移走的條件、不標成要上傳、改回等著下載、一天寫一次，同 Mac 的四個）、`EnterpriseTests.OffloadedRecordingStaysInTheCloudAndComesBack`（接假伺服器：移走、改了只傳文字、不再同步這場和重新轉錄先下載、下載回來不重傳也不馬上又移走、連不上再試一次、關掉雲端紀錄只說明）；`SharedFoldersTests`（同 Mac 的：解析、unknown_member、403 的種類、套用的規則、同名不合併、共用時重推、名稱）、`EnterpriseTests.SharedFolderBetweenTwoColleagues`（兩個人各自的拾音接多帳號的假伺服器 `SharedFolderServer`：共用、unknown_member、成員拉到資料夾而且同名不合併、放進去帶 `sharedFolder`、同事放的場數、not_owner 和 not_member 不登出、改名跟著改、拿清單之後才被移除時 403 這場留著再一輪變回一般的、又被加回來重推、離開、停止共用）。

### 11.76 子資料夾（R153，M§128、D246）

- 資料：`MigrationSql.V29` 跟 M§128.1 一字不差（含接著舊表下一號的兩行 `sqlite_sequence`；Windows 的 migration 本來就先 `PRAGMA foreign_keys = OFF`、跑完 `foreign_key_check`）。`Folder` 多 `ParentId`。層次的規則在 `Shiyin.Core/Model/FolderTree.cs`（同 Mac 的 `FolderTree`，純函式，資料庫、畫面、測試共用）：`Path`／`PathText`（「A / B / C」）、`Depth`、`Height`、`Descendants`、`WithDescendants`、`Ordered`（照路徑：父在子前面、同一層照名稱）、`ComparePaths`（一層一層照名稱比，前面一樣時短的在前）、`CreateProblem`、`MoveProblem`、`CanShare`、`Find`（先比名稱、同名的都算，沒有再照完整路徑比，「/」前後的空白可有可無；同 Mac 的 `MCPTools.folderScope`）。上層不在、繞成圈的當第一層。不行的原因是 `FolderProblem`，資料庫擋下來丟 `FolderException`；說明的字同 Mac 的 `FolderError`（`AppController.FolderProblemText`）。
- `AppDatabase.Folders.cs`（原本在 `AppDatabase.Meetings.cs` 的資料夾方法搬過來，同 Mac 的 `AppDatabase+Folders`）：`CreateFolder(name, parent)`（同一層同名就用那個）、`EnsureFolderPath`（封包）、`FolderPath`、`FolderPathText`、`FolderDescendants`、`FolderDepth`、`FolderHeight`、`RenameFolder`（同一層撞名才合併，任一個有子資料夾丟 `HasSubfolders`）、`MoveFolder`、`DeleteFolder`（自己和子孫一起刪、所有層的會議移出，回傳刪掉的 id）、`LoadFolderTree`。共用資料夾的名稱只看第一層（`SharedFolderName`、`CreateOwnFolder`），GET shared 套用時這台剛好是子資料夾的移到第一層。自動加入照 `ComparePaths`（`AutoFile`）；MCP 的資料夾參數照 `Find`、含子孫（`MeetingsForAi`）。
- 操作（`AppController.Folders.cs`）：`CreateFolder(name, parent)`（建子資料夾時展開上層和上面每一層，提示「已建立資料夾「完整路徑」」）、`MoveFolder(id, parent)`（不行時提示原因、回傳原因；移進去後展開新的上層）、`DeleteFolder`（每個刪掉的資料夾的側欄鍵都拿掉）、`CanShareFolder`。移會議、自動加入、建議放進資料夾的說明寫完整路徑。`ShareFolder` 擋子資料夾、有子資料夾的，`SharedFolderDialog.Show` 先擋（提示「子資料夾、有子資料夾的資料夾不能共用」）。
- 看資料夾含子孫：`MeetingList.Filtered(…, folders)`、`AskService.Blocks` 的「目前的資料夾」；依資料夾分組 `MeetingList.Groups(…, folders)` 組名是完整路徑、照 `PathComparer`；`SidebarCollapse.ExpandToShow(…, folders)` 帶你去子資料夾裡的會議時上面每一層都展開；`Organizing.Folders` 照路徑排。列表標題（只看這個資料夾時）、會議頁日期那一列的資料夾、合併時選會議的那一列、自動加入條件的視窗標題寫完整路徑；選單、側欄、改名的彈窗、刪除的確認照舊只寫名稱。
- 側欄（`MainWindow.Sidebar.cs`）：照 `SidebarDrag.Tree`（每個資料夾底下接子資料夾；同一層照 `sidebarOrder`、沒排過的照名稱）一層一層加，第 n 層的列內容左邊多 16×n（`LevelIndent`，插入線也從縮排的地方開始），展開的會議、「顯示全部」「沒有會議」跟著所在那一層縮排。展開時先列子資料夾、再列直接在這一層的最近 5 場；有子資料夾時不寫「沒有會議」；「顯示全部 N 場」照這個資料夾連子資料夾的場數（`FolderTree.WithDescendants`，同 M§128.3）：比列出來的多就出現，這一層不到 5 場、會議大多在子資料夾時也有入口。UI Automation 的 `Level` 是第幾層（從 1）。`SidebarKeys` 是整個側欄的順序（每一層混在一個清單，各層照各自的先後）；Alt+↑／↓ 只在同一層裡排（`SidebarDrag.MoveBy(…, siblings)`）。
- 資料夾的選單（`FillFolderMenu`，順序同 Mac）：重新命名…、新增子資料夾…（第三層沒有）、移到… ›、共用…、自動加入的條件…、刪除；共用資料夾沒有新增子資料夾、移到…。「移到…」：「第一層」、分隔線、資料夾照路徑縮排，自己、子孫、共用資料夾、第三層不列，現在的位置打勾停用，放完超過三層、那一層有同名的停用。子資料夾、有子資料夾的「共用…」停用。新增子資料夾用重新命名的對話框（`RenameTarget.NewFolder([], parent)`，`Key` 是 `newSubfolder(3)`，同 Mac）：標題「新增子資料夾」、說明「放在「X」裡」，同一層撞名「已經有「Y」。」、不能建。改名撞到同一層有子資料夾的：「已經有「X」。有子資料夾的資料夾不能合併，換一個名字。」、不能存。
- 會議的「移到資料夾」：照路徑列出所有資料夾、子資料夾縮排，都在的那個資料夾打勾停用（同 Mac），無障礙名稱是完整路徑。
- 拖曳（`MainWindow.Drag.cs`）：資料夾拖到另一個資料夾那一列，上下四分之一是排序（`Before`／`After`，目標是那一列的那一層；不同層時先 `MoveFolder` 到那一層再排）、中間一半是放進去（`Into`；第三層、共用資料夾的列只有排序）。判斷同 Mac 的 `canDropSidebarItem`（`FolderDrop`、`CanDropFolder`，放下去是 `DropFolder`，DEBUG 的 `folderdrop` 走同一條）。不能放的不亮、`AcceptedOperation` 是 None、拖曳的說明寫原因；拖到自己的上層中間不做事；換一層時說明「移到「X」」「移到第一層」。
- 刪除的確認：有子資料夾時加「裡面的 N 個子資料夾也會刪掉。」（英文後面空一格，接下一句），會議數算所有層的；正在看被刪的那一個或它的子孫時回到所有會議。
- 同步（`CloudRecords`，同 Mac 的 `cloudFolderList(synced:)`、`applyCloudFolders`）：`FolderInfo` 多 `Parent`（沒有欄位是 null、第一層 `""`），`Canonical` 有值才寫 `parent`。推：先給每個資料夾雲端 id，再寫上層的雲端 id；`order` 照上一次同步的清單，新的接在後面照 id（拉的時候上層先建，每台的 id 順序不同，照 id 排會兩台一直互相推）。拉：照清單的層次先建上層（新的建在對的上層，第一層照舊 `CreateOwnFolder`；上層建不了子資料夾時放第一層）→ 有 `parent` 的、跟本機不同時移過去（`MoveProblem` 不允許時不動）→ 改名（照那一層合併；`HasSubfolders` 時留著原本的名字）→ 別台刪的上層，直接的子資料夾還在清單裡的先移上一層（不行就第一層）再刪。資料夾有變就 `CloudChanged`（畫面重讀）。沒有 `parent` 的（舊版推的）只照名字；這台的 `Canonical` 跟拉到的不同，下一輪推回有 `parent` 的清單。
- 封包：`PackageJson.MeetingInfo.FolderPath`（在資料夾時寫 `folderPath`，同 Mac）、`ExportBundle.FolderPath`；匯入 `MeetingPackage.PackageFolder`：有 `folderPath` 照路徑（`EnsureFolderPath`，名字去掉前後空白，超過三層的放第三層），只有 `folder` 的放第一層的同名資料夾；同名的是共用資料夾時不放進去（`AppDatabase.OwnFolderId`，同 Mac 的 `ownFolderId`）。MCP 的 `list_meetings` 寫完整路徑，`folder` 參數的說明同 Mac。
- 跟 Mac 不同、Windows 自己定的：
  - 第三條路是鍵盤（沒有選單列）：資料夾那一列 Ctrl+Shift+N 新增子資料夾（Windows 新資料夾的慣用鍵，選單右邊寫這個提示）、Alt+← 移到上一層、Alt+→ 移進上面那個同一層的資料夾；說明寫在那一列的 `HelpText`。
  - 選單的縮排用外距（`IndentMenuItem`：`Margin` 左邊 4＋16×層）：`MenuFlyoutItem` 的範本用滑鼠打開時換成窄的內距（NarrowPadding 的 VisualState 直接設 LayoutRoot 的 Padding），本機的 `Padding`、覆寫內距的資源都蓋不過（2026-12-05 虛擬機），整項（圖示、字、滑過的底）一起往右。
  - 停用的選單項目沒有工具提示：「移到…」裡不能放的、子資料夾的「共用…」把原因寫在右邊（`KeyboardAcceleratorTextOverride`），也放無障礙的 `HelpText`。
  - 移動、建立不行時是底部的提示（`Notice`），不跳「出了一點問題」的對話框。
- 控制通道（名稱同 Mac 的 M§128.5；Mac 寫到檔案的這裡直接回 JSON）：`foldernew <名稱> [上層 id]`（回 `folderId`）、`foldermove <id> <上層 id|top>`（不行時 `error` 是原因）、`folderdrop <id> <目標 id> <into|before|after>`（不能放回 `{"error":"refused"}`、log「folderdrop: refused」）、`folderstate`（`folders` 每個的 id、名稱、上層、路徑、層、高度、共用、雲端 id、場數、含子資料夾的場數、展開了沒、能不能新增子資料夾、能不能共用、`menu`；`sidebar` 看得到的行；`sidebarOrder`、`selection`、`meetingMenu`、`grouping`、`groups`、`folderFilter`、`folderFilterPath`、`filtered`、`meetings`、`rename`、`confirmation`、`noticeMessage`；選單的寫法同 Mac 的 `debugTitles`：全形空白縮排、「（✓）」「（停用）」「（紅）」、右邊的字「（…）」、子選單「移到… ▸ 項目」）、`folderfilter <資料夾|->`、`renameui subfolder <上層 id>`；收資料夾名稱的指令（`renameui folder`、`folderdeleteui`、`sharedfolder …`…）也收 `#<id>` 和完整路徑；`state` 的 `folders` 多 `parent`、`path`。
- 測試：`SubfolderTests`（migration v29：id、會議、條件照舊、刪掉的最大號不再用、同一層重名資料庫擋、不同層可以；建立和三層；移動的各種不行；刪除連子孫；改名合併的限制和對話框的撞名；看資料夾含子孫、提問的範圍、分組的路徑；自動加入照路徑；封包路徑來回、超過三層、舊封包、共用資料夾底下；MCP 的路徑；側欄的順序、Alt+↑／↓ 只在同一層、帶你去會議時每一層展開）、`EnterpriseTests.Subfolders`（`AppController` 的提示、側欄鍵、共用和改名的限制；兩台接假伺服器同步層次：來回、移動、舊版的清單不弄平還改名、`""` 回第一層、指到不在清單的 id 當第一層、這一輪才有的上層和子資料夾、舊版刪掉上層時子資料夾移出來、兩台 id 順序不同時同步幾輪版本不再變）。
- 驗證（2026-12-05 虛擬機）：`foldernew` 建三層（第四層、同一層同名建不出來，不同上層的「2026-12」可以），會議放進各層；側欄展開、縮排；第三層的選單沒有「新增子資料夾…」；「移到…」子選單（縮排、現在的位置打勾停用、超過三層的停用寫原因），選「第一層」移過去；真的滑鼠把資料夾拖進另一個（`uia.sh drag`），拖到自己的子資料夾上不亮、寫原因；Alt+← 移到上一層、Alt+→ 超過三層時提示、Ctrl+Shift+N 打開新增子資料夾（撞名說明、按「建立」）；改名撞到有子資料夾的不能存；刪除的確認（6 個子資料夾、11 場）、真的刪掉後子孫、會議、側欄的鍵都清掉；會議的「移到資料夾」（縮排、移到第三層、提示寫完整路徑）；依資料夾分組的組名；只看資料夾含子資料夾、標題寫完整路徑；`folderdrop` 可以和不行的放法；對比主題（夜空）、英文。拖曳停著的時候 UI Automation 的滑鼠不一定再送 DragOver（`uia.sh drag` 停留時只左右動 1 像素），截圖看到的可能是前一個位置的樣子，放開時照放開的位置算。
### 11.77 錄音中提問（R154，M§129、D247）

- **Core**（跟 Mac 一字不差，標準答案 `prompts/<語言>/ask-live-system.txt`、`ask-live-prompt.txt`、`util/live-ask-lines.json`，`PromptTests.LiveAskPrompts`、`LiveAskLines`）：`AskPrompt.LiveScope`（`"live"`）、`LiveSystem(l, documents)`（同 Mac 的 `liveSystem`：單場的規則 2～6 原樣、開頭和規則 1 改成「到目前為止」、加規則 7；有參考文件時文件那一條接在後面）、`LiveLines`（`[時間] 內容`，沒有說話者；前後空白去掉、空的句子不送）、`LivePrompt(meeting, lines, bookmarks, history, question, today, documents)`（筆記讀會議存好的 `UserNotes`；順序同 M§129.2）、`LiveLineIndex`（同 Mac 的 `LiveAsk.line`：畫面上的整數秒剛好是它的那一句優先，再來是落在 start～end，都沒有就最接近的）。Windows 不錄會議中的畫面（§11.42 還沒做，單場的提問也沒帶），所以沒有畫面那一段；標準答案裡 `-documents-screens` 的那幾份不比，只有文件的（`-documents`）有的話才比。做畫面時跟 `MeetingSystem` 一起加。
- **Services**：`AskService.AskLive(id, question, liveLines, cancel)`：逐字稿用送出時 `Recorder.LiveLines` 的那一份（已定稿的句子；還在變的 `VolatileText` 不送，`LiveTranscript`）、會議存好的我的筆記、標記重點、參考文件、這場錄音中最近 3 組問答；格式、解析、`Validate` 同單場；存進 `questions`（`scope = "live"`，`QuestionRecord.IsLive`），不改資料表。`LiveUnavailableReason(即時逐字稿開著沒, 有沒有句子, 整理工具的原因)` 同 Mac：即時逐字稿關著而且沒有句子 → 整理工具 → 還沒有定稿的句子。`Recorder.HasLiveLines`（同 Mac 的 `hasLiveLines`：有沒有定稿的句子，不複製整份）。同時只問一題：`AskService.Busy`（單場、所有會議、錄音中正在問）、`LiveBusy`（錄音中正在問）；錄音中正在問時會議頁、問所有會議的提問不送，會議頁、問所有會議正在問時錄音中也不送（同 Mac 的 `asking` 只有一個；會議頁和問所有會議之間照舊各自一題，Windows 原本就是這樣）。
- **錄音畫面**（`RecordingPanel`）：右欄的「我的筆記」標題換成 `SelectorBar`（「我的筆記」「提問」，`Ui.QuietTabs`，同會議頁的分頁；字用原本標題的字型、16），切換只換右欄的內容（兩塊都建好，切 `Visibility`）；換一場錄音回到「我的筆記」。切到提問時筆記先存（同 Mac 筆記的編輯器收起時存檔），送出時也先存。
- **提問那頁**（`Views/LiveAsk.cs` 的 `LiveAskPanel`，同 Mac 的 `LiveAskPanel`）：這場錄音中問的問答（`AskTab.QuestionCard`，新的在下面，問題下面、結論上面一行灰字「根據即時逐字稿：錯字還沒校正、還沒分說話者」），還沒有問答時一段說明（同 Mac 的字）；回答中一列「正在用 X 回答…」＋「取消」；最下面不能問的原因（整理工具的問題琥珀色加警示圖示，其他灰字）、輸入框（提示字「問到目前為止的內容」）＋「提問」。有問答時「⋯」（只有圖示，清除問答紀錄）放在右欄分頁那一列的右邊（Mac 放在「提問」旁邊）：右欄只有 300 寬，輸入框旁邊再放「⋯」時提示字會折成兩行（2026-12-05 虛擬機）；切到我的筆記時收起。不能問時輸入框和按鈕停用；回答中只停用按鈕（可以先打下一題）。輸入框、按鈕一直用同一個、不換位置；換了深淺色、對比主題（`Ui.ThemeKey` 變了）時先清掉上一個主題的覆寫再重新給顏色、問答重建（不然對比主題時照樣是淺色、深色的框和底，2026-12-05 虛擬機）。多了一題時那一題的開頭捲到上面，回答中捲到最下面。錄音中換了主題時已經出現的即時逐字稿也重建（時間點的灰字是建的時候給的顏色，淺色換深色後看不見）。
- **右欄的寬度、輸入框**（R154.7、R154.8，同 M§129.1）：`RecordingSideWidth`（Core，數字同 Mac，`RecordingSideWidthTests` 同 Mac 的例子）；右欄 `notesPanel.Width` 照設定 `recordingSideWidth`（DIP），`body.SizeChanged` 時重新算（不改存的值）。右欄左邊一條 1 的線（Windows 原本沒有直的分隔線，`Ui.Divider`）和疊在上面 8 寬的拖曳區 `ColumnResizeHandle`（`ProtectedCursor` 左右箭頭；往左多 2，不擋到即時逐字稿的捲軸）：按下 `CapturePointer`、移動超過 4 才算拖（同 Mac 的 3 點；只是點一下不存，大螢幕存的寬度不會被筆電上夾過的值蓋掉）、拖的期間只改畫面、放開才存；錄音畫面量不到寬度（還沒排版、已經換掉）時存的值只夾最窄；雙擊切換（搶了指標之後 `DoubleTapped` 不會來，`IsSecondPress` 自己看兩下的間隔：`GetDoubleClickTime`、位置差 4 以內，拖動過的不算，2026-12-23 虛擬機）。分頁那一列右邊「⋯」旁邊一顆「加寬右欄／還原寬度」（`\uE740`／`\uE73F`，`Ui.Borderless`；放不寬時停用）。輸入框 `AskComposer`（錄音中、會議頁、問所有會議共用）：`Sheet.Field` 的框、右邊留 40 的內距，送出是疊在右下角 26 的圓形 ↑（`Sheet.Pill` 主要的顏色，`\uE74A`），錄音中兩行起、最多 8 行；`AskComposer.Bind` 讓空的時候也停用（同一個輸入框只掛一次 `TextChanged`，會議頁的輸入列重建時換新的送出）。控制通道 `recordingside standard|wide|<DIP>`，`state` 的 `recorder.sideWidth`、`columnsWidth`。
- **效能**（M§25）：問答的清單只在換一場錄音、送出、回答回來、取消、清除時重建；錄音畫面每次更新只在這一頁開著時看 `LiveLines` 有沒有句子變了（第一句定稿時才重新看能不能問）。整理工具的原因在切到這一頁、主視窗重讀時才問。
- **狀態**（`LiveAsk`，`DetailView` 建一份，錄音畫面和會議頁的 `AskTab` 共用）：正在問的那場（`MeetingId`）、取消（`CancellationToken`）；送出、回來、取消時發 `Changed`（UI 執行緒），回來時主視窗 `Refresh`。停止錄音之後才回來的那一題在會議頁的「提問」分頁顯示「正在用 X 回答…」和「取消」，回來就出現在清單。
- **出處**：錄音中點了（時間點、①）`RecordingPanel.Jump`（同 Mac 的 `jumpLive`）：`LiveLineIndex` 找到那一句，捲到中間、停止跟著最新（「回到最新」出現；捲到最下面時跟原本一樣又跟著最新），那一句亮 3 秒（琥珀色 18% 的底，往外多 4、不改排版；對比主題是一圈文字顏色的細框）。滑過說明照一般的提問（「從 12:30 開始播放」，同 Mac 用同一個 `QuestionView`）。錄完之後（會議頁）照一般的提問跳播放，結論上方灰字「錄音中問的」。
- **控制通道**（名稱同 Mac）：`liveask <問題>`（等於按送出；Windows 不能問時回 `error` 和原因）、`livejump <時間>`、`recordingtab notes|ask`、`cancelask`（Windows 只取消錄音中的提問：控制通道沒有其他的提問）。`state` 的 `recorder` 加 `sideTab`、`liveQuestions`（`count`、`status`：none／answering／answered、`last`：`question`、`found`、`answer`、`citations`）、`liveJump`（最後一次捲到的那一句的開始秒數，沒有是 -1）、`liveAskReason`（可以問是空字串），同 Mac；Windows 多 `followLatest`（即時逐字稿有沒有跟著最新）。另外 `questions <會議 id|all>`（同 Mac 的 `questions`，Windows 直接回 JSON：題目、`scope`、回答）。
- **驗證**：`dotnet test`：`LiveAskTests`（同 Mac 的：即時逐字稿的格式和空白、不能問的三種原因和順序、出處對到哪一句、scope live 的存取、system 的規則編號）、`PromptTests.LiveAskPrompts`、`LiveAskLines`（標準答案，五種語言）、`AppTests.AskLiveUsesTheLiveTranscriptAndSavesLiveScope`（接假的 Anthropic：送出的 system 和內容、存成 live、出處照單場的規則丟掉、錄完追問的之前的問答包含錄音中問的）、`RecorderTests.LiveAskSendsOnlyFinishedLines`（模擬錄音：還在變的那一句不送、`HasLiveLines`）。虛擬機：`record-sim` 錄音中（即時逐字稿開著）接 `fake-llm-server.py`（經反向通道）送出 → 假伺服器收到的提示詞有即時逐字稿、筆記、標記重點；回答的說明那一行、`livejump` 捲過去、取消；即時逐字稿關著、還沒說話、整理工具沒設定的說明；停止後「提問」分頁有「錄音中問的」、再追問一次；淺色、深色、對比主題、英文截圖。

### 11.78 從網址匯入影片、音檔（R156，M§131、D248）

- **Core**（跟 Mac 同樣的例子，單元測試對照）：`MediaLink.Parse`、`MediaTool.Explain`、進度行、`SHA2-256SUMS`、`-J` 的 JSON。migration `MigrationSql.V30` 跟 Mac 一字不差（`meetings.source_url`）。
- **yt-dlp**：`%LOCALAPPDATA%\Shiyin\tools\yt-dlp.exe`（`SHIYIN_HOME\tools`），x64 下載 `yt-dlp.exe`、ARM64 下載 `yt-dlp_arm64.exe`（`RuntimeInformation.ProcessArchitecture`）；版本、更新、比對同 Mac。`ProcessStartInfo.ArgumentList`、`CreateNoWindow`、標準輸出用 UTF-8 讀（`StandardOutputEncoding`；yt-dlp 在 Windows 預設照主控台的字碼頁，加 `--encoding utf-8`）。
- **同意**：`settings.json` 的 `mediaImportConsent`、`mediaImportConsentAt`；「從網址匯入」對話框（`Dialogs.ImportLink`）的狀態區換成說明＋`CheckBox`，主要按鈕「同意並繼續」（同一個 `ContentDialog`，不另開，WinUI 同時只能一個）。設定「一般」的「從網址匯入」、「模型與空間」的 yt-dlp 列同 Mac。
- **工作**：`JobKind.Download`、`JobLane.Download`；`JobRunner.Download` 同 Mac（下載完用解碼器確認讀得了再收）。側欄、會議頁的「下載中」「重新下載」同 Mac。`FileDownload` 30 秒沒收到資料就算中斷（同 `ModelStore`；`ResponseHeadersRead` 時 `HttpClient.Timeout` 管不到內容）。撤回同意後的「重新下載」：`AppController.DownloadNeedsConsent` 事件，主視窗打開「從網址匯入」帶著這場會議。設定頁的 yt-dlp 版本記在記憶體（`MediaTool.InstalledVersion`，模型下載時設定頁每 0.25 秒重畫）。
- **放到介面上**（R156.12、M§131.8、D249）：
  - 側欄下面的「匯入」：字和箭頭合成一個 `HyperlinkButton`（`匯入 ⌄`），點了開 `MenuFlyout`：「匯入錄音或檔案…」（Ctrl+O）、「從網址匯入…」（Ctrl+Shift+O，`KeyboardAcceleratorTextOverride` 顯示快捷鍵）。`MenuFlyoutItem` 畫不了第二行，「影片、音檔、分享連結」放在滑過的說明（`ToolTip`）。
  - 空白頁同 Mac：還沒有會議時三顆按鈕＋「看使用說明」連結字；沒選時的說明。
  - 拖網址：主視窗的 `DragOver` 也收 `StandardDataFormats.WebLink`、`Text`（Edge 拖連結、網址列給的是這兩種）；`Drop` 先看 `WebLink`（瀏覽器拖連結時常常多附一個 .url 捷徑檔，Chromium 的虛擬檔案；是 http、https 的網址連結就當網址，`file://` 這類的照舊看檔案），再來是檔案（照舊匯入），最後是 `Text` 裡的第一個 `http`、`https` 網址（`MediaLink.DroppedUrl`，純函式、有測試）→ `ShowLinkImport(網址)`。
  - 會議頁頂部的來源：日期、長度那一列後面一個 `HyperlinkButton`（連結圖示＋網站名稱，灰字），點了用瀏覽器打開，`ToolTip` 是完整網址。
  - 系統匣的選單本來就列所有線（`JobLane.Download` 的 stage 是「下載」），不用改。
  - 使用說明（`OtherWindows` 的使用說明）同 Mac 那一句，快捷鍵寫 Ctrl+Shift+O。
  - 驗證：`dotnet test`（`DroppedUrl`）；虛擬機：點「匯入」出選單、各項點過，空白頁、會議頁的來源截圖，`shiyinctl dropurl <網址>`（同 Mac 的 DEBUG 指令，走同一個處理）打開對話框、預覽出來。真的拖放（虛擬機沒有瀏覽器）：`scripts/windows/vm/ps/dragsrc.ps1 <網址> [link|link+file]` 在桌面開一個小視窗當拖曳來源（`UniformResourceLocatorW`、文字；`link+file` 另外附 .url 捷徑檔），`uia.sh drag 拾音 '拖曳來源::影片連結' '從左邊選一場會議'`；再從檔案總管拖錄音檔（`'<資料夾>*::<檔名>*'`）確認檔案照舊匯入。
- **驗證**：`dotnet test`（`MediaImportTests`）；虛擬機：同意 → 下載 yt-dlp（ARM64）→ 預覽 → 匯入 → 下載中 → 轉錄完成，取消、重開 app 重新下載；直接連結用 Mac 的 `python3 -m http.server` 經反向通道。

### 11.79 模型的下載來源（R157，M§132、D250）

- 設定 `modelDownloadSource`（`settings.json`，同 Mac）；`ModelSource`（`Shiyin.Services`）：`Parse(value)`、`Url(official, source)`（來源當參數傳：測試平行跑，不讀全域的設定）、`Mirrored(url)`、`IsConnectivityError(Exception)`、`SuggestsMirror(…)`，規則同 M§132.1，Mac 的單元測試和這邊的測試用同樣的例子。`ModelStore.Source` 由 App 接到設定，每個檔案送出要求前讀一次。
- `ModelStore` 送出要求前把 `ModelFile.Url` 換成 `ModelSource.Url(...)`（`DebugUrls` 優先）；目錄（`ModelFile.Url`）不改，`ModelCatalogTests` 照舊跟 Mac 的官方網址比。從 GitHub 下載的（Silero VAD、顯示卡加速的壓縮檔、llama-server）不是 Hugging Face 的網址，不換。
- 每個檔案本來就有內建的 SHA-256（說話者辨識的 sherpa-onnx 模型也是），驗證照舊；Windows 沒有 Mac 的 FluidAudio 那一段。
- 換來源（`SourceChanged()`）：下載中的取消再用新的來源開始；失敗的重新開始；暫停的維持暫停；`.part` 留著，用 Range 接著下載（同一個 commit 的同一個檔）。還沒下載好的檔案都在 GitHub 上的模型（顯示卡加速這類）沒有「新的來源」，失敗的也不自動重新下載（幾百 MB，不是使用者要的）。多檔案的模型換來源時剛好在驗證的那個檔照舊驗證，後面的檔案送出要求時讀到新的來源。
- 取消（暫停、刪除、換來源）之後才冒出來的錯誤一律不改狀態：原本只忽略取消類的例外，取消後才出的網路錯誤會把狀態蓋成失敗、拿掉下一次下載的 token；換來源是先取消再馬上開始，比較容易碰到。
- `ConnectivityFailed`：`HttpRequestException.HttpRequestError` 是 `NameResolutionError`、`ConnectionError`、`SecureConnectionError`，或不是使用者取消的 `TaskCanceledException`（逾時）。讀資料 30 秒沒動靜的逾時原本丟 `IOException`，改成跟 HttpClient 的逾時一樣（`TaskCanceledException` 帶 `TimeoutException`），也算連不上；畫面上的訊息照舊「下載中斷：連線逾時…」。
- 介面：設定「模型與空間」的模型清單最下面「下載來源」ComboBox 和說明、提示（兩行：標題、小字）和「改用 hf-mirror.com」按鈕，文字同 Mac（M§132.4）；系統地區用 `RegionInfo.CurrentRegion.TwoLetterISORegionName == "CN"`（Windows「國家或地區」的設定，app 啟動時讀一次）。設定頁搜尋的「模型與空間」加「下載來源」、Hugging Face、hf-mirror（Mac 同）。DEBUG 的 `state` 有 `modelDownloadSource`、`modelConnectivityFailed`。
- 驗證：`dotnet test`；虛擬機（使用者沒在錄音時）用 `--set modelDownloadSource=hf-mirror` 下載語言偵測模型，截圖設定頁的選單和提示。

### 11.80 讓 AI 工具修改、刪除會議（R158，M§133、D251）

- 設定 `mcpAccess`（`settings.json`）、`McpAccess` 規則同 M§133.1；`McpTools.Run` 的檢查順序、錯誤文字同 Mac。
- 工具、參數檢查、輸出同 M§133.2，標準答案 `mcp/calls.json` 比對（`McpTests.ToolsMatchMac`）。寫入用 `Shiyin.Data` 的 `SetTrashed`、`SaveNotes`、`UpdateInfo`、`SetFolder`、`Replace`、`HasActiveJobs`；說話者改名同 Mac 抽成 `AppDatabase.RenameSpeakerEverywhere`（`RenameSpeaker`、`LearnVoiceprint`、`ClearSpeakerSuggestion`、`ReplaceSpeakerNameInNotes`），`AppController.RenameSpeaker` 也改用它。
- 資料庫：`AppDatabase.OpenWritable(path)`：同 `OpenReadOnly` 的 migration 檢查，用 `SqliteOpenMode.ReadWrite`。
- 通知：寫入後 `EventWaitHandle.TryOpenExisting(@"Local\Shiyin.Changed.<代號>")` → `Set()`；app 啟動時建立同名的 `EventWaitHandle`（AutoReset），背景執行緒等，收到就回 UI 執行緒 `ExternalChange()`（重新載入、正在看的會議進垃圾桶時取消選取、停止播放；`Changed` 事件讓雲端紀錄排同步）。代號：`SHIYIN_HOME` 完整路徑（`Path.GetFullPath`）的 SHA-256 前 12 個十六進位小寫，同 Mac。
- 設定頁「AI 工具」：開關下面「AI 工具可以做的事」三個 RadioButtons 和說明，文字同 M§133.5；使用說明同。
- 套件身分的保護（Windows 才有）：Claude Desktop 的 Windows 版是 MSIX 套件，它叫起來的子程序帶著套件身分，寫 AppData 時新建的檔案會被導到 `AppData\Local\Packages\<套件>\LocalCache`。拾音沒開時資料庫旁邊沒有 `-wal`、`-shm`，MCP 寫入時建的這兩個檔就會被導走；這時打開拾音會有兩份 WAL，資料庫可能壞掉。所以 `McpTools.Run` 在權限檢查之後、打開資料庫之前問 `GetCurrentPackageFullName`（回 0、122 算有身分，15700 算沒有），有身分時修改、刪除的工具一律回 `isError`：`Shiyin can't change meetings from this AI tool on Windows: it runs as a packaged app, and Windows would keep the changes in a separate copy of Shiyin's files. Ask the user to use Claude Code or another AI tool that isn't a packaged app, or to make the change in Shiyin.` 讀的工具照舊。
- 版本紀錄的原因（「AI 工具修改」「取代…」「說話者改名」）：`shiyin-mcp.exe` 啟動時照 app 同樣的規則（`settings.json` 的 `interfaceLanguage`，沒有就看系統語言）載入翻譯表（`InterfaceLanguages`，AppHost 也改用它；兩份 xcstrings 嵌進 `shiyin-mcp.dll`），英文介面存英文。簡體介面存繁體（顯示時才轉），Mac 存簡體，畫面上一樣。
- 跟 Mac 不同的地方：代號在 `GetFullPath` 之後去掉結尾的分隔字元（同 Mac 的 `standardizedFileURL`）；`RenameSpeakerEverywhere`、`McpTools.Call` 多一個 `voiceprints` 參數（Data 層讀不到設定）；`ExternalChange` 先發 `ExternalChanged` 讓 MainState 取消選取，再 `Changed(null)` 重新載入（Windows 的 `LoadLists` 遇到正在看的那場進垃圾桶時會改選下一場）；讀資料的連線逾時本來就有 `DefaultTimeout = 30`。
- 驗證：`dotnet test`（標準答案、權限、共用資料夾、有工作時、通知代號、套件身分、版本原因的語言）；虛擬機：`shiyin-mcp.exe` 送 JSON-RPC 改紀錄、刪除，開著的拾音畫面更新（截圖）；沒有套件身分時照常寫入。

### 11.81 模型下載時顯示速度（R159，M§134）

- `DownloadRate`（`Shiyin.Services`）同 M§134.1，時間用 `Stopwatch.GetTimestamp`；`ModelStore.Start` 清掉、`Progress` 記一筆，`Speed(model)`。
- 設定頁的模型列、首次設定的轉錄模型：文字同 Mac（「%@・%@」「轉錄模型下載中 %lld%%（%@），下載好之前先用快速辨識轉錄。」），速度是 `DownloadRate.Text`：`Recorder.ByteCount` 加「/s」（0 是「0 bytes/s」）。
- 跟 Mac 不同的地方：Windows 的畫面是進度事件來時才更新，卡住沒有事件時速度不會降，所以有模型在下載、又停在「模型與空間」頁時用 1 秒的 `DispatcherQueueTimer` 看一次。只換那一列的進度條、大小和速度，不整頁重畫（§11.91）；首次設定同樣用計時器更新那一行。
- 驗證：`dotnet test`（同 Mac 的算法測試）；虛擬機下載一個模型看設定頁的速度（截圖）。

### 11.82 介面一致性（R160，M§135、D252）

- R160.1（拾音樣式的彈窗）：Windows 的錯誤、確認本來就是 app 自己的 `ContentDialog`（`Dialogs.cs`），不用改；同時只能開一個 `ContentDialog`（§11 的 WinUI 坑），疊在別的對話框上的錯誤照原本的做法（先收起舊的）。
- 照 Mac 做的：R160.2 說話者的「重新命名…」用詞和同一個對話框（頁首、「+N」、逐字稿點名字都開同一個，有「不是他」「合併到」「復原」）；R160.3 移到垃圾桶不確認；R160.4 刪除我的聲音、自訂範本要確認；R160.5 編輯會議資訊的儲存；R160.7 停用寫原因（`ToolTipService.ToolTip`）；R160.8 用詞；R160.10 空白頁；R160.11 用詞修正的處數（共用 `AppDatabase.CountOccurrences`，Mac、Windows 同一套規則）；R160.12 首次設定的整理工具；R160.14 `AutomationProperties.Name`。
- 看 Windows 實際有沒有同樣問題再改的：R160.6（選取、焦點的顏色）、R160.9（搜尋結果的點擊、選取）、R160.13（播放中重畫）。沒有就在提交說明寫查過了。
- 做法：
  - 重新命名說話者是 `Dialogs.RenameSpeaker`（`RenameDialog.cs`，取代 `DetailView` 的 `SpeakerRenameFlyout` 和 `TranscriptTab` 的 `RenameFlyout`）；「儲存」能不能按、說明行是 `Renaming.CanSaveSpeaker`、`SpeakerHint`（純函式、有測試）。名字欄是人物 typeahead（同 Mac，R160.2）：來源只有 `PeopleOverview`；聚焦列出全部、打字後 `Renaming.SpeakerPeopleSuggestions` 過濾排序；列是小頭像加名字；點選填入 canonical 名字、不儲存；↑↓ 亮選、Enter 填入、Esc 只收合列表；大約 6 列高其餘捲動；沒有人物時只有輸入框。按了的動作在對話框關掉後才做。設定「說話者」頁的「重新命名…」用側欄同一個重新命名的對話框（`Dialogs.Rename(owner, state, target)`，開在設定視窗）。
  - 移到垃圾桶：`MainWindow.Trash` 直接 `MoveToTrash`；只選一場而且正在錄音時原因走 `Notice`（底部提示），多選時照舊是錯誤。
  - 停用寫原因：WinUI 停用的元件收不到滑鼠、自己的工具提示不會出現，按鈕包一層透明底的 `Border`、工具提示掛在外層（`Ui.Reasoned`、`Ui.SetReason`），無障礙的 `HelpText` 也是原因；選單項目寫在右邊（`MenuLook.Reason`，同「移到」裡不能放的資料夾）。
  - 用詞修正的處數：`AppDatabase.CountOccurrences`（規則同 `Replace`，不寫入），輸入後 0.2 秒算；說明文字 `AppController.ReplacePreviewText`。提問的例子 `AskSuggestions`（`Asking.cs`）。
  - DEBUG：`renameui speaker <編號>`（目前選的會議）、state 的 `renamingSpeaker`；拿掉 state 的 `confirmDelete`、`deleteTargets` 和 `dialogui trash`（移到垃圾桶不確認了，用 `trashmany`、`sidebarkey delete`）。
- 第二批（M§135.5）：
  - R160.15 查過不用改：Windows 的選單欄位本來就是 `ComboBox`（`Sheet.Combo`，選到的那一項有灰底和字色的指示條），匯出沒有的項目（沒有錄音、沒有紀錄的心智圖）不列、只有一種格式時格式欄位停用；分享的「誰打得開」「有效期限」本來就是「標籤＋下拉」，「改期限」是 `MenuLook` 的選單。
  - R160.16：逐字稿一句的右鍵和滑過時右邊的「⋯」同一份（`TranscriptTab.FillMenu`，`RowMore.Context`／`RowMore.Button`、`Attach`，同紀錄的條目）；正在改的那一句不放「⋯」。
  - R160.17：選到的詞彙群組，籤條旁邊一顆一直看得到的「⋯」（`RowMore.Attach(chip, more, () => true)`），內容同右鍵。
  - R160.18：「建議加入」預設列 5 條（`AppController.GlossarySuggestionPage`），「再看 N 條」／「收起」記在 settings.json 的 `glossarySuggestionsExpanded`（鍵同 Mac）；兩條以上時標題列「全部忽略」（`DismissGlossarySuggestions`，一次寫完）、「全部加入」。
  - R160.19 查過不用改：Windows 的「琥珀色是辨識信心低的段落」本來就自己一行（不擠搜尋列，放不下時省略號），琥珀色的段落有滑鼠提示。
  - R160.20：選到「與我分享」的一場（沒有選會議、沒有多選）時，側欄的 Enter／F2、Delete 不處理（`MainWindow.SharedOnly`），不會落到後面正在看的資料夾。
- 驗證：`dotnet test`；虛擬機截每個改到的對話框、空白頁（淺色、深色），按鈕用 `uia.sh` 按過；移到垃圾桶的各個入口不確認、有提示；停用的按鈕滑過看得到原因。

### 11.83 提問：回答邊產生邊顯示、AI 的建議分開標（R161、R162，M§136、D257、D258）

- **Core**（跟 Mac 一字不差：標準答案 `prompts/<語言>/ask-*`、`schemas/ask-*`、`formats.json`、`util/answer-decode.json`；共用的 `shared/fixtures/ask-stream.json`）：`AskPrompt.Answer` 多 `Suggestions`（舊的沒有是 null）、`Stopped`（只有 true 才寫進 JSON）；`MeetingSchema`、`AllSchema` 多 `suggestions`；`AdviceRules(l, from)` 接在單場（7）、問所有會議（8）、錄音中（8）的規則後面，參考文件那一條照 `NextRuleNumber` 往後排；`Validate` 去掉空的建議；`HistoryText(answer, l)` 多「建議：」那幾行。`Notes/PartialJson.cs`（同 Mac 的 `PartialJSON`：任何地方斷掉都回到目前為止的值，沒結束的物件加 `__partial`）、`AskPrompt.PartialAnswer(json, meetingIds, documentCitations)`。`AskAnswerContent` 多 `Suggestions`、`PlainText`（拷貝回答的純文字，同 Mac）。
- **LLM**：`ILLMBackend.StreamJson(system, prompt, format, onPartial, cancel)`（介面的預設實作直接呼叫 `GenerateJson`）；`LLMClient.StreamJson`。Claude Code（`--output-format stream-json --verbose --include-partial-messages`，`ProcessRunner.Run` 的 `onLine` 一行一行讀 `input_json_delta`，`ClaudeCli.PartialDelta` 同 Mac；使用者在等（`LLMUse.UserWaiting`）時加 `--effort low`，一行 JSON 都沒有就失敗時再試的那一次不帶，`ClaudeCli.Arguments`，同 M§136.2、M§149.2、D259）、Anthropic、OpenAI、OpenAI 相容（`ApiRequest.Stream`：`HttpCompletionOption.ResponseHeadersRead`，200 而且 `text/event-stream` 時一行一行交出 `data:` 後面的字；不是串流時讀完照 `Fetch`）。Codex、Antigravity、Gemini、企業伺服器用預設。`StreamThrottle`（最多每 0.15 秒交一次最新的整段，`Close` 之後不再交；handler 跑完才排下一次，同一時間只有一個、照順序，交的時候又來了新的就跑完再補一次最新的：原本先放掉排程再跑 handler，虛擬機上解析長回答比較慢時兩個 handler 會重疊、舊的蓋掉新的，2026-12-15 code review）。
- **Services**（`Asking.cs`）：`AskRun`（問題、要換掉的 `Replacing`、開始的時間、`Partial` 回呼（背景執行緒）、目前的 `Draft`；送出的會議、參考文件、存成一題的方法由 `AskService` 填）；`AskMeeting`、`AskLive`、`AskAll` 多 `AskRun` 參數（沒給照舊），有 `Replacing` 時 `db.ReplaceQuestion` 換掉那一題（同一個 id），追問的之前的問答只取那一題前面的；`SaveStopped(run)`：`Draft` 有結論、重點或建議時加 `Stopped` 存成一題（問所有會議照舊補關鍵詞、送出的會議、日期），沒有回 null；`Discard(run)`（還沒出字就停止）。回答完存的和停止時存的都經過 `AskRun.Gate`、`Saved`：停止剛好碰上回答完時只存一次（Mac 用 `askRun === context` 判斷，Windows 存檔在背景的工作裡，所以用鎖）。`AppDatabase.ReplaceQuestion`、`DeleteQuestion(id)`、`Question(id)`。`LiveAsk.QuickQuestions`（四個常用的問題，同 Mac）。
- **畫面**（`Views/AskCards.cs`）：
  - `AskTab.AnswerBody(answer, …)` 從 `QuestionCard` 抽出來（結論、重點、AI 的建議、來源、查了什麼），正在回答的卡片也用。「AI 的建議」：小標題（滑過說明同 Mac）、每條前面灰色燈泡（`\uEA80`）、字可以選取、右邊拷貝這一條（`Ui.IconButton`，按了換打勾 1.5 秒）。粗體寫到一半（只有開頭的 `**`）照舊拿掉記號。
  - 底列（`AskCards.Footer`）：停止過的灰字「已停止」、拷貝回答、重新回答（正在回答、整理工具不能用時停用寫原因）、「⋯」（`MenuFlyout`：拷貝回答、拷貝問題、重新回答、分隔線、刪除這一題（紅））；卡片的右鍵（`ContextFlyout`）同一份。最後一題一直顯示，其他的滑過卡片才顯示（透明度 0、`IsHitTestVisible = false`，位置留著）。圖示用 Segoe Fluent 的細線字（拷貝 `\uE8C8`、重新回答 `\uE72C`、⋯ `\uE712`、打勾 `\uE73E`），14 px、次要文字色（`SymbolIcon` 是 20 px，比 Mac 的 13 點 light 粗重，2026-12-15 虛擬機截圖後換掉）；建議的拷貝 13 px。
  - 正在回答的卡片（`StreamingCard`）：問題、一半的回答（只重建這一張卡片的內容，`DispatcherQueue` 收到 `Partial` 時）、底列「正在用 X 回答…（N 秒）」（第 2 秒起，`DispatcherTimer` 每秒；問所有會議照兩段的字；出字後「正在回答…」）＋「停止」（`Sheet.Pill` compact）。換掉某一題時畫在那一題的位置。出字時跟著捲：卡片頂端捲到畫面最上面為止，使用者自己捲動過（`ScrollViewer.ViewChanging` 不是程式捲的）就不跟。
  - 失敗的卡片（`FailedCard`）：問題、警示圖示加原因（`Ui.Signal`）、「重試」；取代原本的 `ShowError`。新問、重試、換會議、關掉問所有會議、停止錄音時清掉。
  - 會議頁（`AskTab`）、問所有會議（`OtherWindows.AskAll`）、錄音中（`LiveAskPanel`）三處都換成上面這幾個；還沒出字就停止時問題放回輸入框。錄音中輸入框上面一排常用的問題（`FlowPanel`、`Sheet.Pill` compact，滑鼠提示是送出的問題；不能問時停用寫原因），空白說明改短（同 Mac）。
  - 拷貝：`Clipboard.SetContent`（DEBUG 加 `--set debugCaptureClipboard=YES` 時不寫剪貼簿，存在記憶體給 `askcopy`）。
- **控制通道**（名稱同 Mac）：`ask <會議 id> <問題>`（Windows 原本沒有：選那場、切到提問、送出；`AskTab.Submit` 直接帶會議 id，這一頁可能還沒換過去）、`askstop`、`askretry`、`reanswer <問答 id>`、`askdelete <問答 id>`、`askcopy <問答 id>`（回傳拷貝的文字）、`livequick <1～4>`；`cancelask` 改成停止；`questions` 多 `stream`（`question`、`replacing`、`answer`、`points`、`suggestions`、`citations`）、`failure`、`restore`。
- **驗證**：`dotnet test`（`AskStreamTests`：共用的 `ask-stream.json`、`PartialJson`、claude 的一行、節流、純文字、換掉和刪除一題；`AppTests` 接假的 Anthropic 串流：出字、停止存成 stopped、重新回答換掉同一題）；虛擬機接 `fake-llm-server.py`（經反向通道，`stream_delay` 調大）走一遍會議頁出字、停止、失敗重試、重新回答、刪除，錄音中按常用的問題，截淺色、深色、英文。
- 2026-12-15 code review 後同 Mac：`ApiRequest.Stream` 多 `maxBusyRetries`（OpenAI 相容的 `PlainServerErrors` 時是 1）；問所有會議的回答記下資料夾（`AskPrompt.Answer.Folder`，JSON 的 `folder`），重新回答、重試用原本的（`Submit` 的 `folderOverride`），資料夾刪掉了用所有會議；不認得 `--effort` 的舊版同 M§136.2。錄音中的提問在 Windows 是錄音畫面自己的一份 `AskFlow`、放回問題時比對會議（`FlowMeeting`），沒有 Mac 那兩個問題。

### 11.84 在紀錄、標題改字時一起改逐字稿（R163，M§137、D260）

- **Core**：`Model/TermFix.cs`（同 Mac 的 `TermFix`，`For(old, new, count)`；字照字素切（`StringInfo`），同 Swift 的 `Character`），測試照共用的 `shared/fixtures/term-fix.json`（`TermFixTests`）。
- **Services**：`AppController.TermFix`（`TermFixOffer(MeetingId, Offer)`）；會議頁的 `NoteItemEditing.Save` 存好之後、`UpdateInfo` 存好而且標題變了時（重新命名也走 `UpdateInfo`；改前用存的 `Title`，空的時不提示，同 Mac）`OfferTermFix`，逐字稿用 `Db.SegmentTexts` 讀一次、候選在記憶體裡數（規則同 `CountOccurrences` 的段數）；設好後發 `Changed`。`ClearTermFix(notify)`：按 ✕、「一起改…」時發 `Changed`；`DetailView.Show` 換了會議時不發（重畫中，不然重畫裡又叫重畫）。
- **畫面**：`DetailView.BuildTop` 猜到說話者那一條下面的 `TermFixBanner`（同那一條的底色；左邊 `\uE8AC` 圖示和「逐字稿還有 N 段寫成『A』，要一起改成『B』嗎？」（一行，太長時省略號），右邊「一起改…」（`Sheet.Pill` compact）和 ✕（`\uE711`，「不用」））。「一起改…」打開 `Dialogs.Replace(window, id, from, to)`（多一個 `initialReplacement`，逐字稿分頁原本的入口照舊）。
- **控制通道**（名稱同 Mac）：`termfix`（回傳目前的建議）、`termfixopen`（＝按「一起改…」）；就地改一條紀錄用原本的 `noteitem edit`。
- **驗證**：`dotnet test`（`TermFixTests`、`AppTests.EditingNotesOrTitleOffersTranscriptFix`：改紀錄、改標題都出建議，逐字稿沒有的寫法、整句改寫不出，✕ 收起來）；虛擬機改一條紀錄和標題、看提示條、「一起改…」的對話框帶好字、全部取代，截圖。

### 11.85 公司的伺服器、拾音雲端的提問也邊產生邊顯示（R161.9，M§36.2、M§36.3、D261）

- `EnterpriseInfo.LlmStream`（`bool?`）登入、重讀 info 時存進帳號（`EnterpriseAccount.LlmStream`，true 或 null），`EnterpriseService.StreamsLlm` = 有帳號而且是 true。
- `EnterpriseApi.StreamJson`：`StreamsLlm` 時呼叫裡面那份 OpenAI 相容的 `StreamJson`（換 token 重送、登入失效的處理同 `Run`），不是時照舊不帶 `stream`。串流中收到有 `kind` 的錯誤只顯示 `message`。
- 驗證：`dotnet test`（帳號存 `LlmStream`、`EnterpriseApi` 有沒有帶 `stream`）；虛擬機接假的雲端（`--llm-stream`）問一題，出字中截圖。

### 11.86 匿名統計記整理工具的設定和「用拾音雲端整理」（R168，M§139、D270）

- `UsageStats`：`Counters` 多 `State`（`UsageState(Summarizer, SummarizerProblem?, Account)`，存在 usage.json 的 `state`，鍵同 Mac）和 `cloudOffer` 這組（`shown`、`tapped`、`confirmed`、`switched`、`cancelled`、`failed`）。`SetState(UsageState)`：記在記憶體，跟今天存著的不一樣才寫檔；`Add` 建今天的新匯總時先放上一次的值。`CloudOfferShown()`：今天設成 1（記憶體記著今天記過了，重畫不寫檔）；`CloudOffer(step)` 加一。送出時上層多 `state`（那一天沒有值就不送）。
- `UsageStats.StateOf(SummarizerProblem?, LLMProvider, EnterpriseKind)`：純函式，值同 Mac 的 `UsageStats.state`（M§139.1）；`providerKey` 是 `ProviderKind(provider)`（改成 public）。
- `AppHost`：`ReportUsageState()` = `Usage.SetState(StateOf(Settings.SummarizerProblem, Usage.ProviderKind(Settings.Provider), Enterprise.Kind))`（例外只記 log）；接 `Settings.Changed`、`Settings.SummarizerChanged`、`Enterprise.Changed`，用 `System.Threading.Timer` 把 0.3 秒內接著來的合成一次（`Changed` 什麼鍵都會來），`Usage.Touch()` 之前也呼叫一次。`CloudOfferShown` 在統計關著時不標記。
- 「用拾音雲端整理」：`NotesTabs.CloudOffer` → `shown`；`ConfirmCloudOffer` 開確認前 `tapped`、確認後 `confirmed`；`AccountSignIn.UseCloud` 有那一場時 `switched`／`failed`；`Fail`（從 `CloudOffer` 開始的）、`Program.EnterpriseSignedIn` 的 `CloudOffer` 帶錯誤 → `failed`；`Cancel`（從 `CloudOffer` 開始、正在登入）→ `cancelled`。
- 測試：`UsageStatsTests`（`state` 的格式同 Mac、存檔讀回、過午夜沿用、沒有值不送、`StateOf` 的表同 Mac 的單元測試、`cloudOffer` 的 `shown` 一天最多 1）。

### 11.87 反應速度、資料不會不見（2026-12-22 審查；M§20.14、§35.1、§117.3、§118、§128.4）

Mac 同一天的審查對照過來，加上只有 Windows 有的問題。

- **畫面**
  - 「我的筆記」（`UserNotesBox`）：輸入框一直是同一個，整頁重畫只換它的外框；打的字還沒存（0.8 秒）時不拿資料庫的舊內容蓋回去。`Unsaved` 是 volatile 的旗標：雲端同步的執行緒來問「正在編輯嗎」（`Cloud.Editing`）時一起看，不能碰輸入框。
  - 錄音中的工具列、提示列：狀態真的變了才重建（原本每次音量、逐字稿更新都換新的按鈕，按下去的那一下會落空、Tab 的焦點會掉）。播放列、錄音島的計時器沒有東西要動時停掉。
  - 搜尋：停 0.2 秒才查，在背景執行緒（`SearchStore`），結果一樣時清單不重建。右鍵選單打開時才建內容。
  - 會議清單：待確認的題數有快取、詞彙建議只讀要用的三欄、雲端的階段連續變化合併成一次重畫。「重建搜尋索引」在背景跑。
- **資料**
  - 領工作（`ClaimNext`）先讀再寫：沒有工作時不拿寫入鎖。升級前的備份只留最近 3 份（M§118.4）。
  - 壓縮（`IAudioCompressor.Seconds`）：壓好的長度跟原本差超過 1%（至少 1 秒）就留原檔；壓好時工作已經取消、會議刪了就不換檔。換好之後先發 `AudioReplaced` 請播放器換檔，再刪原本的 WAV（`LocalFiles.TryDeleteWithRetry`）：停在這場的會議頁時播放器一直開著「麥克風＋電腦聲音」的 WAV，原本先刪再通知，每一場都刪不掉、一小時佔 230 MB。6.4.1 以前留下來的，啟動時在背景清（`AppController.RemoveLeftoverOriginals`，排在 `RecoverEditedAudio` 後面）：m4a 在、長度對得上才刪，錄音只留在雲端的（§11.75 移走了壓好的那份）也刪；編輯過的、換到一半的（§11.40）、`audio\edits\` 有檔的、有工作在排的都不碰（那份可能是唯一的原始錄音，R107.13），沒有錄音又不知道為什麼的也不碰；公司規定刪錄音時連這些一起刪（M§114.3）；會議已經永久刪除的也刪（`HadMeeting`：id 給過會議、現在沒有這場）。復原的錄音搬過去之後寫不進資料庫時，先搬回原處再刪會議，搬不回去就留著會議（`Importer.ImportFile`），這一份才不會被當成永久刪除的清掉。匯入唯讀的檔案，複製後拿掉唯讀（`LocalFiles`），不然之後刪不掉；清垃圾桶每場各自接例外。
  - 結束拾音、更新重開之前先存沒存的字（`MainWindow.FlushDrafts`，`Program.Quit`、`Updater.BeforeRestart`）。
  - 合併說話者照被合併進去的那位原本的「不要用這段聲音認他」；復原說話者的調整（`speaker_undo`）多存 `learnVoice`、`suggestedName`、`suggestionReason`、`suggestionTime`，舊的快照沒有就照預設（鍵同 Mac；標準答案的 `db/` 有這份快照，Mac 重跑 dump-golden 之後才會一樣）。
- **檔案被擋住**（防毒正在掃、備份程式開著；Windows 丟的常是 `UnauthorizedAccessException`，不是 `IOException`）：刪暫存、還原用的搬回去一律走 `LocalFiles`（`TryDelete`、`TryDeleteFolder`、`TryMove`，不丟例外）：多半寫在 `finally`，丟出來會把轉好的結果蓋成失敗。寫 log 也不丟。
- **`settings.json` 被擋住**（`AppSettings`）
  - 寫不進去：值留在記憶體，0.5 秒後自己再試、之後加倍（最多 30 秒；這段時間再改別的設定不會重新算時間），結束、更新重開之前 `Flush` 再試（最多 1 秒）。原本要等下一次改設定才會一起寫，最後改的那一項就掉了。
  - 啟動時讀不到（`AppSettings.Open`，試 5 秒）：app 不往下開，視窗寫「拾音讀不到設定檔」和原因、檔案位置，按「再試一次」（只等 1 秒）或「結束拾音」（`ShowSettingsUnreadable`；介面語言還讀不到，照 Windows 的顯示語言）。這時點的錄音檔、連結先記著，打開之後再處理。不用暫時的值先開：引導會再跳一次、排著的工作會失敗或在錯的地方轉、還沒送的統計會被清掉、清單類的設定（不提醒的 app、側欄的順序）會被空的蓋掉，選了「不整理」的人的逐字稿還可能被送去自動找到的整理工具（試過「先用保守的值、讀到再合併」，code review 找出這些）。
  - MCP 的程序、安裝的 hook（`AppSettings.Load`，試 1 秒）：讀不到用預設值、不存檔；MCP 的開關預設是關，等於這次不給讀。
  - 內容壞了的留成 `settings.json.bad`，從預設值開始。讀的時候不擋別人換檔（MCP 的程序也會讀）。
- **子程序、睡眠**：`ProcessRunner` 的逾時從啟動就算、寫標準輸入時也算；程式結束後最多再等 2 秒讀完輸出（子程序把管線留著時不會一直等）。等企業伺服器轉錄時不擋電腦睡眠（`RunningJob.KeepAwake`／`End`）。
- **轉錄**
  - 即時逐字稿：辨識丟例外原本會讓整個 app 當掉（在自己的執行緒上），改成通知 `Recorder` 重新開始，最多 3 次；中斷期間自動停止改看聲音（M§35.1）。停止時最後一句照樣存。
  - 用企業伺服器、拾音雲端轉的，換了語言不下載這台的模型；改在這台轉時才下載那個語言用的（原本固定下載 Breeze）。伺服器回「沒有內容」時刪掉伺服器上那份、清掉 `RemoteId`。確認語言到一半取消，複製出來的前段一起刪。
- **雲端紀錄**（M§117.3、M§128.4）
  - 一輪開始時記下登入的代別（`EnterpriseServer.LoginGeneration`，登入、登出、登入失效各加一），這一輪的請求都帶著；不一樣了就丟 `OperationCanceledException`、整輪停下來。換 token、送出請求的途中重新登入：上一次登入的結果不用，也不會把新的登入當成失效。換到另一台時，網址、帳號、refresh token、access token 在同一把鎖裡一起換、代別最後才加，標成失效也在同一把鎖裡比代別（`MarkExpired`），`AccessToken` 也在同一把鎖裡一起讀：分開換的話，中間來要 token 的會把新的 refresh token 送到舊的伺服器。Mac 都在主執行緒，中間沒有 `await`，沒有這個空隙。「與我分享」的清單同樣比對。「刪除雲端上的紀錄」等正在跑的那一輪結束。
  - 內容：下載前記 `cloud_version`，套用的交易最前面再比一次（`MeetingPackage.Apply` 的 `check`），變了就這次不套用、下一輪照改的時間比。錄音：`SetCloudAudioFile` 一個交易寫完，原本的 `dirty` 照舊；下載前後都看有沒有在播、在剪這份錄音，下載完這場換過錄音就不放。
  - 同名資料夾、不同的雲端 id：清單裡沒有它原本的 id 時改用清單的（`ReplaceFolderCloudId`），裡面的會議標成要重傳。共用資料夾不換（由 `GET shared` 決定）。
- **還沒改、要實機確認**：`WasapiSource.Concerns` 在麥克風用系統預設時，任何裝置的狀態變了（接上螢幕的喇叭、藍牙耳機斷線）都會讓錄音重開一次。只看正在錄的那個裝置應該就夠，但要在真的電腦上確認：拔掉正在用的預設麥克風時，`DefaultDeviceChanged` 一定會來（虛擬機沒有音效裝置，測不出來）。
- **測試**：`PerformanceTests`、`ProcessRunnerTests`、`RecorderTests`（即時逐字稿中斷）、`AppTests.MergingAndUndoingKeepTheVoiceChoice`、`EnterpriseTests`（`EditsMadeWhileDownloadingAreKept`、`SwitchingAccountsStopsTheRound`、`SigningInWhileRefreshingKeepsTheNewLogin`、`DeletingRemoteWaitsForTheRunningRound`、`SameNameFolderWithAnotherCloudIdIsAdopted`、`EmptyResultIsRemovedFromTheServer`）。

### 11.88 介面盤點的修正（R160.21～R160.24，M§140、D275）

- **先確認**（一律 `Dialogs.Confirm(…, destructive: true)`，字同 Mac）
  - 重新轉錄：`MainWindow.RequestRetranscribe`（選單「重新轉錄（含說話者辨識）…」、升級的提示列）。要不要問由 `AppController.RetranscribeReplaces` 決定：有正式逐字稿、錄音在這台才問；只有即時的、轉錄失敗的直接轉；處理中、垃圾桶裡的不開。確認開著時換了會議就不做。會議頁的「重試」「改在這台電腦轉錄」走 `RequestRetry`，問法一樣（R107.12）。
  - 編輯會議紀錄：`NotesTabs.FinishEditor` 比 `MeetingNotes.Same(Notes, Base)`，改過才問；編輯畫面多了 Esc（同「取消」）。換分頁、換會議照舊自動存。
  - 人物合併 `MainWindow.ConfirmMergePerson`；清除問答 `Dialogs.ClearQuestions`（會議頁、錄音中、問所有會議，題數從資料庫數）；刪除 key 在 `SettingsWindow.ConfirmDeleteKey`，說明寫認證管理員，刪完整欄重建、測試結果一起清掉。
  - 停止分享的連結：分享的對話框已經是 `ContentDialog`，同時只能開一個，用裡面的確認頁（同「停止分享…」）。
- **打到一半的字**
  - 提問：`AskService.Drafts`（`AskDrafts`，會議 id；問所有會議是 0）；結束拾音時 `Flush` 存起來（`drafts` 的 `ask`、settings.json 的 `askAllDraft`），這次沒動過的從那裡讀。`AskDrafts.Field` 把一個輸入框接上去：WinUI 的 `TextChanged` 是之後才來，換會議時先把上一場打的存起來再換；沒有自己改過的輸入框不寫回去（錄音中和會議頁是兩個輸入框、同一格）。
  - 分享：收件人改用共用資料夾的 `ColleagueEmailsField`。收信箱、停用的原因是純函式（`ShareRecipients.Take`、`Blocked`）。輸入框有字時 `sheet.Primary` 先拿掉：主要按鈕停用時 `SheetDialog` 不理 Enter，這時 Enter 是「變成一顆」。輸入框空著按 Enter 走 `StartSharing`，跟按「分享」一樣會先出第一次的說明（原本直接送出）。
  - 逐字稿單段：清空時「儲存」停用、寫原因，Enter 不理。
- **切回會議**：`MainState.Select` 選到會議時不在「會議」就切回去；重讀清單時改選下一場的那次（`reloading`）不切，停在人物、詞彙頁不會被拉走。開始錄音、錄完、通知、會議連結、問答的出處本來就走 `Reveal`。
- **分享的取消**：`ShareDialog.creating` 而且還沒有分享的內容，關掉就 `CancelShare`；剛傳完才取消的也不記成已分享、請伺服器刪掉。「更新內容」關掉照樣傳完。關掉之後打開別場的分享：寫「正在傳另一場會議，等它完成再試一次」（`AppController.ShareBusyMeeting`），不畫別場的進度和「取消」（M§99.4）。
- **其他**：用詞修正改了正確寫法也收掉上一次的結果；語言偵測的模型停用時寫「正在錄音」；分享的「拷貝」按了寫「已拷貝」1.5 秒（主視窗的提示被對話框蓋住）；人物頁時間點的提示改成「跳到這裡」（只跳、不播放）。
- **不重算**
  - 逐字稿：`TranscriptTab` 記著列出來的內容是照什麼排的（這場、篩選、原文／精簡、能不能改、深淺色），一樣就不重排、不重找。原本篩選說話者或看精簡版時，每次重畫都換一份清單，捲動位置會跳。換篩選時停在同一段。
  - 詞彙頁：清單沒重讀過（`MainState.ListsLoaded`）、設定和公司的詞沒變就不算簽名（要讀四張表）；打字後列出來的還是同一批詞時不重建清單。
- **本來就沒有的問題**：換整理工具時設定頁整欄重建，沒存的 key 不會留著；會議中的畫面 Windows 沒有做，沒有「已截圖」。
- **測試**：`UxConsistencyTests`（收件人、分享停用的原因、提問的草稿）、`AppTests.RetranscribeAsksOnlyWhenItReplacesTheTranscript`。DEBUG 指令 `requestui retranscribe|clearquestions <會議 id>`、`requestui mergeperson <人的 id> <另一位的 id>` 打開確認（同 Mac）。

### 11.89 重畫不動使用者正在看的地方（2026-12-22 虛擬機）

在真的視窗上看 §11.87、§11.88 那一批時找到的，都是原本就有的：

- **捲動位置**：讀到一半，背景的工作做完、加一個詞、改語言就會重讀會議、重畫，逐字稿和紀錄跳回最上面。
  - 換框裡的內容用 `Reuse.Show`：已經是同一個元件就不動。`Border.Child` 再設一次同一個，WinUI 會拿下來再放回去，裡面的清單捲回最上面。
  - 逐字稿的清單放的是 `Line`（一列一個物件，裡面換段落），`ListSync.Apply` 只動有變的那幾列；要動的超過 200 列（換說話者、重新轉錄）整份換掉，捲回原本看的那一段附近。正在改的那一段不重建（游標、選取、打到一半的字）。
  - 紀錄（條列、人物）同一頁用同一個捲動區、只換裡面（`NotesTabs.Reading`，認哪一場、哪種檢視、哪一版、欄位寬度）；重新整理之後從最上面開始。心智圖重建後捲回原來的位置。
  - 提問：題數沒有變多就停在原處，問了新的一題才捲到最下面。
- **切走再切回來畫不出來**：在「提問」切到人物、詞彙再切回會議，丟 0x800F1000，畫面停在人物頁。輸入框一直用同一個，重畫時先從上一個地方拿下來，但那一頁已經離開畫面時 `Parent` 是 null。`Reuse.TakenOut`／`PlacedIn`／`Move` 記著放在哪，提問的輸入框、我的筆記、正在出字的回答卡片都用它。
- **打字打到一半接不下去**（已發布的版本也有）：別場會議轉錄完、雲端同步、加一個詞都會重畫，輸入框拆下來再放回去，焦點跑到旁邊的清單或按鈕，後面打的字全部不見、注音打到一半也會斷；就地改一條紀錄的框更會變回原本的字。
  - 一直有的輸入框不拆：「我的筆記」（`NotesTabs.UserNotesDisclosure`）、逐字稿的搜尋列前三欄、提問的輸入列，重畫只換旁邊的東西。
  - 每次重建的頁面（紀錄的就地編輯和待確認的回答、人物頁、詞彙頁、設定）：`Reuse.IsTyping` 時先不畫，`AfterTyping` 每 1.5 秒看一次、打完再畫（不在離開輸入框的當下畫，那時可能正按著按鈕）。紀錄頁只有題目、條目都沒變（`PageKey`）才等，不然題號會對錯。
  - 就地改一條的框用 `NoteItemBox`（§11.100）：同一條重畫時是同一個，換深淺色、文字大小時重建、字帶過去，原本有焦點的還給它。條目挪了位置照原文找（M§74）。
  - 逐字稿正在改的那一段（`TranscriptTab.EditorLook`）：播到下一句、搜尋、高亮只換那一列的底色（`Mark`），說話者、深淺色、文字大小變了才重建。原本每播一句就重建一次，邊聽邊改時游標跳回最前面、注音會斷。
  - 詞彙頁、人物頁換了深淺色時不等打完：加完詞焦點會留在框裡，等的話整頁一直是上一個主題的顏色。詞彙頁正在就地改一個詞時照樣等：那個框失去焦點就存，換掉會把半個詞存進去。設定的 API key 貼了還沒存，重畫時放回去（只在視窗的記憶體）。
  - 設定視窗：登入狀態、模型進度來的時候（`Update`）只換內容、停在原來的捲動位置；下載模型時每秒一次。
- **逐字稿的搜尋、說話者篩選跟到別場**：在「紀錄」換會議、錄完音才打開逐字稿時，這一頁沒看到換過會議。改看這一頁上次畫的是哪一場。
- **錄音畫面換深淺色**：面板建一次、一直留著，說明文字留著上一個主題的顏色（深色底上的深灰字），`RecordingPanel.Restyle`。
- **按取消要等**：載入模型時停不下來（虛擬機 16 秒），這段時間還寫「轉錄中」像按了沒反應。`JobRunner.ShownJob` 不算按過取消的，畫面馬上是「已取消轉錄」；編輯會議這類會動到錄音檔的照舊用 `RunningJob` 等它真的停。Mac 同樣（`Running.cancelled`）。
- **啟動失敗的兩個視窗**（讀不到設定檔、打不開資料庫）用 `WindowPlacement.Center`：圖示、標題列的深淺色、大小同其他視窗。
- 測試：`ListSyncTests`、`AppTests.CancellingWhileTheModelLoadsShowsCancelledRightAway`；捲動位置在虛擬機用 UI Automation 的 `ScrollPattern` 讀（重畫、重讀會議、換分頁、切到人物再回來都停在同一句，換一場才回最上面）。打字：每個輸入框用注音打「你好」，打三次、觸發重讀、再三次、改這場的內容、再三次，九次都在、焦點沒動（改之前只剩前三次）。

### 11.90 換深淺色後輸入框的字色、框（2026-12-23 虛擬機，原本就有）

- **會議頁提問框的草稿是舊主題的字色**：深色開 app、錄音中把 Windows 換成淺色、在錄音的提問框打字，錄完會議頁的提問框（帶著草稿）是白字，點進去打字或換字才變對。
  - 條件：輸入框建好、還沒放進過畫面就換了主題，之後才填字、放進畫面。會議頁的提問框在 app 開的時候就建好，錄音中沒有顯示。已經放進過畫面的（切到別的分頁再換主題、在畫面上換主題）不會。
  - 這時 `Foreground` 已經是新主題的顏色（`#E4000000`），畫出來的字卻是舊的。
  - 試過沒用的：
    - 直接給 `Foreground`、`RequestedTheme`、放進畫面後停用再啟用。
    - 給同一個筆刷、同色的新筆刷：值沒變，不會重畫。
    - 換了顏色，在同一輪、下一輪、畫過兩格或一秒後才換、但下一輪就放回原本的：還沒畫過，裡面看到的前後是同一個顏色。
  - 做法 `Reuse.RedrawsTextOnThemeChange`：放回畫面、在畫面上換了主題時，數兩次 `CompositionTarget.Rendering`（中間至少畫過一格），`Foreground` 換成透明度少 1 的同一個顏色（看不出來），再數兩次放回原本的（沒設過就清掉）。換顏色的那幾格裡又換了主題，做完再來一次。
    - 提示字是範本裡另一個 TextBlock，沒有這個問題，不用換。
    - 呼叫的地方不要自己給 `Foreground`：給的是 Binding 這類的不換；換顏色的那兩格裡別人給了新的，留著不放回。回呼包 `Ui.Guard`（這裡的例外 WinUI 直接結束程式）。
    - 換的顏色要真的畫到才有用：那兩格（約 30 毫秒）裡框有焦點、游標停在上面、停用時，範本用的是那個狀態的顏色，換了等於沒換。有焦點時點進去本來就會變對；游標剛好在那時移到框上、剛好停用的情況沒有另外處理。主視窗藏著時換主題、叫回來，驗過是對的。
  - 套在一直留著的輸入框：會議頁、錄音中、問所有會議的提問框，我的筆記（錄音中、會議頁），逐字稿的搜尋。
- **錄音中右欄在我的筆記時換深淺色，切回提問時框和底是舊主題的**：淺色時看不到框，空白時停用的送出是黑的（像能按）。
  - 原因：提問那頁只在顯示時（`Shown`）重給顏色，過了換主題才換資源裡的筆刷，框、送出的範本還拿著上一個主題的。提問那頁開著時，是在換主題的當下重給，所以沒事。
  - 做法：`RecordingPanel` 看到主題換了就叫 `LiveAskPanel.Restyle`，那頁收著也一樣。
  - 對比主題關掉時會先後換兩次：先來對比主題的變更（這時 `ActualTheme` 還是對比主題時的，夜空是淺色，重給的是淺色），再來 `ActualThemeChanged`（重給深色）。收著時只換資源的話，資源、`BorderBrush` 都是深色的，畫出來的框和底卻是第一次的淺色（深色的底上量到框 26、底 31，對的是 74～76、41）；原地改筆刷的顏色、不清掉資源也一樣。所以 `Restyle` 把輸入框、送出拿下來放進新的一格（同會議頁的輸入列，`AskComposer.Wrap`），重新進畫面時範本重新拿資源。
  - 同樣收著時原地換資源的按鈕（提問的「⋯」）沒有這個問題：切回來滑過的顏色跟提問那頁開著時換的一樣（量過）。
- **重建時焦點跑掉**：換主題、能不能問變了時，會議頁、問所有會議的輸入列整列重建（輸入框一直是同一個，送出、「更多」是新的），錄音中的提問框重新包一格、常用問題整排重建；逐字稿上面的「我的筆記」、紀錄和人物頁的就地編輯框、逐字稿的就地編輯換主題或文字大小時也重建（就地編輯框每次都是新的框）。改之前拆下來後焦點跑到別的地方：會議頁是「播放」（接著按空白鍵就開始播），問所有會議是上面範圍的「所有會議」。
  - WinUI 量到的（2026-12-23 虛擬機，記 `FocusManager.GettingFocus` 和 `Activated`）：前景時拆下有焦點的元件，焦點馬上移到「播放」；視窗失去前景時（LostFocus，新的是 null；`GetFocusedElement(XamlRoot)` 照樣回原本那一顆，不能拿它判斷在不在前景，2026-12-30），下一次啟用時 WinUI 自己再給一次（GettingFocus，舊的是 null），原本的元件不在了就給「播放」，點標題列叫回來也一樣。這一下 `TrySetNewFocusedElement` 回 false、換不了；`InputDevice` 是最後用過的裝置、不是這一下的原因，分不出是不是點擊。背景視窗的 `Control.Focus` 會把視窗叫到前面（問所有會議在前面時主視窗重建，前景被搶走）。
  - 做法（`Reuse.RestoreFocusWhenPlaced`、`Reuse.RestoreFocus`）：拆下來之前記下焦點在框裡還是送出上、是哪一種（鍵盤的話焦點框照樣在），以一直留著的那個元件為鍵。原本沒有焦點的不搶。
    - 視窗是前景：同步放回去的（輸入列、錄音中的提問框）放完馬上還，中間按的鍵不會跑到「播放」；其他的等元件的 Loaded，兩秒內沒放回畫面就不還。
    - 視窗在背景、或在 `Activated` 裡重建（問所有會議回到前景時才發現能不能問變了）：等下一次啟用時 WinUI 給焦點的那一下，給完、那一下點擊也處理完（Low）之後焦點還在 WinUI 給的那個上才還。鍵盤、程式、點標題列叫回來都會還；點的是別的元件就不還（焦點已經是點到的那個）；點的就是 WinUI 給的那個（「播放」）也不還：它已經有焦點、不會再來一次 GettingFocus，Low 在按下、放開之間，這時拿走焦點按鈕會取消這一下（看按下的位置在不在它裡面）；那一下給的是對話框裡的也不還（背景時開了對話框）。啟用後一秒內沒等到就不等。每個視窗只留最新的一筆在等（同一時間只有一個元件有焦點）。
    - 還的時候才決定給誰：原本在送出上、新的送出停用了（變成不能問）就給框；原本在「更多」上、它收起來了（沒有問答）也給框。同一格連續重建兩次（對比主題關掉時），第二次讀到的已經沒有焦點，照樣用第一次記的；就地編輯框、常用問題每次是新的，背景時第二次重建讀到的是從沒拿到焦點的那個，所以舊的還沒還的那筆（連同焦點方式）搬到新的（`Reuse.ForgetPendingFocus`）；常用問題在拆下輸入框之前先讀（拆下有焦點的框時 WinUI 會把焦點移到別的地方）。
  - 每次重建都是新的按鈕（就地編輯框的「儲存」「取消」、我的筆記的展開鈕、會議頁上方那排…）見 §11.91。
  - 注音打到一半時換主題，組到一半的字還是會斷（拆下來再放回去就會，同 `Reuse.IsTyping`），沒有另外處理。
- **問所有會議的範圍**（所有會議｜最近 30 天）：視窗開著時換深淺色，字照舊主題（淺色換深色後是深字，幾乎看不到）。`QuietTabs` 的顏色是給的時候決定的，換主題時跟著輸入列一起重給。
- **對比主題**（§11.3）：
  - 問所有會議開著時開關對比主題，範圍、輸入列不會跟著換。改成同主視窗、設定視窗，`Ui.OnContrastChanged` 重給。
  - 一直留著的輸入框（會議頁、問所有會議的提問框）從淺色、深色換成對比主題時，`Sheet.Field` 原本直接不做，上一個主題的框和底留著。改成拿掉 Field 自己給的那幾個資源，照平台的樣子（同 `LiveAskPanel.Restyle` 先清掉）。只看這個框自己的 `Resources.Keys`：框自己沒有時，`ContainsKey`、`TryGetValue` 也會找到平台的資源（空的也說有）。
  - 找得到的只有核心框架的資源（量到 `SystemControlTransparentBrush`、`SystemControlForegroundBaseHighBrush`、`TextControlBorderBrush`），控制項程式庫的（`SelectorBarItem*`、`TextFillColor*`、`AccentFill*`）找不到。所以 `Ui.QuietTabs` 的 `Set`（`TryGetValue` 拿到筆刷就改它的顏色）在對比主題拿掉自己的鍵之後是找不到、建新的，不會改到平台共用的筆刷：對比主題開關前後 `SystemControlTransparentBrush` 照樣是 `#00FFFFFF`。
- 驗證（虛擬機）：
  - 錄音中換主題的步驟，兩個方向都做。草稿是新主題的字色，`Foreground` 放回 `#E4000000`。同一個建置把重畫關掉時是白字（對照組）。
  - 我的筆記（錄音中寫、錄完在逐字稿上面看）字色對。這個情況關掉重畫也是對的，套上去是預防。
  - 錄完時主視窗藏起來（`closewindow main`），藏著換到提問、再叫回來：草稿字色對。錄音中主視窗藏著時換深淺色、再叫回來：框、草稿、送出都是新主題的。
  - 錄音中提問那頁開著：淺色、深色、夜空、換回一般（深色），框、底、停用的送出都是那個主題的。有焦點時換深淺色：焦點還在輸入框，框是有焦點的樣子。
  - 右欄在我的筆記時深色換淺色、再換回深色，每次切回提問：空白的框、停用的送出、填了字的框都是那個主題的。改之前淺色時看不到框、送出是黑的。深色 → 夜空 → 一般（深色）也一樣（只換資源時是淺色主題的框和底）。
  - 問所有會議開著、有草稿，深色→淺色→深色：範圍、草稿都對。會議頁的提問框在畫面上換兩次也對。
  - 深色、淺色各一次 → 夜空 → 一般，會議頁的提問、問所有會議都開著、都有草稿：對比主題時範圍、兩個輸入框、送出都是系統色；換回來是原本的框和底，草稿的字色對。
  - 焦點（前景）：會議頁、問所有會議、錄音中的提問框、逐字稿上面的我的筆記、紀錄的就地編輯框有焦點時換深淺色、文字大小，焦點還在框裡；會議頁、問所有會議的「更多」、錄音中的常用問題（「決定了什麼」）有焦點時換深淺色，焦點在新的同一顆；「決定了什麼」有焦點時開關對比主題（重建兩次）也是；會議頁開關對比主題（連續重建兩次）也是。Tab 到送出再換，送出（會議頁是新的那一個）有焦點、焦點框在；送出有焦點時變成不能問（`llmprovider none`），焦點回到框。改之前會議頁跑到「播放」、問所有會議跑到「所有會議」。打到一半換主題，游標還在原本的位置。
  - 焦點（背景，`uia.ps1 bgclick` 不先拉到前面、真的滑鼠點）：問所有會議在前面時主視窗重建，前景一直是問所有會議（每 0.1 秒記前景視窗的標題；改之前主視窗搶走前景）。之後點主視窗的標題列、用程式叫回來，焦點在原本的框裡；點的是「搜尋所有會議」，焦點在搜尋框。問所有會議在背景時能不能問變了，點它的標題列叫回來焦點在輸入框，點「最近 30 天」焦點在那一項。送出有焦點、背景時變成不能問，叫回來焦點在框；背景重建兩次、送出照樣能按，叫回來焦點在新的送出。重建後背景又開了對話框（編輯會議資訊），叫回來焦點在對話框裡。我的筆記、就地編輯框、錄音中的提問框、常用問題在背景重建也一樣，不搶前景、叫回來焦點在原本的元件；就地編輯框在背景連續改兩次文字大小、「決定了什麼」有焦點時在背景開關對比主題（各重建兩次），點標題列叫回來焦點在原本的元件；會議頁的「更多」也一樣。「⋯」有焦點時問所有會議在背景變成可以問，點標題列叫回來焦點在新的「⋯」。直接點「播放」叫回來，焦點在「播放」（虛擬機沒有音效裝置，播不出來，看不到有沒有開始播）。問所有會議在背景等著時關掉，沒有出錯。

### 11.91 重建時焦點給新的同一顆（2026-12-24 虛擬機，原本就有）

- **問題**：就地編輯（紀錄、人物頁、逐字稿）按 Esc 取消、Enter 存、點「儲存」「取消」之後焦點跑到「播放」，接著按空白鍵就開始播。每次重畫都新建的按鈕有焦點時重建（換深淺色、文字大小、切分頁、開關提示條、條列｜心智圖）也一樣：就地編輯框的「儲存」「取消」、逐字稿上面我的筆記的展開鈕、會議頁上方那排和提示條、紀錄每一條的「⋯」和時間連結、「待確認 N 題」、逐字稿的每一句和說話者篩選、原文｜精簡、提問的紀錄、「重點標記 N」、播放列上面的主題帶、人物頁。一直留著的輸入框照舊用 §11.90 的 `RestoreFocusWhenPlaced`。
- **做法**（`Ui/SameFocus.cs`）：
  - 建的時候每一顆給 id：名字跟著狀態變的、要從別的地方指到的（編輯框關掉後回到那一條的「⋯」：`notes.more:<段>:<第幾條>:<子項>`、`people.more:<會議>:<第幾條>`）、範本裡的（Expander 的展開鈕）用 `Reuse.Same(元件, id)` 明寫；其他的 `Reuse.SameAll(根, 前綴)` 照「種類＋無障礙名稱（沒有就是按鈕上的字）」給，只走程式建的那幾層（Panel、Border、Viewbox、UserControl、SelectorBar 的項目、Expander 的標題、ContentControl 的內容）。種類是 ButtonBase、SplitButton（匯出；不是 ButtonBase）、SelectorBarItem、ComboBox、ToggleSwitch。
  - 同一個根裡同名的不給：用「第幾個」認的話，原本那顆不見時（按了「不用」「略過」，那一項收起來）會對到下一項的同名按鈕，焦點默默落在沒碰過的按鈕上，接著按空白鍵就按了它。一項一顆的以那一項為鍵明寫：提示條的關閉（`detail.banner.<哪一條>.close`、`notes.<哪一條>.dismiss`）、待確認每一題的「略過」「是」「不是」（以那一題的編號為鍵，`ReviewDraft.KeyOf`：`review.item:<編號>`、就地回答的卡片 `review.card.item[@<第幾張>]:<編號>`、說話者 `review.speaker:<說話者>:<建議的名字>`；用題號的話，前面的題目修正完拿掉、後面往前移時會對到另一題；用題目的字的話，改了說話者的名字就認不得）、每一條的「？」（`notes.marker:<段>:<第幾條>:<子項>`；名字「待確認 N 題」跟著題數變）、用詞修正的接受、還原、忽略（`transcript.fix:<id>`）和一組的（`transcript.group:<第一條 id>`）、主題帶的每一段（`player.topic:<開始秒數>`）、提問的每張卡片（`ask.card:<紀錄 id>` 底下再 `SameAll`）。紀錄「人物」檢視的卡片裡負責的待辦，「⋯」的 id 後面加 `@<第幾張>`（負責人寫了好幾位時每張都有）。
  - id 記在 WinUI 的元件上（附加屬性），不用 C# 物件當鍵的表：一般的 `new Button()` 在 C# 這邊只是包裝，沒有參照時會被收掉，下次事件拿到的是新的包裝、表裡的 id 就不見了（量到的：啟動後會議頁上方的「分享」「匯出」認不出來；「⋯」沒事是因為它自己的事件處理參照著它）。
  - 每個視窗記著現在有焦點、有 id 的那顆（強參照：背景時拆掉的要等到下一次啟用才看得到），在 `GettingFocus` 同步更新（`GotFocus` 是非同步的，按下、放開連在一起時（觸控板輕點、UI Automation 的點擊）放開那一下的重建比它早）。
  - 要真的停過才當起點：按的就是它、Tab 過去的、`LeaveTo` 指定的、之後輪到過一次（High、`GotFocus`）它還有焦點。拆除途中路過的不算：沒有 id 的那個（輸入框、可以選字的段落）被拆掉時，焦點一路跳過舊頁裡有 id 的按鈕，從那顆開始的話焦點會給了使用者沒去過的那顆（「拷貝這一段」，接著按空白鍵就蓋掉剪貼簿）。
  - 從它移走（不是 Tab、方向鍵）時開始記一連串移動：每一下的舊的、舊的那時往上每一層、新的、是不是按了新的那顆。等這次重建做完（Low）才看，不能在移動的那一下判斷：拆的那一下舊的看起來還在畫面裡（ContentControl 換內容、`Children.Clear()`、`Border.Child = null` 都一樣，往上找得到視窗、`IsLoaded` 是 true），一整頁拆掉時焦點一路往下跳好幾次（編輯框 → 「拷貝這一段」→ 主題帶的按鈕 →「播放」）。重建做完了、還在等新的那顆出現時又移動了（使用者點了別的、又一次重建），那一筆不等了，這一下重新看。
  - 看的時候從失去焦點的那顆開始，每一下換成新的那顆的情況：Tab、方向鍵；按的就是新的那顆；舊的還在原地（往上每一層一樣：程式給了別的、使用者點了別的）。舊的還在不在原地，那一下做完時（High）先看一次、最後再看一次：分頁列的方向鍵是控制項自己給的焦點（方向是 `None`），移完才重畫整頁，只在最後看的話舊的也拆掉了，會還給「條列」，不是剛移到的「心智圖」。拆掉、被搬走（重建造成的）、啟用視窗時 WinUI 給的，都不換。
  - 按了哪一顆看按下時記的「按到的地方往上每一層」（重建做完時拆掉的分頁項目裡面已經拆開了，按到的那段字往上找不到它）。按鈕按下時就拿焦點（焦點先移、視窗後收到按下，收到時記在剛才那一下），分頁的項目放開時才拿（先收到按下，移的那一下看）。按到的地方要比舊的更靠近新的那顆才算：按的是舊的、拆掉後焦點跑到包著它的那一層（一列）不算。
  - 最後要的就是現在有焦點的那顆、焦點已經不在最後一下給的那顆（跑進選單、對話框了）就不動；其他的給 id 一樣的新的那顆，照原本的方式（鍵盤的話焦點框照樣在）。新的還沒建好時，`Same` 看到它放進畫面再試。重建做完前最多等十秒（很重的重建在虛擬機上 Low 可能一秒多才輪到），做完後新的一秒內要出現。
  - 收著時不在 Tab 順序裡的（列的「⋯」滑過才看得到）先放進去才拿得到（`IsTabStop` 是 false 時 `Focus` 回 false）；`RowMore` 在「⋯」有鍵盤焦點時顯示它。
  - 視窗在背景時拆掉的：等啟用時 WinUI 給焦點的那一下（舊的是 null）照上面一樣看。點的是別的元件就是點到的那顆，點的就是「播放」就留在「播放」。
- 一直留著的不拿下來再放回去：逐字稿的搜尋列重畫時，前面一樣的（搜尋框、第幾個、上下一個、說話者篩選、原文｜精簡）留在原位，只換後面不一樣的。拿下來再放回同一格的話，焦點跳走了它卻看起來沒動過（還在原地、往上每一層一樣），會當成程式給了別的，不還回去。
- **紀錄「人物」檢視的就地編輯**：同一條待辦在好幾張卡片時，編輯框只放在動手的那一張（雙擊、右鍵「編輯這一條」記下是哪一張），那張不在了（改了負責人、從條列開始改的、DEBUG 的 `editui`）放第一張。共用的編輯框放進一張就從另一張拿走，原本一律跑到最後一張、動手的那張留一個空位（舊版就有）。
- 程式明給的焦點都從 `Reuse.Give` 給（還給新的同一顆、§11.90 還給輸入框、逐字稿回到那一句、⌃F 到搜尋框）：不開新的一筆，還沒看完的那一筆也丟掉。真的拿到了才算（對話框開著時給外面的，對話框會取消這次移動，`Focus` 照樣回 true）。不然拆掉時焦點最後落到的那顆（有 id、輪到過一次）會被當成起點，緊接著的重建（存了之後馬上重畫一次、Changed 再重畫一次）又拆到它時，焦點從剛還好的那顆被搬走。
- 要還的時候視窗已經不在前景（重建之後使用者切到別的 app）：不還（背景的 `Focus` 會把視窗叫到前面），記回要還的那顆，等啟用時照背景的做法再看。這時 `GetFocusedElement` 是 null，要先看是不是前景、再看焦點還在不在最後落到的那顆。
- **滑鼠點的給「播放」**（`player.play`，播放列一直是同一顆）：看不到焦點框，空白鍵照 M§9.4 是播放／暫停（同 Mac，也同改之前）。給新的同一顆的話，邊聽邊校稿時點「接受」再按空白鍵，會把剛接受的還原。看的是焦點方式（`FocusState.Pointer`）；原本用 Tab 過去、這一下用滑鼠點的（已經有焦點，不會再來一次 `GettingFocus`），收到按下時改記成滑鼠。滑鼠點編輯框的「儲存」「取消」也是：那一條的「⋯」這時看不到，空白鍵會打開它的選單；而且存了之後 `Changed` 會再重建一次，只有鍵盤的才給「⋯」，兩顆停的地方才一樣。沒有播放列的地方（人物頁、沒有錄音的會議）照樣給新的同一顆、`LeaveTo` 指定的，不然會落到「錄音」。
- 鍵盤按了會換成另一顆的（用詞修正的「接受」→「還原」、「略過」→「取消略過」）是同一個 id，焦點給換上的那顆：跟一般按鈕一樣，接著按空白鍵是再按一次（復原）。
- **分頁列的方向鍵不能當場重畫**：`SelectorBar` 是在焦點移動的途中（`GettingFocus`）改選取，`SelectionChanged` 裡馬上重畫、把有焦點的那一項拆掉，WinUI 直接結束程式（虛擬機：Tab 到「條列」按 →，app 就不見了；6.4.0 也是這樣寫）。每次重畫都是新的那兩排（會議頁的「條列｜心智圖｜人物」、引導的「你平常用哪個 AI？」）用 `DispatcherQueue.TryEnqueue` 等焦點移完再重畫，要做的時候才看現在選到哪一個（忙的時候 → ← 兩下都排在重畫前面，先看的話後一下會被當成沒變）。重畫完到還焦點之間按的方向鍵會落在「播放」上、不算（虛擬機：→ ← 同時送，停在「心智圖」，選取和焦點一致），不處理。一直留著的（「紀錄｜逐字稿｜提問」「原文｜精簡」、問所有會議的範圍、錄音中的右欄）沒事，但搜尋列重排時「原文｜精簡」要留在原位。
- 就地回答的卡片：鍵盤按「收合」回到那一條的「？」，按「送出」給那一條的「⋯」（「？」可能跟著不見），沒送成（還沒設定整理工具）時卡片還開著、留在「送出」。清單的「全部略過」按完自己就不能按了，給「待確認 N 題」；不給「送出」，不然再按一次空白鍵就全部送出。兩個「送出」明寫 id（`review.submit`、`<那一條的「？」>/submit`）：字是「送出 N 題回答」，靠字認的話按完卡片的「送出」會落到清單那顆，再按一次空白鍵就把別題也送出。
- **整塊重畫的內容**（`RepaintFocus`：對話框的 `SheetDialog.Repaint(內容, 重畫)`——分享、共用資料夾、從網址匯入的預覽、舊用戶的「帳號」，引導，設定的每一頁，整份紀錄的編輯器，詞彙表）：上面那一套認的是一顆一顆的按鈕，對話框在 popup 裡、`Reuse` 也看不到。有焦點的那顆被拆掉或停用（按了「分享」「建立連結」，等伺服器）之後，WinUI 把焦點給別的（6.6.2 以前都是這樣，2026-12-30 虛擬機用真的滑鼠、按鍵重現）：
  - 對話框：不見了或跑到後面的主視窗。Tab 走不到、Esc 關不掉，空白鍵按到的是後面的按鈕。
  - 設定：跑到「搜尋設定」。「OpenAI 相容 API」打完網址點「API key」那一格，貼上的 key 進到搜尋框；用鍵盤 Tab 出不了網址那一格。
  - 編輯器：按「往上移」之後跑到播放列的議題，再按空白鍵就跳去播。
  - 詞彙表：就地改完一個詞（按 Enter、Esc，或點「找詞或新增」、別的詞）之後跑到「錄音」。接著打的字不見，打到空白鍵就開始錄音。
  - 引導的整理工具：檢查完登入狀態、測試完會重畫，焦點從選項跑到「上一步」，再按空白鍵就退回前一步。從網址匯入：密碼按 Enter 送出後那一格換掉，跑到「取消」。
- 做法（這些地方共用）：
  - 拆之前焦點在內容裡時先停在外面那一層（對話框的 `Form`、設定和編輯器的捲動區：暫時收得到焦點、不畫焦點框，離開時收回去）。這時 Esc 照舊，Tab 走到裡面的下一顆，空白鍵不會按到東西，Enter 是對話框的主要動作。
  - 重畫完在新的內容裡找同一顆（種類＋無障礙名稱，沒有就是欄位的標題；重畫前、後有兩顆以上同名的都不猜），照原本的方式（鍵盤的話焦點框照樣在）給它，輸入框的游標也放回去。新的那顆還沒載入的等它載入；停用、不見了就留在外面那一層，之後重畫時回來了再給（伺服器回來了，「建立連結」換成「拷貝」就不給）。
  - 還給同一顆時不捲動：使用者捲到哪就停在哪。
  - 加一列、刪一列的自己說做完要給誰：「新增」給新的那一列的輸入框（捲到看得到）；「往上移」「往下移」給同一條的同一顆，到頭了給另一個方向的；鍵盤刪掉的給補上來那一列的輸入框（刪光了給那一段的「新增」），不給它的刪除鍵，再按一下空白鍵就又刪一條。滑鼠刪的停在捲動區。
  - 名字會變、或好幾顆同名的，照 `Tag` 認（`RepaintFocus` 的 `item`＋`Reuse.FindTag`）：模型的「下載」「暫停」「繼續下載」是同一顆（`model.<模型>`），每個模型各有一顆「刪除…」（`model.<模型>.delete`）。認不出來的話鍵盤按「暫停」之後要從頭走一次。
  - 清單的一列不照名字認，照它的 id（詞彙表的詞）。詞彙表就地改完按 Enter、Esc 回到那個詞（改成已經有的詞會合併，到留下的那一個），刪掉的（Delete、選單）到補上來的那個詞，可以接著用方向鍵。
  - 從選單選的（右鍵、「⋯」、排序）等選單收起來、焦點回到原本那一列再重畫：先畫的話選單要還焦點的那一列已經不在了。
  - 開著的下拉選單、按鈕跳出的選單，焦點在另一個 popup 裡，算在打開它的那一顆上。選取著的文字（連結的網址）有焦點時不是 `Control`，停在外面那一層。
  - 焦點不在內容裡（在 ✕、在對話框本身、在搜尋）時照常重畫，不動焦點。
  - **視窗在背景時不給焦點**（邊上傳邊用別的 app、模型下載好了、換深淺色）：背景的 `Focus` 會把視窗叫到前面，在「問所有會議」打的字就進到分享的對話框。先重畫；回到前面時等 WinUI 給完它自己挑的（對話框的話可能在後面的主視窗裡）、叫回來的那一下點擊也處理完，再停在外面那一層、給新的同一顆。點的就是有焦點的（按鈕、輸入框）時照使用者點的。分享的資料回來、游標要到信箱欄位時，從連結匯入查完要密碼時（多半切去別的 app 找密碼了），對話框在背景打開時也一樣（`RepaintFocus.To`）。
  - 對話框的焦點要跑到外面時的退路（`keepInside`）：能按的主要按鈕，不然停在對話框本身，不能讓它跑到主視窗。
  - **同一個對話框裡的確認頁**（第一次分享的說明、「停止分享…」「停止連結…」）：打開時焦點在確認的按鈕（同 `Dialogs.Confirm`），按「取消」回到打開它的那一顆。照名字找的話會落到頁尾同名的「取消」，再按一次就整個關掉、名單不見。
  - **按了先停用自己、做完再打開的按鈕**（「測試整理工具」「重建搜尋索引」、從網址匯入的「同意並繼續」→「匯入」）：停用時焦點留著（`Ui.Busy`，`AllowFocusWhenDisabled`）。不留的話 WinUI 給下一個，整理工具頁是「轉錄完成後自動整理」的開關，再按一次空白鍵就把它打開了。
  - **打開的時候資料就回來了**（點連結打開「從網址匯入」，伺服器很快就說要密碼）：打開的動畫之後會再給一次焦點，要給誰那時才看（`FocusOn` 一起換掉 `SheetDialog.Focus`），不然游標又回到網址那一格，打的密碼把網址蓋掉。使用者按了鍵、點了哪裡就不再給。
  - 引導走到最後一步：「略過」「下一步」收起來，焦點接到「開始使用」。
  - 按住 Enter 不放時，一直來的那些不算（`KeyStatus.WasKeyDown`）：信箱變成一顆 → 第一次分享的說明 → 直接分享出去，說明一閃就過了。
  - 打開已經分享的對話框，游標也在信箱欄位（同還沒分享的）：不說的話 `ContentDialog` 給第一顆，是第一個人的「移除」，按到 Enter 就把人拿掉了。名單先用本機記著的畫，伺服器回來還是名單時只更新內容，不再搶一次游標（這中間使用者可能已經在打字）。
  - **按了才出現的輸入框，游標直接在裡面**：「誰打得開」選「知道連結和密碼的人」、按「改密碼…」都是要打密碼（`RepaintFocus.Run` 的 `next`）。
  - **引導的帳號那一步不等打字**：登入中、登入失敗要馬上看到，按 Enter 登入時游標正在「公司網址」裡，等打完的話看起來像沒反應。只有貼 API key 那一步等。
  - 選了建議的同事、刪掉一顆名字之後，游標回到輸入框：那一顆拿掉後焦點會落到頁尾的「取消」，按 Enter 就關掉了、其實沒共用。
- **手上正有東西時先不重畫**（`Reuse.InHand`：按著滑鼠、按鈕按下去還沒放開、選單開著）：背景的事件（模型下載好了、登入狀態、上傳完成）晚一點再畫（`AfterTyping`，每 1.5 秒看一次）。按下和放開之間那一顆被換掉就沒反應，下拉選單一打開就被收掉。分享的對話框另外看密碼欄位：每次重畫都是新的 `PasswordBox`、游標只能在最前面，接著打的字會跑到前面（是圓點看不出來，存下去的密碼就是錯的），正在打密碼時等離開那一格再畫。開著確認頁時不整塊重畫。
- **只有進度變了就地換數字，不重畫**：分享的上傳（`UpdateInPlace`）、模型的下載（`SettingsWindow.ModelsChanged`，一秒四次，另外每秒看一次速度；`ModelsKey` 是進度以外的狀態，變了才重畫這一頁）。每次都重畫的話，重畫完到新的那一顆放進畫面之間焦點停在最外層，剛好這時按 Tab 就跳回第一顆（虛擬機上十次有四次）；「暫停」按了沒反應、「轉錄」頁的下拉選單自己收掉也是這樣來的。
- **清單整個重建**（側欄：標題、日期、資料夾變了，別台同步進來；`KeepPlace`）：同一個清單停在原來捲到的地方，焦點在某一列上的還給同一列（會議、人物、搜尋結果照 id，其他列照 `AutomationId`；那一列沒了、捲到看不到的地方時不管）。原本 WinUI 捲回最上面、焦點跑到第一列。換資料夾、搜尋別的字、換排序或篩選是另一個清單，照舊從最上面開始。
- **視窗在不在前面**：背景重建清單時 WinUI 會自己把焦點給別的列，視窗因此算啟用了（來一次 `Activated`，前面還是別的 app），之後真的回到前面不會再有 `Activated`、`GettingFocus`。所以：
  - 能不能給焦點看 `Reuse.CanFocus`：在前面，或這條執行緒現在用的就是它（`GetActiveWindow`，這時給焦點不會把它叫到前面）。只看前景的話會一直等一個不會來的通知（改名存了馬上切走，回來焦點在「所有會議」）。前面是拾音自己的設定、提問視窗時不給。
  - 要不要送收音提醒的通知（`MainWindow.IsForeground`）直接問 Windows 前面是哪個視窗，不記 `Activated` 的狀態：記的話在別的 app 時清單重建過一次，之後的提醒都不送。
- **離開輸入框就存的**（詞彙表就地改一個詞）：離開多半是因為點了別的。等那一下放開、做完再存（`Reuse.WhenFree`），存好只換清單那一塊，剛點的（「找詞或新增」、群組、別的詞）還在；整頁要換的照資料變了的規則晚一點換。輸入框的右鍵選單打開時也會來一次 `LostFocus`，這時 `FocusState` 不是 `Unfocused`，不算離開（貼上、全選之後還在改）。
- **雙擊打開輸入框的**（詞彙表的詞）：`DoubleTapped` 在第二下「按下去」就來，放開時 `ListView` 再把焦點給那一列；當下打開的話，輸入框剛拿到焦點就被搶走、馬上存掉收起來（約七次一次）。等放開再打開（`Reuse.WhenFree`）。
- **做的事要一陣子的，回來時先看設定還是不是同一組**（「測試整理工具」）：測試中改了網址或模型，舊的結果不寫在新的設定旁邊。
- 就地編輯的 Esc 接在整個框上（`InlineEditor.EscapeCancels`）：原本只接在輸入框，Tab 到「取消」「儲存」時按 Esc 沒反應、框一直開著，旁邊卻寫著「Esc 取消」。
- **就地編輯關掉時**（`Reuse.LeaveTo`、逐字稿的 `ReturnToRow`）：焦點在框裡時存、取消（Enter、Esc、點「儲存」「取消」），紀錄、人物頁給那一條的「⋯」，逐字稿給那一句。鍵盤關的照鍵盤（有焦點框），滑鼠點的照上面給「播放」（`InlineEditor.How`：按下時一定是 `Pointer`，其他的都算鍵盤，螢幕閱讀器用程式給焦點的也是）。正在整理、錄音中框留著等能存時照舊。逐字稿回到那一句之後，空白鍵照 M§9.4 是播放／暫停（焦點不在輸入框，同 Mac）；紀錄、人物頁回到的「⋯」是按鈕，空白鍵打開選單。`LeaveTo` 先丟掉這個視窗還沒看完的那一筆：焦點在「儲存」（Tab 過去的、重建後還回來的）時點「取消」，按下那一下從「儲存」移過來就開了一筆，留著的話拆掉時的跳動會併進那一筆，最後找的是已經不在的「取消」，焦點留在「播放」。
- 驗證（虛擬機，`uia.sh`）：
  - 就地編輯：紀錄的一條 Esc、Enter、Tab 到「儲存」再按 Esc，焦點在那一條的「⋯」（看得到、有焦點框）；逐字稿 Esc、Tab 到「儲存」按空白鍵或 Esc，焦點在那一句。改之前都是「播放」（焦點在「儲存」時按 Esc 沒反應）。滑鼠點「取消」「儲存」（改了字、沒改字）：紀錄給「播放」，人物頁沒有播放列、回到那一條的「⋯」，逐字稿回到那一句。
  - 重建：逐字稿的「儲存」、紀錄編輯框的「儲存」「取消」有焦點時換深淺色（背景）、文字大小（前景），焦點在新的同一顆（文字大小那次焦點跳了三次）；我的筆記的展開鈕連換兩次文字大小；紀錄的時間連結；會議頁上方「分享」「匯出」「更多」「編輯」換到逐字稿再換回來（剛啟動時也是）。
  - 點擊：滑鼠點「待確認 5 題」、再點一次收起、點「心智圖」「條列」，焦點在「播放」；用詞修正滑鼠點「還原」後按空白鍵，修正沒被動到；Tab 到「接受」按空白鍵，焦點在同一條的「還原」，再按一次回到「接受」；焦點已經在「接受」上時改用滑鼠點，給「播放」。
  - 分頁列（真的按 Tab 走過去，UI Automation 設的焦點方向鍵不認）：「條列」→「心智圖」→「人物」再按回來，選取和焦點都在新的那一項；「紀錄｜逐字稿｜提問」「原文｜精簡」也是；引導的「你平常用哪個 AI？」換過去，下面的選項跟著換、焦點在新的那一項。改之前按 → app 直接結束。
  - 就地回答的卡片：鍵盤按「收合」回到那一條的「？」，滑鼠點「收合」給「播放」。鍵盤按「全部略過」，焦點在「待確認 N 題」。「送出」要整理工具，沒有真的按。
  - 人物頁：待辦的就地編輯 Esc、Enter、點「取消」、Tab 到「取消」按空白鍵、Tab 到「儲存」按空白鍵，焦點在那一條的「⋯」；Tab 到「儲存」「取消」換文字大小，在新的同一顆；「移除這個人…」「重新命名」換文字大小也是。
  - 紀錄的「人物」檢視（測試資料讓一條待辦的負責人寫兩位，兩張卡片都有）：雙擊哪一張編輯框就在哪一張（改之前一律在最後一張），Esc 回到那一張的「⋯」；Tab 到「儲存」換文字大小，焦點在「儲存」、框還在那一張。
  - 待確認：「略過」按空白鍵，焦點在同一題的「取消略過」，再按一次回到「略過」；略過第 3 題後拿掉第 1 題（後面的往前移），焦點還在原本那題。
  - 逐字稿：那一句的時間連結（背景換深色）、說話者連結（換文字大小）在新的那一句的同一顆；說話者篩選、「精簡」、「用詞修正…」也是；前景改說話者的名字（整場重讀）時說話者篩選、「精簡」有焦點，焦點照舊在它們上面。下面的主題帶（每次重畫都是新的）換文字大小，焦點在新的同一段（改之前是「播放」）。
  - 背景：主視窗焦點在「匯出」、問所有會議在前面時換兩次文字大小，前景一直是問所有會議（每 0.1 秒記前景視窗的標題）；點主視窗的標題列叫回來，焦點在新的「匯出」。
  - §11.90 的沒有變：會議頁的提問框換文字大小、問所有會議的提問框和「更多」在背景換深淺色，焦點照舊。側欄、詞彙頁換文字大小本來就沒事（不是新建的）。
  - 對話框（2026-12-30，都是真的按鍵、每按一下印焦點在哪）：分享——Tab 到「同時建立連結」按三次空白鍵，焦點都在；Tab 到「誰打得開」用 ↑↓ 換、用空白鍵展開再按 Enter 選、用滑鼠選，焦點都在；「建立連結」等伺服器 6 秒時和完成後焦點在對話框本身，Esc 關得掉；讀不到分享狀態時「再試一次」連按兩次，還是連不上時焦點在它上面。邊上傳邊打同事的名字，進度在走、字和游標都在。共用資料夾——「共用」失敗後焦點回到「共用」、錯誤寫在對話框裡；移掉一個人之後 Esc 關得掉。改之前勾一次「同時建立連結」焦點就不見、Esc 沒反應。
  - 設定（2026-12-30，真的滑鼠、按鍵）：見 §11.41。整份紀錄的編輯器：第二條的「往上移」連按兩次空白鍵（上去、下來），焦點都在同一條；用鍵盤刪掉一條，到補上來那一條的輸入框；刪光一段到那一段的「新增一條」，按 Enter 加一條、直接打字。
  - 沒驗到：人物頁的「顯示全部」（示範資料不夠多，不會出現）、提問的卡片（虛擬機不能整理，沒有提問的紀錄）、提示條的關閉（示範資料沒有提示條）、待確認的「是」「不是」（示範資料的題目都不是是非題）、播放中重建（虛擬機沒有音效裝置）、要還的時候剛好切到別的 app（時間太短，沒重現出來，照原始碼補的）。都是同一套做法。逐字稿那一句的「⋯」用 Tab 走不到（Tab 從列裡直接跳出清單，原本就是），右鍵、選單鍵照舊。

### 11.92 沒有逐字稿時的「開始轉錄」（R174，M§146、D285）

- 判斷在 `AppController`（`MeetingDetail` 不知道錄音放在哪）：`RetryTranscribes(detail)` 給會議頁那一條和 `Retry`。那一條的字和按下去做的事在畫的時候一起決定：「我的筆記」存檔只改記憶體、不重畫，按的時候才判斷的話，寫著「開始轉錄」卻拿剛打的筆記去整理（review 抓到）。`OffersTranscription(detail)` 給「紀錄」「逐字稿」兩頁。兩頁的按鈕走 `RequestRetranscribe`：沒有正式逐字稿時直接轉，畫面還沒更新、逐字稿已經有了時照舊先確認（§11.88）。
- 「逐字稿」那一頁每次重畫都是新的按鈕，明寫 id（`transcript.transcribe`，§11.91）；「紀錄」那一頁整頁 `SameAll` 就有。
- 種類的字放在 `AppDatabase.TooLong`（`Shiyin.Data` 看不到 `ServerTranscriber`），`TooLongException.Kind` 用同一個。

### 11.93 內容欄：寬度跟著視窗（R175，M§147、D291）

原本紀錄最寬 680、提問 760、靠左；會議頁上方、分頁列、搜尋列、人物頁是整個視窗寬，逐字稿的每一段也是（視窗 1,920 寬時一行一百多個字）。

- 寬度的算法在 `Shiyin.Core` 的 `PageColumn`（`MaxWidth = 1000`、`ContentWidth(scale, padding)`，同 Mac），`PageColumnTests` 對同樣的數字。
- `ReadingColumn` 多兩件事：`centered`（比欄寬還寬時放中間，位置取整數）；寬度可以給函式，每次排版問一次（文字大小改了、錄音開始了，一直留著的元件不用重建）。`Ui.Page(child, padding)` 是放進內容欄的寫法：`padding` 是外面那一層已經加的左右內距（`Border.Padding`、`Ui.Scroll`），內距在 `child` 自己身上就給 0。底色要整個視窗寬的（提示條）放在外面那一層。
- 用的地方：
  - 會議頁上方（標題、日期和與會者、各種提示）、分頁列：`DetailView` 的 `topColumn`、`tabsColumn`，這兩個一直留著，每次重畫 `InvalidateMeasure`。錄音中下面是左右兩欄，`topColumn` 的上限給無限大，照舊靠左。
  - 紀錄（條列、人物）、心智圖上面那一段、編輯會議紀錄（「取消／完成」那一列和內容）。
  - 逐字稿：搜尋列、「我的筆記」、提示條（底色照舊整個寬）、信心低的圖例。每一段在 `ListView` 裡：清單照舊整個寬（捲軸在視窗邊上、兩邊的空白也捲得動），欄寬用清單左右的內距做（`ApplyColumn`：原本的 10 加上多出來的一半），`SizeChanged`、文字大小改了重算。
  - 提問：問答、輸入列（`AskTab.InputBar` 回的就是放進欄裡的）。
  - 人物頁：上面那一塊和內容。
  - 詞彙：上限照舊 1,040，改成置中。
  - 「問所有會議」的視窗、「與我分享」裡還沒匯入的會議。
  - 還沒有會議紀錄時的說明（`NotesTabs.Placeholder`）。
- 不動的：播放條、錄音中的畫面、使用說明（另一個視窗，最寬 680 靠左）。
- 還沒匯入的分享會議（`MainWindow.Shared.cs`）：字不跟文字大小，欄寬也不跟，固定 1,000 置中（同 Mac）。
- 編輯會議開著時改文字大小：`Rescale` 等關掉編輯再做（`rescalePending`）。原本只靠關掉時的重建，逐字稿看得到的那幾段是留著用的，字停在舊的大小（這次以前就有）、左右的留白也會跟上面的搜尋列對不齊。
- 文字大小改了：`Ui.ContentScale` 的 setter 叫 `ReadingColumn.WidthsChanged()`，每一個寬度會變的欄（建的時候記弱參考）重新量。裡面的東西沒變時 WinUI 不會自己重排，留在畫面上沒有重建的欄（逐字稿的搜尋列、提問的輸入列、「問所有會議」）會停在舊的位置（虛擬機：文字從最大調到最小，搜尋列還在原地）。
- 驗證（2026-12-27，虛擬機、螢幕暫時調成 1,920 寬、示範資料）：1,920 寬的紀錄、逐字稿、提問、心智圖、編輯會議紀錄（滑鼠點開）、詞彙、人物頁、「可能聽錯的字」提示條（底色整個寬、字在欄裡）、模擬錄音（標題靠左，停了回到欄裡）、還沒有會議紀錄的那一場；「問所有會議」拉到 1,500 寬；文字大小 3 級 → −1 級（逐字稿、提問，每一列都跟著動）；1,100 寬跟原本一樣。審查之後補驗：「還沒有精簡版」的說明（整欄）、編輯會議開著時改文字大小再關掉（字和欄寬都是新的）、「問所有會議」開了又關掉後馬上改文字大小（沒有出錯）、逐字稿捲到中間把視窗拉窄再拉回（每一段的上下位置不動）。沒看的：淺色（只改位置）。
- 驗證（2026-12-28，虛擬機 1,920 寬）：還沒匯入的分享會議（Mac 上開假的雲端伺服器、SSH 通道接進虛擬機，一個帳號分享給另一個）1,880 寬標題和按鈕在中間那一欄、1,100 寬貼左。拉視窗的工作量（2,000 句的逐字稿，視窗 1,400～1,880 寬一次 20 點來回三輪，DEBUG 版每一步用掉的 CPU 時間，各量三次）：6.4.2 是 49、66、66 毫秒，現在 84、74、70 毫秒，差不多（這個範圍兩版的欄寬都已經到上限，只是整欄跟著移動）。
### 11.94 側邊欄、橫幅裡放不下的字（M§22.2）

橫的 `StackPanel`（`Ui.Row`）給每個子元件無限寬：放不下的字不會換行、不會加刪節號，直接被上一層切掉，排在後面的整個看不到。中文都放得下，英文在側欄（固定 300）和 1,000 寬的視窗就會。

- `ShrinkRow`（`Ui.cs`）：橫的一排，放不下時只有其中一個（第 `flexible` 個）變窄、自己加刪節號或換行，其他的照自己的寬度留著。`Elastic` 是另一個可以縮短的子元件（進度條）：會變窄的那一個一行放不下時，它先從 `MaxWidth` 縮到 `MinWidth`。收起來的子元件不算間距；要放在寬度有限的地方（上一層給無限寬時量不出放不下）。
- 用的地方（做法同 Mac）：
  - 會議列、資料夾展開的會議的「日期＋狀態」（`StatusLine`）：日期、狀態的名稱、百分比三段（`MeetingStatus.LabelParts`，合起來就是 `Label`），名稱截、百分比留著。兩種列都記著現在顯示的整句（`RowView.Label`、`PeekView.Note`），變了才重設。
  - 「與我分享」的「分享者 · 日期」：截分享者、日期留著。
  - 轉錄中的橫幅（`DetailView.StatusBanner`）：說明換行、進度條 160 縮到 60（讓出來的寬度多留 1：TextBlock 拿到剛好自己一行的寬度，縮放不是 100% 時可能折行）。原本英文「Transcribing on the enterprise server 15%, about 15 min left」被切在「about 15」，進度條整個看不到。
- `BannerPanel`（`Ui.cs`，`DetailView.Banner` 用）：橫幅裡「說明＋右邊的按鈕」。平常同原本的兩欄（按鈕照自己的大小、說明拿剩下的）；剩下的寬度讓說明在 `lines` 行內放不下時（算法同 Mac 的 `BannerLayout`），按鈕換到說明下面一行、靠右。會議狀態的橫幅給 2（失敗的原因 3）；其他的橫幅（垃圾桶、公司規定刪錄音、沒存到的筆記…）說明自己會一直換行，給 0：只在說明不到 180 寬時才換。原本英文三顆按鈕時說明只剩一百點左右。原本用的三欄 Grid 第一欄是空的、欄距照算，有按鈕的橫幅說明比沒有按鈕的往右 12；現在都從內距 14 開始（同 Mac）。判斷放不放得下時多留 1（同 `ShrinkRow` 的 `WidthSlack`）。
  - 有轉圈的橫幅（整理中、正在套用編輯、正在改用拾音雲端、輔助工作）：轉圈和說明放兩欄（`StatusBanner` 的 `Working`，`Ui.Split`），說明才會換行（2026-12-30）。原本是橫的 `StackPanel`，英文「Revising the meeting notes from your answers with OpenAI-compatible API…」在小螢幕開 150% 縮放時（視窗最窄到 837）後半段被切掉。
  - 逐字稿上面「N 處可能聽錯的字」那一條也用它（給 1：說明要整段放得下一行）。原本英文、最窄的視窗「Accept All」被切掉（2027-01-01）。
- 側欄最下面雲端紀錄的狀態列（`CloudRecordsUi.SidebarStatus`）：圖示、訊息、右邊的連結三欄，訊息在中間拿剩下的寬度、最多兩行。原本圖示和訊息一起放在照內容寬度的那一欄，英文的訊息把「管理…」「重試」擠到側欄外面。
- 驗證（2026-12-28，虛擬機，英文介面、視窗 1,000 寬，假的雲端和公司伺服器經 SSH 通道）：
  - 側欄：會議列「12/28 Transcribing on the enterprise… 11%」、展開的會議「…on the ent… 11%」、等公司伺服器有刪節號；分享者是 31 個字的名字（名字截掉、日期完整）；方案沒有雲端紀錄（兩行、「Manage…」在）。
  - 橫幅：公司伺服器排隊一行；轉錄中 11% 說明兩行、進度條 60、兩顆按鈕完整（淺色也看過）；等公司伺服器兩行；免費方案排隊（三顆按鈕）、雲端的額度用完（三顆按鈕、說明兩行）按鈕在下一行、說明完整。
  - 中文介面：列上「12/28 企業伺服器轉錄中 26%」；橫幅轉錄中一列（進度條在說明右邊）、免費方案排隊三顆按鈕一列、已取消一列，跟原本一樣；雲端的額度用完說明兩行、按鈕在下一行（原本說明被擠成三行）。

### 11.95 推薦用拾音雲端轉錄、「先不用」（R176、R177，M§148、D292、D293）

- 判斷 `Shiyin.Core/Transcribe/CloudSpeedOffer.cs`（純函式）；會議頁那一行的狀態和按下去的步驟 `Shiyin.Services/CloudSpeed.cs`（會議頁每秒問一次；`info` 真的轉得慢時才問、問到就記住，問不到 10 分鐘後再問）；畫面在 `Views/DetailView.cs` 轉錄中那一條，確認用 `ContentDialog`（開之前先收起舊的）；換過去是 `JobRunner.TranscribeOnCloud`。
- 上傳的是 16 kHz 單聲道 WAV（一小時約 115 MB），網路慢時上傳就要好幾分鐘：說明只寫「通常幾分鐘」，不寫確定的數字。
- 說話者辨識也在雲端做，聲紋跟結果一起回來（R50.6），不用另外在這台電腦跑。
- 加速的種類（R176.10）：在這台電腦轉錄完成時看實際載入的 whisper（`UseGpu` 而且真的有顯示卡裝置）、Qwen 的執行檔和 `GpuAcceleration.Kind`：`nvidia`、`amd`、`intel`、`none`，記每種轉了幾秒。後台 `usage_daily` 加 `accel_nvidia`、`accel_amd`、`accel_intel`、`accel_none` 和 `cloud_speed_*` 七欄（`migrate-cloud-speed.sql`）。加完是 92 欄，D1 一張表、一次綁定的上限都是 100：**只剩 8 欄**，下次要加統計先另開一張表。只有 Windows 送，Mac 的格式不變。
- 剩餘時間的起點是進度開始走的時候（`RunningJob.Advance`），不是工作開始的時候；進度退回去（顯示卡出錯、改用處理器重轉）就重新記。
- 測試：判斷表；換過去、額度不夠時這台電腦接著轉、重開後照樣在雲端、改回這台電腦之後重開不會又去雲端、之前改在這台電腦重試的照樣換得過去、剛好轉完（`EnterpriseTests.CloudSpeed.cs`、`CloudSpeedTests.cs`）；引導「先不用」的兩種情況；介面文字 `l10n.py windows-check`。
- 虛擬機：`fake-cloud-server.py`（多 `freePlan`、`limits`，`--max-meeting <分鐘>`、`--minutes-left <分鐘>`、`--reserved <分鐘>` 模擬別台正在轉、把額度佔走）、`--set cloudSpeedMinutes=<分鐘>` 把 15 分鐘的門檻改短（只在 DEBUG）；看沒登入、登入中、額度不夠、換過去、「改在這台電腦轉錄」、深淺色、中英文、窄視窗。控制通道 `cloudspeedrow <會議 id>`（那一行現在的樣子、剩餘時間、payload）、`cloudspeed <會議 id> [信箱]`（同按按鈕；信箱給假雲端的登入）、`cloudspeedno <會議 id>`（不用、知道了）。

### 11.96 CLI 的模型清單（R179，M§19.7）

- 問法、讀法同 Mac：`ClaudeCli.Choices`（stream-json 的 `initialize`）、`CodexCli.Choices`（`codex debug models`）。清單是 `LLMModelChoice`（代號、名稱、建議），`ILLMBackend.ListChoices` 預設用 `ListModels` 的代號當名稱，Antigravity、API、公司伺服器照舊。逾時 30 秒；執行不了、結束代碼不是 0（Codex）、看不懂都是空的，照舊可以自己輸入。
- 選單（`SettingsWindow`）：名稱在左、代號在右（快捷鍵的位置，`MenuLook.Hint`），名稱同代號時只寫一次。有建議時分「建議」「其他」兩段。每次打開重新問、先顯示上次的（還沒問到過、上次問不到時從「正在取得模型清單…」開始）；連開兩次只用最後一次的；沒問到或跟上次一樣就不重畫。開在按鈕下面、靠右對齊，放不下時 WinUI 自己換位置。清單跟著那一頁，換整理工具、網址、key 會重畫整頁、從頭問。
- 有沒有「選擇」：找得到那個 CLI（`HasTool`，含 Codex 桌面版附的）才有。`HasTool` 記 30 秒，按「重新檢查登入狀態」時跟桌面版的快取一起忘掉（`AppHost.ForgetTools`）；原本沒裝、這次找到了就重畫整頁，「選擇」馬上出現。
- 選單關掉就取消，不留著還在跑的 CLI。選了直接存（選單開著時整頁剛好重畫的話，原本的輸入框已經不在畫面上）。
- 測試：`LLMTests.ClaudeModelChoicesComeFromTheInitializeResponse`、`CodexModelChoicesSkipHiddenModels`、`CliModelListsAskTheTool`（假的腳本：參數、stdin、結束代碼不是 0、沒有安裝）。
- 虛擬機（2026-12-29，官方的 arm64 原檔）：Codex 0.180.0 沒登入也列得出 12 個、隱藏的 3 個不列，約 0.8 秒；Claude Code 2.1.358 沒登入時只有 Opus、Fable、Sonnet、Haiku，不分建議。登入後的清單用假的 `claude.exe` 重播：分兩段、選了填代號並存起來；很慢、問不到、上次問不到再打開、換成 Codex 再換回來、深淺色、英文；剛裝好按「重新檢查」、關掉選單後 `claude.exe` 結束。

### 11.97 播放時捲走就先不跟（R20.3.2，M§21.12）

- 規則同 Mac（兩邊各有一個 `PlaybackFollow`，測試是同樣的情況）：播到下一句捲過去；正在播的那一句被捲出畫面就不跟、右下角出現「回到播放位置」；按了、自己捲回來、換了播放位置（時間軸、時間點，包括跳到正在播的同一句）再繼續跟。暫停、改字、那一句沒列在清單裡（說話者篩選、精簡版藏起來）時沒有按鈕、也不捲；跳到這種句子時記著，播到列著的那一句再捲過去。兩處不同：暫停時換了位置、兩秒內按播放（還沒播過的隔多久都一樣），Windows 直接捲過去（分不出是 MediaPlayer 晚開始播），Mac 之前捲走了的話是出現按鈕；已經捲走時開始改字，Mac 留著「回到播放位置」，Windows 收起來、改完再出現。
- 判斷都在 `Shiyin.Core/Model/PlaybackFollow.cs`（不碰畫面，`PlaybackFollowTests`）；`TranscriptTab.Follow` 播放中每 0.2 秒問一次，量那一列露出多少（三成以上算看得到，比清單還高的長句佔到清單的三成就算）。
  - 換了播放位置：`Player` 跳過（`Seeks`、`Sought`）而且播放時間已經到那裡。MediaPlayer 晚一點才到新的位置，還沒到就捲會先閃回原本那一句；兩秒還沒到就不等了（在「紀錄」跳的，切過來時早就播過去，之後剛好播到那個時間不能算）。同一句不看時間差：畫面卡一下也會差很多，不能把使用者捲走的拉回來。
  - 帶使用者去看別的地方（點出處、「跳到第一處」、搜尋的上一個、下一個，`TranscriptTab.Look`）：之前的跳轉、清單重排（為了露出那一句取消了說話者篩選）都不再捲回正在播的那一句，等清單排好再看它還在不在畫面上。
  - 錄音壓縮好換檔案（`MainState` 的 `AudioReplaced`）：接回原本的位置不算跳過（`Player.Seek` 的 `restoring`），重新載入時歸零的那一下也不記。
  - 清單自己變了（視窗大小、打開「我的筆記」、文字大小、篩選、原文／精簡）：正在跟的照樣跟，捲走的照樣不跟。捲過去之後 0.6 秒內不判斷，清單還沒排好。
- 按鈕：`Ui.Floating`，錄音畫面的「回到最新」也用同一個。平台按鈕的底是半透明的（深色只有 6%），直接疊在內容上時後面的字會透出來跟按鈕的字疊在一起，所以外面包一塊實心底。
  - 底色用平台的主題資源（XAML 的 `{ThemeResource SolidBackgroundFillColorQuarternaryBrush}`：淺色白、深色 #2C2C2C、對比主題是視窗的底色），不用 `Ui` 裡其他底色的做法（聽 `ActualThemeChanged`）：元件拿下來再放回去之後 WinUI 就不再送這個事件（2026-12-29 虛擬機：錄音中看別場再回來、換成深色，白字在白底上）。
  - 收起來時焦點剛好在按鈕上，給「播放」（`Reuse.LeaveToPlay`）。不處理的話 WinUI 給下一個可以按的，也就是時間軸上的議題，接著按空白鍵會跳到那個議題的開頭，不是暫停。
- 虛擬機沒有音效裝置，MediaPlayer 播不了：DEBUG 的 `playerclock on` 換成假的播放（不出聲、照真的時間走），`state` 的 `follow` 是正在播的那一句、看不看得到、按鈕出現了沒（§15.3）。
- 雙擊文字進編輯（R105.4）：可以選取的 `TextBlock` 自己吃掉雙擊（選一個詞），`DoubleTapped +=` 收不到，要 `AddHandler(…, handledEventsToo: true)`。Windows 版從一開始就雙擊不進去，驗這一項時才發現。拖曳選字、點一下不會進編輯。別句改到一半時不換過去、框裡的字跟那一句現在的字比，規則同 Mac（M§79，`Shiyin.Core/Model/SegmentEdit.cs`、`SegmentEditTests`）；那一句的字變了，正在改的那一列重建（`EditorLook`），「儲存」、選單拿到的才不是舊的那一份。
- 虛擬機（2026-12-29，400 句、27 分鐘的假會議，真的滾輪、滑鼠、鍵盤）：
  - 播到畫面外的下一句會跟著捲；往前、往後捲走，出現按鈕，換了好幾句位置都沒動；按按鈕、自己捲回來、跳到別的時間（包括正在播的同一句）都接著跟。暫停時沒有按鈕，暫停時捲走、再播放才出現。
  - 換原文／精簡、篩選說話者、打開「寫筆記」、視窗縮小、文字放大：在跟的照樣跟，捲走的沒有被拉回來。切到紀錄再回來、換一場、右鍵改字中都對。
  - 播放中按校正建議的「跳到第一處」（沒篩選、那一句被篩選藏起來）：停在那一句，換過一句也沒有被拉走。捲走時真的壓縮一次換檔案（`1.wav` → `1.m4a`）：繼續播、捲動位置沒變。在「紀錄」跳到 0:12、換一場再回來從頭播、捲走：播過 0:12 沒有被拉回。搜尋的上一個、下一個也停得住。
  - 改到一半：雙擊、右鍵別句都不換過去、提示寫得出是哪一句；用說話者篩選、精簡版藏起來時，右鍵「編輯這一句」帶到那一句。編輯中按「全部接受」：還沒打字的框換成新的字（那一句被篩選藏起來時也是），接著打、改回原本的字都存得對；刪掉正在改的那一句：沒打字的編輯收起來，打過字的按「復原」接著改。
  - 淺色、深色、對比主題（夜空，看的是「回到最新」那一顆）、英文介面的按鈕都看得清楚；用滑鼠、鍵盤按，或焦點在按鈕上時自己捲回來，焦點都在「暫停」，再按空白鍵是暫停。

### 11.98 錄音中往上捲，不被新的字拉回去（R2.2）

- 有人一直在講話時，辨識中的那一句一秒更新好幾次。原本要整個捲完才算「使用者捲走了」，捲到一半剛好進來一次就被拉回最新：虛擬機用一段連續講話的錄音往上捲 6 次，3 次捲不上去。
- 規則改成跟 Mac 一樣（`LiveFollow`，M§25.4）：還在捲就算，離開最底下（40 點）那一刻就不跟；捲回最底下再跟；字變多、變少、重新換行造成的位移不算。判斷在 `Shiyin.Core/Model/LiveFollow.cs`（`LiveFollowTests`）。
  - 剛滾了一格滾輪（往上）、手指或觸控板剛開始拖的 0.3 秒內先不拉：畫面下一格才開始動，這時拉一次，那一下就不見了。
  - 點了回答的出處是從最底下捲上去，頭幾格還在 40 點以內，不能當成「回到最底下」又跟起來。
- 虛擬機（2026-12-29，同一段錄音 1 倍速、3 倍速，真的滾輪）：各往上捲 6 次都停在原地、出現「回到最新」，按了回去；沒人捲的 8 秒看了 68 次都在跟。點出處、看別場再回來、視窗變窄變寬、文字放大縮小，在跟的照樣跟、往上看著的照樣停著。

### 11.99 錯誤只認固定的代號（R180，M§149、D297）

規則、代號、說明文字同 M§149。Windows 的做法：

- 共用的流程是 `Shiyin.LLM/CliFailure.cs`（`CliRun.Retrying`、`CliAttemptException`），每種工具的原因在 `Backends.cs`、`CodexStatus.cs`，登入狀態在 `CliLoginStatus.cs`（設定頁和失敗之後問的是同一份）。
- 一問一答的子程序：`ProcessRunner.Talk`，標準輸入是 `ProcessInput`（收到回答再 `Write`，問完 `Close`）；問完 3 秒還沒結束就結束整棵子程序樹。
- 有沒有網路：`NetworkStatus.Probe`（`Shiyin.Core/Localization/NetworkStatus.cs`）。連不連得到看例外的種類（`NetworkStatus.IsUnreachable`：`HttpRequestException` 的 `HttpRequestError`、`SocketException`、逾時）。
- 恢復時間照 app 的介面語言和這台電腦的時區寫（同 Mac 的格式）。
- Windows 的整理工具還沒送畫面的圖片（SC4），沒有「不帶圖再試」；`--effort` 的規則同 Mac。
- 從 AI 工具移除（M§149.6）：設定檔的位置同 `McpClients`（`CLAUDE_CONFIG_DIR` 或 `%USERPROFILE%\.claude.json`）。
- 即時逐字稿開頭的標點（M§5.3）Windows 不用做：整句重認（§7），標點跟著那一句，不會被分到下一行；只有句號的那種在辨識時就拿掉（§7 的 `SpeechText.Words`）。
- 設定頁「測試整理工具」的結果、「狀態」那一列用 `Ui.Bar`（會換行）：失敗的說明多了工具自己的訊息，放在橫的 `StackPanel` 會被切掉；英文的「沒有安裝」也會把重新檢查的按鈕擠出去。
- 圖示加一段說明的地方同理用 `Ui.Split`：「從網址匯入」的說明（原本 yt-dlp 的訊息只看得到第一行）、帳號頁「重新登入」旁邊的錯誤、會議頁上方的三條（以前的版本、待確認處理完、文件有變動，視窗窄的時候）。
- 驗證：`dotnet test`（`CliFailureTests`、`LLMTests`、`MediaImportTests`、`McpTests`）；虛擬機：開 app 之前把放假 CLI 的資料夾加在 PATH 最前面（`claude.exe`、`codex.exe`、`agy.exe`；`--set debugToolDirectory=` 只有 yt-dlp 會看），看會議頁的橫幅和按鈕、設定頁的登入狀態。

### 11.100 改到一半的字不會不見（R20.6、R85.9、R112.8、R160.22，M§21.15、§74、§60.2、§86、§140、D298）

規則同 Mac。Windows 的做法：

- 正在改的那一條紀錄：`Shiyin.Services/NoteItemEditing.cs`（`AppController.NoteItems`），會議頁、人物頁共用，不碰畫面（`AppTests.NoteItems.cs`）。`Settle` 跟上新的紀錄、`Restore`／`RestorePerson` 接回來、`Save`、`Cancel`、`DismissLost`。
- 框：`Ui/NoteItemBox.cs`，兩頁各一個。`TextChanged` 是之後才來，所以重畫、存檔、結束之前都先讀一次 `box.Text`。人物頁打字中先不重畫，那一條在別處變了（改了說話者的名字）、框還沒動過時用 `Sync` 換成新的字，不然存的時候蓋回舊的。
- 待確認的回答：`ReviewDraft` 照題目走的規則同 Mac（M§31.2）。輸入框用 `Ui/AnswerBoxes.cs`，每一題（和「不是」後面的更正、說話者的「是誰？」）一個，重畫時一直是同一個，換了深淺色才重建、字帶過去；原本每次重畫都新建，舊的框晚到的 `TextChanged` 還會照舊的題號寫到別題。題號要變了、要存、要送出、按了「是」「不是」「略過」之前先收一次（`Collect`）；再按一次「不是」留著現在填的更正。同一題在待確認那一頁和那一條下面的卡片都看得到時，在一邊打，另一邊跟著。
- 打字中整頁先不重畫（`NotesTabs.PageKey` 沒變時），所以會改變畫面的狀態都要放進 `PageKey`：漏了展開的那一條（`ReviewDraft.Expanded`）時，在輸入框打字時點別條的「？」，卡片要等到離開輸入框才出現（2026-12-30 虛擬機）。
- 整份紀錄的編輯器（`NotesEditor`）：`FlushEditor` 收掉之後要補一次重畫。沒改過的不用存、沒有人重畫：按 ✕ 收到系統匣再打開、點側欄裡展開的同一場、「編輯會議…」取消之後，畫面上還是那個編輯器，再打的字按「完成」沒反應、換頁就不見（6.6.2 以前，2026-12-30 虛擬機重現）。開著時換深淺色、文字大小用同一份內容重建（`Restyle`）：顏色是建的時候給的，深色裡「取消」會變成黑底黑字。
- 停止回答時把問題放回輸入框：`AskDrafts.Field.PutBack`，已經在打下一題的不蓋掉（M§136.7）。
- 有換行的條目（在 Mac 打的、整理工具寫的）：單行的 `TextBox` 設 `Text` 時只留第一行，存了後面的就不見。`InlineEditor.SetText` 有換行時先開 `AcceptsReturn`；這種框自己會收 Enter，所以「Enter 儲存」接在 `PreviewKeyDown`。整份紀錄的編輯器也用它。
- 結束時存：`Program.FlushDrafts`（主視窗、自訂範本、提問）。結束拾音、更新重開會叫；登出、關機、Windows Update 重開不走那條路，系統只送 `WM_ENDSESSION`（`wParam` 不是 0 才是真的要結束），用 WinUIEx 的 `WindowManager.WindowMessageReceived` 接在主視窗上（藏在系統匣時也收得到），同一下把設定也寫好。
- DEBUG：`noteitem draft|save`、`personitem edit|draft|save|cancel|delete <第幾條> [文字]`；`state` 的 `noteItemEdit`、`noteItemDraft`、`lostNoteDraft`、`askDraft`、`askAllDraft`。
- 驗證（虛擬機）：改到一半換分頁、換會議、收到系統匣、換深淺色、換文字大小、結束再打開；登出用 `SendMessageTimeout` 對拾音的每個視窗送 `WM_QUERYENDSESSION`、`WM_ENDSESSION`（`wParam` 1）再直接結束程序，對照組不送就沒有存到。注音組字中的 Enter、Esc 會先被輸入法收走，拾音收不到（`PreviewKeyDown` 也不會來），不用另外處理；測的時候按鍵要在同一次送完，中間換過前景的話字會先確認，那一下 Enter 就真的送出了。

### 11.101 設定做減法（R181，M§150、D303）

哪些一直開著、哪些合在一起、哪些平常不出現同 Mac（M§150）。Windows 的做法和不同的地方：

- **沒有的**：說話者辨識的模型（沒有 Nemotron-3）、系統的即時動態、在 Dock 顯示、翻譯、環境檢查、更新網址、截圖和字幕的快捷鍵。「麥克風權限設定」留著：Mac 沒收到聲音時錄音畫面會帶去系統設定，Windows 沒有別的地方能開。開關和選單從 29 個變 21 個。
- **一直開著的**：`TranscriptionOptions` 固定 `Diarize`、錄兩邊時 `EchoCancel`；以前存在 `settings.json` 的 `diarize`、`echoCancellation`、`autoDetectLanguage` 不讀也不刪。
- **合在一起的開關**：`Shiyin.Services/MergedSwitch.cs`（測試的例子同 Mac）、`SettingsWindow.Merged`。就地改、不重畫整頁：開關的動畫、焦點都留著；按「全部打開」之後那一行收起來，焦點給上面的開關。「偵測到線上會議時」選「不用管」時，「自動停止錄音」那一塊換成另一種說明（§11.104）。
- **這台電腦留多久的錄音**：`localAudioDays`（0 是全部留著、7、30、90），選單一個（M§150、R181.6）。
- **排法**（R181.9）：`Ui.Setting(控制項, 小字)` 左邊標題和一行小字、右邊開關或選單，同 Windows 11 的設定和 Mac 的設定頁。原本是標題、開關、小字三行直排，小字離下一個標題太近，分不出是誰的說明，一頁也長得多。
  - `SettingRow`：剩給字的不到 200 點（而且字放不下）時，控制項換到下面靠左（視窗 720 寬時的選單）。
  - 「開啟／關閉」在開關左邊、開關貼齊右邊，切換時不會左右移；不能改的時候標題一起變淡。
  - 匿名使用統計的視窗也是同一種（標題、說明在左邊，開關在右邊）。
  - 標題從控制項的 `Header` 拿出來，名字改放 `AutomationProperties.Name`：朗讀、UI Automation、重畫時找回焦點（`Reuse.KeyOf`）都認它。
- **搜尋**：一項都對不上時，導覽裡一行「找不到「…」」（`NavigationViewItemHeader`，放在 `MenuItems` 最後）。
- **「把會議存到雲端」按了取消**：開關留在開啟，看起來像打開了，其實沒有。取消時沒有東西變，`RefreshCounts` 不通知畫面，那一頁沒有重畫（虛擬機重現，加了「沒變就不通知」之後一直都有；Mac 沒有這個問題）。取消時自己重畫那一頁。
- 驗證（2026-12-31，虛擬機，UI Automation、真的滑鼠和按鍵）：每個開關關了再開、選單換過再換回，跟 `settings.json` 對；以前只關掉一部分的（標記重點、會議結束、檢查可能聽錯的字）照舊、寫得出來、「全部打開」；選了鏡像、同意過從網址匯入的看得到，改回官方、撤回同意之後收起來；錄音中三組快捷鍵、關掉馬上放、只關標記重點的只有兩組、停止後剩一組；↑↓ 換選單、空白鍵按開關、按「全部打開」之後焦點停在原來的地方；快捷鍵被別的程式佔走時寫出來、放掉之後再打開這一頁就拿回來；有認識的人時的重錄、刪除、全部刪除；匿名使用統計的視窗；接假的雲端看帳號頁。淺色、深色、對比主題、中文、英文、900 和 720 寬、720×500 都截圖看過。

### 11.102 逐字稿一次選好幾句（R182，M§151、D304）

規則、文字、快捷鍵（⌘ 換成 Ctrl）同 M§151；選取的規則是 `Shiyin.Core/Model/SentenceSelection.cs`（標準答案 `util/selection.json`、`util/copy-lines.json`），畫面在 `TranscriptTab.Selection.cs`、`SelectionBar.cs`。以下是 Windows 的做法和不一樣的地方。

- **收點擊**：整列用 `AddHandler(…, handledEventsToo: true)` 收 `PointerPressed`（滑鼠）和 `Tapped`（觸控、筆：手指按下也可能是要捲）。可以選取的文字、時間和名字的按鈕會先處理按下，所以用掉這一下之後要 `ReleasePointerCaptures()`（按鈕放開時才不算按下、文字不會開始選字），反白的字也清掉。
- **選取中蓋一層**：說話者和文字上面有一塊透明的 `Border`（`RowParts.Cover`），平常 `IsHitTestVisible = false`，選取中才打開：點一下是選這一句，不是改名、選字、「接受」。時間和「⋯」不蓋，照樣能按。
- **列的狀態**：一列的零件放在 `slot.Tag`（`RowParts`），選取變了只改建出來的那幾列的底色，不重建。選起來的用 `AutomationProperties.ItemStatus`「已選取」告訴螢幕閱讀器。對比主題沒有底色，改成一圈框；選取中只框選起來的。
- **鍵盤**：主視窗的 `root.PreviewKeyDown` 在選取中、焦點在會議頁又不是輸入框時先交給 `TranscriptTab.HandleKey`。要用 Preview：Ctrl+Delete 平常是把會議移到垃圾桶的加速鍵，選取中是刪句子。側欄、輸入框、對話框裡的鍵照舊。同一個地方擋按住不放的 Delete（`KeyStatus.WasKeyDown`）和剛用鍵盤刪掉句子一秒內的（`JustDeleted`）：不然會接著把會議一場一場移到垃圾桶。
- **焦點**：選一句時焦點給那一列，之後的 Delete、Ctrl+C 才不是搜尋框的字；從選單開始選時等選單把焦點還完（`DispatcherQueuePriority.Low`）再給。收起下面那一條之前，焦點在它的按鈕上就先給最近點的那一句，不然會跑到「播放」，接著按空白鍵就開始播。從「是誰說的」選單選的也是：WinUI 在選單關掉後把焦點還給打開它的按鈕，等還完才收那一條（`EndAfterMenu`）。
- **「是誰說的」** 往上開（`TopEdgeAlignedLeft`）。刪光後的「復原」放在空白頁「開始轉錄」左邊；選取中雲端不套用別台的版本（`DetailView.Editing`）。底部提示往上讓 60（`LiftNotices`）。離開分頁、看人物用 `root.Unloaded`（重新放進畫面時也會來，看 `IsLoaded`）。
- **改句子的框**：游標已經在最前面、最後面時，輸入框用不到的方向鍵、Home、End、Page Up、Page Down 會漏給清單，焦點就跑到別句去（原本就有的）；在框上擋掉。
- **驗證**（2027-01-01，虛擬機，真的滑鼠、按鍵、模擬的觸控；state 的 `sentences`、`lines`）：Ctrl、Shift、直接點、點兩下、點名字、時間、「接受」、「⋯」；右鍵和下面那一條的拷貝、是誰說的、刪除、復原；Esc、Delete、Ctrl+Delete、Ctrl+C、Ctrl+A 和在搜尋框裡按同樣的鍵；換篩選、精簡、分頁、會議、人物；改到一半、從選單編輯、拆成兩句、開別的對話框；播放中不捲、結束後到下一句捲過去；垃圾桶裡；最後一句捲得到那一條上面；長按選單開始選、手指點、滑動是捲；按住 Delete、Ctrl+Delete 不放，會議都還在；刪光 65 句按「復原」一字不差。2,080 句：全選 43 毫秒、刪除 0.3 秒、復原 0.55 秒。淺色、深色、對比主題、英文、最窄的視窗、最大的字都截圖看過。

### 11.103 從那個字開始播（R183，M§152、D305）

時間怎麼估同 M§152（`Shiyin.Core/Transcribe/WordTiming.cs`，標準答案 `util/word-times.json`）；那一句的聲音用 `Shiyin.Services/AudioLevels.cs` 讀（先轉 16 kHz，每 10 毫秒一格音量）。

- **點到哪個字**：`TextBlock` 沒有「這一點是哪個字」。`WordAt` 用每個字前面那條線的位置（`ContentStart.GetPositionAtOffset(i).GetCharacterRect`，寬度是 0）二分找：先找哪一行、再找哪個字。行尾要從下一個位置往回看，往前看已經是下一行的開頭；表情、罕用字是兩個 UTF-16，點在右半邊要往前收一格。句子右邊、下面的空白不算。
- **右鍵點在哪個字**：有 `ContextFlyout` 的元件收不到 `ContextRequested`（平台先開了選單）。改記 `RightTapped`、`Holding` 的位置，兩個都比選單的 `Opening` 早；選單關掉就忘掉，鍵盤、「⋯」打開的從句子的開頭播。
- **Alt 點**放開 Alt 之後視窗不會跑進系統選單（中間點過滑鼠）。右 Alt（AltGr）在某些鍵盤等於 Ctrl+Alt，不算。
- **DEBUG**：`charat <句子 id> <第幾個字>` 回傳那個字在螢幕上的框（實際像素），配合真的滑鼠點；state 的 `wordPlay`。
- **驗證**（2027-01-01，虛擬機）：單聲道、雙聲道各 30 個字，點到的字全對，估的時間差中位 0.2 秒、75% 在 0.43 秒內（同一批字 Mac 是 0.23、0.25 秒）；英文、標點、表情、罕用字、換行、句子右邊的空白、點兩下、選取中按 Alt 點、最大的字。

### 11.104 偵測到開會時自動開始錄（R184，M§153、D306）

規則、時間、文字同 M§153，以下是 Windows 的做法和不一樣的地方。

- **誰在開會**：`Shiyin.Services/MeetingCalls.cs`（同 Mac 的同名檔，標準答案 `util/meeting-calls.json`）。`MeetingDetector` 每 2 秒把在用麥克風的程式交給它，事件變成 `Prompt`（`Start`、`AutoStart`、`Stop`）或 `Brief`；同一次的 `Brief` 排在前面。在用麥克風的程式怎麼看出來見 §12.4。
- **設定**：選單「偵測到線上會議時」（`MeetingDetector.Mode`，兩個鍵同 Mac）。選了就重畫這一頁，三種各有說明。Windows 沒有權限要先問。
- **倒數**：`MeetingStartCountdown`（`AppHost.MeetingStart`），每 0.5 秒看一次。會議結束的倒數（`MeetingEndCountdown`）又有會議 app 用麥克風、在設定關掉自動停止時馬上收起（`Allowed`）；「繼續錄」是 `Continue()`，記下是哪一場。
- **顯示**：`PromptContent`（`MeetingPrompts.cs`）是一個提醒的字、按鈕、期限，島和右下角的小視窗畫同一份，換秒數時只換字。自動開始的倒數不用系統通知：島關著一律用小視窗（`MeetingPromptWindow`：寬 460 放得下英文的三個按鈕，高度照內容、字變大時跟著長）。瀏覽器的、一般的提醒照舊用系統通知。小視窗有標題列，按 ✕、Alt+F4 關掉當成「這次不用」（`AppWindow.Closing`，程式自己收起時不會觸發）：不能關掉了還照樣開始錄；會議結束的倒數關掉照舊跑完。
- **開始**：`AppController.StartRecording(folder, app, automatic)`。自動開始的發 `StartedAutomatically`：主視窗在前景時不換畫面；不在前景時換到錄音中的會議，視窗縮小或收在系統匣照舊，不叫出來。開始不了發 `StartFailed`（`Prompt.StartFailed`），一樣寫在島或小視窗；原因在主視窗的對話框，收在系統匣時按「打開拾音」才打開。
- **不到 1 分鐘**：`AppController.DiscardBrief`。還沒進資料庫的動作由主視窗回答（`InUse`：筆記打到一半、提問還在回答）。停止之後 `RecordingFinished` 看是不是這一場：是的話放垃圾桶、動態寫 `brief`、發 `Discarded`（畫面還停在那一場就回到原本看的），不排轉錄、不算統計。
- **DEBUG**：`--set debugRecordFile=<音檔>`（用檔案當錄音，虛擬機沒有音效裝置；給不存在的檔案就是開始不了）、`--set meetingStartCountdownSeconds=20`；`meetingapp zoom.exe on|off`、`meetingaction <id>`（小視窗開著時按小視窗的）；state 的 `meetingStartCountdown`、`meetingPrompt`、`meetingMuted`、`meetingWatching`。
- **測試**：`MeetingCallsTests`（標準答案、哪些 app 可以自己開始、三種設定、倒數、改成不用管、同一個 app 好幾個名字、哪個程式在收音、過期的使用紀錄）、`AppTests.AutomaticRecordings`、`AppTests.MeetingRecordingThatCannotStart`、`AppTests.UntouchedRecording`、`ServicesTests.MeetingEndCountdownStopsOnlyTheSameRecording`。
- **驗證**（2027-01-01，虛擬機，`debugRecordFile` 當錄音、`meetingapp` 當會議 app）：倒數 → 自動開始（設定只錄麥克風的也兩邊都錄）→ 不到 1 分鐘進垃圾桶、回到原本的會議、沒有轉錄、沒有再說會議結束；「馬上開始」、標過重點的不丟；「不要再提醒」；倒數中不用麥克風就收起、又連回來取消結束的倒數；自己停掉的用問的、不再自己開始；拾音在前景時不換畫面；縮小、收在系統匣時不跳出來；島、小視窗（中英文）；設定的三個選項存的鍵。審查的修正另外走過：一個 app 很快就停、Teams 還在開就不丟；按「繼續錄」之後只提醒；倒數中 Teams 不蓋掉 Zoom、取消後換它；開始不了時島上說一聲、真的用滑鼠按「打開拾音」主視窗到最前面看得到原因（縮小、收在系統匣都一樣）；小視窗按 ✕ 不會照樣開始錄、會議結束的倒數照樣跑完。

### 11.105 整理工具：Grok（grok CLI）（R185，M§154、D307、D308）

行為、參數、環境變數、失敗的代號同 M§154；以下是 Windows 的做法和不一樣的地方。

- **找 grok**（`WindowsToolLocator.Grok`）：官方安裝程式放在 `%USERPROFILE%\.grok\bin\grok.exe`，沒有再找 PATH、WinGet 的 Links（`xAI.GrokBuild`）裡的 `grok.exe`。npm 上有別人做的同名指令，裝出來的是 `.cmd`，只找 exe 就不會認錯（Mac 只認 `~/.grok/bin`）。
- **呼叫**（`Shiyin.LLM/GrokCli.cs`）：參數用 `ArgumentList`，兩個提示詞是 UTF-8（沒有 BOM）的暫存檔，標準輸入關著。暫存資料夾是 `SHIYIN_HOME\tmp\<guid>\`（`home\`、`workspace\`、兩個提示詞檔），用完整個刪掉。
- **登入狀態、模型清單、失敗的原因**（`GrokStatus`）：`ProcessRunner.Talk` 跟 `grok agent stdio` 打招呼，問完就關掉標準輸入，3 秒還沒結束就結束整棵子程序樹。
- **登入**：`Shell.OpenLoginTerminal(grok, ["login"])`，同 Codex。
- **介面**：設定頁（「沒有安裝」、狀態那一列、登入按鈕、「選擇」、隱私說明）、引導的「其他」（裝了才有）、失敗橫幅的登入按鈕同 Mac。「這台 Mac」換成「這台電腦」的三條在 `Windows.xcstrings`。
- **DEBUG**：`--set debugNoCli=YES` 也當成沒有 grok；`state` 的 `tools.grok`、`summarizer` 的 `loggedIn.grok`；`loginrefresh` 也查 grok。
- **測試**：`GrokCliTests`（參數、環境變數跟 Mac 的原始碼比對、結果和代號的讀法、假的 grok 走一遍）、`ServicesTests.GrokIsACliLikeTheOthers`。
- **驗證**（2027-01-01，虛擬機，官方的 grok 1.0.122 ARM64 版接本機的假伺服器，沒有連 xAI）：登入狀態、模型清單、測試、整理、提問；額度（429）、登入還在但一直換不到憑證（401）、預設模型不能用（404）、模型名稱不對、沒登入的說明；有中文和空格、超過 260 字的資料夾一樣讀得到代號；暫存刪得掉、沒有留下程序、沒有跳出黑色視窗、`%USERPROFILE%\.grok` 沒有變；放滿外掛、hook、MCP、`.agents` 的假使用者資料夾，什麼都沒載入、沒執行（`config.toml` 的 `~` 在 Windows 也展得開）；設定頁的已登入、沒登入（按鈕開終端機跑 `grok login`）、沒安裝。還沒用真的帳號整理過。

### 11.106 換畫面時先不做完整回收（D310）

2027-01-01 虛擬機：同步雲端紀錄時整個 app 不見了（`0xc0000409`，事件紀錄的模組寫 `unknown`）。傾印裡兩條執行緒撞在一起：

- 背景正在上傳錄音，要一塊 8 MB 的緩衝，.NET 做一次**完整回收**。完整回收會請 WinUI 把登記在案的元件走一遍（`ReferenceTrackingStarted`），這時候主執行緒照樣在跑 WinUI 自己的程式。
- 主執行緒正好在更新畫面，把工具列舊的按鈕拆掉。錄音按鈕右邊的箭頭（`AnimatedIcon`）是 WinUI 用一個元件包著另一個元件（`PathIcon`）做的：外層的記憶體已經還了，裡面那個還沒從名單上除名。回收走到它，摸到已經還掉的記憶體，程式直接結束。

這是 WinUI 的問題（用的 2.3.9 和 2026-12-31 的原始碼都一樣），包著做的內建控制項都會：`SplitButton`、`DropDownButton`、`ProgressRing`、`ProgressBar`、`Expander`、`SelectorBar`…。只有**完整回收**會走那份名單，而它幾乎都是背景執行緒要大塊記憶體時引發的（上傳、下載、轉錄、讀大檔）。機會很小，但是第一次同步很多場時，「傳完一場就更新畫面」和「傳下一場要緩衝」會一直同時發生。

- **做法**：`FullCollections.Hold()`（`Shiyin.Services`）把 .NET 的回收模式換成 `LowLatency`，這段時間的完整回收降成小的，不走那份名單；放開之後照常。只是改一個欄位，沒有感覺得到的代價。包在換畫面的入口：背景的事件回到主執行緒（`AppHost.Post`、`AppHost.OnUI`、`Ui.Guard`）、主視窗的 `Refresh`、設定視窗的 `Show`、整塊重畫共用的 `RepaintFocus.Run`（對話框、編輯器、詞彙表）。
- **最多半秒**：一直不做完整回收，別的執行緒又一直要大塊的記憶體，會把記憶體用完（放大測試真的撐爆過；這段時間記憶體不夠時 .NET 也不會先做完整回收再試，直接丟 `OutOfMemoryException`）。半秒還沒畫完就先放開。
- 新的程式要一次換掉一堆元件時，走上面的入口就有；自己接的事件要包 `using var held = FullCollections.Hold();`。**不要自己叫 `GC.Collect`**：強制的完整回收擋不住。
- **沒蓋到的**：C# 這邊的包裝被回收後才拆掉的元件、系統自己收掉的對話框，不在這幾個入口裡，要剛好又有另一次完整回收才會碰到；系統通知記憶體不足時 .NET 照樣會做完整回收。機會都更低。
- **測試**：`FullCollectionsTests`（別的執行緒要大塊記憶體時平常會、這段時間不會；一層包一層；丟例外；放太久自己放開）。
- **放大測試**：DEBUG 的 `shiyinctl gcstress <秒> [off]` 一直放上、拆掉 40 個錄音按鈕那種按鈕，拆的時候逼出完整回收；`off` 是不保護，對照用。還掉的記憶體平常內容還在，摸到了也沒事，要先讓 Windows 把它塗掉：登錄檔 `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\Shiyin.exe` 的 `GlobalFlag`（DWORD）設 `0x30`，測完整個機碼刪掉。
- **驗證**（2027-01-01，虛擬機、DEBUG 版、`GlobalFlag` 開著，每次 20 秒）：不保護 6 次當掉 3 次，一次約 35 輪、拆的時候碰到 120～170 次完整回收；有保護 18 次（約 1,370 輪）都沒當，碰到 0 次。當掉的三次：`0xc0000409` 一次，兩條執行緒停的地方跟原本那次一樣；`0xc000027b` 兩次，是之後再放按鈕時 WinUI 讀不出樣板，只在不保護時出現，沒有再往下查。最終版再登入、上傳 5 次，都正常。
