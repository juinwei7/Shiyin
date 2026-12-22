import SwiftUI

/// 使用說明（R10.4、v2 R14）。提到的按鈕、分頁、選單名稱都要和介面上的文字一致。
struct GuideView: View {
    @Environment(\.snapshotMode) private var snapshotMode

    private struct Step {
        let symbol: String
        let title: String
        let body: String
    }

    private let steps: [Step] = [
        Step(symbol: "record.circle", title: String(localized: "錄音或匯入"),
             body: String(localized: "按工具列的「錄音」（⌘R）開始錄；點按鈕旁的箭頭可以選錄音來源和麥克風，線上會議請選「麥克風＋電腦聲音（線上會議）」，對方的聲音也會錄進來。錄音畫面的音量條旁寫著正在用哪一支麥克風，點一下可以換；藍牙耳機連著時，系統可能自動改用耳機的麥克風，現場會議記得換成這台 Mac 的麥克風。已經有錄音檔的話，拖進視窗、按側欄下面的「匯入」（⌘O），或拖到 Dock 上的拾音圖示都可以。影片、音檔在網路上的話，按「匯入」選「從網址匯入…」（⇧⌘O）貼上網址，或把瀏覽器的網址拖進視窗：只用在你有權使用的內容（自己的、公司內部的、取得授權的），拾音只下載聲音再轉錄，第一次用會先說明、要你同意。")),
        Step(symbol: "text.bubble", title: String(localized: "邊錄邊看、邊記"),
             body: String(localized: "錄音中畫面左邊是即時逐字稿，講完幾秒內就會出現；右邊「我的筆記」每換一行會自動記下當時的錄音時間（錄完在逐字稿分頁頂部的「我的筆記」還能改）。重要的地方按「標記重點」（⌘B），在其他 app 裡也可以按 ⌃⌥⌘B。需要中斷時按「暫停」（⇧⌘P），暫停的時間不會錄進去。截圖、翻譯、字幕、只暫停麥克風，看下面的「錄音中」。")),
        Step(symbol: "waveform", title: String(localized: "正式轉錄、分辨說話者"),
             body: String(localized: "按「停止並轉錄」後，拾音會在這台 Mac 上重新轉錄（中文、英文用 Breeze ASR 25，\(MeetingLanguage.uiNames(model: "turbo"))用 Whisper large-v3-turbo，\(MeetingLanguage.uiNames(model: "qwen"))用 Qwen3-ASR），並分辨不同的說話者。等待的時候，會議紀錄會先用即時逐字稿整理一份草稿，正式版好了會自動換掉。逐字稿上點「說話者 1」可以改成人名，整場都會跟著改；拾音會記住這個人的聲音，之後的會議自動帶入名字（標「自動」，認錯了點一下就能改）。")),
        Step(symbol: "doc.text", title: String(localized: "看會議紀錄"),
             body: String(localized: "轉錄完會自動整理。「紀錄」分頁由上而下是摘要、決議、待辦、未決問題和依議題分段的討論；每一條後面的時間點點一下，就從錄音那裡開始播放。上方的「條列｜心智圖」可以把紀錄畫成心智圖，一眼看出有哪些議題。會議標題下方右邊的選單（寫著「一般會議・中文」這類）可以把範本換成一對一、訪談、課堂／演講、腦力激盪等格式，換完從「更多 → 重新處理」選「重新整理會議紀錄」。想找某件事，可以在「提問」分頁直接問，例如「預算最後決定多少？」，回答先給結論，再條列重點，每一點後面的編號點了就從錄音那裡播放；工具列的「提問」可以一次問所有會議，問「上週決定了什麼」也會照日期找。")),
        Step(symbol: "questionmark.bubble", title: String(localized: "回答待確認、修改"),
             body: String(localized: "整理時沒把握的人名、專有名詞、負責人和期限會列成待確認的題目。紀錄裡有疑問的那一條旁邊會有「？」，點了就能當場回答；紀錄上方右邊的「待確認 N」點開可以一次看完。能用是或否回答的直接按「是」「不是」（按「是」不用等整理工具），其他的在「你的回答」欄位回答，按「送出」，會議紀錄就會依你的答案修正；看不懂或不重要的按「略過」，或一次「全部略過」。也可以按鉛筆圖示直接改。改錯了按鉛筆旁的「復原上一版」圖示。")),
        Step(symbol: "square.and.arrow.up", title: String(localized: "匯出、分享"),
             body: String(localized: "按右上角的「匯出」（⌘E）：會議紀錄可以存成 Markdown、PDF、Word，心智圖可以存成 PNG、PDF、SVG；逐字稿可以存成 txt、srt、vtt、Word；錄音可以存成 m4a、wav；「整場會議（.shiyin）」可以傳給同事，對方雙擊就能匯入。「匯出」旁邊的箭頭可以直接複製會議紀錄或心智圖的圖片，貼到 Notion、Slack 或郵件。會議標題旁的「分享」按鈕：登入公司的伺服器時可以傳給同事、建立連結（對方在側欄的「與我分享」匯入，或把網址貼到「匯入」裡的「從網址匯入…」）；沒有的話用「用 email 寄出…」，拾音做好 PDF、Word 或整場會議的附件，打開你的郵件 app 的新郵件。")),
    ]

    var body: some View {
        if snapshotMode {
            content
        } else {
            ScrollView { content }
        }
    }

    private var content: some View {
        VStack(alignment: .leading, spacing: 30) {
            VStack(alignment: .leading, spacing: 8) {
                Text("拾音使用說明").font(.songti(30))
                Text("拾音把會議變成逐字稿和會議紀錄。錄音、轉錄、說話者辨識都在這台 Mac 上完成。")
                    .foregroundStyle(.secondary)
            }

            VStack(alignment: .leading, spacing: 22) {
                ForEach(Array(steps.enumerated()), id: \.offset) { index, step in
                    HStack(alignment: .firstTextBaseline, spacing: 14) {
                        Text("\(index + 1)")
                            .font(.callout.monospacedDigit().weight(.semibold))
                            // 淺色模式白字、深色模式深色字，在青瓷綠上都看得清楚
                            .foregroundStyle(Color(nsColor: .textBackgroundColor))
                            .frame(width: 24, height: 24)
                            .background(Color.celadon, in: Circle())
                            .alignmentGuide(.firstTextBaseline) { $0[VerticalAlignment.center] + 5 }
                        VStack(alignment: .leading, spacing: 6) {
                            Label(step.title, systemImage: step.symbol)
                                .font(.songti(18))
                                .labelStyle(GuideTitleLabelStyle())
                            Text(step.body)
                                .fixedSize(horizontal: false, vertical: true)
                                .lineSpacing(3)
                        }
                    }
                }
            }

            // 錄音中的截圖、翻譯、字幕、暫停麥克風（R109、R132、R116）
            GuideSection(title: MeetingLanguage.ui(zh: "錄音中", en: "While Recording")) {
                GuideBullet(String(localized: "按「截圖」（⇧⌘S，在其他 app 裡按 ⌃⌥⌘S）截下游標所在的螢幕，例如正在分享的簡報；畫面會夾在逐字稿裡，整理時一起參考。也可以把圖片拖進錄音畫面。"))
                GuideBullet(String(localized: "英文、日文、韓文會議時，用即時逐字稿上方的「翻譯」選單翻成中文：翻譯在上、原文在上或只看翻譯，還沒說完的那一句也會先翻。用 macOS 內建的翻譯，在這台 Mac 上翻，不會存起來。第一次錄外語會議時拾音會問你要不要翻；錄音按鈕旁箭頭的選單、設定 → 轉錄的「翻譯」也可以開關。"))
                GuideBullet(String(localized: "按錄音畫面的「字幕」（⌃⌥⌘T）打開浮動的字幕視窗，顯示最新幾句（或翻譯）。全螢幕開 Zoom、Meet 時也看得到，可以拖、拉大小，滑過時可以調字的大小；分享畫面時別人看不到。"))
                GuideBullet(String(localized: "錄「麥克風＋電腦聲音」時，用喇叭開會或在會議軟體按了靜音，按麥克風圖示、⇧⌘M 或在其他 app 裡按 ⌃⌥⌘M，只暫停拾音的麥克風，電腦聲音照錄；暫停中選單列是斜線的麥克風，逐字稿會標出暫停的時段。"))
            }

            GuideSection(title: String(localized: "找會議、播放")) {
                GuideBullet(String(localized: "側欄上方的「搜尋所有會議」會同時搜標題、逐字稿、會議紀錄和你的筆記，點結果就跳到那一段。"))
                GuideBullet(String(localized: "點任何時間點或視窗底部的時間軸就從那裡播放，空白鍵播放或暫停；播放列右邊可以選 0.75×～2× 的速度。"))
                GuideBullet(String(localized: "逐字稿裡琥珀色的段落辨識信心比較低，值得回頭聽；時間軸上的三角形是待確認題目、圓點是你標的重點；時間軸上面的色塊是議題，點了從那個議題開始聽。"))
                GuideBullet(String(localized: "會議可以分資料夾：在會議上按右鍵（或「更多」）選「移到資料夾」→「新資料夾…」。側欄的資料夾點一下就在原地展開最近 5 場，下面的「其他會議」只列不在資料夾裡的會議。展開後點「顯示全部」，下面的列表就只看這個資料夾，這時新錄的和匯入的會議都會放進去（共用資料夾除外，要自己移進去）。資料夾按右鍵可以重新命名或刪除（會議會保留）。"))
                GuideBullet(String(localized: "會議多了可以整理：列表上方那一行右邊的「顯示方式」（選單列的「顯示方式」也有）可以照日期、標題、長度排序，依月份或資料夾分組，只看有待確認、有你的待辦、某個人參加或某個範本的會議。資料夾按右鍵選「自動加入的條件…」，例如標題有「週會」、某幾個人都參加，新的會議整理完就自動放進去。"))
                GuideBullet(String(localized: "側欄太長時可以收起來：點「資料夾」「其他會議」這些標題就收起或展開；展開的會議點一下直接打開。"))
                GuideBullet(String(localized: "每一種東西都可以直接改：側欄的會議、資料夾、人物按右鍵，或滑鼠移上去時右邊的「⋯」；選到時按 Return 重新命名、按 Delete 刪除。會議紀錄的每一條雙擊就能改，按右鍵可以刪掉那一條（改錯了用「會議 → 復原上一版會議紀錄」）。會議頁上方的說話者點名字就能重新命名。"))
                GuideBullet(String(localized: "刪除的會議會先放進側欄最下面的「垃圾桶」，30 天內都可以還原。"))
                GuideBullet(String(localized: "說話者分得太少（人多、吵雜、手機放在桌上遠距收音）時，從「更多 → 重新處理」選「重新辨識說話者…」，告訴拾音大約幾個人。只會重新分辨誰在說話，逐字稿的文字不會變。錄音中（會議標題下方右邊的選單裡的「大約幾個人」）或匯入時也可以先選。"))
                GuideBullet(String(localized: "說話者分錯了：同一個人被分成兩位，點說話者的名字選「合併到…」；某幾句分錯人，在逐字稿按右鍵選「這句是誰說的」。改錯了，點說話者的名字或按右鍵選「復原」。"))
                // 人物頁（design §60、R85）
                GuideBullet(String(localized: "側欄上方切到「人物」，可以看拾音認識的每個人：一起開過哪些會議、每場說了多久、負責哪些待辦（點了就打開那場會議、從那裡播放）。人物頁的名字下面可以重新命名、把被記成兩個名字的同一個人合併，或移除這個人；側欄的人按右鍵或滑過時右邊的「⋯」也一樣。"))
                // 我的聲音（design §56、R80.6）
                GuideBullet(String(localized: "到「設定 → 說話者 → 我的聲音」錄一段自己的聲音（照著畫面上的文字唸約 20 秒），第一場會議就認得你：聲音像你的說話者會直接帶入你的名字，沒把握時在待確認問你。錄音只用來算聲音特徵，算完就刪掉。"))
                // 聲紋不被帶歪（design §104、R130）
                GuideBullet(String(localized: "幫說話者取名時，「用這段聲音認得他」預設是勾的，之後的會議會自動認出他；這位說話者其實混了別人、或收音很差時取消勾選，名字照改、但不記這段聲音。人物頁的「會議」裡，拿來認他的那幾場後面有聲音圖示，按右鍵（或「⋯」）可以「不要用這場的聲音認他」或改回來。"))
                // 待辦加進提醒事項（design §52、R76.8）
                GuideBullet(String(localized: "待辦可以加到 macOS 的「提醒事項」：在紀錄的「待辦」右邊按「加到提醒事項」，會加進「拾音」列表；期限是日期的會設成到期日，點提醒裡的連結就回到這場會議的那個時間點。加過的不會重複加，在提醒事項裡完成的，紀錄裡那一條會打勾。"))
                // 錄音島（design §57、R81.10）
                GuideBullet(String(localized: "錄音中螢幕上方正中間會出現錄音島（有瀏海的 Mac 接在瀏海兩側），顯示錄了多久、音量和收音提醒；滑鼠移上去可以暫停、標記重點、停止並轉錄，不用切回拾音。全螢幕開會、換桌面都看得到，分享畫面時對方看不到。不想要的話到「設定 → 錄音」關掉「在螢幕上方顯示錄音島」。"))
                // 系統的即時動態（design §57.5、R81.13.6）
                if LiveActivitySupport.isAvailable {
                    GuideBullet(String(localized: "macOS 27.3 以上，錄音中的時間和按鈕改在系統的即時動態（有動態島的 Mac 在動態島，其他 Mac 在選單列）：點開就能暫停、標記重點、打開拾音、停止並轉錄，錄音島只在提醒、偵測會議時出現。想照舊用錄音島，到「設定 → 錄音」關掉「用系統的即時動態顯示錄音」。"))
                }
                GuideBullet(String(localized: "開 Zoom、Teams、Google Meet 等線上會議時，拾音會提醒你開始錄音（打開錄音島時提醒出現在島上）；會議好像結束時提醒停止。不想被某個 app 提醒，在提醒上按「不要再提醒」。"))
                // 定時停止（design §84、R110）
                GuideBullet(String(localized: "錄一場不會一直守著的線上分享、講座時，按錄音畫面計時旁邊的「定時停止」，選 1 小時後、2 小時後或「指定時間…」（例如 16:00），時間到拾音會自己停止並轉錄，暫停也照算。選單列的拾音圖示、「檔案」選單也可以設定或取消。"))
                // 匯出的進度（design §94、R120）
                GuideBullet(String(localized: "匯出錄音、整場會議封包時看得到完成的百分比，可以中途取消。"))
                GuideBullet(String(localized: "遇到問題，可以從「輔助說明」選單選「回報問題…」，會附上版本和環境（不含會議內容）。"))
            }

            // 會議的參考文件（design §39.6、R61.10）
            GuideSection(title: String(localized: "會議的參考文件")) {
                GuideBullet(String(localized: "會議中一起討論的文件（簡報、規格書、報價單、白板照片）可以加進會議：會議標題下迴紋針圖示的選單（還沒有文件時寫「加入文件」）選「加入文件…」，或把 PDF、Word、PowerPoint、圖片拖進視窗。純文字、Markdown 要從「加入文件…」選（拖進來的 txt 會當成逐字稿、md 會當成筆記）。"))
                GuideBullet(String(localized: "整理會議紀錄、提問時，文件讀出來的文字會一起送給整理工具，幫忙看懂討論、寫對數字和名稱。紀錄還是以會議中講的為準，用到文件的地方會註明出處，會議說的跟文件不一樣時會列成待確認。已經整理好的會議加了文件，按紀錄上方的「重新整理會議紀錄」。"))
                GuideBullet(String(localized: "掃描的 PDF、圖片用 macOS 的文字辨識讀出文字。一場會議的文件合計最多 4 萬字，太長的只送前面的部分。Keynote、Pages 請先匯出成 PDF。"))
            }

            // 讓 AI 工具讀取會議（本地 MCP，design §44.4、R69）
            GuideSection(title: String(localized: "讓 AI 工具讀取會議")) {
                GuideBullet(String(localized: "Claude Code、Codex、Claude Desktop、Cursor（Grok Build）、GitHub Copilot 等支援 MCP 的 AI 工具可以直接讀拾音的會議：到「設定 → AI 工具」打開「讓 AI 工具讀取會議」，在「加到 AI 工具」找到你用的工具按「加入」（只列出這台 Mac 上有的）；不用了按那一列的「⋯」選「從…移除」。清單裡沒有的工具用「其他工具」的「複製」，自己貼到那個工具的設定裡。拾音不用開著。"))
                GuideBullet(String(localized: "加好之後在 AI 工具裡直接問，例如「列出我這週的會議」「上週所有會議的待辦有哪些」「找出提到預算的會議，整理成一段給主管」，也可以跟其他工具一起用（把待辦開成工單、寫週報）。回答裡的會議連結點了會打開拾音、跳到那個時間點。"))
                // 修改、刪除（design §133.5、R158）
                GuideBullet(String(localized: "預設只能讀。在「AI 工具可以做的事」選「可以修改」，AI 工具也能幫你改會議紀錄（例如回答待確認）、標題、日期、參與者、資料夾、說話者的名字，或取代聽錯的字；選「可以修改和刪除」還能把會議移到垃圾桶（30 天內可以還原）。改過的會議紀錄可以從版本紀錄復原；正在錄音、轉錄或整理的會議不能改。"))
                GuideBullet(String(localized: "垃圾桶裡的會議、正在錄的會議讀不到。讀到的會議內容會交給那個 AI 工具處理，跟整理會議紀錄一樣會離開這台 Mac；關掉開關就讀不到了。"))
            }

            GuideSection(title: String(localized: "設定（⌘,）")) {
                GuideBullet(String(localized: "「整理工具」：選 Claude、Codex、Antigravity（需要先安裝並登入對應的 CLI），或填 Anthropic、OpenAI 的 API key。覺得整理太慢，可以在「模型」填比較快的模型，例如 sonnet。「範本」那一頁內建五種；也可以複製一份來改，或自己新增段落與指示。"))
                GuideBullet(String(localized: "「錄音」「轉錄」：錄音來源和麥克風、線上會議的提醒和快捷鍵；會議語言、正式轉錄的引擎、要不要即時逐字稿和說話者辨識（轉錄模型在「模型與空間」下載）。「正式轉錄」可以選 Breeze ASR 25（建議，聯發科的台灣模型，會參考詞彙表）、Qwen3-ASR（阿里巴巴開源，多人會議漏字少，全程本機）或 macOS 內建（不用下載模型、速度快，但英文專有名詞比較容易錯）。「說話者辨識的模型」可以選 Nemotron-3（實驗性，英文會議分得比較準，最多分 8 人）。錄「麥克風＋電腦聲音」時，「轉錄前消除喇叭的回音」會先扣掉麥克風錄到的對方聲音。"))
                GuideBullet(String(localized: "「說話者」：拾音認識的人和他們的聲紋，可以改名、刪除，或關掉記住聲音的功能。"))
                // 詞彙表放在側欄（design §103、R129.3）
                GuideBullet(String(localized: "詞彙表在主視窗側欄的「詞彙」：加入系統名、產品名、人名的正確寫法，這對專有名詞的正確率影響很大。在上面的框打字就能找，沒有的詞按 Return 加入（可以一次貼上好幾個）；點一下選、⌘ 或 ⇧ 點選好幾個一起加到群組或刪除，雙擊直接改；匯入匯出在右上角的「⋯」。轉錄時會先放跟這場會議有關的詞。設定的「詞彙表」頁有「打開詞彙表」。"))
                GuideBullet(String(localized: "「檢查與更新」：檢查更新（有新版時拾音會詢問，同意後自動下載、驗證並重新打開；也可以從「拾音」選單選「檢查更新…」）、環境檢查；錄音和模型佔用的空間在「模型與空間」。"))
                // 分享畫面時藏起拾音的視窗（design §53、R77.2）
                GuideBullet(String(localized: "「一般」的「分享畫面時藏起拾音的視窗」：打開後，用 Zoom、Teams、Google Meet 分享整個螢幕時別人看不到拾音，截圖、螢幕錄影也拍不到。"))
                // 只在選單列（design §113、R141）
                GuideBullet(String(localized: "「一般」的「在 Dock 顯示拾音」：關掉後，沒有開著拾音的視窗時 Dock 上不會有拾音，只留選單列的圖示；打開主視窗或設定時才暫時出現。"))
                if EnterpriseServer.shared.hasAccount && !EnterpriseServer.shared.transcribes {
                    // 公司關掉伺服器轉錄（R50.9）：帳號頁沒有轉錄的選項
                    GuideBullet(String(localized: "「帳號」：登入的公司伺服器、你的帳號，可以選要不要用它整理，或登出。公司的伺服器沒有提供轉錄，錄音在這台 Mac 上轉錄。整理工具選「公司」就用公司的模型。"))
                } else if EnterpriseServer.shared.hasAccount {
                    GuideBullet(String(localized: "「帳號」：登入的拾音雲端或公司的伺服器、你的帳號，可以選要不要用它轉錄、整理，或登出。整理工具選「公司」或「拾音雲端」就用那邊的模型。"))
                } else if !CloudService.isAvailable {
                    // 雲端還沒開放（R136.8）：帳號只能登入公司的伺服器
                    GuideBullet(String(localized: "「帳號」：輸入公司給的網址，登入公司架好的拾音伺服器，就能用公司的伺服器轉錄、整理、分享會議（拾音雲端即將推出）。不登入也能用所有本機的功能。"))
                }
            }

            GuideSection(title: String(localized: "資料與隱私")) {
                GuideBullet(String(localized: "錄音、逐字稿和會議紀錄都只存在這台 Mac 上（~/Library/Application Support/Shiyin），不會被 iCloud 同步。"))
                GuideBullet(String(localized: "即時逐字稿、正式轉錄、說話者辨識都在本機進行，不需要網路。翻譯用 macOS 內建的翻譯，也在這台 Mac 上。"))
                GuideBullet(String(localized: "整理、回答待確認、提問、猜說話者時，會把逐字稿文字、你的筆記、加入的文件讀出來的文字和詞彙表送到你選的整理工具，錄音檔和文件的原始檔不會送出。選「不整理」就完全離線。"))
                GuideBullet(String(localized: "聲紋（說話者的聲音特徵，一組數字，不是錄音）只存在這台 Mac，不會放進匯出的 .shiyin 封包。"))
                GuideBullet(String(localized: "API key 存在 macOS 鑰匙圈，不會寫進任何檔案。"))
                // 企業伺服器（R52.1）：登入了才寫，沒登入的人照原本的說明
                if EnterpriseServer.shared.kind == .cloud {
                    GuideBullet(String(localized: "登入拾音雲端時：選「用拾音雲端轉錄」才會把錄音上傳到拾音雲端轉錄，轉完就刪；選拾音雲端整理時，逐字稿送到拾音雲端整理。說話者在這台 Mac 辨識，聲紋不會上傳。帳號、用量（分鐘、次數，不含會議內容）存在拾音雲端。"))
                } else if EnterpriseServer.shared.hasAccount && !EnterpriseServer.shared.transcribes {
                    // 公司關掉伺服器轉錄（R50.9）：錄音不會上傳
                    GuideBullet(String(localized: "登入公司的企業伺服器時：公司的伺服器沒有提供轉錄，錄音在這台 Mac 上轉錄，不會上傳；選「公司」整理時，逐字稿送到公司的伺服器，由公司選的模型整理（公司機房裡的模型，或公司接的 AI 服務）。說話者在這台 Mac 辨識，聲紋不會上傳。公司的後台只看得到用量的數字（幾分鐘、幾次），看不到會議內容。你分享的會議存在公司的伺服器，直到你停止分享或到期。"))
                } else if EnterpriseServer.shared.hasAccount {
                    GuideBullet(String(localized: "登入公司的企業伺服器時：錄音會上傳到公司自己的伺服器轉錄，不經過其他雲端服務，轉完就刪；選「公司」整理時，逐字稿送到公司的伺服器，由公司選的模型整理（公司機房裡的模型，或公司接的 AI 服務）。說話者在這台 Mac 辨識，聲紋不會上傳。公司的後台只看得到用量的數字（幾分鐘、幾次），看不到會議內容。你分享的會議存在公司的伺服器，直到你停止分享或到期。"))
                }
                // 匿名使用統計（design §30.5）：有統計網址的版本才寫
                if UsageStats.isOffered {
                    GuideBullet(String(localized: "每天送一份匿名的使用統計（版本、系統、錄音和轉錄的分鐘數、用了哪些功能和設定、失敗的次數和種類），不含任何會議內容。在設定 → 一般可以關掉。"))
                }
            }

            GuideSection(title: String(localized: "系統需求")) {
                Grid(alignment: .leadingFirstTextBaseline, horizontalSpacing: 18, verticalSpacing: 9) {
                    requirement(String(localized: "晶片"), String(localized: "Apple Silicon（M1 以上）"))
                    requirement(String(localized: "系統"), String(localized: "macOS 26 以上"))
                    requirement(String(localized: "記憶體"), String(localized: "8 GB 以上。轉錄加說話者辨識時最高約 2.9 GB，長錄音分段轉錄，會議長短影響不大（4 小時的會議 2.9 GB，M3 Pro 實測）"))
                    requirement(String(localized: "磁碟空間"), String(localized: "約 1.7 GB 給模型（轉錄 1.66 GB、說話者辨識 21 MB；開\(MeetingLanguage.uiNames(model: "turbo"))會議另外 574 MB、自動偵測語言 60 MB），另外加上錄音：轉錄完會壓縮成 m4a，每小時約 10～30 MB"))
                    requirement(String(localized: "先安裝"), String(localized: "不需要另外安裝任何工具。要整理會議紀錄的話，安裝並登入 claude、codex 或 agy，或準備 Anthropic、OpenAI 的 API key"))
                    requirement(String(localized: "網路"), String(localized: "第一次使用下載模型時需要（約 1.7 GB）；整理會議紀錄時需要。錄音、轉錄不需要"))
                }
            }

            GuideSection(title: String(localized: "快捷鍵")) {
                Grid(alignment: .leadingFirstTextBaseline, horizontalSpacing: 18, verticalSpacing: 7) {
                    shortcut("⌘R", String(localized: "開始或停止錄音"))
                    shortcut("⌃⌥⌘R", String(localized: "在其他 app 裡也能開始或停止錄音（可以在設定 → 錄音關掉）"))
                    shortcut("⇧⌘P", String(localized: "暫停或繼續錄音"))
                    shortcut("⌘B", String(localized: "錄音中標記重點"))
                    shortcut("⌃⌥⌘B", String(localized: "錄音中在其他 app 裡也能標記重點"))
                    shortcut("⇧⌘S / ⌃⌥⌘S", String(localized: "錄音中截圖（⌃⌥⌘S 在其他 app 裡也能按）"))
                    shortcut("⇧⌘M / ⌃⌥⌘M", String(localized: "錄音中暫停或繼續錄麥克風（⌃⌥⌘M 在其他 app 裡也能按）"))
                    shortcut("⌃⌥⌘T", String(localized: "錄音中打開或收起字幕視窗"))
                    shortcut("⌘O", String(localized: "匯入"))
                    shortcut("⇧⌘O", String(localized: "從網址匯入"))
                    shortcut("⌘E", String(localized: "匯出"))
                    shortcut(String(localized: "空白鍵"), String(localized: "播放或暫停"))
                    shortcut(String(localized: "⌘1～⌘3"), String(localized: "切換紀錄、逐字稿、提問"))
                    shortcut("⌘+ / ⌘−", String(localized: "放大、縮小會議內容的文字（⌘0 回到標準大小）"))
                    shortcut("⌘F", String(localized: "搜尋逐字稿（在「逐字稿」）"))
                    shortcut("⌘G / ⇧⌘G", String(localized: "搜尋逐字稿時跳到下一個、上一個（也可以按 Return、⇧Return）"))
                    shortcut("⌘,", String(localized: "設定"))
                    shortcut("⌘?", String(localized: "打開這份說明"))
                }
            }

            Text("之後隨時可以從「輔助說明」選單（⌘?）或選單列的拾音圖示，再打開這份說明。")
                .font(.callout)
                .foregroundStyle(.secondary)
        }
        .padding(36)
        .frame(maxWidth: 680, alignment: .leading)
        .frame(maxWidth: .infinity, alignment: .leading)
        .textSelection(.enabled)
    }

    private func requirement(_ label: String, _ value: String) -> some View {
        GridRow {
            Text(label).foregroundStyle(.secondary)
            Text(value).fixedSize(horizontal: false, vertical: true)
        }
    }

    private func shortcut(_ keys: String, _ action: String) -> some View {
        GridRow {
            Text(keys).monospaced().foregroundStyle(.primary)
            Text(action)
        }
    }
}

private struct GuideTitleLabelStyle: LabelStyle {
    func makeBody(configuration: Configuration) -> some View {
        HStack(spacing: 8) {
            configuration.icon.foregroundStyle(.secondary).font(.body)
            configuration.title
        }
    }
}

private struct GuideSection<Content: View>: View {
    let title: String
    @ViewBuilder var content: Content

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(title).font(.songti(18))
            content
        }
    }
}

private struct GuideBullet: View {
    let text: String
    init(_ text: String) { self.text = text }

    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 8) {
            Text("•").foregroundStyle(.secondary)
            Text(text).fixedSize(horizontal: false, vertical: true).lineSpacing(3)
        }
    }
}
