#if DEBUG
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shiyin.LLM;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Platform;
using Shiyin.Services;
using Shiyin.Transcribe;

namespace Shiyin.App.Debug;

/// <summary>
/// DEBUG 的控制通道（design-windows §15.3，對應 Mac 的 DebugControl）：named pipe「shiyin-debug」，一行一個指令（JSON 陣列），回一行 JSON。
/// 驗證時用 shiyinctl.exe 送指令，不送鍵盤事件。只在 DEBUG 建置裡有
/// </summary>
public static partial class ControlPipe
{
    public const string Name = "shiyin-debug";

    /// <summary>控制通道的 export 進行中的匯出（exportcancel 取消，R120）</summary>
    static CancellationTokenSource? debugExport;

    /// <summary>直接在回報的執行緒呼叫（Progress&lt;T&gt; 會排到 UI 執行緒，順序、時間不好比）</summary>
    sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    public static void Start(AppHost host, App app)
    {
        var thread = new Thread(() => Loop(host, app)) { IsBackground = true, Name = "debug-control" };
        thread.Start();
        Log.Info("debug control installed");
    }

    static void Loop(AppHost host, App app)
    {
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte);
                pipe.WaitForConnection();
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
                var line = reader.ReadLine();
                if (line is null) continue;
                var args = (JsonNode.Parse(line) as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").ToArray() ?? [];
                var done = new TaskCompletionSource<JsonNode>();
                host.Post(() =>
                {
                    try { done.SetResult(Run(host, app, args)); }
                    catch (Exception e) { done.SetResult(new JsonObject { ["error"] = e.Message, ["stack"] = e.StackTrace ?? "" }); }
                });
                var result = done.Task.Wait(TimeSpan.FromSeconds(30)) ? done.Task.Result : new JsonObject { ["error"] = "timeout" };
                // 要等網路的指令（分享，M§99.6）：在 UI 執行緒開始，這裡等它做完（UI 執行緒不卡住）
                if (result is JsonObject marker && marker.ContainsKey(LaterKey) && later is { } work)
                {
                    later = null;
                    // 工作丟出沒接住的例外時回錯誤：Wait 丟的 AggregateException 在這個執行緒上沒人接，整個 app 會結束（2026-12-06）
                    try { result = work.Wait(TimeSpan.FromMinutes(10)) ? work.Result : new JsonObject { ["error"] = "timeout" }; }
                    catch (AggregateException e) { result = new JsonObject { ["error"] = e.InnerException?.Message ?? e.Message }; }
                }
                writer.WriteLine(result.ToJsonString());
            }
            catch (IOException) { }
        }
    }

    static JsonNode Ok => new JsonObject { ["ok"] = true };

    /// <summary>
    /// gcstress：一直放上、拆掉 40 個錄音按鈕那種按鈕（右邊的箭頭是 WinUI 包著另一個元件做的），拆的時候另一個執行緒一直要 8 MB 的記憶體
    ///（同上傳錄音的緩衝）逼出完整回收。回做了幾輪、拆的時候碰到幾次完整回收；當掉的話 shiyinctl 收不到回覆。
    /// 還掉的記憶體要馬上被塗掉才看得出來：先在登錄檔把 Shiyin.exe 的 GlobalFlag 設成 0x30（design-windows §11.106）
    /// </summary>
    static async Task<JsonNode> GcStress(AppHost host, MainWindow main, double seconds, bool off)
    {
        var (collections, rounds, stop, tearing) = (0, 0, false, false);
        var allocate = new Thread(() =>
        {
            while (!Volatile.Read(ref stop))
                if (Volatile.Read(ref tearing)) GC.KeepAlive(new byte[8 * 1024 * 1024]);
                else Thread.SpinWait(50);
        }) { IsBackground = true };
        FullCollections.DebugOff = off;
        try
        {
            allocate.Start();
            for (var until = Environment.TickCount64 + (long)(seconds * 1000); Environment.TickCount64 < until; rounds++)
            {
                await host.OnUI(main.DebugAddButtons);
                // C# 這邊的包裝先回收掉（還在的話，拆的時候元件不會當場釋放）。在 UI 執行緒做：這時候它不可能正在拆
                await host.OnUI(GC.Collect);
                GC.WaitForPendingFinalizers();
                await host.OnUI(() =>
                {
                    var before = GC.CollectionCount(2);
                    Volatile.Write(ref tearing, true);
                    main.DebugRemoveButtons();
                    Volatile.Write(ref tearing, false);
                    collections += GC.CollectionCount(2) - before;
                });
            }
        }
        finally
        {
            Volatile.Write(ref stop, true);
            allocate.Join();
            FullCollections.DebugOff = false;
        }
        return new JsonObject { ["rounds"] = rounds, ["fullCollections"] = collections, ["mode"] = System.Runtime.GCSettings.LatencyMode.ToString() };
    }

    const string LaterKey = "__later";
    static Task<JsonNode>? later;

    /// <summary>回傳要等的工作：控制通道的執行緒等它做完再回（同一時間只有一個指令）</summary>
    static JsonNode Later(Func<Task<JsonNode>> work)
    {
        later = work();
        return new JsonObject { [LaterKey] = true };
    }

    static JsonNode Run(AppHost host, App app, string[] args)
    {
        var main = (MainWindow?)typeof(App).GetField("main", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(app);
        // 會議列表的排序、分組、篩選，資料夾自動歸類，定期會議（M§71～§73、design-windows §11.30～§11.32）
        if (Organize(host, main, args) is { } organized) return organized;
        // 分享會議（M§99.6、design-windows §11.58）
        if (Shares(host, main, args) is { } shared) return shared;
        // 紀錄的時間點、詞彙頁、聲紋（design-windows §11.60～§11.63）
        if (Polish(host, main, args) is { } polished) return polished;
        // 雲端紀錄（M§117、design-windows §11.72）
        if (Cloud(host, args) is { } cloud) return cloud;
        // 本機只留最近的錄音（M§127、design-windows §11.75）
        if (LocalAudioCommand(host, args) is { } localAudio) return localAudio;
        // 共用資料夾（M§126.4、design-windows §11.75）
        if (SharedFolderCommand(host, main, args) is { } sharedFolder) return sharedFolder;
        // 動態、公告（M§123.5、design-windows §11.73）
        if (Activity(host, main, args) is { } activity) return activity;
        switch (args.FirstOrDefault())
        {
            case "state": return State(host, main);
            // packages <package family>：用 Packages.ByFamily、Manifest 查 MSIX 套件（測查 Codex、Claude 桌面版的系統呼叫，design-windows §10）
            case "packages" when args.Length > 1:
                return new JsonArray([.. Platform.Packages.ByFamily(args[1]).Select(p =>
                {
                    var (name, appId) = Platform.Packages.Manifest(p.Path, "?");
                    return (JsonNode)new JsonObject { ["fullName"] = p.FullName, ["path"] = p.Path, ["name"] = name, ["appId"] = appId };
                })]);
            // tools refresh：清掉桌面版的快取（等於「重新檢查」）
            case "tools" when args.Length > 1 && args[1] == "refresh": host.ForgetTools(); return Ok;
            case "select" when args.Length > 1 && long.TryParse(args[1], out var id): main?.Reveal(id); return Ok;
            // tab <summary|transcript|ask>；舊名稱當別名：topics → 紀錄、review → 紀錄並展開待確認、notes → 逐字稿並展開我的筆記（R44.1）
            // notesview list|mindmap|people：紀錄分頁切換成條列、心智圖或人物（M§42.5、M§66；寫進測試家目錄的 settings.json）
            case "notesview" when args.Length > 1:
                host.Settings.Set(AppSettings.NotesViewKey, args[1].ToLowerInvariant() switch { "mindmap" => "mindMap", "people" => "people", _ => "list" });
                main?.Refresh();
                return Ok;
            // peoplenotes <會議 id>：等於按「人物」的「產生每個人的重點」（M§66、design-windows §11.25）
            case "peoplenotes" when args.Length > 1 && long.TryParse(args[1], out var peopleMeeting):
                host.Controller.GeneratePeopleNotes(peopleMeeting);
                return Ok;
            // cleantranscript <會議 id>：等於按逐字稿「精簡」的「產生精簡版」（M§70、design-windows §11.29，同 Mac）；
            // transcriptview original|clean：逐字稿的「原文｜精簡」（寫進測試家目錄的 settings.json）
            case "cleantranscript" when args.Length > 1 && long.TryParse(args[1], out var cleanMeeting):
                host.Controller.GenerateCleanTranscript(cleanMeeting);
                return Ok;
            case "transcriptview" when args.Length > 1:
                host.Settings.Set(AppSettings.TranscriptViewKey, args[1] == "clean" ? "clean" : "original");
                main?.Refresh();
                return Ok;
            // addterm <文字>：新增詞彙（R94.1，同 Mac 的 addterm：「\n」當換行、一次好幾個），回傳說明（沒有要說的是空的）
            case "addterm" when args.Length > 1:
                return new JsonObject { ["message"] = host.Controller.AddTerms(args[1].Replace("\\n", "\n")) ?? "" };
            // glossaryexport <路徑>、glossaryimport <路徑>：詞彙表匯出、匯入（R117，同 Mac），不開挑選器，回傳說明
            case "glossaryexport" when args.Length > 1:
                return new JsonObject { ["message"] = host.Controller.ExportGlossary(args[1]) };
            case "glossaryimport" when args.Length > 1:
                return new JsonObject { ["message"] = host.Controller.ImportGlossary(args[1]) };
            // seek <秒> [play]、toggle：播放（同 Mac）
            case "seek" when args.Length > 1 && double.TryParse(args[1], System.Globalization.CultureInfo.InvariantCulture, out var seekTo):
                host.Player.Seek(seekTo, args.Length > 2 && args[2] == "play");
                return Ok;
            // seekitem <秒> <anchor>：等於按了紀錄某一條的時間點（anchor 是 summary:0、topicPoint:1:2、topic:0 這類，M§101.3）；seek 是播放條的跳轉，會清掉
            case "seekitem" when args.Length > 1 && double.TryParse(args[1], System.Globalization.CultureInfo.InvariantCulture, out var itemAt):
                host.Player.Seek(itemAt, false, args.Length > 2 ? args[2] : null);
                return Ok;
            case "toggle": host.Player.Toggle(); return Ok;
            // playerclock on|off：假的播放，不出聲、不用 MediaPlayer，照真的時間走（虛擬機沒有音效裝置，驗播放跟隨、播放頭用，design-windows §11.97）
            case "playerclock" when args.Length > 1: host.Player.DebugClock(args[1] == "on"); return Ok;
            // charat <句子 id> <第幾個字>：那個字在螢幕上的框（實際像素：左 上 寬 高），給真的滑鼠點
            case "charat" when args.Length > 2 && long.TryParse(args[1], out var charLine) && int.TryParse(args[2], out var charAt):
                return main?.TranscriptTab.DebugCharacter(charLine, charAt) is { } box
                    ? new JsonObject { ["left"] = box.X, ["top"] = box.Y, ["width"] = box.Width, ["height"] = box.Height } : new JsonObject { ["error"] = "not shown" };
            // audiooutput on|off|real：當成有、沒有可以出聲的裝置（虛擬機本來就沒有，驗接上裝置之後才把錄音交給播放器）
            case "audiooutput" when args.Length > 1:
                Platform.AudioOutputs.DebugAvailable = args[1] switch { "on" => true, "off" => false, _ => null };
                return Ok;
            case "tab" when args.Length > 1 && DetailTabs.Resolve(args[1]) is { } resolved:
                main?.State.OpenTab(resolved.Tab, resolved.ExpandReview, resolved.ExpandNotes);
                return Ok;
            // 人物頁（M§60.2、design-windows §11.22）：sidebar people|meetings（側欄的「會議｜人物」）；person <人的 id>（切到人物、選這個人）
            case "sidebar" when args.Length > 1 && main is not null:
                if (args[1] == "glossary") main.State.ShowGlossary();   // sidebar glossary：側欄的「詞彙」（M§103）
                else main.State.SetSidebar(args[1] == "people" ? SidebarMode.People : SidebarMode.Meetings);
                return Ok;
            case "person" when args.Length > 1 && long.TryParse(args[1], out var personId) && main is not null:
                main.State.SelectPerson(personId);
                return Ok;
            case "closewindow" when args.Length > 1:
                if (args[1] == "main") main?.AppWindow.Hide();
                else if (args[1] == "settings") app.CloseSettings();
                return Ok;
            case "open" when args.Length > 1:
                switch (args[1])
                {
                    // open settings [頁面]：provider、templates、recording、transcription、models、general、ai、enterprise 或 0～7（R108、design-windows §11.41）；
                    // 以前的頁名（speakers、status、names、advanced、storage）開到現在的那一頁。沒給頁面時停在上次那頁
                    case "settings": app.ShowSettings(args.Length > 2 ? args[2] : null); break;
                    case "guide": app.ShowGuide(); break;
                    case "report": app.ShowReport(); break;
                    case "ask": app.ShowAskAll(); break;
                    case "onboarding": app.ShowOnboarding(); break;
                    // open account：舊用戶的「帳號」對話框（R136.4，同 Mac 的 preview account）
                    case "account": _ = app.ShowAccountDialog(); break;
                    default: app.ShowMain(); break;
                }
                return Ok;
            // settingssearch [文字]：等於在設定視窗的搜尋框打字（沒給文字是清掉）；回傳留下的頁面和目前的頁面
            case "settingssearch" when app.Settings is { } searching:
                searching.Search(args.Length > 1 ? args[1] : "");
                return new JsonObject { ["page"] = searching.CurrentPage, ["visible"] = new JsonArray([.. searching.VisiblePages.Select(x => (JsonNode)x)]) };
            case "quit": _ = app.Quit(confirmed: true); return Ok;
            // updateprompt <版本> [說明]：直接跳出「拾音 x 可以更新了」的詢問（不檢查更新；開發版沒有更新器，按「下載並更新」什麼都不做）
            case "updateprompt" when args.Length > 1:
                { var (version, notes) = (args[1], args.Length > 2 ? args[2] : null); host.Post(() => _ = App.Current.DebugAskToUpdate(version, notes)); }
                return Ok;
            // openlink <shiyin:…>：等於點了這個網址（AI 工具給的會議連結 shiyin://open?meeting=…&t=…，M§44.5）
            case "openlink" when args.Length > 1: { var link = args[1]; host.Post(() => App.Current.OpenLink(link)); } return Ok;
            // 待確認就地回答（R41，M§31.2）：reviewexpand <summary|decisions|actionItems|openQuestions|topic|custom|person> <位置> [第二個位置]（- 收合）；
            // reviewsubmit（送目前的草稿）；reviewskipall（全部略過）；review <會議 id> <答案 JSON：{"0":"答案"}> <略過的題號，逗號分隔>（直接送 SubmitReview）
            case "reviewexpand" when args.Length > 1 && main is not null:
            {
                var a = args.Length > 2 && int.TryParse(args[2], out var x) ? x : 0;
                var b = args.Length > 3 && int.TryParse(args[3], out var y) ? y : 0;
                main.ReviewDraft.Expanded = args[1] switch
                {
                    "summary" => NoteItemRef.Summary(a), "decisions" => NoteItemRef.Decisions(a), "actionItems" => NoteItemRef.ActionItems(a),
                    "openQuestions" => NoteItemRef.OpenQuestions(a), "topic" => NoteItemRef.TopicPoint(a, b), "custom" => NoteItemRef.Custom(a, b),
                    "person" => NoteItemRef.Person(a, b), _ => null,
                };
                main.Refresh();
                return Ok;
            }
            case "reviewsubmit" when main is not null:   // reviewsubmit [段落 位置 [第二個位置]]：給了段落就是按那一條卡片的「送出」（只送那幾題）
            {
                IReadOnlySet<int>? only = null;
                if (args.Length > 2 && main.State.Detail is { } submitDetail)
                {
                    var a = args.Length > 2 && int.TryParse(args[2], out var x) ? x : 0;
                    var b = args.Length > 3 && int.TryParse(args[3], out var y) ? y : 0;
                    NoteItemRef? r = args[1] switch
                    {
                        "summary" => NoteItemRef.Summary(a), "decisions" => NoteItemRef.Decisions(a), "actionItems" => NoteItemRef.ActionItems(a),
                        "openQuestions" => NoteItemRef.OpenQuestions(a), "topic" => NoteItemRef.TopicPoint(a, b), "custom" => NoteItemRef.Custom(a, b),
                        "person" => NoteItemRef.Person(a, b), _ => null,
                    };
                    only = r is { } rr && submitDetail.ReviewLinks.TryGetValue(rr, out var list) ? list.ToHashSet() : new HashSet<int>();
                }
                main.ReviewDraft.Submit(only);
                main.Refresh();
                return Ok;
            }
            // editnotes <會議 id> <會議紀錄 JSON 或 JSON 檔的路徑>：存成新的一版，同按「完成」（同 Mac 的 editnotes；design-windows §11.25）
            case "editnotes" when args.Length > 2 && long.TryParse(args[1], out var notesId):
            {
                var json = File.Exists(args[2]) ? File.ReadAllText(args[2]) : args[2];
                if (MeetingNotes.Decode(json) is not { } edited) return new JsonObject { ["error"] = "not notes JSON" };
                host.Controller.SaveEditedNotes(edited, notesId);
                return Ok;
            }
            case "reviewskipall" when main?.State.Detail is { } skipDetail:
                main.ReviewDraft.SkipAllUnanswered(skipDetail);
                main.ReviewDraft.Flush();
                main.Refresh();
                return Ok;
            case "review" when args.Length > 2 && main?.State.Detail is { } reviewDetail:
            {
                var answers = (JsonNode.Parse(args[2]) as JsonObject)?.Where(p => int.TryParse(p.Key, out _))
                    .ToDictionary(p => int.Parse(p.Key), p => p.Value?.GetValue<string>() ?? "") ?? [];
                var dismissed = (args.Length > 3 ? args[3] : "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet();
                return new JsonObject { ["ok"] = host.Controller.SubmitReview(reviewDetail.Meeting.Id!.Value, answers, dismissed) };
            }
            case "record-sim" when args.Length > 1:
                var speed = args.Length > 2 && double.TryParse(args[2], out var s) ? s : 1;
                // 第三個參數：1 是雙聲道，2 是雙聲道、電腦聲音全是 0（design-windows §11.18），3 是雙聲道的音檔左邊送麥克風、右邊送電腦聲音（M§97.5）
                var both = args.Length > 3 && args[3] is "1" or "2" or "3";
                return new JsonObject
                {
                    ["meetingId"] = host.Controller.StartSimulatedRecording(args[1], speed, both, main?.State.CurrentFolder, args.Length > 3 && args[3] == "2",
                                                                            args.Length > 3 && args[3] == "3"),
                };
            case "recordstop": host.Recorder.Stop(); return Ok;
            // 錄音中提問（M§129.3，名稱同 Mac）：liveask <問題>（等於在錄音畫面的提問按送出；不能問時回原因，Mac 是跳錯誤訊息）；
            // livejump <時間>（等於點回答裡出處的時間點）；recordingtab notes|ask（等於按右欄的分頁）；cancelask（等於按「取消」，Windows 只取消錄音中的提問）
            case "liveask" when args.Length > 1 && main is not null:
                return main.Recording.Ask.Send(string.Join(" ", args[1..])) is { } why ? new JsonObject { ["error"] = why } : Ok;
            case "livejump" when args.Length > 1 && main is not null: main.Recording.Jump(args[1]); return Ok;
            case "recordingtab" when args.Length > 1 && main is not null && args[1] is "notes" or "ask": main.Recording.SetPane(args[1] == "ask"); return Ok;
            // recordingside standard|wide|<DIP>（同 Mac，R154.7）：等於按右欄的「加寬右欄」或把分隔線拖到那個寬度；寫 settings.json 的 recordingSideWidth
            case "recordingside" when args.Length > 1 && main is not null:
                var columns = main.Recording.ColumnsWidth;
                if (args[1] == "standard") main.Recording.SetSideWidth(RecordingSideWidth.Standard);
                else if (args[1] == "wide") { if (columns <= 0) return new JsonObject { ["error"] = "錄音畫面沒有顯示" }; main.Recording.SetSideWidth(RecordingSideWidth.Wide(columns)); }   // l10n-skip
                else if (double.TryParse(args[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sideWidth)) main.Recording.SetSideWidth(sideWidth);
                else return new JsonObject { ["error"] = "recordingside standard|wide|<DIP>" };
                return Ok;
            case "cancelask" when main is not null: main.LiveAsk.Stop(); return Ok;
            // 提問（M§136.7，名稱同 Mac）：ask <會議 id> <問題>（選那場、切到提問、送出）；askstop（＝「停止」，會議頁或錄音中正在回答的那一題）；
            // askretry（＝失敗卡片的「重試」）；reanswer <問答 id>；askdelete <問答 id>；askcopy <問答 id>（回傳拷貝的文字；要用 --set debugCaptureClipboard=YES 開）；
            // livequick <1～4>（＝錄音中的常用問題）
            case "ask" when args.Length > 2 && main is not null && long.TryParse(args[1], out var askId):
                main.Reveal(askId);
                main.State.SetTab(DetailTab.Ask);
                main.AskTab.Submit(string.Join(" ", args[2..]), meeting: askId);
                return Ok;
            case "askstop" when main is not null:
                if (main.LiveAsk.Flow.Busy) main.LiveAsk.Stop(); else main.AskTab.Flow.Stop();
                return Ok;
            case "askretry" when main is not null:
                if (main.LiveAsk.Flow.Failure is not null) main.LiveAsk.Retry(); else main.AskTab.Retry();
                return Ok;
            case "reanswer" or "askdelete" or "askcopy" when args.Length > 1 && main is not null && long.TryParse(args[1], out var qid2) && host.Db.Question(qid2) is { } record:
                switch (args[0])
                {
                    case "reanswer": main.AskTab.Reanswer(record); return Ok;
                    case "askdelete": main.AskTab.Delete(record); return Ok;
                    default:
#if DEBUG
                        Views.AskCards.Captured = null;
                        Views.AskCards.Copy(Views.AskCards.PlainText(record, mid => main.State.Meetings.FirstOrDefault(m => m.Id == mid)?.Meeting.DisplayTitle,
                            mid => main.State.Meetings.FirstOrDefault(m => m.Id == mid)?.Meeting.MeetingDate));
                        return new JsonObject { ["text"] = Views.AskCards.Captured ?? "" };
#else
                        return Ok;
#endif
                }
            case "livequick" when args.Length > 1 && main is not null && int.TryParse(args[1], out var quickIndex) && quickIndex >= 1 && quickIndex <= AskService.QuickQuestions.Count:
                return main.Recording.Ask.Send(AskService.QuickQuestions[quickIndex - 1].Question) is { } quickWhy ? new JsonObject { ["error"] = quickWhy } : Ok;
            // questions <會議 id|all>：這場（或問所有會議）的問答（同 Mac 的 questions，Windows 直接回 JSON）：題目、scope（錄音中問的是 live）、回答
            case "questions" when args.Length > 1:
            {
                var list = host.Db.Questions(args[1] == "all" ? null : long.TryParse(args[1], out var qid) ? qid : -1);
                // 正在回答的一半的回答、失敗的那一題、放回輸入框的問題（M§136.7）：錄音中的優先，再來會議頁
                var flow = main is null ? null : main.LiveAsk.Flow.Busy || main.LiveAsk.Flow.Failure is not null ? main.LiveAsk.Flow : main.AskTab.Flow;
                var run = flow?.Run;
                var draft = run?.Draft;
                return new JsonObject
                {
                    ["askingLive"] = main?.LiveAsk.MeetingId is not null,
                    ["asking"] = flow?.Busy == true,
                    ["stream"] = run is null ? new JsonObject() : new JsonObject
                    {
                        ["question"] = run.Question, ["replacing"] = run.Replacing ?? -1, ["answer"] = draft?.Text ?? "",
                        ["points"] = draft?.Points?.Count ?? 0, ["suggestions"] = draft?.Suggestions?.Count ?? 0, ["citations"] = draft?.Citations.Count ?? 0,
                    },
                    ["failure"] = flow?.Failure is { } failure
                        ? new JsonObject { ["question"] = failure.Run.Question, ["message"] = failure.Message, ["replacing"] = failure.Run.Replacing ?? -1 }
                        : new JsonObject(),
                    ["restore"] = flow?.Restore ?? "",
                    ["questions"] = new JsonArray([.. list.Select(q => (JsonNode)new JsonObject
                    {
                        ["id"] = q.Id ?? -1, ["question"] = q.Question, ["scope"] = q.Scope, ["provider"] = q.Provider,
                        ["answer"] = JsonNode.Parse(q.Answer.Length > 0 ? q.Answer : "{}"),
                    })]),
                };
            }
            // stoptimer <秒數|off>：從現在起幾秒後定時停止（M§84）
            case "stoptimer" when args.Length > 1:
                host.Recorder.SetStopTimer(args[1] != "off" && double.TryParse(args[1], out var after) ? DateTime.Now.AddSeconds(after) : null);
                return Ok;
            case "recordpause": if (host.Recorder.IsPaused) host.Recorder.Resume(); else host.Recorder.Pause(); return Ok;
            // micpause on|off：等於按錄音畫面的麥克風圖示（R116、M§90）
            case "micpause": host.Recorder.SetMicPaused(args.Length > 1 && args[1] == "on"); return Ok;
            case "recordstall" when args.Length > 1 && int.TryParse(args[1], out var channel):
                host.Recorder.SimulateStall(channel, args.Length > 2 && double.TryParse(args[2], out var seconds) ? seconds : null);
                return Ok;
            case "recordinterrupt" when args.Length > 1 && int.TryParse(args[1], out var ch): host.Recorder.SimulateInterruption(ch); return Ok;
            case "recordlang" when args.Length > 1 && MeetingLanguages.Parse(args[1]) is { } language: host.Recorder.SwitchLanguage(language, LanguageSource.Manual); return Ok;
            // 麥克風（R58、M§38.7）：fakemic <名稱> <bluetooth 0|1> [內建的名稱]：假的麥克風（只在記憶體，第一支當成系統預設）；fakemic off 清掉。
            // 模擬錄音（record-sim）的 micDevice 照設定從這裡找，測得到選單、提示列、通知、換了之後錄音不中斷
            // enrollvoice <音檔> <名字>：用音檔代替麥克風錄「我的聲音」（design-windows §11.20），回傳錯誤訊息（成功是空的）
            case "enrollvoice" when args.Length > 2:
            {
                var samples = host.Decoder.Decode(args[1]);
                var error = host.Controller.EnrollVoice(args[2], samples).GetAwaiter().GetResult();
                return new JsonObject { ["error"] = error ?? "" };
            }
            case "enrolldelete": host.Controller.DeleteEnrollment(); return Ok;
            // playingapp <名稱> <meeting|browser|other> <裝置> <1=在預設裝置上> <預設裝置的名稱>｜playingapp off：假的正在出聲的 app（design-windows §11.18）
            case "playingapp" when args.Length > 1:
                host.FakePlayingApps = args[1] == "off" ? null
                    : args.Length > 5 ? [new Services.Capture.Recorder.PlayingApp(args[1], args[2], args[3], args[4] == "1", args[5])] : [];
                return Ok;
            case "fakemic" when args.Length > 1:
                if (args[1] == "off") host.FakeMicrophones = [];
                else
                {
                    var fakes = new List<Services.Capture.MicrophoneDevice> { new("fake:default", args[1], IsBluetooth: args.Length > 2 && args[2] == "1") };
                    if (args.Length > 3) fakes.Add(new("fake:builtin", args[3], IsBuiltIn: true));
                    host.FakeMicrophones = fakes;
                }
                return Ok;
            // micswitch <id|default>：等於在錄音列的麥克風清單選一支（沒在錄音時只改設定）
            case "micswitch" when args.Length > 1: host.Recorder.SwitchMicrophone(args[1] == "default" ? "" : args[1]); return Ok;
            case "michint" when args.Length > 1 && args[1] == "dismiss": host.Recorder.DismissMicHint(); return Ok;
            // textsize <−1～5>：會議內容的文字大小（R59），等於按快捷鍵或在設定頁選
            case "textsize" when args.Length > 1 && int.TryParse(args[1], out var level):
                host.Settings.Set(AppSettings.TextSizeKey, (double)TextSizes.Clamp(level));
                return Ok;
            // import [lang=zh|en|ja] <檔案…>：同 Mac 的 shiyinctl import。跟拖進來一樣分流：封包、逐字稿、Markdown 直接匯入，錄音不跳匯入選項
            // 會議的參考文件（design-windows §11.8、M§39.7）：adddoc <會議 id> <檔案>…（同「加入文件…」選了這些檔）；drop <檔案>…（等於拖進主視窗）；
            // removedoc <文件 id>；docread <檔案> <zh|en|ja>（只讀出文字，回傳 kind、pages、ocr 或 error）；docbanner <會議 id> dismiss|resummarize
            case "adddoc" when args.Length > 2 && long.TryParse(args[1], out var docMeeting):
                _ = host.Controller.AddDocuments(args[2..], docMeeting);
                return Ok;
            case "drop" when args.Length > 1: main?.RequestImport(args[1..]); return Ok;
            case "removedoc" when args.Length > 1 && long.TryParse(args[1], out var documentId): host.Controller.RemoveDocument(documentId); return Ok;
            case "docread" when args.Length > 2:
            {
                var docLanguage = MeetingLanguages.Parse(args[2]) ?? MeetingLanguage.Zh;
                var started = DateTime.UtcNow;
                try
                {
                    var r = Task.Run(() => DocumentFiles.Read(args[1], docLanguage, new Platform.WindowsOcr())).GetAwaiter().GetResult();
                    return new JsonObject
                    {
                        ["kind"] = r.Kind.Raw(), ["pages"] = new JsonArray([.. r.Pages.Select(x => (JsonNode)x)]), ["ocr"] = r.Ocr,
                        ["seconds"] = (DateTime.UtcNow - started).TotalSeconds,
                    };
                }
                catch (Shiyin.IO.DocumentError e) { return new JsonObject { ["error"] = e.Message, ["code"] = e.Code }; }
            }
            case "docbanner" when args.Length > 2 && long.TryParse(args[1], out var bannerMeeting):
                if (args[2] == "dismiss") host.Controller.DismissDocumentsChanged(bannerMeeting); else host.Controller.Resummarize(bannerMeeting);
                return Ok;
            case "import" when args.Length > 1:
            {
                var files = args[1..].ToList();
                var options = new ImportOptions();
                if (files[0].StartsWith("lang=") && MeetingLanguages.Parse(files[0][5..]) is { } importLanguage)
                {
                    options = options with { Language = importLanguage };
                    files.RemoveAt(0);
                }
                var folder = main?.State.CurrentFolder;
                var media = host.Controller.RequestImport(files, folder, main?.State.Selection);
                _ = host.Controller.ImportFiles(media, options, folder);
                return Ok;
            }
            // 拆成兩句（M§46.3，對目前選取的會議）：splitsegment <段落 id> <UTF-16 位置> <說話者|new> [前半句的說話者|new]；
            // splitmode <段落 id> 打開對話框（等於右鍵「拆成兩句…」）；splitcaret <位置> 把對話框的游標放到那裡；undospeaker 復原
            case "splitsegment" when args.Length > 3 && main?.State.Selection is long splitMeeting && long.TryParse(args[1], out var splitId) && int.TryParse(args[2], out var at):
                host.Controller.SplitSegment(splitMeeting, splitId, at, args[3] == "new" ? null : int.Parse(args[3]),
                    args.Length > 4 ? new Shiyin.Data.AppDatabase.HeadSpeaker(args[4] == "new" ? null : int.Parse(args[4])) : null);
                return Ok;
            case "splitmode" when args.Length > 1 && main?.State.Detail is { } splitDetail && long.TryParse(args[1], out var modeId)
                                  && splitDetail.Segments.FirstOrDefault(s => s.Id == modeId) is { } splitSegment:
                _ = Dialogs.SplitSegment(main, splitDetail, splitSegment);
                return Ok;
            case "splitcaret" when args.Length > 1 && int.TryParse(args[1], out var caret): Dialogs.SplitBox?.Select(caret, 0); return Ok;
            case "undospeaker" when main?.State.Selection is long undoMeeting: host.Controller.UndoSpeakerEdit(undoMeeting); return Ok;
            // 多選（R88、M§62、design-windows §11.23）：selectmany <id,id,…>（等於 Ctrl 點選）；trashmany、restoremany、purgemany <id,id,…>（不經過確認）；
            // showtrash 0|1；confirmemptytrash（打開確認對話框）；emptytrash（不經過確認）
            case "selectmany" when args.Length > 1 && main is not null: main.State.SetListSelection(Ids(args[1])); return Ok;
            case "trashmany" when args.Length > 1: host.Controller.MoveToTrash(Ids(args[1])); return Ok;
            // 詞彙表的群組（M§100.4、design-windows §11.59）：glossarygroup add <名稱> | rename <id> <名稱> | delete <id> | set <群組 id> <詞 id,…> on|off
            case "glossarygroup" when args.Length > 2:
                switch (args[1])
                {
                    case "add": host.Controller.CreateGlossaryGroup(args[2]); break;
                    case "rename" when args.Length > 3 && long.TryParse(args[2], out var renameId): host.Controller.RenameGlossaryGroup(renameId, args[3]); break;
                    case "delete" when long.TryParse(args[2], out var deleteId): host.Controller.DeleteGlossaryGroup(deleteId); break;
                    case "set" when args.Length > 4 && long.TryParse(args[2], out var setId): host.Controller.SetGroup(setId, Ids(args[3]), args[4] == "on"); break;
                }
                main?.Refresh();
                return Ok;
            // glossaryfilter all|none|<群組 id>：詞彙表（主視窗側欄的「詞彙」，M§103）看哪一組；glossarysort added|recent|alpha
            case "glossaryfilter" when args.Length > 1 && main is not null:
                main.GlossaryEditor.GlossaryFilter = args[1] == "all" ? 0 : args[1] == "none" ? -1 : long.TryParse(args[1], out var filterId) ? filterId : 0;
                main.Refresh();
                return Ok;
            // 詞彙頁（M§110）：glossaryselect <詞,…>（空的是取消選取）、glossaryfind <字>（\n 寫成換行）、glossaryfindsubmit（按 Enter）
            case "glossaryselect" when main is not null:
            {
                var wanted = (args.Length > 1 ? args[1] : "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(w => w.ToLowerInvariant()).ToHashSet();
                main.GlossaryEditor.DebugSelect(host.Db.Glossary().Where(g => wanted.Contains(g.Term.ToLowerInvariant())).Select(g => g.Id).OfType<long>());
                return Ok;
            }
            case "glossaryfind" when main is not null:
                main.GlossaryEditor.DebugFind(string.Join(' ', args.Skip(1)).Replace("\\n", "\n"));
                return Ok;
            case "glossaryfindsubmit" when main is not null:
                main.GlossaryEditor.DebugSubmit();
                return Ok;
            case "glossarysort" when args.Length > 1:
                host.Settings.Set(AppSettings.GlossarySortKey, args[1]);
                main?.Refresh();
                return Ok;
            // openglossary：等於按設定頁的「打開詞彙表」（M§103）
            case "openglossary": app.ShowGlossary(); return Ok;
            // glossaryorder <會議 id>：轉錄這場時詞彙的順序（M§98.5、design-windows §11.57）
            case "glossaryorder" when args.Length > 1 && long.TryParse(args[1], out var orderId) && host.Db.Meeting(orderId) is { } orderMeeting:
            {
                var context = host.Db.GlossaryContext(orderId);
                var terms = host.Enterprise.Glossary.Merged(host.Db.Glossary().Select(t => t.Term));
                var ranked = GlossaryOrder.Rank(terms, context, host.Db.GlossaryGroupsOf(terms));
                return new JsonObject
                {
                    ["terms"] = new JsonArray([.. ranked.Terms.Select(t => (JsonNode)t)]), ["related"] = ranked.Related,
                    ["folderMeetings"] = context.Folder.Count, ["recentMeetings"] = context.Recent.Count,
                    ["prompt"] = WhisperRules.Prompt(ranked.Terms, orderMeeting.MeetingLanguage),
                };
            }
            // prioritize <會議 id>[,…]：等於右鍵選單的「先轉錄這場」（M§96.4）
            case "prioritize" when args.Length > 1: host.Controller.PrioritizeTranscription(Ids(args[1]), announce: true); return Ok;
            case "restoremany" when args.Length > 1: host.Controller.Restore(Ids(args[1])); return Ok;
            case "purgemany" when args.Length > 1: host.Controller.DeletePermanently(Ids(args[1])); return Ok;
            case "showtrash" when main is not null: main.State.ShowTrashList(args.Length > 1 && args[1] == "1"); return Ok;
            case "confirmemptytrash" when main is not null: _ = main.ConfirmEmptyTrash(); return Ok;
            case "emptytrash": host.Controller.EmptyTrash(); return Ok;
            // requestui retranscribe <會議 id>｜clearquestions <會議 id>｜mergeperson <人的 id> <另一位的 id>：打開不能復原的動作的確認（R160.21、M§140，同 Mac；用 dialogui 按）
            case "requestui" when args.Length > 2 && main is not null && long.TryParse(args[2], out var requestId):
                switch (args[1])
                {
                    case "retranscribe": main.State.Reveal(requestId); _ = main.RequestRetranscribe(requestId); return Ok;
                    case "clearquestions": main.State.Reveal(requestId); _ = Dialogs.ClearQuestions(main, host, requestId, main.Refresh); return Ok;
                    case "mergeperson" when args.Length > 3 && long.TryParse(args[3], out var intoId) && main.State.People.FirstOrDefault(p => p.Id == intoId) is { } into:
                        _ = main.ConfirmMergePerson(requestId, into);
                        return Ok;
                    default: return new JsonObject { ["error"] = "unknown request" };
                }
            // 刪除一句（R89、M§63）：deletesegment <會議 id> <段落 id>；分割會議（R90、M§64）：splitmeeting <會議 id> <段落 id>（不經過確認），
            // splitconfirm <會議 id> <段落 id>（打開確認對話框，等於右鍵「從這裡分成兩場…」）
            case "deletesegment" when args.Length > 2 && long.TryParse(args[1], out var deleteMeeting) && long.TryParse(args[2], out var deleteId):
                main?.State.Reveal(deleteMeeting);
                host.Controller.DeleteSegment(deleteMeeting, deleteId);
                return Ok;
            // 刪除一位說話者的所有句子（R171、M§144）：deletespeaker <會議 id> <說話者編號或名字>（打開確認，等於選單的「刪除「X」說的所有句子…」）；
            // 最後加 confirm 不經過確認直接刪（同 Mac）
            case "deletespeaker" when args.Length > 2 && main is not null && long.TryParse(args[1], out var speakerMeeting):
            {
                main.State.Reveal(speakerMeeting);
                if (MeetingDetail.Load(host.Db, speakerMeeting) is not { } speakerDetail) return new JsonObject { ["error"] = "no meeting" };
                int? speakerIdx = int.TryParse(args[2], out var given) ? given
                    : speakerDetail.Speakers.Where(p => p.Value == args[2]).Select(p => (int?)p.Key).FirstOrDefault();
                if (speakerIdx is not int deleteIdx) return new JsonObject { ["error"] = "no speaker" };
                if (args.Length > 3 && args[3] == "confirm") host.Controller.DeleteSpeakerSegments(speakerMeeting, deleteIdx);
                else _ = main.ConfirmDeleteSpeakerSegments(speakerDetail, deleteIdx);
                return Ok;
            }
            case "splitmeeting" when args.Length > 2 && long.TryParse(args[1], out var splitWhole) && long.TryParse(args[2], out var splitAt):
                main?.State.Reveal(splitWhole);
                _ = host.Controller.SplitMeeting(splitWhole, splitAt);
                return Ok;
            case "splitconfirm" when args.Length > 2 && main is not null && long.TryParse(args[1], out var confirmMeeting) && long.TryParse(args[2], out var confirmAt):
            {
                main.State.Reveal(confirmMeeting);
                main.State.SetTab(DetailTab.Transcript);
                if (main.State.Detail?.Segments.FirstOrDefault(s => s.Id == confirmAt) is not { } confirmSegment) return new JsonObject { ["error"] = "no such segment" };
                _ = main.ConfirmSplitMeeting(confirmMeeting, confirmSegment);
                return Ok;
            }
            // 編輯會議（R107、M§81.6，同 Mac 的名稱）：editmeeting <會議 id> keep=<開始>-<結束>[,…] [split=<秒>] [merge=<會議 id>[:<開始>-<結束>,…]]
            //（不經過畫面和確認；merge 沒給範圍是整場，照會議開始的先後接）；restoreedit <會議 id>（不經過確認）、confirmrestoreedit <會議 id>；
            // editage <會議 id> <天數>（把最後編輯的時間改早，接著清一次過期的）；openedit <會議 id>（打開編輯畫面）
            case "editmeeting" when args.Length > 1 && long.TryParse(args[1], out var editId) && host.Db.Meeting(editId) is { } editMeeting:
            {
                static List<(double, double)> Ranges(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(r => r.Split('-')).Where(p => p.Length == 2 && Num(p[0]) is not null && Num(p[1]) is not null)
                    .Select(p => (Num(p[0])!.Value, Num(p[1])!.Value)).ToList();
                List<(double, double)> Whole(Meeting m) => [(0, Math.Max(m.DurationSeconds ?? 0, host.Db.Segments(m.Id!.Value).Select(x => x.End).DefaultIfEmpty(0).Max()))];
                var mine = Whole(editMeeting);
                double? cut = null;
                (Meeting Meeting, List<(double, double)> Ranges)? merged = null;
                foreach (var arg in args[2..])
                {
                    var value = arg.Split('=', 2) is { Length: 2 } kv ? kv[1] : "";
                    if (arg.StartsWith("keep=")) mine = Ranges(value);
                    else if (arg.StartsWith("split=")) cut = Num(value);
                    else if (arg.StartsWith("merge=") && long.TryParse(value.Split(':')[0], out var otherId) && host.Db.Meeting(otherId) is { } other)
                        merged = (other, value.Split(':', 2) is { Length: 2 } parts ? Ranges(parts[1]) : Whole(other));
                }
                var pieces = mine.Select(r => new EditPlan.Piece(editId, r.Item1, r.Item2)).ToList();
                if (merged is { } m2)
                {
                    var theirs = m2.Ranges.Select(r => new EditPlan.Piece(m2.Meeting.Id!.Value, r.Item1, r.Item2)).ToList();
                    pieces = string.CompareOrdinal(m2.Meeting.CreatedAt, editMeeting.CreatedAt) < 0 ? [.. theirs, .. pieces] : [.. pieces, .. theirs];
                }
                _ = host.Controller.ApplyMeetingEdit(editId, new EditPlan(pieces), cut);
                return Ok;
            }
            case "restoreedit" when args.Length > 1 && long.TryParse(args[1], out var restoreId): _ = host.Controller.RestoreMeetingEdit(restoreId); return Ok;
            case "confirmrestoreedit" when args.Length > 1 && main is not null && long.TryParse(args[1], out var confirmRestore): _ = main.ConfirmRestoreEdit(confirmRestore); return Ok;
            case "editage" when args.Length > 1 && long.TryParse(args[1], out var ageId):
                host.Db.AgeEdit(ageId, args.Length > 2 ? Num(args[2]) ?? 31 : 31);
                host.Controller.PurgeExpiredEdits();
                return Ok;
            case "openedit" when args.Length > 1 && main is not null && long.TryParse(args[1], out var openId): main.OpenEditor(openId); return Ok;
            // editorstate start=<秒> end=<秒> del=<a-b,…> sel=<a-b|none> cut=<秒|none> playhead=<秒> zoom=<倍> merge=<會議 id|none> lines=<id,…> play apply cancel：
            // 直接改打開的編輯畫面（同 Mac；apply、cancel 等於按「套用…」「取消」，會打開確認）
            case "editorstate" when Views.MeetingEditView.Current is { } view:
            {
                var e = view.Editor;
                static (double, double)? Range(string text) => text.Split('-') is { Length: 2 } p && Num(p[0]) is double a && Num(p[1]) is double b ? (Math.Min(a, b), Math.Max(a, b)) : null;
                foreach (var arg in args[1..])
                {
                    var parts = arg.Split('=', 2);
                    var value = parts.Length > 1 ? parts[1] : "";
                    switch (parts[0])
                    {
                        case "start": e.DebugSetRange(Num(value), null); break;
                        case "end": e.DebugSetRange(null, Num(value)); break;
                        case "del": e.DebugSetDeleted(value.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Range).OfType<(double, double)>()); break;
                        case "sel": e.SetSelection(Range(value)); break;
                        case "cut": e.DebugSetCut(Num(value)); break;
                        case "playhead": e.Seek(Num(value) ?? 0); break;
                        case "zoom": view.SetZoomForDebug(Num(value) ?? 1); break;
                        case "lines": view.SelectLinesForDebug(value.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse)); break;
                        case "merge":
                            if (long.TryParse(value, out var mergeId) && host.Db.Meeting(mergeId) is { } mergeMeeting) view.MergeForDebug(mergeMeeting);
                            else e.Unmerge();
                            break;
                        case "swap": e.SwapMergeOrder(); break;   // 合併時對調先後（R107.11）
                        case "play": view.TogglePlayForDebug(); break;
                        case "apply": _ = view.ConfirmApply(); break;
                        case "cancel": _ = view.Cancel(); break;
                    }
                }
                return Ok;
            }
            case "purge" when args.Length > 1 && long.TryParse(args[1], out var purge): host.Controller.DeletePermanently(purge); return Ok;
            // export <notes|transcript|audio|package> <格式> <路徑> [times 1/0] [speakers 1/0] [會議 id，預設目前選取的]：同 Mac 的 shiyinctl export。
            // 在 UI 執行緒上跑（PDF 要建 WebView2），所以不等它：失敗時寫 <路徑>.error（同 Mac）
            case "export" when args.Length > 3 && Enum.TryParse<ExportItem>(args[1], true, out var item):
            {
                var path = args[3];
                var exportId = args.Length > 6 && long.TryParse(args[6], out var given) ? given : main?.State.Selection;
                // 收到的每一次進度寫進 <路徑>.progress.json（R120，同 Mac）；exportcancel 取消進行中的這一個
                var values = new List<double>();
                debugExport = new CancellationTokenSource();
                var token = debugExport.Token;
                _ = ExportAsync();
                async Task ExportAsync()
                {
                    var result = "ok";
                    try
                    {
                        if (exportId is not long id) throw new InvalidOperationException("no meeting selected");  // l10n-skip
                        await host.Controller.Export(item, args[2], args.Length <= 4 || args[4] == "1", args.Length <= 5 || args[5] == "1", id, path,
                            token, progress: new SyncProgress(v => { lock (values) values.Add(v); }));
                    }
                    catch (OperationCanceledException) { result = "cancelled"; }
                    catch (Exception e) { result = "error"; File.WriteAllText(path + ".error", $"ERROR {e.Message}"); }
                    double[] seen;
                    lock (values) seen = [.. values];
                    File.WriteAllText(path + ".progress.json", new JsonObject
                    {
                        ["result"] = result, ["values"] = new JsonArray([.. seen.Select(v => (JsonNode)v)]), ["exists"] = File.Exists(path),
                    }.ToJsonString());
                }
                return Ok;
            }
            case "exportcancel":
            {
                debugExport?.Cancel();
                return Ok;
            }
            // gcstress <秒> [off]：一直放上、拆掉按鈕，拆的時候在別的執行緒逼出完整回收，看會不會當掉（design-windows §11.106）。
            // off 是不保護，對照用
            case "gcstress" when args.Length > 1 && main is not null && double.TryParse(args[1], out var stressSeconds):
                return Later(() => Task.Run(() => GcStress(host, main, stressSeconds, args.Contains("off"))));
            // metrics [reset]：UI 執行緒最長卡住多久（同 Mac 的 metrics，M§21.12）；加 reset 讀完歸零
            case "metrics":
            {
                var result = new JsonObject { ["maxMainGapMs"] = Math.Round(DebugMetrics.MaxMainGapMs, 1) };
                if (args.Length > 1 && args[1] == "reset") DebugMetrics.Reset();
                return result;
            }
            // cancel <會議 id>、retry <會議 id>：等於會議頁的「取消」「重試／重新下載」（名稱同 Mac）
            case "cancel" when args.Length > 1 && long.TryParse(args[1], out var cancelId): host.Controller.CancelJobs(cancelId); return Ok;
            case "retry" when args.Length > 1 && long.TryParse(args[1], out var retryId): host.Controller.Retry(retryId); return Ok;
            case "llmprovider" when args.Length > 1:
                host.Settings.DebugProvider = LLMProviders.Parse(args[1]);
                host.Settings.DebugModel = args.Length > 2 ? args[2] : null;
                host.Settings.NotifySummarizerChanged();
                return Ok;
            // 企業伺服器（design-windows §12.11）：login <網址> <信箱>（伺服器開發用的登入，不經過瀏覽器，登入後套用預設）、logout、
            // expire（access token 立刻過期）、local <會議 id>（等於按「改在這台電腦轉錄」）。結果看 state 的 enterprise
            case "enterprise" when args.Length > 1:
                switch (args[1])
                {
                    case "login" when args.Length > 3:
                        enterpriseError = null;
                        _ = Task.Run(async () =>
                        {
                            try { await host.Enterprise.DebugDevSignIn(args[2], args[3]); host.ApplyEnterpriseDefaults(); }
                            catch (Exception e) { enterpriseError = e.Message; }
                        });
                        break;
                    case "logout": _ = Task.Run(() => host.Enterprise.SignOut()); break;
                    case "expire": host.Enterprise.InvalidateAccess(); break;
                    case "glossary": _ = Task.Run(() => host.Enterprise.RefreshGlossary()); break;   // 重新拿公司詞彙表（R53）
                    // pending：還在等瀏覽器的登入頁網址（虛擬機沒有瀏覽器時，從外面登入、再用 Start-Process 交回 shiyin://auth）
                    case "pending": return new JsonObject { ["url"] = host.Enterprise.PendingLoginUrl?.ToString() ?? "" };
                    case "join" when args.Length > 2:   // join <shiyin://join?server=…>：等於點了加入連結（R49.7）
                        { var link = args[2]; host.Post(() => App.Current.OpenLink(link)); }
                        break;
                    case "local" when args.Length > 2 && long.TryParse(args[2], out var meeting): host.Runner.TranscribeLocally(meeting); break;
                }
                return Ok;
            case "llmkey" when args.Length > 2 && host.Keys is MemoryKeyStore memory:
                memory.Keys[args[1]] = args[2];
                host.Settings.NotifyKeysChanged();   // 等於存了新的 key：解除暫停（M§34.4）
                return Ok;
            case "summarizer":   // 整理工具準備好了沒、登入快取（M§34.6）
            {
                var problem = host.Settings.SummarizerProblem;
                return new JsonObject
                {
                    ["provider"] = host.Settings.Provider.Code(), ["ready"] = problem is null,
                    ["problem"] = problem is null ? "" : problem.Kind.ToString(), ["message"] = problem?.Message ?? "",
                    ["action"] = problem?.ActionTitle ?? "",
                    ["loggedIn"] = new JsonObject
                    {
                        ["claude"] = CliLogin.Cached(LLMProvider.Claude) is { } c ? (c ? "yes" : "no") : "unknown",
                        ["codex"] = CliLogin.Cached(LLMProvider.Codex) is { } x ? (x ? "yes" : "no") : "unknown",
                        ["antigravity"] = CliLogin.Cached(LLMProvider.Antigravity) is { } a ? (a ? "yes" : "no") : "unknown",
                        ["grok"] = CliLogin.Cached(LLMProvider.Grok) is { } g ? (g ? "yes" : "no") : "unknown",
                    },
                };
            }
            case "loginrefresh":   // 重新查 claude、codex、agy、grok 的登入狀態
                host.Post(async () =>
                {
                    await CliLogin.Refresh(LLMProvider.Claude);
                    await CliLogin.Refresh(LLMProvider.Codex);
                    await CliLogin.Refresh(LLMProvider.Antigravity);
                    await CliLogin.Refresh(LLMProvider.Grok);
                });
                return Ok;
            case "llmurl" when args.Length > 2 && LLMProviders.Parse(args[1]) is { } provider: host.Llm.BaseUrlOverrides[provider] = args[2]; return Ok;
            case "modelurl" when args.Length > 2 && Enum.TryParse<ModelStore.Model>(args[1], true, out var model): host.Models.DebugUrls[model] = args[2]; return Ok;
            case "model" when args.Length > 2 && Enum.TryParse<ModelStore.Model>(args[2], true, out var m):
                switch (args[1])
                {
                    case "start": host.Models.Start(m); break;
                    case "pause": host.Models.Pause(m); break;
                    case "delete": host.Models.Delete(m); break;
                }
                return Ok;
            case "hotkey": host.HotKeys.Simulate(args.ElementAtOrDefault(1) switch { "bookmark" => HotKey.Bookmark, "mic" => HotKey.Mic, _ => HotKey.Record }); return Ok;
            case "meetingapp" when args.Length > 2:
                host.Detector.Simulated[args[1]] = args[2] == "on";
                return Ok;
            case "micusage":   // micusage [次數]：現在誰在用麥克風，兩個來源分開列（design-windows §12.4）；給次數就連續看，量時間、有沒有漏控制代碼和記憶體
            {
                var usage = new WindowsMicrophoneUsage();
                var times = args.Length > 1 ? int.Parse(args[1]) : 1;
                using var self = System.Diagnostics.Process.GetCurrentProcess();
                (int Handles, long KB) Used() { self.Refresh(); return (self.HandleCount, self.PrivateMemorySize64 / 1024); }
                usage.AppsUsingMicrophone();
                var (first, watch) = (Used(), System.Diagnostics.Stopwatch.StartNew());
                for (var i = 0; i < times; i++) usage.AppsUsingMicrophone();
                var (each, last) = (watch.Elapsed.TotalMilliseconds / times, Used());
                return new JsonObject
                {
                    ["capturing"] = new JsonArray([.. usage.Capturing().Order().Select(x => (JsonNode)x)]), ["recorded"] = new JsonArray([.. usage.Recorded().Order().Select(x => (JsonNode)x)]),
                    ["ms"] = Math.Round(each, 2), ["handles"] = last.Handles - first.Handles, ["privateKB"] = last.KB - first.KB,
                };
            }
            // 錄音島（design-windows §11.21、M§57.3）：island hover on|off（等於滑鼠移上去、移開）；meetingaction <later|mute|start|continue|stop>（按島上偵測會議的按鈕）
            case "island" when args.Length > 2 && args[1] == "hover": app.Island?.SetHover(args[2] == "on"); return Ok;
            case "meetingaction" when args.Length > 1:
                if (app.PromptWindow is { } small) small.Perform(args[1]); else app.Island?.Perform(args[1]);
                return Ok;
            case "rediarize" when args.Length > 2 && long.TryParse(args[1], out var meeting):
                host.Controller.Rediarize(meeting, int.TryParse(args[2], out var n) ? n : null);
                return Ok;
            case "language" when args.Length > 2 && long.TryParse(args[1], out var lm) && MeetingLanguages.Parse(args[2]) is { } l:
                host.Controller.SetMeetingLanguage(lm, l);
                return Ok;
            // 匿名使用統計（design-windows §12.10、M§30.7）：DEBUG 版只在這裡設了網址才累計、送出
            case "usageurl" when args.Length > 1:   // usageurl <網址|off>：只在記憶體設統計網址
                host.Usage.Url = args[1] == "off" ? null : args[1];
                host.Usage.Touch();
                return Ok;
            case "usage": return host.Usage.DebugSnapshot();   // 目前的檔案和下一份要送的
            case "usageage" when args.Length > 1 && int.TryParse(args[1], out var days): host.Usage.DebugAge(days); return Ok;   // 把今天的匯總改成幾天前
            case "usagesend": _ = host.Usage.SendPending(); return Ok;
            default: return new JsonObject { ["error"] = "unknown command" };
        }
    }

    static string? enterpriseError;

    /// <summary>「1,3,4」這種逗號分隔的會議 id</summary>
    static List<long> Ids(string text) =>
        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => long.TryParse(s, out var v) ? v : -1).Where(v => v >= 0).ToList();

    /// <summary>state 的 tools：執行檔、桌面版的名稱和啟動用的 id、子程序的 PATH</summary>
    static JsonObject? ToolState(ToolCommand? tool) => tool is null ? null : new JsonObject
    {
        ["path"] = tool.Executable, ["desktopApp"] = tool.DesktopApp, ["appId"] = tool.AppUserModelId,
        ["pathEnv"] = tool.Environment?.GetValueOrDefault("PATH")?.Split(';').FirstOrDefault(),
    };

    static double? Num(string text) => double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;

    /// <summary>打開的編輯畫面（同 Mac 的 editor）：把手、刪掉的段落、片段、試聽的時間；沒打開是空的物件</summary>
    static JsonObject EditorState()
    {
        if (Views.MeetingEditView.Current is not { } view) return new JsonObject();
        var e = view.Editor;
        var plan = e.Plan;
        var (time, simulated) = view.PreviewState;
        return new JsonObject
        {
            ["meetingId"] = e.MeetingId, ["start"] = e.Start, ["end"] = e.End, ["total"] = e.Total, ["playhead"] = e.Playhead, ["zoom"] = e.Zoom,
            ["deleted"] = new JsonArray([.. e.Deleted.Select(r => (JsonNode)new JsonArray(r.Lower, r.Upper))]),
            ["selection"] = e.Selection is { } sel ? new JsonArray(sel.Lower, sel.Upper) : null, ["cut"] = e.Cut ?? -1, ["planCut"] = e.PlanCut ?? -1,
            ["merged"] = e.MergedPart?.Id ?? -1, ["isPlaying"] = e.IsPlaying, ["hasChanges"] = e.HasChanges, ["planDuration"] = plan.Duration,
            ["pieces"] = new JsonArray([.. plan.Pieces.Select(p => (JsonNode)new JsonArray(p.MeetingId, p.Start, p.End))]),
            ["selectedLines"] = new JsonArray([.. e.SelectedLines.Order().Select(x => (JsonNode)x)]), ["lines"] = e.Lines.Count, ["removedLines"] = e.RemovedLines,
            ["loadingPeaks"] = e.IsLoadingPeaks, ["peaks"] = new JsonArray([.. e.Peaks.Select(p => (JsonNode)new JsonArray(p.Key, p.Value.Length))]),
            ["summary"] = e.Summary.Main + e.Summary.Detail,
            ["preview"] = new JsonObject { ["time"] = time, ["simulated"] = simulated },
        };
    }

    /// <summary>state 的 glossaryGroups（M§100.4）：id、名稱、詞數</summary>
    static JsonArray GlossaryGroupsJson(AppHost host)
    {
        var memberships = host.Db.GlossaryMemberships();
        return new JsonArray([.. host.Db.GlossaryGroups().Select(g => (JsonNode)new JsonObject
        {
            ["id"] = g.Id, ["name"] = g.Name, ["terms"] = memberships.Values.Count(list => list.Contains(g.Id)),
        })]);
    }

    static JsonNode State(AppHost host, MainWindow? main)
    {
        var r = host.Recorder;
        var running = new JsonArray();
        foreach (var lane in Enum.GetValues<JobLane>())
            if (host.Runner.Running(lane) is { } job)
                running.Add(new JsonObject
                {
                    ["lane"] = lane.Code(), ["meetingId"] = job.Job.MeetingId, ["kind"] = job.Job.Kind.Code(), ["stage"] = job.Stage, ["progress"] = job.Progress,
                    ["server"] = job.Server is { } note ? new JsonObject { ["text"] = note.Text, ["waiting"] = note.Waiting } : null,
                });
        var models = new JsonObject();
        foreach (var model in Enum.GetValues<ModelStore.Model>()) models[model.ToString()] = host.Models.StateOf(model).ToString();
        return new JsonObject
        {
            ["version"] = host.Version,
            ["home"] = host.Paths.Home,
            ["selection"] = main?.State.Selection,
            // 多選、清空垃圾桶、分割會議（M§62、§64）：對話框開著時是要處理的那幾場、那一句
            ["multiSelected"] = new JsonArray([.. (main?.State.MultiSelected ?? []).Select(x => (JsonNode)x)]),
            // 排隊等轉錄的會議，照轉錄的順序（M§96.4）
            ["transcribeQueue"] = new JsonArray([.. host.Controller.TranscribeQueue().Select(x => (JsonNode)x)]),
            ["glossaryGroups"] = GlossaryGroupsJson(host),
            // 分享會議（M§99.6）：分享對話框的樣子、選到的「與我分享」、與我分享的場數、上傳下載中
            ["shareDialog"] = ShareDialog.Current is { } shareDialog ? new JsonObject
            {
                ["meetingId"] = shareDialog.MeetingId, ["mode"] = shareDialog.Mode, ["emails"] = new JsonArray([.. shareDialog.Emails.Select(e => (JsonNode)e)]),
            } : null,
            ["selectedShared"] = main?.State.SelectedShared,
            ["sharedWithMe"] = host.Controller.SharedWithMe.Count,
            ["shareBusy"] = host.Controller.ShareBusy,
            ["shareProgress"] = host.Controller.ShareProgress,
            ["showTrash"] = main?.State.ShowTrash,
            ["trashCount"] = main?.State.Trash.Count,
            ["confirmPurge"] = new JsonArray([.. (main?.PurgeTargets ?? []).Select(x => (JsonNode)x)]),
            ["confirmEmptyTrash"] = main?.ConfirmingEmptyTrash,
            ["splitMeetingRequest"] = main?.SplitMeetingRequest ?? -1,
            ["splittingMeeting"] = host.Controller.ApplyingEdit ?? -1,
            // 編輯會議（M§81.6，同 Mac）：正在套用的那場、打開的編輯畫面、選取中的會議的快照（剩幾天）、合併時選會議的彈窗、還原的確認
            ["applyingEdit"] = host.Controller.ApplyingEdit ?? -1,
            ["editingMeeting"] = main?.EditingMeeting ?? -1,
            ["editor"] = EditorState(),
            ["meetingEdit"] = main?.State.Selection is long editSelection && host.Db.EditRecord(editSelection) is { } record ? new JsonObject
            {
                ["audioFile"] = record.AudioFile, ["daysLeft"] = record.DaysLeft(), ["editedAt"] = record.EditedAt,
                ["splitInto"] = new JsonArray([.. record.SplitIds.Select(x => (JsonNode)x)]), ["mergedFrom"] = new JsonArray([.. record.MergedIds.Select(x => (JsonNode)x)]),
            } : new JsonObject(),
            ["mergePickerOpen"] = Dialogs.MergePickerOpen,
            ["confirmRestoreEdit"] = Dialogs.RestoringEdit ?? -1,
            ["tab"] = main?.State.Tab.ToString().ToLowerInvariant(),
            ["reviewExpanded"] = main?.State.ReviewExpanded,
            ["notesView"] = host.Settings.NotesView,
            // 「人物」（M§66、design-windows §11.25）：選取中的會議每一張的名字、對到的說話者、說了幾秒和百分比、重點幾條、負責的待辦（原本的位置）
            ["peopleCards"] = new JsonArray([.. (main?.State.Detail is { Notes: { } peopleNotes } peopleDetail ? peopleDetail.PeopleCards(peopleNotes) : [])
                .Select(c => (JsonNode)new JsonObject
                {
                    ["index"] = c.Index, ["name"] = c.Person.Name, ["speaker"] = c.Speaker, ["seconds"] = c.Seconds, ["percent"] = c.Percent,
                    ["points"] = c.Person.Points.Count, ["owned"] = new JsonArray([.. c.Owned.Select(o => (JsonNode)o.Index)]),
                })]),
            // 心智圖的縮放（R91、design-windows §11.24）：使用者選的倍數（null 是預設）、畫面上用的倍數（不含文字大小）
            ["mindMapZoom"] = main?.MindMapZoom.Value,
            ["mindMapScale"] = main?.MindMapZoom.Scale,
            // 播放（同 Mac 的 player）、播放條上的議題帶（M§43.3）：選取中的會議，長度同播放條
            ["player"] = new JsonObject
            {
                ["loaded"] = host.Player.IsLoaded, ["waiting"] = host.Player.IsWaiting, ["mixing"] = host.Player.IsMixing, ["playing"] = host.Player.IsPlaying, ["time"] = host.Player.CurrentTime, ["duration"] = host.Player.Duration,
                ["anchor"] = host.Player.Anchor ?? "",
            },
            // 逐字稿的播放跟隨（design-windows §11.97）：正在播的那一句、看不看得到、「回到播放位置」出現了沒
            ["follow"] = main?.TranscriptTab.DebugFollow is { } follow ? new JsonObject { ["playing"] = follow.Playing, ["shown"] = follow.Shown, ["away"] = follow.Away } : null,
            // 一次選好幾句（R182、design-windows §11.102）：選取中嗎、選了哪幾句、下面那一條的字；從那個字開始播（R183）：第幾個字、第幾秒
            ["sentences"] = main?.TranscriptTab.DebugSelection is { } picked
                ? new JsonObject { ["on"] = picked.On, ["ids"] = new JsonArray([.. picked.Ids.Select(x => (JsonNode)x)]), ["bar"] = picked.Bar } : null,
            ["lines"] = main?.TranscriptTab.DebugLines is { } lines ? new JsonObject
            {
                ["listed"] = lines.Listed, ["editing"] = lines.Editing, ["undo"] = lines.Undo, ["top"] = lines.Top, ["bottom"] = lines.Bottom, ["first"] = lines.First, ["marked"] = lines.Marked,
            } : null,
            ["wordPlay"] = main?.TranscriptTab.DebugWordPlay is { } wordPlay ? new JsonObject { ["at"] = wordPlay.At, ["time"] = wordPlay.Time } : null,
            ["topicRanges"] = new JsonArray([.. (main?.State.Detail is { Notes: { } topicNotes } topicDetail
                ? MindMap.TopicRanges(topicNotes, Math.Max(host.Player.Duration, topicDetail.Meeting.DurationSeconds ?? 0), MindMap.TopicLabel(MeetingLanguages.Interface))
                : []).Select(r => (JsonNode)new JsonObject { ["branch"] = r.Branch, ["title"] = r.Title, ["start"] = r.Start, ["end"] = r.End })]),
            ["userNotesExpanded"] = main?.State.UserNotesExpanded,
            // 精簡逐字稿（M§70、design-windows §11.29）：原文｜精簡、選取中的會議有幾句精簡版（0 是還沒產生）、上次失敗的原因、產生中的進度
            ["transcriptView"] = host.Settings.TranscriptView,
            ["cleanLines"] = main?.State.Detail?.CleanLines.Count,
            ["cleanEmpty"] = main?.State.Detail?.CleanLines.Count(p => p.Value.Length == 0),
            ["cleanFailure"] = main?.State.Detail?.CleanFailure,
            ["cleaning"] = main?.State.Detail?.Meeting.Id is long cleaningId && host.Controller.CleaningProgress(cleaningId) is { Active: true } cleaning
                ? new JsonObject { ["progress"] = cleaning.Progress } : null,
            // 詞彙表（R94）
            ["glossary"] = new JsonArray([.. host.Db.Glossary().Select(t => (JsonNode)t.Term)]),
            ["glossarySelection"] = main is null ? null : new JsonArray([.. main.GlossaryEditor.SelectedTermNames.Select(n => (JsonNode)n)]),
            ["glossaryFind"] = main?.GlossaryEditor.Query,
            ["glossaryFindHint"] = main is null ? null : host.Controller.GlossaryFindHint(main.GlossaryEditor.Query) ?? "",
            // 會議列表、資料夾的條件（M§71、§72，同 Mac 的 list、folderRules）
            ["list"] = ListState(main),
            ["folderRules"] = FolderRulesState(main),
            // 移除一個人的確認開著時是誰（R85.7，同 Mac；沒有是 -1）、人物頁改名的輸入框開著沒（Mac 沒有）
            ["confirmRemovePerson"] = main?.RemovingPerson ?? -1,
            // 每一種東西都能直接改、刪（R100，同 Mac）：刪除資料夾的確認開著時是哪個；就地改的那一條
            ["confirmDeleteFolder"] = main?.DeletingFolder is long deleting ? main.State.FolderName(deleting) : "",
            // 重新命名的對話框開著時要改的東西（R102，同 Mac：meeting(42)、folder(3)、newFolder([1, 2])…；沒開是空字串）
            ["renameTarget"] = Dialogs.RenamingTarget?.Key ?? "",
            // 重新命名說話者的對話框開著時是哪一位（R160.2）；沒開是 -1
            ["renamingSpeaker"] = Dialogs.RenamingSpeaker ?? -1,
            // 照 Sheet 樣子的對話框（R106、design-windows §11.39）開著時是它的標題，沒開是空字串
            ["sheet"] = Dialogs.OpenSheet ?? "",
            // 設定視窗（R108、design-windows §11.41）：開著時目前的頁面、搜尋的字、側欄看得到的頁面；沒開是空字串。settingsPageStored 是 settings.json 記住的頁面
            ["settingsPage"] = App.Current.Settings?.CurrentPage ?? "",
            ["settingsSearch"] = App.Current.Settings?.SearchText ?? "",
            ["settingsVisible"] = new JsonArray([.. (App.Current.Settings?.VisiblePages ?? []).Select(x => (JsonNode)x)]),
            ["settingsPageStored"] = host.Settings.String(AppSettings.SettingsPageKey) ?? "",
            ["editingNoteItem"] = main?.NotesTabs.EditingItem(main.State.Detail)?.ToString() ?? "",
            // 不管現在看的是哪一頁（同 Mac）：正在就地改的那一條、打到一半的字；那一條不在了留下的字；打到一半的提問
            ["noteItemEdit"] = host.Controller.NoteItems.Current is { } itemEdit ? $"{itemEdit.MeetingId} {itemEdit.Item}" : "",
            ["noteItemDraft"] = host.Controller.NoteItems.Text,
            ["lostNoteDraft"] = host.Controller.NoteItems.Lost?.Text ?? "", ["lostNotePersonPage"] = host.Controller.NoteItems.Lost?.PersonPage ?? -1,
            ["askDraft"] = host.Ask.Drafts[main?.State.Selection ?? 0], ["askAllDraft"] = host.Ask.Drafts[AskDrafts.All],
            ["bookmarks"] = new JsonArray([.. (main?.State.Detail?.Bookmarks ?? []).Select(b => (JsonNode)new JsonObject { ["id"] = b.Id, ["time"] = b.Time, ["label"] = b.Label })]),
            // 側欄的收合（R101，同 Mac）：收起來的段落、在原地展開的資料夾和定期會議
            ["sidebarCollapsed"] = new JsonArray([.. SidebarCollapse.Collapsed(host.Settings).Order(StringComparer.Ordinal).Select(x => (JsonNode)x)]),
            ["sidebarExpanded"] = new JsonArray([.. SidebarCollapse.Expanded(host.Settings).Order(StringComparer.Ordinal).Select(x => (JsonNode)x)]),
            // 「資料夾」那一段實際的順序（R103.2，同 Mac）、匯入的對話框開著沒
            ["sidebarOrder"] = new JsonArray([.. (main?.SidebarKeys() ?? []).Select(x => (JsonNode)x)]),
            ["showImportSheet"] = Dialogs.ImportOpen,
            // 側欄的資料夾（R104，同 Mac）：資料夾表裡的每一個和場數（名字，另外多 folderId，R118）
            // 子資料夾（R153）：上層的 id、完整路徑
            ["folders"] = new JsonArray([.. (main?.State.Folders ?? []).Select(f => (JsonNode)new JsonObject
            {
                ["name"] = f.Name, ["count"] = f.Count, ["folderId"] = f.Id, ["parent"] = main!.State.FolderTree.Parent(f.Id), ["path"] = main.State.FolderPathText(f.Id),
            })]),
            ["folderRuleDialog"] = Dialogs.EditingFolderRule is long editing ? main?.State.FolderName(editing) : null,
            // 會議結束的倒數（R95、M§69）：剩幾秒，沒在倒數是 -1（同 Mac 的 meetingprompts 的 countdown）
            ["meetingEndCountdown"] = host.MeetingEnd.Remaining(DateTime.UtcNow),
            // 自動開始錄的倒數（R184、M§153.3）；現在的提醒：哪一種、哪個 app、按鈕，在島上還是右下角的小視窗
            ["meetingStartCountdown"] = host.MeetingStart.Remaining(DateTime.UtcNow),
            ["meetingPrompt"] = (App.Current.PromptWindow?.Shown ?? App.Current.Island?.Prompt) is { } asking ? new JsonObject
            {
                ["kind"] = asking.Prompt switch
                {
                    MeetingDetector.Prompt.Start => "start", MeetingDetector.Prompt.AutoStart => "auto", MeetingDetector.Prompt.Stop => "stop", MeetingDetector.Prompt.StartFailed => "failed", _ => "stoptimer",
                },
                ["app"] = asking.Prompt?.App.Id, ["text"] = asking.Text, ["window"] = App.Current.PromptWindow is not null,
                ["actions"] = new JsonArray([.. asking.Actions.Select(a => (JsonNode)a.Id)]),
            } : null,
            ["meetingWatching"] = host.Detector.Watching,
            ["meetingMuted"] = new JsonArray([.. host.Detector.Muted.Select(x => (JsonNode)x)]),
            ["reviewInline"] = main?.ReviewDraft.Expanded?.ToString(),
            // 會議的參考文件（M§39.7）：選取中的會議
            ["documents"] = new JsonArray([.. (main?.State.Detail?.Documents ?? []).Select(d =>
            {
                var use = main!.State.Detail!.DocumentUse.GetValueOrDefault(d.Id ?? 0);
                return (JsonNode)new JsonObject
                {
                    ["id"] = d.Id, ["name"] = d.Name, ["kind"] = d.Kind, ["file"] = d.File, ["pages"] = d.PageTexts.Count, ["ocr"] = d.Ocr,
                    ["includedPages"] = use?.IncludedPages ?? 0, ["truncated"] = use?.Truncated ?? false,
                };
            })]),
            ["readingDocuments"] = new JsonObject(host.Controller.ReadingDocuments.Select(p =>
                new KeyValuePair<string, JsonNode?>(p.Key.ToString(), new JsonArray([.. p.Value.Select(n => (JsonNode)n)])))),
            ["documentsChanged"] = new JsonArray([.. host.Controller.DocumentsChanged.Order().Select(x => (JsonNode)x)]),
            ["meetings"] = main?.State.Meetings.Count,
            ["running"] = running,
            ["models"] = models,
            // 模型的下載來源、最近一次是不是連不上（R157、design-windows §11.79）
            ["modelDownloadSource"] = host.Settings.ModelDownloadSource,
            ["modelConnectivityFailed"] = host.Models.ConnectivityFailed,
            ["transcriptionEngine"] = host.Settings.TranscriptionEngine,
            ["provider"] = host.Settings.Provider.Code(),
            // 找到的 claude、codex、agy、grok：使用者自己裝的，或桌面版附的（M§37.4、design-windows §10）
            ["tools"] = new JsonObject
            {
                ["claude"] = ToolState(host.Tools.Find("claude")),
                ["codex"] = ToolState(host.Tools.Find("codex")),
                ["agy"] = ToolState(host.Tools.Find("agy")),
                ["grok"] = ToolState(host.Tools.Find("grok")),
                ["claudeDesktop"] = DesktopApps.HasClaude(),
            },
            ["enterprise"] = new JsonObject
            {
                ["url"] = host.Enterprise.SavedUrl?.ToString(), ["hasAccount"] = host.Enterprise.HasAccount, ["signedIn"] = host.Enterprise.IsSignedIn,
                ["email"] = host.Enterprise.Account?.Email, ["serverName"] = host.Enterprise.Account?.ServerName,
                ["expired"] = host.Enterprise.ExpiredMessage, ["error"] = enterpriseError,
                ["glossary"] = new JsonArray([.. host.Enterprise.Glossary.Terms.Select(t => (JsonNode)t)]),
                ["kind"] = host.Enterprise.Kind.ToString().ToLowerInvariant(),
            },
            ["account"] = Account(host),
            // 錄音島（M§57.3）：mode 是 hidden／collapsed／hint／prompt／hover，frame 是實際像素
            ["island"] = App.Current.Island is { } island ? new JsonObject
            {
                ["enabled"] = island.Enabled, ["visible"] = island.AppWindow.IsVisible, ["mode"] = island.Mode,
                ["frame"] = new JsonArray(island.Frame.X, island.Frame.Y, island.Frame.W, island.Frame.H),
                ["hintKey"] = island.HintKey ?? "", ["prompt"] = island.Prompt?.Message ?? "", ["promptText"] = island.Prompt?.Text ?? "",
                ["actions"] = new JsonArray([.. (island.Prompt?.Actions ?? []).Select(a => (JsonNode)a.Id)]),
            } : null,
            // 人物頁（M§60.2）
            ["sidebarMode"] = main?.State.Sidebar switch { SidebarMode.People => "people", SidebarMode.Glossary => "glossary", _ => "meetings" },
            ["selectedPerson"] = main?.State.SelectedPerson ?? -1,
            ["peopleOverview"] = new JsonArray([.. (main?.State.People ?? []).Select(p => (JsonNode)new JsonObject
            {
                ["id"] = p.Id, ["name"] = p.Name, ["meetings"] = p.MeetingCount, ["last"] = p.LastMeetingDate ?? "", ["me"] = p.IsMe,
            })]),
            // 我的聲音（design-windows §11.20）
            ["selfPerson"] = host.Db.Enrollment() is { } me ? new JsonObject { ["id"] = me.PersonId, ["name"] = me.Name, ["createdAt"] = me.CreatedAt } : null,
            ["recorder"] = new JsonObject
            {
                ["isRecording"] = r.IsRecording, ["isPaused"] = r.IsPaused, ["micPaused"] = r.MicPaused, ["meetingId"] = r.MeetingId, ["elapsed"] = r.Elapsed, ["source"] = r.Source,
                // 麥克風暫停的時段、系統匣的圖示（R116.7）
                ["micPauses"] = new JsonArray([.. r.MicPauses.Select(p => (JsonNode)new JsonObject { ["start"] = p.Start, ["end"] = p.End })]),
                ["trayMicPaused"] = App.Current.TrayMicPaused,
                ["language"] = r.Language.Code(), ["liveLines"] = r.LiveLines.Count, ["volatile"] = r.VolatileText, ["liveStatus"] = r.LiveStatus,
                // 錄音中提問（M§129.3，同 Mac）：右欄的分頁、問答、捲到哪一句、不能問的原因（可以問是空字串）；
                // followLatest（即時逐字稿有沒有跟著最新）是 Windows 多的
                ["sideTab"] = main?.Recording.SideTab ?? "notes",
                ["sideWidth"] = main?.Recording.SideWidth, ["columnsWidth"] = main?.Recording.ColumnsWidth,
                ["liveQuestions"] = LiveQuestions(host, main),
                ["liveJump"] = main?.Recording.LiveJump ?? -1,
                ["liveAskReason"] = host.Ask.LiveUnavailableReason(r.HasLiveLines) ?? "",
                ["followLatest"] = main?.Recording.FollowLatest,
                ["deviceWarning"] = r.DeviceWarning, ["hint"] = r.Hint?.ToString(), ["systemSilent"] = r.SystemSilent,
                ["hintText"] = r.Hint is { } shown ? r.HintText(shown) : null, ["systemCulprit"] = r.SystemCulprit?.Name,
                // 正在收音的麥克風、藍牙耳機的提醒（R58、M§38.7）
                ["micDevice"] = r.MicDevice is { } mic
                    ? new JsonObject { ["name"] = mic.Name, ["id"] = mic.Id, ["bluetooth"] = mic.IsBluetooth, ["builtIn"] = mic.IsBuiltIn } : null,
                ["micHint"] = r.MicHint is { } micHint ? new JsonObject { ["name"] = micHint.Name, ["builtIn"] = micHint.BuiltIn?.Name } : null,
                ["levelCheck"] = new JsonObject(r.LevelCheck.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value.ToString())))),
                // 忘了停止錄音（M§35）
                ["idle"] = new JsonObject
                {
                    ["idleSeconds"] = r.IdleSeconds, ["lastSpeechAt"] = r.LastSpeechAt, ["prompt"] = r.IdlePrompt, ["liveActive"] = r.LiveActive,
                    ["remindAfter"] = r.IdleRemindSeconds, ["stopAfter"] = r.IdleStopSeconds,
                },
                // 定時停止（M§84）：剩幾秒，沒設定是 -1
                ["stopTimer"] = new JsonObject
                {
                    ["remaining"] = r.StopAt is DateTime stopAt ? Math.Max(0, (stopAt - DateTime.Now).TotalSeconds) : -1,
                    ["label"] = r.StopAt is DateTime stopLabel ? StopTimer.Label(stopLabel, DateTime.Now) : "",
                    ["countdown"] = r.StopCountdown is DateTime stopCountdown ? Math.Max(0, (stopCountdown - DateTime.Now).TotalSeconds) : -1,
                },
            },
            // 註冊著的快捷鍵（標記重點、暫停麥克風只在錄音中，R19.5、R116.6）
            ["hotKeys"] = new JsonArray([.. host.HotKeys.Registered().Select(k => (JsonNode)k.ToString())]),
            ["textSize"] = host.Settings.TextSize,
            ["inputDevice"] = host.Settings.InputDevice,
            ["notifications"] = host.Notifier.Enabled,
            ["lastToast"] = host.Notifier.LastShown is { } toast ? new JsonObject { ["title"] = toast.Title, ["body"] = toast.Body } : null,
            ["lastNotice"] = main?.LastNotice,
        };
    }

    /// <summary>
    /// state 的 recorder.liveQuestions（M§129.3，同 Mac 的 liveQuestionsInfo）：這場錄音中問的題數、狀態（none／answering／answered）、
    /// 最後一題（題目、有沒有找到、結論、出處的時間點）
    /// </summary>
    static JsonObject LiveQuestions(AppHost host, MainWindow? main)
    {
        var list = main?.Recording.Ask.MeetingId is long id ? host.Db.Questions(id).Where(q => q.IsLive).ToList() : [];
        var answering = main?.LiveAsk.MeetingId is not null;
        var info = new JsonObject { ["count"] = list.Count, ["status"] = answering ? "answering" : list.Count == 0 ? "none" : "answered" };
        if (list.LastOrDefault() is { } last)
        {
            var answer = last.Decoded;
            info["last"] = new JsonObject
            {
                ["question"] = last.Question, ["found"] = answer?.Found ?? false, ["answer"] = answer?.Text ?? "",
                ["citations"] = new JsonArray([.. (answer?.Citations ?? []).Select(c => (JsonNode)c.Time)]),
            };
        }
        return info;
    }
}
#endif
