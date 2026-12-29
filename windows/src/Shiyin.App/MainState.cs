using Microsoft.UI.Dispatching;
using Shiyin.Data;
using Shiyin.Model;
using Shiyin.Services;

namespace Shiyin.App;

/// <summary>
/// 主視窗的狀態（同 Mac 的 AppModel 裡畫面的部分）：選的會議、分頁、篩選、搜尋。
/// 資料改了（服務的事件）先記下，0.15 秒內合併成一次重讀，免得工作進度一直更新時畫面每次都整個重畫（M§21.12）；
/// 一直有新的變動進來時最多等 0.5 秒（ReloadDebounce），不會一直往後延
/// </summary>
public sealed class MainState
{
    readonly AppHost host;
    readonly DispatcherQueueTimer coalesce;
    readonly ReloadDebounce debounce = new();
    bool listDirty, detailDirty;
    /// <summary>每個模型上次看到的狀態：只是下載進度往前就不重畫整個畫面</summary>
    readonly Dictionary<ModelStore.Model, ModelStore.State> modelStates = [];
    /// <summary>上一次記「錄音用過」的那場和時間（Player.Played；M§127）</summary>
    (long Id, DateTimeOffset At)? lastAudioTouch;

    public List<MeetingRow> Meetings { get; private set; } = [];
    public List<MeetingRow> Trash { get; private set; } = [];
    public List<TemplateRecord> Templates { get; private set; } = [];
    public List<GlossaryTerm> Glossary { get; private set; } = [];
    public List<GlossarySuggestion> GlossarySuggestions { get; private set; } = [];
    /// <summary>排隊等轉錄的會議 id，照轉錄的順序（M§96.2）</summary>
    public List<long> TranscribeQueue { get; private set; } = [];
    public long? Selection { get; private set; }
    /// <summary>側欄「與我分享」選到的那一場（分享的 id，R125.5）：右邊是預覽；選了會議就清掉</summary>
    public string? SelectedShared { get; private set; }
    /// <summary>
    /// 會議列表的多選（R88、M§62）：兩場以上時右邊顯示「已選取 N 場會議」；Selection 照舊是目前這場（會議頁、播放）。
    /// 換資料夾、進出垃圾桶、搜尋時清掉；重讀列表時拿掉已經不在列表裡的
    /// </summary>
    HashSet<long> multiSelection = [];
    /// <summary>選了兩場以上時的那幾場（列表的順序），不然是空的</summary>
    public List<long> MultiSelected => multiSelection.Count > 1 ? FilteredMeetings.Select(m => m.Id).Where(multiSelection.Contains).ToList() : [];
    public MeetingDetail? Detail { get; private set; }
    public DetailTab Tab { get; private set; } = DetailTab.Summary;
    /// <summary>紀錄頂部「還有 N 題待確認」有沒有展開（R44.2）；換會議就收起</summary>
    public bool ReviewExpanded { get; set; }
    /// <summary>正在看以前的哪一版會議紀錄（R115.2、M§89）：null 是目前的；換會議、紀錄變了就回到目前的</summary>
    public NotesHistoryEntry? ViewingNotes { get; set; }
    /// <summary>逐字稿頂部「我的筆記」有沒有展開（R44.3）；換會議就收起</summary>
    public bool UserNotesExpanded { get; set; }
    /// <summary>背景的輔助工作做完的結果（沒有找到可能聽錯的字、重新辨識說話者分出幾位）：留在會議頁的狀態列，按「知道了」才收起
    /// （GitHub #67，同 Mac 的 helperResult）；換會議就收起</summary>
    public HelperResult? HelperResult { get; set; }
    /// <summary>手動按「檢查可能聽錯的字」的會議：轉錄完自動跑的檢查沒找到時不留結果，照舊用提示（同 Mac 的 manualChecks）</summary>
    public HashSet<long> ManualChecks { get; } = [];
    public bool ShowTrash { get; private set; }
    /// <summary>側欄目前只看的資料夾（id，R118）；null 是所有會議（R9.2）</summary>
    public long? FolderFilter { get; private set; }
    /// <summary>會議列表的篩選（R97.3、M§71）：只放記憶體，打開拾音時是空的</summary>
    public MeetingFilter Filter { get; private set; } = new();
    /// <summary>每場會議連到哪些人物（「有誰參加」篩選、資料夾的條件和建議）</summary>
    public Dictionary<long, HashSet<long>> MeetingPeople { get; private set; } = [];
    /// <summary>資料夾的自動加入條件（R98、M§72）</summary>
    public List<FolderRule> FolderRules { get; private set; } = [];
    readonly SearchStore search;
    public string SearchQuery => search.Query;
    public List<SearchHit> SearchResults => search.Results;
    public bool SearchActive => search.IsActive;
    /// <summary>還沒查完：結果是上一次的，不說「找不到」</summary>
    public bool SearchPending => search.IsPending;
    /// <summary>側欄是會議還是人物（M§60.2、R85.1）：不記在設定，每次打開都從會議開始</summary>
    public SidebarMode Sidebar { get; private set; } = SidebarMode.Meetings;
    /// <summary>人物列表、選了哪個人（M§60.2）</summary>
    public List<PersonOverview> People { get; private set; } = [];
    public long? SelectedPerson { get; private set; }
    /// <summary>右邊顯示人物頁：選了「人物」，而且不在垃圾桶、沒在搜尋（搜尋的結果是會議）</summary>
    public bool ShowsPeople => Sidebar == SidebarMode.People && !ShowTrash && !SearchActive;
    /// <summary>右邊顯示詞彙表（R129）：選了「詞彙」，而且不在垃圾桶、沒在搜尋</summary>
    public bool ShowsGlossary => Sidebar == SidebarMode.Glossary && !ShowTrash && !SearchActive;
    /// <summary>這場會議排在轉錄隊伍的第幾個（0 是下一個；不算正在轉的那場）；沒有在排隊等轉錄是 null</summary>
    public int? QueuePosition(long meetingId) => TranscribeQueue.IndexOf(meetingId) is var i and >= 0 ? i : null;

    /// <summary>畫面要重畫（在 UI 執行緒）</summary>
    public event Action? Changed;
    /// <summary>錄音的狀態變了（在 UI 執行緒）：只更新錄音的畫面和工具列</summary>
    public event Action? RecorderChanged;
    /// <summary>模型下載的進度往前了（在 UI 執行緒）：只重畫側欄底部的進度條</summary>
    public event Action? ModelProgress;

    public MainState(AppHost host)
    {
        this.host = host;
        coalesce = DispatcherQueue.GetForCurrentThread().CreateTimer();
        coalesce.Interval = TimeSpan.FromMilliseconds(150);
        coalesce.IsRepeating = false;
        coalesce.Tick += (_, _) => Ui.Guard(Flush);
        search = new SearchStore(host.Controller.Search, host.Post);
        search.Changed += () => Changed?.Invoke();
        host.Controller.Changed += id => host.Post(() => MarkDirty(id));
        // AI 工具（本地 MCP）改了資料庫（M§133.4）：AppHost 已經切到 UI 執行緒
        host.Controller.ExternalChanged += ExternalChange;
        // 雲端紀錄（R144）：正在看的那場的錄音先下載；同步的狀態變了重畫（側欄底部、會議頁的雲朵）
        host.Cloud.Selected = () => Selection;
        // 合併著畫：第一次把幾百場存上雲端、新電腦第一次拉下來時，每一場的階段都變一次
        host.Cloud.StateChanged += () => host.Post(Schedule);
        // 本機只留最近的錄音（R152、M§127）：開始播放時記這台用到這場的錄音（一天最多寫一次）。
        // 一直點時間點時每一下都會來：同一場一小時內記過就不再寫資料庫（同 Mac）
        host.Player.Played += () =>
        {
            if (Selection is not long id || Detail?.Meeting.Id != id) return;
            var now = DateTimeOffset.Now;
            if (lastAudioTouch is { } last && last.Id == id && now - last.At < TimeSpan.FromHours(1)) return;
            lastAudioTouch = (id, now);
            try { host.Db.TouchAudio(id); }
            catch (Microsoft.Data.Sqlite.SqliteException e) { Log.Error($"touch audio failed: {e.SqliteErrorCode}"); }
        };
        // 模型的狀態不在資料庫裡，不重讀（原本每個下載進度都整份重讀、重建會議頁）。主視窗跟著變的只有側欄底部的下載進度、
        // 「可以重新轉錄」的提示（CanUpgradeTranscript）：進度往前（約每 0.25 秒一次）只重畫側欄底部，其他的變化合併成一次重畫
        host.Models.Changed += model => host.Post(() =>
        {
            var state = host.Models.StateOf(model);
            var progressOnly = ModelStore.IsProgressOnly(modelStates.GetValueOrDefault(model), state);
            modelStates[model] = state;
            if (progressOnly) ModelProgress?.Invoke(); else Schedule();
        });
        // 錄音中的狀態（計時、即時文字、音量提示）變得很頻繁：只通知錄音的畫面，不重讀資料庫（M§25）
        host.Recorder.Changed += () => host.Post(() => RecorderChanged?.Invoke());
        host.Runner.AudioReplaced += id => host.Post(() =>
        {
            if (Selection != id) return;
            // 錄音壓縮成 m4a 後換檔案：接著原本的位置，正在播的繼續播
            var (time, playing) = (host.Player.CurrentTime, host.Player.IsPlaying);
            host.Player.Unload();
            ReloadDetail(forceAudio: true);
            if (time > 0 || playing) host.Player.Seek(time, playing, restoring: true);
            Changed?.Invoke();
        });
        // 分割會議、永久刪除要換掉或刪掉錄音檔（design-windows §11.23）：正在播的那場先放掉檔案。
        // 要在搬檔案之前做完，所以不在 UI 執行緒上時等它做完（最多 5 秒）
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        host.Controller.ReleasingAudio += id =>
        {
            void Release() { if (Selection == id || Detail?.Meeting.Id == id) host.Player.Unload(); }
            if (dispatcher.HasThreadAccess) { Release(); return; }
            // 不 Dispose：超過 5 秒才跑到時還要 Set
            var done = new ManualResetEventSlim();
            if (dispatcher.TryEnqueue(() => { try { Ui.Guard(Release); } finally { done.Set(); } })) done.Wait(TimeSpan.FromSeconds(5));
        };
        // 分享的狀態（名單、連結、進度、與我分享，R125）：只重畫，不重讀資料庫
        host.Controller.SharesChanged += () => host.Post(() => Changed?.Invoke());
        host.Controller.SharedItemGone += id => host.Post(() =>
        {
            if (SelectedShared != id) return;
            SelectedShared = null;
            Changed?.Invoke();
        });
        // 分割會議換好錄音檔：重新載入播放器（檔名可能沒變，要強制重新載入）
        host.Controller.AudioReplaced += id => host.Post(() =>
        {
            if (Selection != id) return;
            ReloadDetail(forceAudio: true);
            Changed?.Invoke();
        });
    }

    /// <summary>
    /// AI 工具（本地 MCP）在另一個程序改了資料庫（M§133.4、design-windows §11.80）：正在看的那場被移到垃圾桶了（沒在看垃圾桶）
    /// 就停止播放、取消選取（同 Mac 的 externalChange，不改選下一場）；重新載入由接著來的 Changed 做
    /// </summary>
    void ExternalChange()
    {
        if (Selection is not long id || ShowTrash) return;
        Meeting? meeting;
        try { meeting = host.Db.Meeting(id); }
        catch (Microsoft.Data.Sqlite.SqliteException e) { Log.Error($"external change read failed: {e.SqliteErrorCode}"); return; }
        if (meeting?.DeletedAt is null) return;
        host.Player.Unload();
        Select(null);
    }

    /// <summary>
    /// 筆記編輯器存檔（同 Mac 的 saveUserNotes，M§20.4）：畫面上是同一場時，記憶體裡的那份也跟著換。只寫資料庫的話，
    /// 沒有重讀這場的重畫（切分頁、雲端同步、別場的工作）會拿舊的筆記蓋回輸入框，再打字前面打的就沒了（2026-12-22 審查）
    /// </summary>
    public void SaveUserNotes(long id, string text)
    {
        if (host.Controller.SaveUserNotes(id, text) && Detail?.Meeting is { } meeting && meeting.Id == id) meeting.UserNotes = text;
    }

    void MarkDirty(long? meetingId)
    {
        listDirty = true;
        if (meetingId is null || meetingId == Selection) detailDirty = true;
        Schedule();
    }

    /// <summary>0.15 秒內沒有新的變動就 Flush（沒有要重讀的就只重畫）；一直有新的進來時，從第一個算起最多等 0.5 秒</summary>
    void Schedule()
    {
        if (!debounce.Extend(Environment.TickCount64)) return;
        coalesce.Stop();
        coalesce.Start();
    }

    void Flush()
    {
        debounce.Flushed();
        if (listDirty) LoadLists();
        if (detailDirty) ReloadDetail();
        listDirty = detailDirty = false;
        Changed?.Invoke();
    }

    public void Reload()
    {
        LoadLists();
        ReloadDetail();
        Changed?.Invoke();
    }

    /// <summary>清單重讀過幾次：看著詞彙頁時，主視窗的重畫靠它知道資料庫有沒有可能變了</summary>
    public int ListsLoaded { get; private set; }

    void LoadLists()
    {
        ListsLoaded++;
        // 正在看的那場移到垃圾桶時改選下一場（R9.3）：先記住重讀前側欄看到的順序
        var shown = Selection is not null && !ShowTrash ? Groups.SelectMany(g => g.Rows).Select(r => r.Id).ToList() : null;
        try
        {
            Meetings = host.Db.MeetingRows();
            Trash = host.Db.MeetingRows(trash: true);
            Templates = host.Db.Templates();
            Glossary = host.Db.Glossary();
            // 公司已經有的詞不再建議（R53.3）
            GlossarySuggestions = [.. host.Db.GlossarySuggestions().Where(s => !host.Enterprise.Glossary.Contains(s.Term))];
            MeetingPeople = host.Db.MeetingPeople();
            FolderRules = host.Db.FolderRules();
            FolderList = host.Db.Folders();
            FolderTree = new FolderTree(FolderList);
            TranscribeQueue = host.Controller.TranscribeQueue();
        }
        catch (Microsoft.Data.Sqlite.SqliteException e) { Log.Error($"reload failed: {e.SqliteErrorCode}"); }
        if (Selection is long id && !Meetings.Any(m => m.Id == id) && !Trash.Any(m => m.Id == id)) Selection = null;
        // 看的資料夾被刪掉、合併掉了就回到所有會議（只看資料夾表；R104：會議都移走了的、只有條件的也在表裡）
        if (FolderFilter is long folder && !FolderList.Any(f => f.Id == folder)) FolderFilter = null;
        // 多選裡已經不在列表的（移到垃圾桶、永久刪除、還原之後）拿掉，剩不到兩場就清掉（M§62）
        if (multiSelection.Count > 0)
        {
            var listed = FilteredMeetings.Select(m => m.Id).ToHashSet();
            multiSelection.IntersectWith(listed);
            if (multiSelection.Count < 2) multiSelection.Clear();
        }
        search.Refresh();
        LoadPeople();
        if (shown is not null && Selection is long current && Trash.Any(m => m.Id == current))
        {
            var listed = Meetings.Select(m => m.Id).ToHashSet();
            Select(MeetingList.NeighborAfter(current, shown, shown.Where(i => !listed.Contains(i)).ToHashSet()), reloading: true);
        }
    }

    /// <summary>人物列表（M§60.1）：改名、合併、刪除、新的會議都會變；選的人不在了就清掉</summary>
    void LoadPeople()
    {
        try { People = host.Db.PeopleOverview(); }
        catch (Microsoft.Data.Sqlite.SqliteException e) { Log.Error($"people reload failed: {e.SqliteErrorCode}"); }
        if (SelectedPerson is long p && !People.Any(x => x.Id == p)) SelectedPerson = null;
        // 篩選的人不在了（合併、刪除）就不篩這一項
        if (Filter.PersonId is long filtered && !People.Any(x => x.Id == filtered)) Filter = Filter with { PersonId = null };
    }

    /// <summary>側欄的「會議｜人物」（M§60.2）</summary>
    public void SetSidebar(SidebarMode mode)
    {
        if (Sidebar == mode) return;
        Sidebar = mode;
        multiSelection.Clear();
        if (mode == SidebarMode.People) LoadPeople();
        Changed?.Invoke();
    }

    /// <summary>側欄選到「詞彙」（R129.2）：側欄的那一列、設定頁的「打開詞彙表」、DEBUG 的 openglossary；在垃圾桶裡時先出來（搜尋由主視窗清掉）</summary>
    public void ShowGlossary()
    {
        if (ShowTrash) ShowTrash = false;
        Sidebar = SidebarMode.Glossary;
        multiSelection.Clear();
        Changed?.Invoke();
    }

    /// <summary>改名之後選這個名字的人（改成已經有的名字時合併過去，選那個人）</summary>
    public void SelectPersonNamed(string name)
    {
        LoadPeople();
        SelectPerson(People.FirstOrDefault(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))?.Id);
    }

    /// <summary>選一個人（側欄的人物列表、DEBUG 的 person）；側欄切到人物</summary>
    public void SelectPerson(long? id)
    {
        Sidebar = SidebarMode.People;
        LoadPeople();
        SelectedPerson = id is long p && People.Any(x => x.Id == p) ? p : null;
        Changed?.Invoke();
    }

    public void ReloadDetail(bool forceAudio = false)
    {
        var previous = Detail?.Meeting;
        var previousNotes = Detail?.Meeting.Notes;
        Detail = Selection is long id ? MeetingDetail.Load(host.Db, id) : null;
        // 紀錄變了（整理完、改用某一版、編輯）：回到目前的版本（R115.6）
        if (ViewingNotes is not null && (Detail is null || previous?.Id != Detail.Meeting.Id || previousNotes != Detail.Meeting.Notes)) ViewingNotes = null;
        if (Detail is null)
        {
            host.Player.Unload();
            return;
        }
        var meeting = Detail.Meeting;
        if (forceAudio || previous?.Id != meeting.Id || previous?.AudioFile != meeting.AudioFile)
        {
            if (host.Paths.HasAudio(meeting)) host.Player.Load(host.Paths.AudioPath(meeting), meeting.Channels == "both"); else host.Player.Unload();
        }
    }

    /// <summary>列表上的會議（R97、M§71）：資料夾、篩選（垃圾桶不篩選）、排序</summary>
    public List<MeetingRow> FilteredMeetings
    {
        get
        {
            var rows = MeetingList.Filtered(ShowTrash ? Trash : Meetings, ShowTrash, FolderFilter, Filter, Sort, MeetingPeople, MyName, FolderTree);
            // 只放資料夾以外的會議（R101.6）
            return ListShowsOthersOnly ? rows.Where(r => !SidebarCollapse.InFolder(r)).ToList() : rows;
        }
    }

    /// <summary>下面的列表是「其他會議」（R101.6）：只放不在資料夾的會議</summary>
    public bool ListShowsOthersOnly => SidebarCollapse.ShowsOthersOnly(Meetings, ShowTrash, FolderFilter, Filter, Grouping);

    /// <summary>列表的排序、分組（R97.2）：記在 settings.json</summary>
    public MeetingSort Sort => host.Settings.MeetingSort;
    public MeetingGrouping Grouping => host.Settings.MeetingGrouping;

    /// <summary>實際用的分組：看某個資料夾時不依資料夾分組；垃圾桶、搜尋不分組</summary>
    public MeetingGrouping EffectiveGrouping => ShowTrash ? MeetingGrouping.None : MeetingList.Effective(Grouping, FolderFilter);

    /// <summary>分組後的列表（不分組時一段、標題是空的）</summary>
    public List<MeetingGroup> Groups => MeetingList.Groups(FilteredMeetings, EffectiveGrouping, Sort, ShowTrash, FolderName, FolderTree);

    /// <summary>「我」的名字（R80）：「有我的待辦的」用；沒有設定「我」是 null</summary>
    public string? MyName => MeetingList.MyName(People);

    /// <summary>篩選的說明（列表上方那一列）</summary>
    public string FilterSummary => MeetingList.FilterSummary(Filter, People, Templates);

    public FolderRule? RuleFor(long folderId) => FolderRules.FirstOrDefault(r => r.FolderId == folderId);

    /// <summary>所有資料夾（R104、M§78：自己建的空資料夾、會議都移走了的資料夾也在；R118：其他地方都記 id，名字問 FolderName）</summary>
    public List<Folder> FolderList { get; private set; } = [];

    /// <summary>側欄的資料夾和場數：資料夾表裡的每一個，依名稱排序（沒有會議的是 0 場）</summary>
    public List<(long Id, string Name, int Count)> Folders => Organizing.Folders(Meetings, FolderList);

    /// <summary>資料夾的層次（子資料夾，R153、M§128）：跟 FolderList 一起讀</summary>
    public FolderTree FolderTree { get; private set; } = new([]);

    /// <summary>資料夾的名字（R118：只用來顯示）；null、找不到是空字串</summary>
    public string FolderName(long? id) => FolderTree.Get(id)?.Name ?? "";

    /// <summary>完整路徑「產品 / 客戶 / 2026-12」（R153.3、R153.6：會議頁的資料夾、列表的標題、依資料夾分組）；null、找不到是空字串</summary>
    public string FolderPathText(long? id) => FolderTree.PathText(id);

    /// <summary>共用資料夾（R151、M§126.2）：0 一般、1 我建立的、2 我加入的（讀記憶體裡的資料夾清單）</summary>
    /// <summary>側欄每一列重畫都會問：用 FolderTree 的字典，不逐一找（code review 2026-12-07，同 Mac 的 folderRecord）</summary>
    public int FolderSharing(long? id) => FolderTree.Get(id)?.Shared ?? 0;

    public void SetSort(MeetingSort sort)
    {
        if (Sort == sort) return;
        host.Settings.Set(AppSettings.MeetingSortKey, sort.Code());
        Changed?.Invoke();
    }

    public void SetGrouping(MeetingGrouping grouping)
    {
        if (Grouping == grouping) return;
        host.Settings.Set(AppSettings.MeetingGroupingKey, grouping.Code());
        Changed?.Invoke();
    }

    /// <summary>換篩選時取消多選（M§71）</summary>
    public void SetFilter(MeetingFilter filter)
    {
        if (Filter == filter) return;
        Filter = filter;
        multiSelection.Clear();
        Changed?.Invoke();
    }

    /// <summary>新會議要放進的資料夾：正在看某個資料夾時就放那裡（null 是不放）</summary>
    /// <summary>
    /// 新錄的、匯入的會議放進的資料夾：正在看的那個。看著共用資料夾時不放：放進去同事就看得到，要自己移進去、經過說明
    /// （R151.2，2026-12-07 code review 後使用者選的，同 Mac 的 currentFolder）
    /// </summary>
    public long? CurrentFolder => ShowTrash || FolderSharing(FolderFilter) != 0 ? null : FolderFilter;

    public MeetingStatus? DetailStatus => Detail is null ? null : host.Controller.Status(Detail);

    /// <param name="reloading">重讀清單時改選下一場（看的那場被移到垃圾桶）：停在人物、詞彙頁時不拉走</param>
    public void Select(long? id, bool reloading = false)
    {
        // 程式換到多選以外的會議（還原、錄音停止後跳到那場、點通知）時，多選換成那一場（M§62）
        var clearedMulti = false;
        if (multiSelection.Count > 0 && (id is not long target || !multiSelection.Contains(target)))
        {
            multiSelection.Clear();
            clearedMulti = true;
        }
        // 選了會議：「與我分享」的預覽收起來
        var clearedShared = id is not null && SelectedShared is not null;
        if (clearedShared) SelectedShared = null;
        // 停在詞彙、人物頁時點會議、點搜尋結果、匯入：回到會議，不然右邊看不到（R129、R160.23、M§140）
        var leftPage = id is not null && !reloading && Sidebar != SidebarMode.Meetings;
        if (leftPage) Sidebar = SidebarMode.Meetings;
        if (Selection == id)
        {
            if (clearedMulti || clearedShared || leftPage) Changed?.Invoke();
            return;
        }
        Selection = id;
        ReviewExpanded = false;
        UserNotesExpanded = false;
        HelperResult = null;
        ViewingNotes = null;
        host.Controller.ReviewFinished.Clear();
        ReloadDetail();
        Changed?.Invoke();
    }

    /// <summary>
    /// 會議列表的選取改了（Ctrl、Shift 點選，R88.1）：兩場以上存進多選、目前這場不變；只剩一場時選那一場；都沒選時清掉（同 Mac 的 listSelection）
    /// </summary>
    public void SetListSelection(IReadOnlyCollection<long> ids)
    {
        if (ids.Count > 1)
        {
            if (multiSelection.SetEquals(ids)) return;
            multiSelection = [.. ids];
            Changed?.Invoke();
            return;
        }
        multiSelection.Clear();
        Select(ids.Count == 1 ? ids.First() : null);
    }

    /// <summary>側欄點「與我分享」的一場（R125.5）：右邊換成預覽</summary>
    public void SelectShared(string id)
    {
        Sidebar = SidebarMode.Meetings;
        multiSelection.Clear();
        Selection = null;
        SelectedShared = id;
        ReloadDetail();
        Changed?.Invoke();
    }

    public void Reveal(long id)
    {
        LoadLists();
        // 從人物頁、通知、會議連結打開一場會議：側欄切回會議（M§60.2）
        Sidebar = SidebarMode.Meetings;
        ShowTrash = Trash.Any(m => m.Id == id);
        Selection = null;
        Select(id);
        ExpandToShow(id);
    }

    /// <summary>
    /// 程式帶你去某場會議時（reveal、搜尋結果點進去）：展開側欄的會議列表和那場所在的那一組（R101.1、design-windows §11.34）。
    /// 設定改了主視窗會重畫
    /// </summary>
    public void ExpandToShow(long id) => SidebarCollapse.ExpandToShow(host.Settings, id, Groups, Meetings, FolderTree);

    /// <summary>
    /// 點了資料夾、定期會議在原地展開的那一場（R101.2）：人物模式換回會議、選那場；下面的列表不換（同 Mac 的 openFromSidebar）
    /// </summary>
    public void OpenFromSidebar(long id)
    {
        var changed = Sidebar != SidebarMode.Meetings || multiSelection.Count > 0;
        Sidebar = SidebarMode.Meetings;
        multiSelection.Clear();
        if (Selection != id) Select(id);
        else if (changed) Changed?.Invoke();
    }

    /// <summary>還原了好幾場（R88、M§62）：回到會議列表、選取那幾場，目前這場是第一場</summary>
    public void RevealMany(IReadOnlyList<long> ids)
    {
        LoadLists();
        Sidebar = SidebarMode.Meetings;
        ShowTrash = false;
        FolderFilter = null;
        Selection = null;
        multiSelection.Clear();
        var restored = ids.Where(id => Meetings.Any(m => m.Id == id)).ToList();
        Select(restored.Count > 0 ? restored[0] : null);
        if (restored.Count > 1)
        {
            multiSelection = [.. restored];
            Changed?.Invoke();
        }
    }

    public void SetTab(DetailTab tab)
    {
        if (Tab == tab) return;
        Tab = tab;
        Changed?.Invoke();
    }

    /// <summary>切到分頁並展開頂部的那一條（搜尋結果跳到筆記、控制通道的 tab review|notes）</summary>
    public void OpenTab(DetailTab tab, bool expandReview = false, bool expandNotes = false)
    {
        Tab = tab;
        if (expandReview) ReviewExpanded = true;
        if (expandNotes) UserNotesExpanded = true;
        Changed?.Invoke();
    }

    public void SetFolder(long? folder)
    {
        if (FolderFilter != folder) multiSelection.Clear();
        FolderFilter = folder;
        Changed?.Invoke();
    }

    /// <summary>側欄點「所有會議」或資料夾（M§60.2）：回到會議模式、只看那個資料夾，畫面重畫一次</summary>
    public void ShowMeetings(long? folder)
    {
        if (FolderFilter != folder) multiSelection.Clear();
        Sidebar = SidebarMode.Meetings;
        FolderFilter = folder;
        Changed?.Invoke();
    }

    public void ToggleTrash() => ShowTrashList(!ShowTrash);

    /// <summary>進出垃圾桶（DEBUG 的 showtrash）：選取、多選清掉</summary>
    public void ShowTrashList(bool trash)
    {
        if (ShowTrash == trash) return;
        ShowTrash = trash;
        Selection = null;
        SelectedShared = null;
        multiSelection.Clear();
        ReloadDetail();
        Changed?.Invoke();
    }

    /// <summary>搜尋框的字變了：停 0.2 秒才在背景查（SearchStore）。每個按鍵不重畫，只有開始搜尋、清掉、收起「找不到」、拿掉多選時才畫；
    /// 查完結果換了再畫一次</summary>
    public void SetSearch(string query)
    {
        var (active, notFound, selected) = (SearchActive, SearchActive && !SearchPending && SearchResults.Count == 0, multiSelection.Count > 0);
        multiSelection.Clear();
        search.Set(query);
        if (active != SearchActive || notFound || selected) Changed?.Invoke();
    }
}

/// <summary>側欄選到的：會議、人物（M§60.2）、詞彙（R129、M§103：下面的列表照舊是會議）</summary>
public enum SidebarMode { Meetings, People, Glossary }

/// <summary>輔助工作做完的結果（GitHub #67）：哪一場、要說的話</summary>
public sealed record HelperResult(long MeetingId, string Text);
