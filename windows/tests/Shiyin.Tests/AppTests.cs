using System.Text;
using System.Text.Json.Nodes;
using Shiyin.Data;
using Shiyin.IO;
using Shiyin.LLM;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Services;
using Shiyin.Services.Capture;
using Shiyin.Text;
using Shiyin.Speech;
using Shiyin.Transcribe;
using Shiyin.Whisper;
using Xunit;

namespace Shiyin.Tests;

/// <summary>會議的操作（AppController）、偵測會議、更新的驗證、提問、回報問題</summary>
public sealed partial class AppTests : IDisposable
{
    readonly TempHome home = new();
    readonly ShiyinPaths paths;
    readonly AppDatabase db;
    readonly HttpClient http = new();
    readonly TestServer server = new();

    public AppTests()
    {
        paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        db = new AppDatabase(paths.Database, paths.Backups);
    }

    public void Dispose()
    {
        server.Dispose();
        http.Dispose();
        db.Dispose();
        home.Dispose();
    }

    sealed class Keys : IKeyStore
    {
        public string? Read(string account) => "sk-test";
        public bool Exists(string account) => true;
    }

    sealed class NoTools : IToolLocator
    {
        public ToolCommand? Find(string name) => null;
    }

    LLMClient Llm()
    {
        var llm = new LLMClient(new Keys(), new NoTools(), new ProcessRunner(), http);
        llm.BaseUrlOverrides[LLMProvider.Anthropic] = server.Url;
        return llm;
    }

    static void WriteWav(string path, double seconds)
    {
        var count = (int)(seconds * 16000);
        using var writer = new WavWriter(path, 1);
        writer.Write([Enumerable.Range(0, count).Select(i => 0.1f * MathF.Sin(i * 0.05f)).ToArray()], count);
    }

    AppController Controller(AppSettings settings, out Recorder recorder, ActivityLog? activity = null, ISpeechEngines? engines = null, IAudioCompressor? compressor = null,
        MeetingDetector? detector = null, UsageStats? usage = null)
    {
        var catalog = Enum.GetValues<ModelStore.Model>().ToDictionary(m => m, m => new ModelStore.ModelInfo(m.ToString(), [new($"{m}.bin", NowhereUrl, 1, "")]));
        foreach (var m in catalog.Keys) File.WriteAllText(Path.Combine(paths.Models, $"{m}.bin"), "x");
        var models = new ModelStore(paths.Models, http, catalog);
        var runner = new JobRunner(db, settings, paths, models, Llm(), new WavDecoder(), engines ?? new NoEngines(), compressor ?? new NoCompressor(), NoPower.Instance);
        recorder = new Recorder(settings, paths, NoPower.Instance, new Recorder.Hooks((_, _) => [], _ => null, null, _ => null));
        return new AppController(db, settings, paths, models, runner, recorder, new WavDecoder(), null, "3.6.0") { Activity = activity, Detector = detector, Usage = usage };
    }

    /// <summary>按了取消還停不下來的引擎（正在載入模型）：放開 Release 才結束</summary>
    sealed class LoadingEngines : ISpeechEngines
    {
        public readonly ManualResetEventSlim Loading = new(), Release = new();
        public (List<Transcribe.TranscribedSegment> Segments, List<int> Seams, int SampleCount) WhisperFile(Whisper.IAudioStream audio, double chunkSeconds,
            string model, string prompt, string language, Whisper.WhisperControl control)
        {
            Loading.Set();
            Release.Wait(TimeSpan.FromSeconds(20));
            throw new Whisper.WhisperException(Whisper.WhisperErrorKind.Cancelled);
        }
        public List<TranscribedSegment> Qwen(float[] samples, IReadOnlyList<(int Start, int End)> chunks, MeetingLanguage language,
            IReadOnlyList<string> glossary, bool retry, bool guard, WhisperControl control) => throw new NotSupportedException();
        public List<Transcribe.TranscribedSegment> WhisperSamples(float[] samples, IReadOnlyList<(int Start, int End)> chunks, string model, string prompt,
            string language, Whisper.WhisperControl control) => throw new NotSupportedException();
        public List<Transcribe.TranscribedSegment> Fast(Whisper.IAudioStream audio, MeetingLanguage language, Action<double> progress, CancellationToken cancel) =>
            throw new NotSupportedException();
        public Speakers.Diarizer.Output Diarize(float[] samples, int? minSpeakers, Action<double> progress, CancellationToken cancel) =>
            throw new NotSupportedException();
        public List<float[]?> Embed(float[] samples, IReadOnlyList<(double Start, double End)> spans, CancellationToken cancel) =>
            throw new NotSupportedException();
    }

    /// <summary>紀錄的一條現在在哪（同 Mac 的 testLocateFindsTheSameItemAfterItMoved）</summary>
    [Fact]
    public void LocateFindsTheSameItemAfterItMoved()
    {
        static List<MeetingNotes.Item> Items(params string[] texts) => [.. texts.Select(t => new MeetingNotes.Item(t, ""))];
        var notes = new MeetingNotes { Summary = Items("甲", "乙", "丙", "丁"), Topics = [new("一", "", Items("甲", "子")), new("二", "", Items("丑", "子"))] };
        Assert.Equal(NoteItemRef.Summary(2), notes.Locate(NoteItemRef.Summary(2), "丙"));
        notes = notes.Removing(NoteItemRef.Summary(0));
        Assert.Equal(NoteItemRef.Summary(1), notes.Locate(NoteItemRef.Summary(2), "丙"));
        Assert.Null(notes.Locate(NoteItemRef.Summary(0), "甲"));
        Assert.Equal(NoteItemRef.TopicPoint(1, 1), notes.Locate(NoteItemRef.TopicPoint(1, 0), "子"));
        Assert.Equal(NoteItemRef.TopicPoint(0, 1), notes.Locate(NoteItemRef.TopicPoint(0, 0), "子"));
        Assert.Equal(NoteItemRef.TopicPoint(0, 0), notes.Locate(NoteItemRef.TopicPoint(5, 0), "甲"));
        Assert.Null(notes.Locate(NoteItemRef.Decisions(0), "乙"));
    }

    /// <summary>改說話者的名字、「一起改…」整份換字時照條數和時間點認（同 Mac 的 testFollowKeepsTheItemWhenEveryLineIsReworded）</summary>
    [Fact]
    public void FollowKeepsTheItemWhenEveryLineIsReworded()
    {
        static MeetingNotes Notes(string name, params string[] times) => new()
        {
            Summary = [.. times.Select(t => new MeetingNotes.Item($"{name}說 {t}", t))],
            Topics = [new("一", "", [new($"{name}負責估價", "00:09"), new($"{name}沒有時間")])],
        };
        var old = Notes("說話者 2", "00:01", "00:05");
        var renamed = Notes("陳家豪", "00:01", "00:05");
        Assert.Equal((NoteItemRef.Summary(1), "陳家豪說 00:05"), renamed.Follow(NoteItemRef.Summary(1), "說話者 2說 00:05", old));
        Assert.Equal((NoteItemRef.TopicPoint(0, 0), "陳家豪負責估價"), renamed.Follow(NoteItemRef.TopicPoint(0, 0), "說話者 2負責估價", old));
        Assert.Null(renamed.Follow(NoteItemRef.TopicPoint(0, 1), "說話者 2沒有時間", old));
        Assert.Null(Notes("陳家豪", "00:01").Follow(NoteItemRef.Summary(0), "說話者 2說 00:01", old));
        Assert.Null(Notes("陳家豪", "00:01", "00:07").Follow(NoteItemRef.Summary(0), "說話者 2說 00:01", old));
    }

    /// <summary>文字一樣的有好幾條時還是原本那個人的，不會接到別人的那一條（同 Mac 的 testFollowTellsIdenticalItemsApart）</summary>
    [Fact]
    public void FollowTellsIdenticalItemsApart()
    {
        static MeetingNotes Tasks(params (string Owner, string Task)[] items) =>
            new() { ActionItems = [.. items.Select(x => new MeetingNotes.ActionItem(x.Owner, x.Task, "", "00:20"))] };
        static NoteItemRef? Found(MeetingNotes now, int index, MeetingNotes old) => now.Follow(NoteItemRef.ActionItems(index), "準備簡報", old)?.Item;
        var old = Tasks(("王小明", "訂會議室"), ("王小明", "準備簡報"), ("李小美", "準備簡報"));
        var shorter = Tasks(("王小明", "準備簡報"), ("李小美", "準備簡報"));
        Assert.Equal(NoteItemRef.ActionItems(0), Found(shorter, 1, old));
        Assert.Equal(NoteItemRef.ActionItems(1), Found(shorter, 2, old));
        Assert.Equal(NoteItemRef.ActionItems(1), Found(old, 0, shorter));
        Assert.Equal(NoteItemRef.ActionItems(2), Found(old, 1, shorter));
        // 王小明的那一條不在了：不是李小美的那一條
        var gone = Tasks(("王小明", "訂會議室"), ("李小美", "準備簡報"));
        Assert.Null(Found(gone, 1, old));
        Assert.Equal(NoteItemRef.ActionItems(1), Found(gone, 2, old));
        // 前面刪了一條，王小明又改了名字
        var renamed = Tasks(("王大明", "準備簡報"), ("李小美", "準備簡報"));
        Assert.Equal(NoteItemRef.ActionItems(0), Found(renamed, 1, old));
        Assert.Equal(NoteItemRef.ActionItems(1), Found(renamed, 2, old));
    }

    /// <summary>待確認的題目換了位置、換了字（同 Mac 的 testReviewItemsMove）</summary>
    [Fact]
    public void ReviewItemsMoveWithTheirQuestions()
    {
        static MeetingNotes Asking(string[] questions, string time = "00:05", string item = "王小明下週三完成") => new()
        {
            Summary = [new(item, "00:12")],
            ReviewItems = [.. questions.Select(q => new MeetingNotes.ReviewItem(time, q))],
        };
        static string Moved(MeetingNotes now, MeetingNotes old) =>
            string.Join(" ", now.ReviewItemsMoved(old).OrderBy(p => p.Key).Select(p => $"{p.Key}→{p.Value}"));
        var old = Asking(["糖漿誰調？", "燕麥奶跟誰訂？", "場地費問誰？"]);
        Assert.Equal("0→0 1→1 2→2", Moved(old, old));
        Assert.Equal("1→0 2→1", Moved(Asking(["燕麥奶跟誰訂？", "場地費問誰？"]), old));   // 前一題整理好了
        Assert.Equal("0→2 2→1", Moved(Asking(["新的一題？", "場地費問誰？", "糖漿誰調？"], "00:09"), old));
        Assert.Equal("", Moved(Asking(["改成下個月上線？"]), old));   // 重新整理過，整份換掉
        // 改了說話者的名字：題目的字變了，條數和時間點都沒變
        var named = Asking(["王小明說的日期對嗎？", "場地費問誰？"]);
        Assert.Equal("0→0 1→1", Moved(Asking(["王大明說的日期對嗎？", "場地費問誰？"], item: "王大明下週三完成"), named));
        Assert.Equal("1→0", Moved(Asking(["場地費問誰？", "王大明說的日期對嗎？"]), named));   // 字一樣的先認，位置被佔走了就分不出來
        // 沒有時間點的（從文字匯入的會議）：字換了就分不出是不是同一題，回答不能接到別題
        var untimed = Asking(["場地費問誰？", "燕麥奶跟誰訂？"], "");
        Assert.Equal("0→0", Moved(Asking(["場地費問誰？", "上線日期對嗎？"], ""), untimed));
        Assert.Equal("0→1 1→0", Moved(Asking(["燕麥奶跟誰訂？", "場地費問誰？"], ""), untimed));
        // 兩題的字一樣：一題對一題
        var twice = Asking(["是誰？", "是誰？", "哪一天？"]);
        Assert.Equal("0→0 1→1 2→2", Moved(twice, twice));
        Assert.Equal("0→0 2→1", Moved(Asking(["是誰？", "哪一天？"]), twice));
        // 同一句問兩次、時間點不同：照時間點認，前一題整理好了，後面那題的回答留著
        static MeetingNotes Timed(params (string Time, string Question)[] items) => new()
        {
            Summary = [new("王小明下週三完成", "00:12")],
            ReviewItems = [.. items.Select(i => new MeetingNotes.ReviewItem(i.Time, i.Question))],
        };
        var apart = Timed(("00:05", "是誰？"), ("00:05", "哪一天？"), ("00:30", "是誰？"));
        var left = Timed(("00:05", "哪一天？"), ("00:30", "是誰？"));
        Assert.Equal("1→0 2→1", Moved(left, apart));
        Assert.Equal("0→1 1→2", Moved(apart, left));   // 復原上一版
    }

    /// <summary>載入模型時按取消：畫面馬上是「已取消」，不會一直寫「轉錄中」；背後還在收尾，編輯會議要等它停</summary>
    [Fact]
    public void CancellingWhileTheModelLoadsShowsCancelledRightAway()
    {
        var settings = AppSettings.InMemory();
        var engines = new LoadingEngines();
        var controller = Controller(settings, out _, engines: engines);
        var wav = Path.Combine(home.Path, "取消.wav");
        WriteWav(wav, 3);
        controller.Runner.Start();
        controller.ImportFiles([wav], new ImportOptions(), null).GetAwaiter().GetResult();
        var id = Assert.Single(db.MeetingRows()).Id;
        Assert.True(engines.Loading.Wait(TimeSpan.FromSeconds(20)));
        MeetingStatus Now() => controller.Status(MeetingDetail.Load(db, id)!);
        Assert.IsType<MeetingStatus.Transcribing>(Now());
        controller.CancelJobs(id);
        Assert.IsType<MeetingStatus.Cancelled>(Now());
        Assert.Null(controller.Runner.ShownJob(id));
        Assert.NotNull(controller.Runner.RunningJob(id));
        engines.Release.Set();
        Assert.True(SpinWait.SpinUntil(() => controller.Runner.RunningJob(id) is null, TimeSpan.FromSeconds(20)));
        Assert.IsType<MeetingStatus.Cancelled>(Now());
    }

    /// <summary>一次匯入好幾個檔：標題、日期各自推算，參加者、範本、語言、人數每一場都照對話框選的（M§26.2）</summary>
    [Fact]
    public void ImportingSeveralFilesKeepsTheChosenOptions()
    {
        var controller = Controller(AppSettings.InMemory(), out _);
        string[] files = [Path.Combine(home.Path, "第一場 2026-08-27.wav"), Path.Combine(home.Path, "第二場 2026-08-28.wav")];
        foreach (var file in files) WriteWav(file, 1);
        controller.ConfirmImport(files, new ImportOptions { Title = "對話框的標題", Participants = "王小明、李小美", Language = MeetingLanguage.En, MinSpeakers = 4 }, null)
            .GetAwaiter().GetResult();
        var meetings = db.MeetingRows().Select(r => db.Meeting(r.Id)!).OrderBy(m => m.MeetingDate).ToList();
        Assert.Equal(["2026-08-27", "2026-08-28"], meetings.Select(m => m.MeetingDate));
        Assert.DoesNotContain(meetings, m => m.Title.Contains("對話框"));
        Assert.All(meetings, m => Assert.Equal(("en", (int?)4), (m.Language, m.MinSpeakers)));
        Assert.All(meetings, m => Assert.Contains("李小美", m.Participants));
    }

    sealed class NoEngines : ISpeechEngines
    {
        public List<TranscribedSegment> Qwen(float[] samples, IReadOnlyList<(int Start, int End)> chunks, MeetingLanguage language,
                                             IReadOnlyList<string> glossary, bool retry, bool guard, WhisperControl control) => throw new NotSupportedException();
        public (List<Transcribe.TranscribedSegment> Segments, List<int> Seams, int SampleCount) WhisperFile(Whisper.IAudioStream audio, double chunkSeconds,
            string model, string prompt, string language, Whisper.WhisperControl control) => throw new NotSupportedException();
        public List<Transcribe.TranscribedSegment> WhisperSamples(float[] samples, IReadOnlyList<(int Start, int End)> chunks, string model, string prompt,
            string language, Whisper.WhisperControl control) => throw new NotSupportedException();
        public List<Transcribe.TranscribedSegment> Fast(Whisper.IAudioStream audio, MeetingLanguage language, Action<double> progress, CancellationToken cancel) =>
            throw new NotSupportedException();
        public Speakers.Diarizer.Output Diarize(float[] samples, int? minSpeakers, Action<double> progress, CancellationToken cancel) =>
            throw new NotSupportedException();
        public List<float[]?> Embed(float[] samples, IReadOnlyList<(double Start, double End)> spans, CancellationToken cancel) =>
            throw new NotSupportedException();
    }

    sealed class NoCompressor : IAudioCompressor
    {
        public Task Compress(string wavPath, string m4aPath, CancellationToken cancel) => Task.CompletedTask;
        public double? Seconds(string path) => null;
    }

    /// <summary>
    /// 合併說話者照原本的「不要用這段聲音認他」（原本變回要用）；復原說話者的調整連這個設定、名字的建議一起回來，
    /// 以前的快照沒有這幾欄時照預設（2026-12-22 審查，同 Mac）
    /// </summary>
    [Fact]
    public void MergingAndUndoingKeepTheVoiceChoice()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["voiceprints"] = "YES" });
        var controller = Controller(settings, out _);
        var id = db.InsertMeeting(new Meeting { Title = "週會", MeetingDate = "2026-12-01" }, null).Id!.Value;
        db.SaveTranscript(id, [new Segment { MeetingId = id, Start = 0, End = 2, Text = "一", Speaker = 1, Kind = "final" },
            new Segment { MeetingId = id, Seq = 1, Start = 2, End = 4, Text = "二", Speaker = 2, Kind = "final" }], 4, 2,
            new Dictionary<int, SpeakerVoice> { [1] = new([1, 0, 0], 60, "mix"), [2] = new([0, 1, 0], 60, "mix") });
        db.RenameSpeakerEverywhere(id, 1, "小魏", null, voiceprints: true, learn: false);
        db.Write(d => d.Execute("UPDATE speakers SET learn_voice = 0, suggested_name = 'Amy', suggestion_reason = '自我介紹', suggestion_time = '00:01' WHERE meeting_id = ? AND idx = 2", id));
        SpeakerName Speaker(int idx) => db.Speakers(id).Single(s => s.Idx == idx);
        controller.MergeSpeaker(id, 2, 1);
        Assert.False(Speaker(1).LearnVoice);
        Assert.True(db.UndoSpeakerEdit(id));
        Assert.Equal((false, "Amy", "自我介紹", "00:01"), (Speaker(2).LearnVoice, Speaker(2).SuggestedName, Speaker(2).SuggestionReason, Speaker(2).SuggestionTime));
        Assert.False(Speaker(1).LearnVoice);
        // 以前的快照
        controller.MergeSpeaker(id, 2, 1);
        db.Write(d => d.Execute("UPDATE speaker_undo SET snapshot = replace(replace(snapshot, '\"learnVoice\":false', '\"x\":0'), 'suggest', 'old')"));
        Assert.True(db.UndoSpeakerEdit(id));
        Assert.Equal((true, (string?)null), (Speaker(2).LearnVoice, Speaker(2).SuggestedName));
    }

    /// <summary>垃圾桶滿 30 天的錄音刪不掉（唯讀、被別的程式開著）：其他場照樣清掉，啟動後面的事（復原錄音、工作佇列）照做</summary>
    [Fact]
    public void AnUndeletableRecordingDoesNotStopTheLaunch()
    {
        // Windows 用唯讀檔測不出來（會先拿掉屬性），這裡用不能寫的資料夾
        if (OperatingSystem.IsWindows()) return;
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" });
        var controller = Controller(settings, out _);
        var ids = Enumerable.Range(0, 2).Select(i => db.InsertMeeting(new Meeting { Title = $"舊的 {i}", MeetingDate = "2026-01-01" }, "wav").Id!.Value).ToList();
        foreach (var id in ids) File.WriteAllText(paths.AudioPath(db.Meeting(id)!), "x");
        db.Write(d => d.Execute("UPDATE meetings SET deleted_at = '2026-01-01T00:00:00Z'"));
        var mode = File.GetUnixFileMode(paths.Audio);
        File.SetUnixFileMode(paths.Audio, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try { controller.Start(); }
        finally
        {
            File.SetUnixFileMode(paths.Audio, mode);
            controller.Runner.TerminateAll(TimeSpan.FromSeconds(5));
        }
        Assert.All(ids, id => Assert.Null(db.Meeting(id)));
    }

    // MARK: 錄音存檔、復原

    /// <summary>我的聲音（R80、M§56.1）：一份 enroll 聲紋就是「我」；比對照常帶入；30 份的上限不刪 enroll；重錄換掉、刪除只刪那份</summary>
    [Fact]
    public void EnrolledVoiceIsMe()
    {
        static float[] OneHot(int i) { var v = new float[40]; v[i] = 1; return v; }
        Assert.Null(db.Enrollment());
        db.EnrollVoiceprint("  小魏 ", OneHot(0));
        Assert.Equal("小魏", db.Enrollment()?.Name);
        Assert.NotNull(db.PeopleSummaries().Single().EnrolledAt);
        // 新的會議裡就是我的聲音的說話者直接帶入
        var first = db.InsertMeeting(new Meeting { SourceFilename = "a" }, null).Id!.Value;
        db.SaveTranscript(first, [new Segment { MeetingId = first, End = 20, Text = "x", Speaker = 1 }], 1, 1,
            new Dictionary<int, SpeakerVoice> { [1] = new(OneHot(0), 20, "mic") });
        Assert.Equal(1, db.MatchVoiceprints(first));
        Assert.Equal(("小魏", "voiceprint"), (db.Speakers(first).Single().Name, db.Speakers(first).Single().NameSource));
        // 會議裡學到 31 份：只留最新的 30 份，enroll 不刪
        for (var i = 1; i <= 31; i++)
        {
            var id = db.InsertMeeting(new Meeting { SourceFilename = $"m{i}" }, null).Id!.Value;
            db.SaveTranscript(id, [new Segment { MeetingId = id, End = 20, Text = "x", Speaker = 1 }], 1, 1,
                new Dictionary<int, SpeakerVoice> { [1] = new(OneHot(i), 20, "mic") });
            db.LearnVoiceprint(id, 1, "小魏");
        }
        Assert.Equal(31, db.PeopleSummaries().Single(p => p.Name == "小魏").VoiceprintCount);
        Assert.Equal("小魏", db.Enrollment()?.Name);
        // 重錄成另一個名字：只剩一份 enroll，小魏留著（會議用到）
        db.EnrollVoiceprint("小陳", OneHot(39));
        Assert.Equal("小陳", db.Enrollment()?.Name);
        Assert.Equal(30, db.PeopleSummaries().Single(p => p.Name == "小魏").VoiceprintCount);
        // 刪除：enroll 沒了，只靠它存在的小陳拿掉，小魏照舊
        db.DeleteEnrollment();
        Assert.Null(db.Enrollment());
        Assert.Equal(["小魏"], db.PeopleSummaries().Select(p => p.Name));
    }

    /// <summary>錄「我的聲音」（R80.3、M§56.2）：算有聲音的秒數、完全沒聲音的提示；取說話最多、≥ 8 秒的那一位的聲紋</summary>
    [Fact]
    public void VoiceEnrollmentCountsSpeech()
    {
        var source = new BurstSource();
        var enrollment = new VoiceEnrollment(() => source);
        enrollment.Start();
        source.Send(12, 0.2f);   // 12 秒說話
        source.Send(4, 0);       // 4 秒完全沒聲音
        Assert.InRange(enrollment.VoicedSeconds, 11.9, 12.1);
        Assert.InRange(enrollment.Seconds, 15.9, 16.1);
        Assert.True(enrollment.CanFinish);
        Assert.True(enrollment.MicSilent);
        Assert.Equal(16 * 16000, enrollment.Stop().Length);
        Assert.False(enrollment.Recording);

        static Shiyin.Speakers.Diarizer.Output Output(Dictionary<int, double> seconds) =>
            new([], seconds.Keys.ToDictionary(k => k, k => new float[] { k }), seconds, null, []);
        Assert.Equal([2f], VoiceEnrollment.BestVoiceprint(Output(new() { [1] = 5, [2] = 9 })));
        Assert.Null(VoiceEnrollment.BestVoiceprint(Output(new() { [1] = 5 })));
    }

    sealed class BurstSource : IAudioSource
    {
        public Action<float[]>? OnSamples { get; set; }
        public Action? OnInterruption { get; set; }
        public void Start() { }
        public void Stop() { }
        /// <summary>一次送 seconds 秒（每 0.1 秒一段），amplitude 0 是完全沒聲音</summary>
        public void Send(double seconds, float amplitude)
        {
            for (var n = 0; n < (int)Math.Round(seconds * 10); n++)
                OnSamples?.Invoke(Enumerable.Range(0, 1600).Select(i => amplitude * MathF.Sin(i * 0.07f)).ToArray());
        }
    }

    [Fact]
    public async Task RecordingIsSavedAndQueued()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["liveTranscription"] = "NO" });
        var activity = new ActivityLog(Path.Combine(home.Path, "activity.json"));
        var controller = Controller(settings, out var recorder, activity);
        var source = Path.Combine(home.Path, "src.wav");
        WriteWav(source, 3);
        var revealed = new List<long>();
        controller.Reveal += revealed.Add;
        var project = db.CreateFolder("專案");
        var id = controller.StartSimulatedRecording(source, 10, false, project)!.Value;
        Assert.Equal("recording", db.Meeting(id)!.Source);
        Assert.Equal(project, db.Meeting(id)!.FolderId);
        await Eventually(() => recorder.Elapsed >= 2.9, 10);
        recorder.Stop();
        var meeting = db.Meeting(id)!;
        Assert.Equal($"{id}.wav", meeting.AudioFile);
        Assert.Equal(3, meeting.DurationSeconds);
        Assert.Equal(JobKind.Transcribe, db.LatestJob(id)!.Kind);
        Assert.Empty(Directory.GetFiles(paths.Recording));
        Assert.Equal(id, revealed[^1]);
        // 動態（R146.2、M§123.1）：錄音完成；按停止的沒有原因
        var recorded = Assert.Single(activity.Items);
        Assert.Equal((ActivityLog.Kind.Recorded, id, meeting.DisplayTitle, (string?)null), (recorded.Kind, recorded.MeetingId!.Value, recorded.Title!, recorded.Detail));

        // 太短（不到 0.5 秒）的錄音：會議刪掉，動態不寫
        var shortSource = Path.Combine(home.Path, "short.wav");
        WriteWav(shortSource, 0.2);
        var shortId = controller.StartSimulatedRecording(shortSource, 10, false, null)!.Value;
        await Task.Delay(300);
        recorder.Stop();
        Assert.Null(db.Meeting(shortId));
        Assert.Single(activity.Items);

        // 會議結束的倒數停的（R95）：動態寫原因，用過就清掉
        var endedId = controller.StartSimulatedRecording(source, 10, false, null)!.Value;
        await Eventually(() => recorder.Elapsed >= 2.9, 10);
        controller.MeetingEndStopped = endedId;
        recorder.Stop();
        Assert.Equal((endedId, "meetingEnd"), (activity.Items[0].MeetingId!.Value, activity.Items[0].Detail!));
        Assert.Null(controller.MeetingEndStopped);
    }

    /// <summary>
    /// 偵測到開會、自動開始的錄音（R184.4～R184.6、M§153.3、§153.4）：兩邊都錄、不搶畫面；不到 1 分鐘就結束的放到垃圾桶、不轉錄、不算進統計；
    /// 使用者動過的、按了按鈕開始的不丟
    /// </summary>
    [Fact]
    public async Task AutomaticRecordings()
    {
        var source = Path.Combine(home.Path, "src.wav");
        WriteWav(source, 30);
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["liveTranscription"] = "NO", ["recordSource"] = "mic", ["debugRecordFile"] = source });
        var activity = new ActivityLog(Path.Combine(home.Path, "activity.json"));
        var usage = new UsageStats(paths.Usage, settings, http, () => new UsageStats.AppInfo("4.1.0", "", "", "zh-Hant")) { Url = "http://127.0.0.1:9/v1/usage" };
        var microphone = new FakeUsage();
        var detector = new MeetingDetector(microphone, settings);
        var controller = Controller(settings, out var recorder, activity, detector: detector, usage: usage);
        detector.IsRecording = () => recorder.IsRecording;
        List<long> revealed = [], started = [], discarded = [];
        var notices = new List<string>();
        controller.Reveal += revealed.Add;
        controller.StartedAutomatically += started.Add;
        controller.Discarded += discarded.Add;
        controller.Notice += notices.Add;
        int Recorded() => (int)JsonNode.Parse(usage.PreviewJson())!["usage"]!["meetingsRecorded"]!;

        // 自動開始：設定是只錄麥克風，這場兩邊都錄；不叫主視窗出來
        microphone.Apps.Add("line.exe");
        detector.Tick();
        var id = controller.StartRecording(null, "line.exe", automatic: true)!.Value;
        Assert.Equal(("both", "both", "mic"), (db.Meeting(id)!.Channels, recorder.Source, settings.RecordSource));
        Assert.Equal((0, id), (revealed.Count, Assert.Single(started)));
        await Eventually(() => recorder.Elapsed >= 0.8, 10);
        // 別場（已經不是正在錄的）的不算
        controller.DiscardBrief();
        Assert.False(recorder.IsRecording);
        var meeting = db.Meeting(id)!;
        Assert.NotNull(meeting.DeletedAt);
        Assert.True(File.Exists(Path.Combine(paths.Audio, $"{id}.wav")));
        Assert.Null(db.LatestJob(id));
        Assert.Equal((id, 0), (Assert.Single(discarded), revealed.Count));
        Assert.Equal("LINE 用麥克風不到 1 分鐘，這段錄音放到垃圾桶了", Assert.Single(notices));
        Assert.Equal((id, "brief"), (activity.Items[0].MeetingId!.Value, activity.Items[0].Detail));
        Assert.EndsWith("不到 1 分鐘就結束了，已移到垃圾桶", ActivityLog.Display(activity.Items[0], meeting).Detail);
        Assert.Equal(0, Recorded());

        // 標了重點：不丟，繼續錄；之後照平常停
        id = controller.StartRecording(null, "line.exe", automatic: true)!.Value;
        await Eventually(() => recorder.Elapsed >= 0.8, 10);
        db.AddBookmark(id, 0.5);
        controller.DiscardBrief();
        Assert.True(recorder.IsRecording);
        recorder.Stop();
        Assert.Null(db.Meeting(id)!.DeletedAt);
        Assert.Equal(JobKind.Transcribe, db.LatestJob(id)!.Kind);
        Assert.Equal(1, Recorded());

        // 筆記打到一半、正在回答提問（還沒進資料庫，App 說的）：不丟
        id = controller.StartRecording(null, "line.exe", automatic: true)!.Value;
        await Eventually(() => recorder.Elapsed >= 0.8, 10);
        controller.InUse = open => open == id;
        controller.DiscardBrief();
        Assert.True(recorder.IsRecording);
        controller.InUse = null;
        // 看到倒數就按錄音的快捷鍵、剛好已經自動開始：是要錄，不是要停；過了一下再按才是停
        controller.ToggleRecording(null);
        Assert.Equal(recorder.Elapsed < 1.5, recorder.IsRecording);
        if (recorder.IsRecording)
        {
            await Eventually(() => recorder.Elapsed >= 1.6, 10);
            controller.ToggleRecording(null);
        }
        Assert.False(recorder.IsRecording);

        // 按了提醒的「開始錄音」、自己按的：不丟；自己按的照設定的來源
        id = controller.StartRecording(null, "line.exe")!.Value;
        Assert.Equal("both", db.Meeting(id)!.Channels);
        controller.DiscardBrief();
        Assert.True(recorder.IsRecording);
        recorder.Stop();
        id = controller.StartRecording(null)!.Value;
        Assert.Equal("mic", db.Meeting(id)!.Channels);
        controller.DiscardBrief();
        Assert.True(recorder.IsRecording);
        recorder.Stop();
        Assert.Single(discarded);
        settings.Set("recordSource", "system");
        id = controller.StartRecording(null, "line.exe", automatic: true)!.Value;
        Assert.Equal("system", db.Meeting(id)!.Channels);   // 只錄電腦聲音的照舊
        recorder.Stop();
    }

    /// <summary>自動開始、從提醒按的開始不了（沒有麥克風、沒有權限；R184.2）：空的會議刪掉、不切過去、在倒數的地方說一聲。自己按的照舊只有主視窗上的錯誤</summary>
    [Fact]
    public async Task MeetingRecordingThatCannotStart()
    {
        var settings = AppSettings.InMemory();   // 測試用的 Recorder 沒有音源：開始不了
        var controller = Controller(settings, out var recorder, detector: new MeetingDetector(new FakeUsage(), settings));
        List<long> shown = [];
        List<string> failed = [];
        controller.Reveal += shown.Add;
        controller.StartedAutomatically += shown.Add;
        controller.StartFailed += app => { lock (failed) failed.Add(app.Name); };
        Task Gone() => Eventually(() => db.AllMeetingsIncludingTrash().Count == 0, 10);

        Assert.Null(controller.StartRecording(null, "zoom.exe", automatic: true));
        await Gone();
        Assert.StartsWith("沒辦法開始錄音", recorder.FailureMessage);
        Assert.Null(controller.StartRecording(null, "msteams_8wekyb3d8bbwe"));
        await Gone();
        Assert.Null(controller.StartRecording(null));
        await Gone();
        await Eventually(() => { lock (failed) return failed.Count == 2; }, 10);
        await Task.Delay(100);
        Assert.Equal(["Zoom", "Microsoft Teams"], failed);
        Assert.Empty(shown);
        Assert.False(recorder.IsRecording);
    }

    /// <summary>動過的錄音不丟（R184.4）：同 Mac 的 testUntouchedRecording</summary>
    [Fact]
    public void UntouchedRecording()
    {
        long Recording() => db.InsertMeeting(new Meeting { MeetingDate = "2026-12-31", SourceFilename = "錄音 2026-12-31 10:00", Source = "recording" }, null).Id!.Value;
        var untouched = Recording();
        Assert.True(db.IsUntouchedRecording(untouched, "general"));
        db.AppendLiveSegment(untouched, 0, 2, "喂");   // 即時逐字稿是自動的，不算動過
        Assert.True(db.IsUntouchedRecording(untouched, "general"));
        var marked = Recording();
        db.AddBookmark(marked, 3);
        Assert.False(db.IsUntouchedRecording(marked, "general"));
        var noted = Recording();
        db.UpdateUserNotes(noted, "記得回電");
        Assert.False(db.IsUntouchedRecording(noted, "general"));
        var titled = Recording();
        db.UpdateInfo(titled, title: "客戶來電");
        Assert.False(db.IsUntouchedRecording(titled, "general"));
        var invited = Recording();
        db.UpdateInfo(invited, participants: "王經理");
        Assert.False(db.IsUntouchedRecording(invited, "general"));
        var filed = Recording();
        db.SetFolderDecided(filed);   // 自己移進、移出資料夾
        Assert.False(db.IsUntouchedRecording(filed, "general"));
        var spoken = Recording();
        db.SetLanguage(spoken, MeetingLanguage.Ja, LanguageSource.Detected);   // 聽出來的是自動的，不算
        Assert.True(db.IsUntouchedRecording(spoken, "general"));
        db.SetLanguage(spoken, MeetingLanguage.Ja, LanguageSource.Manual);
        Assert.False(db.IsUntouchedRecording(spoken, "general"));
        var counted = Recording();
        db.SetMinSpeakers(counted, 3);
        Assert.False(db.IsUntouchedRecording(counted, "general"));
        var templated = Recording();
        db.SetTemplate(templated, "oneonone");
        Assert.False(db.IsUntouchedRecording(templated, "general"));
        Assert.True(db.IsUntouchedRecording(templated, "oneonone"));   // 預設的範本就是它：不是自己換的
        Assert.False(db.IsUntouchedRecording(99_999, "general"));   // 找不到的不能當成沒動過
    }

    [Fact]
    public async Task ControllerAddsInOrderAndMarksChangedNotes()
    {
        // 會議的參考文件（design-windows §11.8、M§39.4）
        var samples = Path.Combine(Golden.Root, "documents");
        var id = db.InsertMeeting(new Meeting { MeetingDate = "2026-11-02", SourceFilename = "a.m4a" }, null).Id!.Value;
        db.SaveNotes(id, new MeetingNotes { Title = "t" }, "claude", "整理", NotesSource.Generated);
        var controller = Controller(AppSettings.InMemory(), out _);
        var errors = new List<string>();
        controller.Error += errors.Add;
        await controller.AddDocuments([Path.Combine(samples, "簡報.pptx"), Path.Combine(samples, "簡報.key"), Path.Combine(samples, "議程.md")], id);
        Assert.Equal(["簡報.pptx", "議程.md"], db.Documents(id).Select(d => d.Name));
        Assert.Contains("Keynote", Assert.Single(errors));
        Assert.Contains(id, controller.DocumentsChanged);
        Assert.Empty(controller.ReadingDocuments);
        // 拖放：文件加到選取中的會議，沒有選取時說明
        Assert.Empty(controller.RequestImport([Path.Combine(samples, "規格書.docx")], null, null));
        Assert.Contains("先選一場會議", errors[^1]);
        controller.DismissDocumentsChanged(id);
        Assert.DoesNotContain(id, controller.DocumentsChanged);
        controller.RemoveDocument(db.Documents(id)[0].Id!.Value);
        Assert.Equal(["議程.md"], db.Documents(id).Select(d => d.Name));
        Assert.Contains(id, controller.DocumentsChanged);
    }

    [Fact]
    public void RecoversCrashedRecordings()
    {
        var settings = AppSettings.InMemory();
        var controller = Controller(settings, out _);
        // 有會議的錄音（標頭沒更新到）、找不到會議的錄音、錄音中當掉沒有檔案的空會議
        var meeting = db.InsertMeeting(new Meeting { Source = "recording", SourceFilename = "錄音" }, null);
        var file = Path.Combine(paths.Recording, $"{meeting.Id}-{Guid.NewGuid()}.wav");
        WriteWav(file, 2);
        var bytes = File.ReadAllBytes(file);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(40), 0);
        File.WriteAllBytes(file, bytes);
        WriteWav(Path.Combine(paths.Recording, $"9999-{Guid.NewGuid()}.wav"), 1);
        var empty = db.InsertMeeting(new Meeting { Source = "recording", SourceFilename = "空的" }, null);
        // 錄音檔已經搬到 audio/、會議還沒寫好就當掉：接回來，不能當成空會議刪掉
        var moved = db.InsertMeeting(new Meeting { Source = "recording", SourceFilename = "搬到一半" }, null);
        WriteWav(Path.Combine(paths.Audio, $"{moved.Id}.wav"), 3);
        // recording 和 audio/ 都有這場的檔案：recording 裡的接回這場，另一份變成單獨一場，不能互相蓋掉
        var both = db.InsertMeeting(new Meeting { Source = "recording", SourceFilename = "兩個檔" }, null);
        WriteWav(Path.Combine(paths.Recording, $"{both.Id}-{Guid.NewGuid()}.wav"), 4);
        WriteWav(Path.Combine(paths.Audio, $"{both.Id}.wav"), 5);
        var notices = new List<string>();
        controller.Notice += notices.Add;
        controller.RecoverRecordings();
        using (var reader = new WavReader(paths.AudioPath(db.Meeting(both.Id!.Value)!))) Assert.Equal(64000, reader.Frames);
        Assert.Contains(db.MeetingRows(), r => r.Meeting.SourceFilename == "復原的錄音.wav" && r.Meeting.Id != both.Id
            && new WavReader(paths.AudioPath(r.Meeting)) is var other && other.Frames == 5 * 16000);
        var kept = db.Meeting(moved.Id!.Value)!;
        Assert.Equal($"{moved.Id}.wav", kept.AudioFile);
        using (var reader = new WavReader(paths.AudioPath(kept))) Assert.Equal(48000, reader.Frames);
        Assert.Equal(JobKind.Transcribe, db.LatestJob(moved.Id!.Value)!.Kind);
        var recovered = db.Meeting(meeting.Id!.Value)!;
        Assert.Equal("復原的錄音", recovered.Title);
        Assert.Equal($"{meeting.Id}.wav", recovered.AudioFile);
        // 長度照檔案算（標頭寫的是 0）：不寫的話，錄音照公司規定刪掉後會被當成錄到一半的空會議
        Assert.Equal((2, 3), (recovered.DurationSeconds, kept.DurationSeconds));
        using (var reader = new WavReader(paths.AudioPath(recovered))) Assert.Equal(32000, reader.Frames);
        Assert.Contains(db.MeetingRows(), r => r.Meeting.SourceFilename == "復原的錄音.wav");
        Assert.Null(db.Meeting(empty.Id!.Value));
        Assert.Empty(Directory.GetFiles(paths.Recording));
        Assert.Contains("找到上次沒有正常結束的錄音，已經復原並開始轉錄。", notices);
    }

    /// <summary>
    /// 匯出中取消（R120、design-windows §11.53）：寫到一半的檔案刪掉；存檔時選了取代的原本那份（封包寫暫存檔、最後才換掉）
    /// 還沒被換掉，取消後留著、內容不變
    /// </summary>
    [Fact]
    public async Task ExportCancelKeepsReplacedFile()
    {
        var controller = Controller(AppSettings.InMemory(), out _);
        var meeting = db.InsertMeeting(new Meeting { SourceFilename = "a.wav" }, "wav");
        WriteWav(paths.AudioPath(meeting), 120);   // 約 3.8 MB：錄音分好幾段放進 zip，取消得到一半
        var id = meeting.Id!.Value;

        var fresh = Path.Combine(home.Path, "新的.shiyin");
        using (var cancel = new CancellationTokenSource())
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => controller.Export(ExportItem.Package, "shiyin", true, true, id, fresh,
                cancel.Token, new Reporter(v => { if (v > 0.3) cancel.Cancel(); })));
        Assert.False(File.Exists(fresh));
        Assert.False(File.Exists(fresh + ".tmp"));

        var existing = Path.Combine(home.Path, "原本的.shiyin");
        File.WriteAllText(existing, "原本的封包");
        using (var cancel = new CancellationTokenSource())
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => controller.Export(ExportItem.Package, "shiyin", true, true, id, existing,
                cancel.Token, new Reporter(v => { if (v > 0.3) cancel.Cancel(); })));
        Assert.Equal("原本的封包", File.ReadAllText(existing));

        // 沒取消：照常換掉
        await controller.Export(ExportItem.Package, "shiyin", true, true, id, existing);
        Assert.NotEqual("原本的封包", File.ReadAllText(existing, Encoding.Latin1));
    }

    sealed class Reporter(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    [Fact]
    public void TrashAndChecksBeforeActions()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" });
        var controller = Controller(settings, out _);
        var notices = new List<string>();
        var errors = new List<string>();
        controller.Notice += notices.Add;
        controller.Error += errors.Add;
        var meeting = db.InsertMeeting(new Meeting { SourceFilename = "a.wav" }, "wav");
        var id = meeting.Id!.Value;
        controller.Retranscribe(id);
        Assert.Contains("這場會議沒有錄音，沒辦法重新轉錄", notices);
        controller.Resummarize(id);
        Assert.Contains("還沒有逐字稿或筆記可以整理", notices);
        db.SaveTranscript(id, [new Segment { MeetingId = id, Text = "x", End = 1 }], 1, 0);
        controller.Resummarize(id);
        Assert.Contains("整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API", errors);
        controller.MoveToTrash(id);
        Assert.NotNull(db.Meeting(id)!.DeletedAt);
        controller.Resummarize(id);
        Assert.Contains("垃圾桶裡的會議要先還原才能操作", notices);
        controller.Restore(id);
        Assert.Null(db.Meeting(id)!.DeletedAt);
        controller.DeletePermanently(id);
        Assert.Null(db.Meeting(id));
    }

    /// <summary>「重新轉錄…」要不要先確認（R160.21）：會換掉正式逐字稿時才問；只有即時的、沒有錄音時不問，現在不能轉時什麼都不開</summary>
    [Fact]
    public void RetranscribeAsksOnlyWhenItReplacesTheTranscript()
    {
        var controller = Controller(AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" }), out _);
        var notices = new List<string>();
        controller.Notice += notices.Add;
        var meeting = db.InsertMeeting(new Meeting { SourceFilename = "a.wav" }, "wav");
        var id = meeting.Id!.Value;
        Assert.False(controller.RetranscribeReplaces(id));
        File.WriteAllText(paths.AudioPath(meeting), "x");
        db.AppendLiveSegment(id, 0, 1, "即時的");
        Assert.False(controller.RetranscribeReplaces(id));
        db.SaveTranscript(id, [new Segment { MeetingId = id, Text = "正式的", End = 1 }], 1, 0);
        Assert.True(controller.RetranscribeReplaces(id));
        // 錄音不在這台（只在雲端、刪掉了）：不會換掉逐字稿，照 Retranscribe 說明原因
        File.Delete(paths.AudioPath(meeting));
        Assert.False(controller.RetranscribeReplaces(id));
        Assert.Empty(notices);
        // 正在處理、在垃圾桶：不開確認，直接說原因
        db.Enqueue(id, JobKind.Transcribe);
        Assert.Null(controller.RetranscribeReplaces(id));
        Assert.Equal(["這場會議還在處理中，完成後再試一次"], notices);
    }

    /// <summary>
    /// 有錄音、沒有逐字稿（R174、M§146，同 Mac）：整理失敗的「重試」改成轉錄（整理工具沒設定也可以），
    /// 沒有逐字稿的分頁在上面那一條沒有轉錄的按鈕時放「開始轉錄」
    /// </summary>
    [Fact]
    public void MissingTranscriptOffersTranscription()
    {
        var controller = Controller(AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" }), out _);
        var errors = new List<string>();
        controller.Error += errors.Add;
        var meeting = db.InsertMeeting(new Meeting { SourceFilename = "a.wav" }, "wav");
        var id = meeting.Id!.Value;
        (bool Retry, bool Offers) State()
        {
            var detail = MeetingDetail.Load(db, id)!;
            return (controller.RetryTranscribes(detail), controller.OffersTranscription(detail));
        }
        void Finish(JobKind kind, JobStatus status) => db.Finish(db.Enqueue(id, kind).Id!.Value, status, "失敗");

        Assert.Equal((false, false), State());   // 沒有錄音
        File.WriteAllText(paths.AudioPath(meeting), "x");
        Assert.Equal((false, true), State());
        controller.MoveToTrash(id);
        Assert.Equal((false, false), State());
        controller.Restore(id);

        // 轉錄失敗、取消：上面那一條就有按鈕
        Finish(JobKind.Transcribe, JobStatus.Failed);
        Assert.Equal((false, false), State());
        Finish(JobKind.Transcribe, JobStatus.Cancelled);
        Assert.Equal((false, false), State());

        // 6.4.0 編輯之後留下的：整理失敗，重試要轉錄；有筆記的失敗是別的原因，照舊再整理一次
        Finish(JobKind.Summarize, JobStatus.Failed);
        Assert.Equal((true, false), State());
        db.UpdateUserNotes(id, "要追的事");
        Assert.Equal((false, true), State());
        controller.Retry(id);
        Assert.Single(errors);
        Assert.Equal(JobStatus.Failed, db.LatestJob(id)!.Status);
        db.UpdateUserNotes(id, "");
        controller.Retry(id);
        Assert.Single(errors);
        var queued = db.LatestJob(id)!;
        Assert.Equal((JobKind.Transcribe, JobStatus.Queued, null), (queued.Kind, queued.Status, queued.Payload));
        Assert.Equal((false, false), State());   // 在跑了

        // 有逐字稿：整理失敗就是整理失敗
        db.SaveTranscript(id, [new Segment { MeetingId = id, Text = "x", End = 1 }], 1, 0);
        db.Finish(queued.Id!.Value, JobStatus.Done);
        Finish(JobKind.Summarize, JobStatus.Failed);
        Assert.Equal((false, false), State());
    }

    /// <summary>標記重點對到的句子（R8.5、M§74）：後半句的開頭離前半句不到 0.05 秒時，前半句的標記不算到後半句；播放跟隨照舊多算 0.05 秒</summary>
    [Fact]
    public void BookmarkMapsToItsOwnSentence()
    {
        var id = db.InsertMeeting(new Meeting { SourceFilename = "a" }, null).Id!.Value;
        db.SaveTranscript(id, [
            new Segment { MeetingId = id, Seq = 0, Start = 4.20, End = 4.24, Text = "大家" },
            new Segment { MeetingId = id, Seq = 1, Start = 4.24, End = 5.0, Text = "好，今天的週會" }], 5, 0);
        var detail = MeetingDetail.Load(db, id)!;
        var (first, second) = (detail.Segments[0].Id, detail.Segments[1].Id);
        Assert.Equal((first, second, (long?)null), (detail.BookmarkSegmentId(4.20), detail.BookmarkSegmentId(4.24), detail.BookmarkSegmentId(4.0)));
        Assert.Equal(second, detail.SegmentId(4.20));
    }

    /// <summary>
    /// 「產生精簡版」（R96.2、M§70）：沒設整理工具、整理工具還沒準備好時不排、說原因；排的是輔助線的 clean（不改會議的狀態），
    /// 已經在排時不重複排；失敗的原因帶到 MeetingDetail.CleanFailure
    /// </summary>
    [Fact]
    public void GenerateCleanTranscriptQueuesAuxiliaryJob()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" });
        var controller = Controller(settings, out _);
        var errors = new List<string>();
        controller.Error += errors.Add;
        var id = db.InsertMeeting(new Meeting { SourceFilename = "a" }, null).Id!.Value;
        db.SaveTranscript(id, [new Segment { MeetingId = id, Seq = 0, Start = 0, End = 2, Text = "嗯，好" }], 2, 0);
        controller.GenerateCleanTranscript(id);
        Assert.Equal(["整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API"], errors);
        Assert.Null(db.LastJob(id, JobKind.Clean));
        settings.Set(AppSettings.ProviderKey, "anthropic");
        settings.HasKey = _ => false;
        controller.GenerateCleanTranscript(id);
        Assert.Equal(2, errors.Count);
        Assert.Null(db.LastJob(id, JobKind.Clean));
        settings.HasKey = _ => true;
        controller.GenerateCleanTranscript(id);
        controller.GenerateCleanTranscript(id);
        Assert.Equal(1L, db.Read(d => d.Scalar("SELECT COUNT(*) FROM jobs WHERE meeting_id = ? AND kind = 'clean'", id)));
        Assert.Equal((JobKind.Clean, JobStatus.Queued), (db.LastJob(id, JobKind.Clean)!.Kind, db.LastJob(id, JobKind.Clean)!.Status));
        Assert.Equal((true, (double?)null), controller.CleaningProgress(id));
        // 輔助工作：會議的狀態照舊是完成（列表不顯示排隊中）
        Assert.Null(db.LatestJob(id));
        Assert.Equal(JobLane.Assist, JobKind.Clean.Lane());
        Assert.True(JobKind.Clean.IsAuxiliary() && JobKind.Clean.UsesSummarizer());
        Assert.Equal(JobKind.Clean, JobKinds.Parse("clean"));
        Assert.Null(MeetingDetail.Load(db, id)!.CleanFailure);
        var job = db.ClaimNext(JobLane.Assist)!;
        db.Finish(job.Id!.Value, JobStatus.Failed, "額度用完了", null);
        Assert.Equal("額度用完了", MeetingDetail.Load(db, id)!.CleanFailure);
        Assert.Equal((false, (double?)null), controller.CleaningProgress(id));
    }

    /// <summary>新增詞彙（R94.1、M§68）：一次好幾個、已經有的跳過，說明同 Mac；勾選後一起刪除</summary>
    [Fact]
    public void AddTermsExplainsWhatWasAdded()
    {
        var controller = Controller(AppSettings.InMemory(), out _);
        var notices = new List<string>();
        controller.Notice += notices.Add;
        Assert.Null(controller.AddTerms("Redis"));
        Assert.Equal("「Redis」已經在詞彙表裡了", controller.AddTerms(" Redis "));
        Assert.Equal("已加入 3 個詞彙", controller.AddTerms("Kubernetes、拾音\nSendGrid,kubernetes"));
        Assert.Equal("已加入 1 個詞彙，1 個已經有了", controller.AddTerms("Redis；Claude Code"));
        Assert.Null(controller.AddTerms(" ，、\n "));
        Assert.Equal(["「Redis」已經在詞彙表裡了", "已加入 3 個詞彙", "已加入 1 個詞彙，1 個已經有了"], notices);
        Assert.Equal(["Redis", "Kubernetes", "拾音", "SendGrid", "Claude Code"], db.Glossary().Select(t => t.Term));
        var ids = db.Glossary().Where(t => t.Term is "拾音" or "SendGrid").Select(t => t.Id!.Value).ToList();
        controller.DeleteTerms(ids);
        Assert.Equal(["Redis", "Kubernetes", "Claude Code"], db.Glossary().Select(t => t.Term));
    }

    /// <summary>
    /// 側欄展開、排序的資料夾（R101、R103、design-windows §11.34、§11.36）：鍵是 id（R118），改名不用搬；改成已經有的名字（合併）時
    /// 拿掉原本那個的鍵（留下的那個照舊的位置）；刪除資料夾時拿掉
    /// </summary>
    [Fact]
    public void SidebarKeysFollowFolderRenameAndDelete()
    {
        var settings = AppSettings.InMemory();
        var controller = Controller(settings, out _);
        var a = db.InsertMeeting(new Meeting { SourceFilename = "a", MeetingDate = "2026-11-02" }, null).Id!.Value;
        var b = db.InsertMeeting(new Meeting { SourceFilename = "b", MeetingDate = "2026-11-09" }, null).Id!.Value;
        var client = db.CreateFolder("客戶");
        var design = db.CreateFolder("設計");
        var weekly = db.CreateFolder("例會");
        db.SetFolder([a], client);
        db.SetFolder([b], design);
        SidebarCollapse.SetRow(settings, SidebarCollapse.FolderKey(client), true);
        SidebarCollapse.SetRow(settings, SidebarCollapse.FolderKey(design), true);
        SidebarCollapse.SetSection(settings, "folders", false);
        settings.Set(AppSettings.SidebarOrderKey, [SidebarCollapse.FolderKey(weekly), SidebarCollapse.FolderKey(client), SidebarCollapse.FolderKey(design)]);
        var expanded = settings.StringList(AppSettings.SidebarExpandedKey);
        Assert.Equal(client, controller.RenameFolder(client, "客戶 A"));
        Assert.Equal(["客戶 A", "設計"], db.MeetingRows().Select(r => db.FolderName(r.Meeting.FolderId)).Distinct().Order());
        Assert.Equal(expanded, settings.StringList(AppSettings.SidebarExpandedKey));
        // 改成已經有的名字：合併進「設計」，原本那個的鍵拿掉，「設計」照舊的位置
        Assert.Equal(design, controller.RenameFolder(client, "設計"));
        Assert.Equal([design, design], new[] { a, b }.Select(id => db.Meeting(id)!.FolderId));
        Assert.Equal([SidebarCollapse.FolderKey(design)], settings.StringList(AppSettings.SidebarExpandedKey));
        Assert.Equal([SidebarCollapse.FolderKey(weekly), SidebarCollapse.FolderKey(design)], settings.StringList(AppSettings.SidebarOrderKey));
        controller.DeleteFolder(design);
        Assert.Empty(settings.StringList(AppSettings.SidebarExpandedKey));
        Assert.Equal([SidebarCollapse.FolderKey(weekly)], settings.StringList(AppSettings.SidebarOrderKey));
        Assert.Equal([(long?)null, null], new[] { a, b }.Select(id => db.Meeting(id)!.FolderId));
        // 段落的收合不受影響
        Assert.Equal(["folders"], settings.StringList(AppSettings.SidebarCollapsedKey));
    }

    /// <summary>
    /// 重新命名的對話框（R102、M§76）：目前的名字從資料庫讀（沒取過標題的會議是檔名、人物和標記不靠畫面的列表）；儲存走原本的動作
    /// （會議只改標題、鎖住標題，沒改不存；資料夾改名排序的鍵跟著改；新資料夾移進去；人物同名合併；標記）
    /// </summary>
    [Fact]
    public void RenameDialogReadsAndCommits()
    {
        var settings = AppSettings.InMemory();
        var controller = Controller(settings, out _);
        var a = db.InsertMeeting(new Meeting { SourceFilename = "2026-11-02 週會.m4a", MeetingDate = "2026-11-02", Participants = "王小明" }, null).Id!.Value;
        var b = db.InsertMeeting(new Meeting { SourceFilename = "b.m4a", Title = "客戶訪談", MeetingDate = "2026-11-09" }, null).Id!.Value;
        Assert.Equal("2026-11-02 週會", controller.CurrentName(new RenameTarget.Meeting(a)));
        Assert.Equal("客戶訪談", controller.CurrentName(new RenameTarget.Meeting(b)));
        // 沒改不存（標題不會被鎖住）；改了只改標題，日期、與會者照舊
        controller.CommitRename(new RenameTarget.Meeting(a), "2026-11-02 週會");
        Assert.False(db.Meeting(a)!.TitleLocked);
        controller.CommitRename(new RenameTarget.Meeting(a), " 產品週會 ");
        var renamed = db.Meeting(a)!;
        Assert.Equal(("產品週會", "2026-11-02", "王小明", true), (renamed.Title, renamed.MeetingDate, renamed.Participants, renamed.TitleLocked));

        // 新資料夾：會議移進去；資料夾改名只改名字（id、排序的鍵不變）；目前的名字從資料庫讀
        controller.CommitRename(new RenameTarget.NewFolder([a, b]), "客戶");
        var client = db.Folders().Single(f => f.Name == "客戶").Id;
        Assert.Equal([(long?)client], db.MeetingRows().Select(r => r.Meeting.FolderId).Distinct());
        Assert.Equal("客戶", controller.CurrentName(new RenameTarget.Folder(client)));
        var weekly = db.CreateFolder("例會");
        settings.Set(AppSettings.SidebarOrderKey, [SidebarCollapse.FolderKey(client), SidebarCollapse.FolderKey(weekly)]);
        Assert.Equal(client, controller.CommitRename(new RenameTarget.Folder(client), "客戶 A"));
        Assert.Equal("客戶 A", db.FolderName(client));
        Assert.Equal([(long?)client], db.MeetingRows().Select(r => r.Meeting.FolderId).Distinct());
        Assert.Equal([SidebarCollapse.FolderKey(client), SidebarCollapse.FolderKey(weekly)], settings.StringList(AppSettings.SidebarOrderKey));
        // 從會議的選單建「新資料夾」，名字已經有：移進那一個，不多建
        controller.CommitRename(new RenameTarget.NewFolder([a]), "例會");
        Assert.Equal(weekly, db.Meeting(a)!.FolderId);
        Assert.Equal(2, db.Folders().Count);
        controller.DeleteFolder(client);
        Assert.Equal([SidebarCollapse.FolderKey(weekly)], settings.StringList(AppSettings.SidebarOrderKey));
        controller.DeleteFolder(weekly);

        long amy = 0, ming = 0;
        db.Write(d =>
        {
            d.Execute("INSERT INTO people (name, created_at) VALUES (?, ?)", "Amy", Clock.Now());
            amy = d.LastInsertRowId;
            d.Execute("INSERT INTO people (name, created_at) VALUES (?, ?)", "王小明", Clock.Now());
            ming = d.LastInsertRowId;
        });
        Assert.Equal("王小明", controller.CurrentName(new RenameTarget.Person(ming)));
        controller.CommitRename(new RenameTarget.Person(ming), "AMY");
        Assert.Equal([(amy, "Amy")], db.PeopleOverview().Select(p => (p.Id, p.Name)));

        // 「+」建空的資料夾（R104）：資料夾表多一個、提示；同名的不建；會議都移走了還在
        var notices = new List<string>();
        controller.Notice += notices.Add;
        controller.CommitRename(new RenameTarget.NewFolder([]), " 空的資料夾 ");
        Assert.Contains("空的資料夾", db.Folders().Select(f => f.Name));
        Assert.Equal("已建立資料夾「空的資料夾」", notices[^1]);
        var design = db.CreateFolder("設計");
        controller.MoveToFolder([b], design);
        Assert.Equal("已移到「設計」", notices[^1]);
        notices.Clear();
        Assert.Null(controller.CreateFolder("設計"));
        Assert.Empty(notices);
        controller.MoveToFolder([b], null);
        Assert.Contains("設計", db.Folders().Select(f => f.Name));

        db.AddBookmark(b, 754, "");
        var mark = db.Bookmarks(b).Single();
        Assert.Equal("", controller.CurrentName(new RenameTarget.Bookmark(mark.Id!.Value)));
        controller.CommitRename(new RenameTarget.Bookmark(mark.Id!.Value), "報價");
        Assert.Equal("報價", db.Bookmark(mark.Id!.Value)!.Label);
        // 空白不存
        controller.CommitRename(new RenameTarget.Bookmark(mark.Id!.Value), "  ");
        Assert.Equal("報價", db.Bookmark(mark.Id!.Value)!.Label);
    }

    /// <summary>
    /// 會議拖到列表的標題（R103.1、M§77）：在看資料夾＝移進去、「其他會議」＝移出資料夾；都不在資料夾裡時說一聲
    /// </summary>
    [Fact]
    public void DropOnListHeaderMovesMeetings()
    {
        var controller = Controller(AppSettings.InMemory(), out _);
        var notices = new List<string>();
        controller.Notice += notices.Add;
        var a = db.InsertMeeting(new Meeting { SourceFilename = "a", MeetingDate = "2026-11-02" }, null).Id!.Value;
        var b = db.InsertMeeting(new Meeting { SourceFilename = "b", MeetingDate = "2026-11-09" }, null).Id!.Value;
        var client = db.CreateFolder("客戶");
        controller.DropOnListHeader([a, b], client, othersOnly: false);
        Assert.Equal([client, client], new[] { a, b }.Select(id => db.Meeting(id)!.FolderId));
        Assert.Equal("已把 2 場會議移到「客戶」", notices[^1]);
        controller.DropOnListHeader([a, b], null, othersOnly: true);
        Assert.All(new[] { a, b }.Select(id => db.Meeting(id)!), m => Assert.Null(m.FolderId));
        Assert.Equal("已把 2 場會議移出資料夾", notices[^1]);
        controller.DropOnListHeader([a], null, othersOnly: true);
        Assert.Equal("這場會議沒有在任何資料夾裡", notices[^1]);
        controller.DropOnListHeader([a, b], null, othersOnly: true);
        Assert.Equal("這些會議都沒有在資料夾裡", notices[^1]);
        // 看所有會議時（不是其他會議）不動
        controller.DropOnListHeader([a], null, othersOnly: false);
        Assert.Null(db.Meeting(a)!.FolderId);
    }

    /// <summary>
    /// 每一種東西都能直接改、刪（R100、M§74）：就地改一條紀錄（待辦只改事項、時間點不變、留一個版本、空的和沒改的不存）、
    /// 刪除一條（不確認、提示怎麼復原、復原上一版拿回來）；標記重新命名；詞改成已經有的詞時合併
    /// </summary>
    [Fact]
    public void EditAndDeleteThingsInPlace()
    {
        var controller = Controller(AppSettings.InMemory(), out _);
        var notices = new List<string>();
        controller.Notice += notices.Add;
        var id = db.InsertMeeting(new Meeting { SourceFilename = "a", Title = "週會" }, null).Id!.Value;
        var notes = new MeetingNotes
        {
            Summary = [new("決定省錢", "00:01"), new("下週上線", "00:05")], ActionItems = [new("小明", "寄信", "2026-11-20", "00:10")],
            Topics = [new("進度", "00:00", [new("快取", "00:02")])], People = [new("小明", [new("報告進度", "00:03")])],
        };
        db.SaveNotes(id, notes, "claude", "整理", NotesSource.Generated);
        Assert.Equal("寄信", notes.TextAt(NoteItemRef.ActionItems(0)));
        Assert.Null(notes.TextAt(NoteItemRef.Summary(5)));
        Assert.Same(notes, notes.WithText(NoteItemRef.TopicPoint(1, 0), "x"));

        EditItem(controller, id, NoteItemRef.ActionItems(0), " 寄信給客戶\r ");
        EditItem(controller, id, NoteItemRef.TopicPoint(0, 0), "Redis 快取");
        EditItem(controller, id, NoteItemRef.Summary(0), "  ");
        EditItem(controller, id, NoteItemRef.Person(0, 0), "報告進度");
        var edited = db.Meeting(id)!.DecodedNotes!;
        Assert.Equal(new MeetingNotes.ActionItem("小明", "寄信給客戶", "2026-11-20", "00:10"), edited.ActionItems[0]);
        Assert.Equal(("Redis 快取", "00:02"), (edited.Topics[0].Points[0].Text, edited.Topics[0].Points[0].Time));
        Assert.Equal("決定省錢", edited.Summary[0].Text);
        Assert.Equal(2, db.VersionCount(id));

        controller.DeleteNoteItem(id, NoteItemRef.Summary(0));
        Assert.Equal(["下週上線"], db.Meeting(id)!.DecodedNotes!.Summary.Select(i => i.Text));
        Assert.Equal(["已刪除一條紀錄，可以按紀錄分頁「編輯」旁的「復原上一版」還原"], notices);
        controller.DeleteNoteItem(id, NoteItemRef.Summary(9));
        Assert.Single(notices);
        controller.UndoNotes(id);
        Assert.Equal(["決定省錢", "下週上線"], db.Meeting(id)!.DecodedNotes!.Summary.Select(i => i.Text));

        // 改到一半時前面刪了一條：改到的是原本那一條，不是同一個位置的別條
        controller.NoteItems.Begin(id, NoteItemRef.Summary(1), Notes(id));
        controller.DeleteNoteItem(id, NoteItemRef.Summary(0), "決定省錢");
        controller.NoteItems.Save("下個月上線");
        Assert.Equal(["下個月上線"], db.Meeting(id)!.DecodedNotes!.Summary.Select(i => i.Text));
        // 打開選單之後那一條不在了：不動、說原因
        notices.Clear();
        controller.DeleteNoteItem(id, NoteItemRef.Summary(0), "決定省錢");
        Assert.Equal(["會議紀錄已經變了，這一條沒有改動"], notices);
        Assert.Equal(["下個月上線"], db.Meeting(id)!.DecodedNotes!.Summary.Select(i => i.Text));

        db.AddBookmark(id, 12, "重點");
        var bookmark = db.Bookmarks(id)[0];
        controller.RenameBookmark(id, bookmark.Id!.Value, " 決議 ");
        Assert.Equal("決議", db.Bookmarks(id)[0].Label);

        controller.AddTerms("Redis\nRedls\nKubernetes");
        long Term(string t) => db.Glossary().First(x => x.Term == t).Id!.Value;
        controller.RenameTerm(Term("Kubernetes"), " K8s ");
        controller.RenameTerm(Term("Redls"), "Redis");
        controller.RenameTerm(Term("K8s"), "  ");
        Assert.Equal(["Redis", "K8s"], db.Glossary().Select(t => t.Term));
    }

    /// <summary>
    /// 人物頁的待辦可以改、刪（R85.9、M§60.2）：改的是那場的紀錄、留一個版本；讀了之後那一條變了（重新整理過）就不動；
    /// 刪除提示怎麼復原；那場有工作在排時不能改、說原因
    /// </summary>
    [Fact]
    public void EditAndDeletePersonActionItems()
    {
        var controller = Controller(AppSettings.InMemory(), out _);
        var notices = new List<string>();
        controller.Notice += notices.Add;
        var id = db.InsertMeeting(new Meeting { SourceFilename = "a", Title = "週會", MeetingDate = "2026-12-17" }, null).Id!.Value;
        db.SaveNotes(id, new MeetingNotes
        {
            ActionItems = [new("小明", "寄信", "2026-12-20", "00:10"), new("小華", "訂會議室", "", "00:20"), new("小明", "改報價", "", "00:30")],
        }, "claude", "整理", NotesSource.Generated);
        var items = db.PersonActionItems("小明");
        Assert.Equal(["寄信", "改報價"], items.Select(i => i.Item.Task));
        Assert.Null(controller.PersonItemBlockedReason(id));

        void Edit(PersonActionItem entry, string text)
        {
            if (controller.NoteItems.BeginPerson(entry, items)) controller.NoteItems.Save(text, offersTermFix: false);
        }
        Edit(items[1], " 改報價單\r ");
        Edit(items[0], "寄信");   // 沒改
        Edit(items[0], "  ");     // 空的
        var edited = db.Meeting(id)!.DecodedNotes!;
        Assert.Equal(new MeetingNotes.ActionItem("小明", "改報價單", "", "00:30"), edited.ActionItems[2]);
        Assert.Equal(["寄信", "訂會議室", "改報價單"], edited.ActionItems.Select(i => i.Task));
        Assert.Equal(1, db.VersionCount(id));   // 改之前的那份留成一個版本

        // 這頁讀了之後紀錄變了（舊的那一條不在原本的位置）：不動，說原因
        Assert.False(controller.NoteItems.BeginPerson(items[1], items));
        Assert.False(controller.DeletePersonActionItem(items[1]));
        Assert.Equal("改報價單", db.Meeting(id)!.DecodedNotes!.ActionItems[2].Task);
        Assert.Equal(["那場會議的紀錄已經變了，這條待辦沒有改動", "那場會議的紀錄已經變了，這條待辦沒有改動"], notices);
        notices.Clear();

        Assert.True(controller.DeletePersonActionItem(db.PersonActionItems("小明")[0]));
        Assert.Equal(["訂會議室", "改報價單"], db.Meeting(id)!.DecodedNotes!.ActionItems.Select(i => i.Task));
        Assert.Equal(["已刪除一條待辦，打開那場會議、按「編輯」旁的「復原上一版」可以還原"], notices);
        controller.UndoNotes(id);
        Assert.Equal(["寄信", "訂會議室", "改報價單"], db.Meeting(id)!.DecodedNotes!.ActionItems.Select(i => i.Task));

        // 那場有工作在排：不能改、說原因
        notices.Clear();
        db.Enqueue(id, JobKind.Summarize);
        Assert.Equal("正在處理這場會議，完成後才能編輯", controller.PersonItemBlockedReason(id));
        Assert.False(controller.NoteItems.BeginPerson(db.PersonActionItems("小明")[0], items));
        Assert.Equal("寄信", db.Meeting(id)!.DecodedNotes!.ActionItems[0].Task);
        Assert.Equal(["正在處理這場會議，完成後才能編輯"], notices);

        // 跟會議頁同一個規則：錄音排著壓縮、在校正逐字稿時照樣能改（壓縮會排在別場的轉錄後面）；轉錄還在排、先看到草稿的也可以
        db.CancelJobs(id);
        db.Enqueue(id, JobKind.Compress);
        db.Enqueue(id, JobKind.Correct);
        Assert.Null(controller.PersonItemBlockedReason(id));
        db.Enqueue(id, JobKind.Transcribe);
        Assert.Equal("正在處理這場會議，完成後才能編輯", controller.PersonItemBlockedReason(id));

        // 這頁讀了之後才丟進垃圾桶：不能改
        var before = db.PersonActionItems("小明")[0];
        db.CancelJobs(id);
        db.SetTrashed(id, true);
        Assert.Equal("垃圾桶裡的會議不能編輯，先還原", controller.PersonItemBlockedReason(id));
        Assert.False(controller.DeletePersonActionItem(before));
        Assert.Equal(3, db.Meeting(id)!.DecodedNotes!.ActionItems.Count);
    }

    /// <summary>「人物」的「產生每個人的重點」（R92.4、M§66）：排 summarize，payload 只多 people；沒設整理工具時不排、說原因。草稿的 payload 跟以前一字不差</summary>
    [Fact]
    public void GeneratePeopleNotesQueuesPeopleOnlySummarize()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" });
        var controller = Controller(settings, out _);
        var errors = new List<string>();
        controller.Error += errors.Add;
        var id = db.InsertMeeting(new Meeting { SourceFilename = "a" }, null).Id!.Value;
        db.SaveTranscript(id, [
            new Segment { MeetingId = id, Seq = 0, Start = 0, End = 2, Text = "一", Speaker = 1 },
            new Segment { MeetingId = id, Seq = 1, Start = 2, End = 4, Text = "二", Speaker = 2 },
        ], 4, 2);
        db.SaveNotes(id, new MeetingNotes { Title = "週會", Summary = [new("決定省錢")] }, "anthropic", "整理", NotesSource.Generated);
        controller.GeneratePeopleNotes(id);
        Assert.Equal(["整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API"], errors);
        Assert.Null(db.LatestJob(id));
        settings.Set(AppSettings.ProviderKey, "anthropic");
        settings.HasKey = _ => false;
        controller.GeneratePeopleNotes(id);
        Assert.Equal(2, errors.Count);
        Assert.Null(db.LatestJob(id));
        settings.HasKey = _ => true;
        controller.GeneratePeopleNotes(id);
        var job = db.LatestJob(id)!;
        Assert.Equal((JobKind.Summarize, JobStatus.Queued, """{"draft":false,"people":true}"""), (job.Kind, job.Status, job.Payload));
        Assert.Equal(2, errors.Count);
        Assert.Equal("""{"draft":true}""", JobRunner.Encode(new SummarizePayload(true)));
        Assert.Equal("""{"draft":false}""", JobRunner.Encode(new SummarizePayload()));
    }

    /// <summary>wav 一律 60 秒，壓好的看設定</summary>
    sealed class Lengths(double m4a) : IAudioCompressor
    {
        public double? Seconds(string path) => !File.Exists(path) ? null : path.EndsWith(".m4a", StringComparison.Ordinal) ? m4a : 60;
        public Task Compress(string wavPath, string m4aPath, CancellationToken cancel) => throw new NotSupportedException();
    }

    /// <summary>
    /// 以前壓完沒刪掉的 wav，啟動時清（M§6.4）：長度對得上的才刪。還在用、對不上、編輯過、編輯或還原停在一半、有工作在排、認不出是哪一場的都留著；
    /// 永久刪除過的會議不留錄音
    /// </summary>
    [Fact]
    public void LeftoverOriginalsAreRemovedOnlyWhenSafe()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" });
        Directory.CreateDirectory(paths.EditsAudio);
        void Add(string name) => File.WriteAllText(Path.Combine(paths.Audio, name), "x");
        long Meeting(string? audio, params string[] others)
        {
            var id = db.InsertMeeting(new Meeting { SourceFilename = "a", Title = "週會" }, null).Id!.Value;
            db.SetAudioFile(id, audio is null ? "" : $"{id}.{audio}");
            foreach (var extension in new[] { "wav", audio }.OfType<string>().Distinct()) Add($"{id}.{extension}");
            foreach (var other in others) Add(string.Format(other, id));
            return id;
        }
        var (done, deleted) = (Meeting("m4a"), Meeting("m4a"));
        var (edited, missing, queued) = (Meeting("m4a"), Meeting("m4a"), Meeting("m4a"));
        // 錄音移到雲端了（本機只留最近的錄音；要聽時等著下載的也算）：雲端那份就是壓好的，這台的 wav 用不到。
        // 沒有錄音、又不是移走的（Meeting(null)：編輯停在一半、認不出原因）留著，那份可能是唯一的
        foreach (var state in new[] { AppDatabase.CloudAudioOffloaded, AppDatabase.CloudAudioPending })
            db.MarkCloudSynced(Meeting(null), "https://cloud.example.com it@example.com", state, 1, "sha", state);
        long[] kept = [Meeting("wav"), Meeting(null), Meeting(null, "{0}.wav.0.editing"), Meeting("m4a", "{0}.m4a.0.edited"), Meeting("m4a", "{0}.wav.0.split"),
                       Meeting("m4a", "{0}.wav.editing"), Meeting("m4a", "{0}.m4a.editing"), Meeting("m4a", "edits/{0}.wav"), Meeting("m4a", "edits/{0}.m4a"), edited, missing, queued];
        db.Write(d => d.Execute("INSERT INTO meeting_edits (meeting_id, snapshot, audio_file, created_at, edited_at) VALUES (?, '{}', '', '2026-12-24T00:00:00Z', '2026-12-24T00:00:00Z')", edited));
        File.Delete(Path.Combine(paths.Audio, $"{missing}.m4a"));
        db.Enqueue(queued, JobKind.Transcribe);
        db.DeleteMeeting(deleted);
        string[] unknown = ["9999.wav", "備份.wav", $"0{done}.wav"];
        foreach (var name in unknown) Add(name);
        List<string> Left() => Directory.GetFiles(paths.Audio, "*.wav").Select(f => Path.GetFileName(f)).Order().ToList();
        var always = kept.Select(id => $"{id}.wav").Concat(unknown).ToList();

        // 長度對不上：只有永久刪除過的清掉
        Controller(settings, out _, compressor: new Lengths(30)).RemoveLeftoverOriginals();
        Assert.Equal(always.Append($"{done}.wav").Order().ToList(), Left());
        Controller(settings, out _, compressor: new Lengths(60)).RemoveLeftoverOriginals();
        Assert.Equal(always.Order().ToList(), Left());
        Assert.True(File.Exists(Path.Combine(paths.Audio, $"{done}.m4a")));
    }

    /// <summary>草稿紀錄排在轉錄後面（M§21.3）：會議的狀態照轉錄的，草稿好了、失敗、取消都不會蓋住轉錄排隊中、失敗、取消；之後的正式整理照舊（同 Mac）</summary>
    [Fact]
    public void StatusSkipsTheDraft()
    {
        foreach (var status in new[] { JobStatus.Queued, JobStatus.Failed, JobStatus.Cancelled, JobStatus.Done })
            foreach (var draftStatus in new[] { JobStatus.Queued, JobStatus.Done, JobStatus.Failed, JobStatus.Cancelled })
            {
                var id = db.InsertMeeting(new Meeting { SourceFilename = "a" }, null).Id!.Value;
                long Add(JobKind kind, string? payload, JobStatus done)
                {
                    var job = db.Enqueue(id, kind, payload).Id!.Value;
                    if (done != JobStatus.Queued) db.Finish(job, done, done == JobStatus.Failed ? "沒有網路" : null);
                    return job;
                }
                long? Latest()
                {
                    var row = db.MeetingRows().Single(r => r.Id == id);
                    Assert.Equal(row.LatestJob?.Id, db.LatestJob(id)?.Id);
                    return row.LatestJob?.Id;
                }
                var transcribe = Add(JobKind.Transcribe, null, status);
                var draft = Add(JobKind.Summarize, JobRunner.Encode(new SummarizePayload(true)), draftStatus);
                // 轉錄好了照舊算：整理工具出問題、正式整理沒排時，草稿失敗的原因還要看得到
                Assert.Equal(status == JobStatus.Done ? draft : transcribe, Latest());
                foreach (var payload in new[] { null, JobRunner.Encode(new SummarizePayload(People: true)) })
                {
                    var summary = Add(JobKind.Summarize, payload, JobStatus.Done);
                    Assert.Equal(summary, Latest());
                }
            }
    }

    /// <summary>
    /// 轉錄失敗、先看到草稿（M§21.3）：整理工具讀的是正式逐字稿，回答、再找、每個人的重點、重新整理都先說要完成轉錄，不排（會把「轉錄失敗」蓋掉）；
    /// 只有確認、略過的照常。轉錄好了：草稿失敗的「重試」排正式整理
    /// </summary>
    [Fact]
    public void DraftWaitsForTheTranscript()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "anthropic" });
        settings.HasKey = _ => true;
        var controller = Controller(settings, out _);
        var notices = new List<string>();
        controller.Notice += notices.Add;
        var id = db.InsertMeeting(new Meeting { SourceFilename = "a", UserNotes = "記得問預算" }, null).Id!.Value;
        var transcribe = db.Enqueue(id, JobKind.Transcribe).Id!.Value;
        var draft = db.Enqueue(id, JobKind.Summarize, JobRunner.Encode(new SummarizePayload(true))).Id!.Value;
        MeetingDetail Detail() => MeetingDetail.Load(db, id)!;
        Assert.True(controller.NotesLocked(Detail()));   // 還沒有草稿
        db.SaveNotes(id, new MeetingNotes { Title = "週會", Summary = [new("決定省錢")], ReviewItems = [new("00:01", "省多少？"), new("00:02", "誰負責？")] },
            "anthropic", "整理", NotesSource.Draft);
        db.Finish(draft, JobStatus.Done);
        // 轉錄還在排隊：草稿可以改；開始轉就鎖住
        Assert.IsType<MeetingStatus.Queued>(controller.Status(Detail()));
        Assert.False(controller.NotesLocked(Detail()));
        // 改了可以復原上一版；開始轉就不行
        string Summary() => db.Meeting(id)!.DecodedNotes!.Summary.Single().Text;
        db.SaveNotes(id, db.Meeting(id)!.DecodedNotes! with { Summary = [new("決定省一成")] }, null, "手動編輯", NotesSource.Edit);
        controller.UndoNotes(id);
        Assert.Equal(("決定省錢", 2), (Summary(), db.Meeting(id)!.NotesDraft));   // 還沒有正式逐字稿，復原了還是草稿
        db.SaveNotes(id, db.Meeting(id)!.DecodedNotes! with { Summary = [new("決定省兩成")] }, null, "手動編輯", NotesSource.Edit);
        Assert.Equal(transcribe, db.ClaimNext(JobLane.Transcribe)!.Id);
        Assert.True(controller.NotesLocked(Detail()));
        controller.UndoNotes(id);
        Assert.Equal("決定省兩成", Summary());
        Assert.Equal(["這場會議還在處理中，完成後再試一次"], notices);
        notices.Clear();

        db.Finish(transcribe, JobStatus.Failed, "沒有網路");
        var answers = new Dictionary<int, string> { [0] = "一成" };
        Assert.False(controller.SubmitReview(id, answers, new HashSet<int>()));
        controller.FindMoreReview(id);
        controller.GeneratePeopleNotes(id);
        controller.Resummarize(id);
        Assert.Equal(Enumerable.Repeat("還沒有逐字稿，請先完成轉錄", 4), notices);
        Assert.Equal(transcribe, db.LatestJob(id)!.Id);
        Assert.Equal(new MeetingStatus.Failed(JobKind.Transcribe, "沒有網路"), controller.Status(Detail()));
        Assert.True(controller.SubmitReview(id, new Dictionary<int, string>(), new HashSet<int> { 1 }));
        Assert.Equal(["省多少？"], db.Meeting(id)!.DecodedNotes!.ReviewItems.Select(i => i.Question));
        // 換回最早的那一版也還是草稿；有正式逐字稿之後就不算了
        controller.UseNotesVersion(id, db.NotesHistory(id)[^1].VersionId!.Value);
        Assert.Equal(("決定省錢", 2), (Summary(), db.Meeting(id)!.NotesDraft));
        db.SaveTranscript(id, [new Segment { MeetingId = id, Seq = 0, Start = 0, End = 2, Text = "一", Speaker = 1 }], 2, 1);
        controller.UndoNotes(id);
        Assert.Equal(("決定省兩成", 0), (Summary(), db.Meeting(id)!.NotesDraft));

        // 轉錄好了、草稿因為整理工具失敗、正式整理沒排
        var other = db.InsertMeeting(new Meeting { SourceFilename = "b" }, null).Id!.Value;
        db.Finish(db.Enqueue(other, JobKind.Transcribe).Id!.Value, JobStatus.Done);
        db.SaveTranscript(other, [new Segment { MeetingId = other, Seq = 0, Start = 0, End = 2, Text = "一", Speaker = 1 }], 2, 1);
        db.Finish(db.Enqueue(other, JobKind.Summarize, JobRunner.Encode(new SummarizePayload(true))).Id!.Value, JobStatus.Failed, "登入已過期");
        Assert.Equal(new MeetingStatus.Failed(JobKind.Summarize, "登入已過期"), controller.Status(MeetingDetail.Load(db, other)!));
        controller.Retry(other);
        var job = db.LatestJob(other)!;
        Assert.Equal((JobKind.Summarize, JobStatus.Queued, null), (job.Kind, job.Status, job.Payload));
        Assert.True(controller.NotesLocked(MeetingDetail.Load(db, other)!));
    }

    /// <summary>
    /// 「再找不確定的地方」（R114、M§88）：排 summarize，payload 多 review；沒有紀錄、沒設整理工具時不排、說原因；
    /// 送出待確認後記進 ReviewFinished，排了之後拿掉
    /// </summary>
    [Fact]
    public void FindMoreReviewQueuesReviewOnlySummarize()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" });
        var controller = Controller(settings, out _);
        var errors = new List<string>();
        var notices = new List<string>();
        controller.Error += errors.Add;
        controller.Notice += notices.Add;
        var id = db.InsertMeeting(new Meeting { SourceFilename = "a" }, null).Id!.Value;
        db.SaveTranscript(id, [new Segment { MeetingId = id, Seq = 0, Start = 0, End = 2, Text = "一", Speaker = 1 }], 2, 1);
        controller.FindMoreReview(id);
        Assert.Equal(["還沒有會議紀錄，整理完才能再找不確定的地方"], notices);
        db.SaveNotes(id, new MeetingNotes { Title = "週會", Summary = [new("決定省錢")], ReviewItems = [new("00:01", "省多少？")] },
            "anthropic", "整理", NotesSource.Generated);
        controller.FindMoreReview(id);
        Assert.Equal(["整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API"], errors);
        Assert.Null(db.LatestJob(id));
        Assert.True(controller.SubmitReview(id, new Dictionary<int, string>(), new HashSet<int> { 0 }));
        Assert.Contains(id, controller.ReviewFinished);
        settings.Set(AppSettings.ProviderKey, "anthropic");
        settings.HasKey = _ => true;
        controller.FindMoreReview(id);
        var job = db.LatestJob(id)!;
        Assert.Equal((JobKind.Summarize, JobStatus.Queued, """{"draft":false,"review":true}"""), (job.Kind, job.Status, job.Payload));
        Assert.DoesNotContain(id, controller.ReviewFinished);
    }

    /// <summary>
    /// 待確認只有確認、略過時的提示（GitHub #52、M§31.3）：「不是」沒填正確答案跟略過一樣移除、不排修正，
    /// 但提示不說「不用修改」（code review 2026-12-08）
    /// </summary>
    [Fact]
    public void ReviewNoWithoutCorrectionIsHonest()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" });
        var controller = Controller(settings, out _);
        var notices = new List<string>();
        controller.Notice += notices.Add;
        var id = db.InsertMeeting(new Meeting { SourceFilename = "a" }, null).Id!.Value;
        db.SaveTranscript(id, [new Segment { MeetingId = id, Seq = 0, Start = 0, End = 2, Text = "一", Speaker = 1 }], 2, 1);
        db.SaveNotes(id, new MeetingNotes { Title = "週會", Summary = [new("決定省錢")], ReviewItems = [new("00:01", "省一成？"), new("00:01", "負責人是小王？")] },
            "anthropic", "整理", NotesSource.Generated);
        Assert.True(controller.SubmitReview(id, new Dictionary<int, string> { [0] = "是", [1] = "不是" }, new HashSet<int>()));
        Assert.Equal(["已處理 2 題；回答「不是」的 1 題沒有填正確答案，會議紀錄沒有修改"], notices);
        Assert.Empty(db.Meeting(id)!.DecodedNotes!.ReviewItems);
        Assert.Null(db.LatestJob(id));
    }

    /// <summary>
    /// 修正中的題目（R41.3、M§31.2；GitHub #32）：送去依回答修正的題目在工作排隊、進行中時不列、不標、不算題數，
    /// 畫面上的題號跳過它；工作失敗後再出現
    /// </summary>
    [Fact]
    public void RevisingReviewItemsHiddenUntilJobEnds()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "anthropic" });
        settings.HasKey = _ => true;
        var controller = Controller(settings, out _);
        var id = db.InsertMeeting(new Meeting { SourceFilename = "a" }, null).Id!.Value;
        db.SaveTranscript(id, [new Segment { MeetingId = id, Seq = 0, Start = 0, End = 30, Text = "一", Speaker = 1 }], 30, 1);
        db.SaveNotes(id, new MeetingNotes
        {
            Title = "週會", Summary = [new("決定省錢", "00:01"), new("預算下週定", "00:20")],
            ReviewItems = [new("00:01", "省多少？"), new("00:20", "誰定預算？"), new("00:25", "哪一週？")],
        }, "anthropic", "整理", NotesSource.Generated);
        var before = MeetingDetail.Load(db, id)!;
        Assert.Empty(before.RevisingReviewItems);
        Assert.Equal(3, before.ReviewCount);
        Assert.Equal([0], before.ReviewLinks[NoteItemRef.Summary(0)]);

        Assert.True(controller.SubmitReview(id, new Dictionary<int, string> { [0] = "一成" }, new HashSet<int>()));
        var queued = MeetingDetail.Load(db, id)!;
        Assert.Equal(JobStatus.Queued, queued.LatestJob!.Status);
        Assert.Equal([0], queued.RevisingReviewItems);
        Assert.Equal(2, queued.ReviewCount);
        Assert.False(queued.ReviewLinks.ContainsKey(NoteItemRef.Summary(0)));
        Assert.Equal([1, 2], queued.ReviewLinks[NoteItemRef.Summary(1)]);
        Assert.Equal([1, 2], new[] { queued.ReviewNumber(1), queued.ReviewNumber(2) });

        var job = db.ClaimNext(JobLane.Llm)!;
        Assert.Equal(JobKind.Revise, job.Kind);
        Assert.Equal([0], MeetingDetail.Load(db, id)!.RevisingReviewItems);

        db.Finish(job.Id!.Value, JobStatus.Failed, "逾時");
        var failed = MeetingDetail.Load(db, id)!;
        Assert.Empty(failed.RevisingReviewItems);
        Assert.Equal(3, failed.ReviewCount);
        Assert.Equal(3, failed.ReviewNumber(2));
        Assert.Equal([0], failed.ReviewLinks[NoteItemRef.Summary(0)]);
    }

    /// <summary>
    /// 前一批還在依回答修正時又送出（M§31.2、GitHub #41）：不擋，排成第二個修正工作（原本擋下來只跳提示，回答沒送出），
    /// 兩批的題目都先不列；修正期間略過的題目從紀錄拿掉，修正存結果時也不會跑回來
    /// </summary>
    [Fact]
    public void AnswersWhileRevisingQueueAnotherRevision()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "anthropic" });
        settings.HasKey = _ => true;
        var controller = Controller(settings, out _);
        var notices = new List<string>();
        controller.Notice += notices.Add;
        var id = db.InsertMeeting(new Meeting { SourceFilename = "a" }, null).Id!.Value;
        db.SaveTranscript(id, [new Segment { MeetingId = id, Seq = 0, Start = 0, End = 30, Text = "一", Speaker = 1 }], 30, 1);
        db.SaveNotes(id, new MeetingNotes
        {
            Title = "週會", Summary = [new("決定省錢", "00:01")],
            ReviewItems = [new("00:01", "省多少？"), new("00:20", "誰定預算？"), new("00:25", "哪一週？")],
        }, "anthropic", "整理", NotesSource.Generated);
        var start = db.Meeting(id)!.DecodedNotes!;

        Assert.True(controller.SubmitReview(id, new Dictionary<int, string> { [0] = "一成" }, new HashSet<int>()));
        var first = db.ClaimNext(JobLane.Llm)!;
        Assert.Empty(notices);
        Assert.True(controller.SubmitReview(id, new Dictionary<int, string> { [1] = "老闆" }, new HashSet<int>()));
        Assert.Equal(["前面的回答還在修正，這次的回答排在後面接著改"], notices);
        var detail = MeetingDetail.Load(db, id)!;
        Assert.True(detail.IsRevising);
        Assert.Equal([0, 1], detail.RevisingReviewItems.Order());
        Assert.Equal(1, detail.ReviewCount);

        // 修正期間略過第三題：馬上從紀錄拿掉；第一批的結果（照開始時的紀錄，還有第三題）存的時候也拿掉
        Assert.True(controller.SubmitReview(id, new Dictionary<int, string>(), new HashSet<int> { 2 }));
        var current = db.Meeting(id)!.DecodedNotes!;
        Assert.Equal(["省多少？", "誰定預算？"], current.ReviewItems.Select(r => r.Question));
        var revised = new MeetingNotes { Title = "週會", ReviewItems = [new("00:20", "誰定預算？"), new("00:25", "哪 一週？"), new("00:28", "新的題目？")] };
        Assert.Equal(["誰定預算？", "新的題目？"], revised.WithoutReviewItemsResolvedBetween(start, current).ReviewItems.Select(r => r.Question));
        Assert.Same(revised, revised.WithoutReviewItemsResolvedBetween(start, start));

        // 第一批做完，第二批接著跑
        db.Finish(first.Id!.Value, JobStatus.Done, null);
        var second = db.ClaimNext(JobLane.Llm)!;
        Assert.Equal(JobKind.Revise, second.Kind);
        Assert.Equal(["誰定預算？"], JobRunner.Decode<RevisePayload>(second.Payload)!.Answers.Select(a => a.Question));
    }

    /// <summary>
    /// 「人物」的每一張（R92.2、M§66）：有重點的人才有；名字不分大小寫、去頭尾空白對說話者；說了幾秒、百分比只算正式逐字稿、
    /// 對不到說話者時沒有；負責人跟名字一樣或包含名字（不分大小寫）的待辦和原本的位置
    /// </summary>
    [Fact]
    public void PeopleCardsFollowSpeakersAndOwners()
    {
        var id = db.InsertMeeting(new Meeting { SourceFilename = "a" }, null).Id!.Value;
        db.SaveTranscript(id, [
            new Segment { MeetingId = id, Seq = 0, Start = 0, End = 30, Text = "一", Speaker = 1 },
            new Segment { MeetingId = id, Seq = 1, Start = 30, End = 40, Text = "二", Speaker = 2 },
            new Segment { MeetingId = id, Seq = 2, Start = 40, End = 100, Text = "三", Speaker = 1 },
            new Segment { MeetingId = id, Seq = 3, Start = 100, End = 130, Text = "四", Speaker = 3 },
            new Segment { MeetingId = id, Seq = 4, Start = 130, End = 140, Text = "沒有說話者" },
        ], 140, 3);
        db.RenameSpeaker(id, 1, "Amy");
        db.RenameSpeaker(id, 2, "王小明");
        db.SaveNotes(id, new MeetingNotes
        {
            Summary = [new("決定省錢")],
            People = [
                new("  amy ", [new("報告進度", "00:10")]),
                new("說話者 3", []),
                new("陳美玲", [new("提議延後")]),
                new("王小明", [new("回報快取", "00:35"), new("負責部署")]),
            ],
            ActionItems = [new("王小明", "寄信", "2026-11-20", "00:36"), new("AMY、王小明", "訂會議室", ""), new("", "沒人負責", "")],
        }, "anthropic", "整理", NotesSource.Generated);
        var detail = MeetingDetail.Load(db, id)!;
        Assert.Equal(new Dictionary<int, double> { [1] = 90, [2] = 10, [3] = 30 }, detail.SpokenSeconds());
        var cards = detail.PeopleCards(detail.Notes!);
        Assert.Equal([0, 2, 3], cards.Select(c => c.Index));
        Assert.Equal([1, null, 2], cards.Select(c => c.Speaker));
        // 90／130、沒對到、10／130
        Assert.Equal([90, null, 10], cards.Select(c => c.Seconds));
        Assert.Equal([69, null, 8], cards.Select(c => c.Percent));
        Assert.Equal([[1], [], [0, 1]], cards.Select(c => c.Owned.Select(o => o.Index).ToArray()));
        Assert.True(MeetingDetail.Owns("小明", "小明 "));
        Assert.False(MeetingDetail.Owns("小明", " "));
    }

    [Fact]
    public void SpeakerEditsAndRename()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" });
        var controller = Controller(settings, out _);
        var id = db.InsertMeeting(new Meeting { SourceFilename = "a" }, null).Id!.Value;
        db.SaveTranscript(id, [
            new Segment { MeetingId = id, Seq = 0, Start = 0, End = 2, Text = "一", Speaker = 1 },
            new Segment { MeetingId = id, Seq = 1, Start = 2, End = 4, Text = "二", Speaker = 2 },
            new Segment { MeetingId = id, Seq = 2, Start = 4, End = 6, Text = "三", Speaker = 2 },
        ], 6, 2);
        controller.RenameSpeaker(id, 1, "  小明  ");
        Assert.Equal("小明", db.Speakers(id).Single(s => s.Idx == 1).Name);
        controller.RenameSpeaker(id, 1, "");
        Assert.Equal("說話者 1", db.Speakers(id).Single(s => s.Idx == 1).Name);
        controller.MergeSpeaker(id, 2, 1);
        Assert.All(db.Segments(id), s => Assert.Equal(1, s.Speaker));
        controller.UndoSpeakerEdit(id);
        Assert.Equal([1, 2, 2], db.Segments(id).Select(s => s.Speaker ?? 0));
        var detail = MeetingDetail.Load(db, id)!;
        Assert.Equal(detail.Segments.Skip(1).Select(s => s.Id!.Value), detail.SpeakerRun(detail.Segments[2].Id!.Value));
        Assert.Equal(detail.Segments[1].Id, detail.SegmentId(2.5));
        controller.ReassignSegments(id, [detail.Segments[2].Id!.Value], null);
        Assert.Equal([1, 2, 3], db.Segments(id).Select(s => s.Speaker ?? 0));
    }

    /// <summary>拆成兩句的對話框開著時，那一句改過了、不在了：位置是照舊的字選的，不拆、說一聲</summary>
    [Fact]
    public void SplitStopsWhenTheSentenceHasChanged()
    {
        var controller = Controller(AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" }), out _);
        var id = db.InsertMeeting(new Meeting { SourceFilename = "a" }, null).Id!.Value;
        db.SaveTranscript(id, [new Segment { MeetingId = id, Seq = 0, Start = 0, End = 4, Text = "報價給了場地也訂了", Speaker = 1 }], 4, 1);
        var segment = db.Segments(id).Single();
        List<string> notices = [];
        controller.Notice += notices.Add;
        controller.SplitSegment(id, segment.Id!.Value, 4, null, seen: "報價寄了場地也訂了");
        controller.SplitSegment(id, segment.Id!.Value + 100, 4, null);
        Assert.Equal(["報價給了場地也訂了"], db.Segments(id).Select(s => s.Text));
        Assert.Equal(["這一句已經改過，沒有拆開", "這一句已經改過，沒有拆開"], notices);
        controller.SplitSegment(id, segment.Id!.Value, 4, null, seen: segment.Text);
        Assert.Equal(["報價給了", "場地也訂了"], db.Segments(id).Select(s => s.Text));
    }

    /// <summary>是非題的回答（R32、M§27）：依會議語言的文字，認得回來；認不出來的是 null</summary>
    [Fact]
    public void YesNoAnswerText()
    {
        Assert.Equal("是", new YesNoAnswer(true).Text(MeetingLanguage.Zh));
        Assert.Equal("不是，Lumio Cache", new YesNoAnswer(false, "Lumio Cache").Text(MeetingLanguage.Zh));
        Assert.Equal("No, Alice", new YesNoAnswer(false, "Alice").Text(MeetingLanguage.En));
        Assert.Equal("いいえ、森", new YesNoAnswer(false, "森").Text(MeetingLanguage.Ja));
        Assert.Equal("", new YesNoAnswer((bool?)null).Text(MeetingLanguage.En));
        Assert.Equal(new YesNoAnswer(false, "Lumio Cache"), YesNoAnswer.Parse("不是，Lumio Cache", MeetingLanguage.Zh));
        Assert.Equal(new YesNoAnswer(true), YesNoAnswer.Parse("はい", MeetingLanguage.Ja));
        Assert.Equal(new YesNoAnswer((bool?)null), YesNoAnswer.Parse("", MeetingLanguage.Zh));
        Assert.Null(YesNoAnswer.Parse("對", MeetingLanguage.Zh));
    }

    /// <summary>聲紋分兩段（R33、M§21.4）：很像而且跟第二像的人差得夠遠才帶入，其他夠像的存成建議；
    /// 待確認的說話者題目送出：是、不是加名字、不是沒填、略過；「是別人」的名單</summary>
    [Fact]
    public void VoiceprintQuestions()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" });
        var controller = Controller(settings, out _);
        static float[] V(params float[] v) => v;
        long Meeting(string name, params (int Idx, float[] Vector)[] voices)
        {
            var id = db.InsertMeeting(new Meeting { SourceFilename = name }, null).Id!.Value;
            db.SaveTranscript(id, voices.Select((v, i) => new Segment { MeetingId = id, Seq = i, Start = i, End = i + 1, Text = $"{i}", Speaker = v.Idx }).ToList(),
                voices.Length, voices.Length, voices.ToDictionary(v => v.Idx, v => new SpeakerVoice(v.Vector, 20, "mic")));
            return id;
        }
        // 兩個認識的人：甲 [1,0,0,0]、乙 [0.6,0.8,0,0]（兩人有點像，0.6）
        var first = Meeting("first", (1, V(1, 0, 0, 0)), (2, V(0.6f, 0.8f, 0, 0)));
        db.LearnVoiceprint(first, 1, "甲");
        db.LearnVoiceprint(first, 2, "乙");
        // 說話者 1 幾乎就是甲 → 帶入；說話者 2 跟乙 0.71（≥ 0.6、< 0.78）→ 建議；說話者 3 跟誰都不像 → 不動
        var second = Meeting("second", (1, V(1, 0.05f, 0, 0)), (2, V(0.6f, 0.8f, 1, 0)), (3, V(0, 0, 0, 1)));
        Assert.Equal(1, db.MatchVoiceprints(second));
        var speakers = db.Speakers(second).ToDictionary(s => s.Idx);
        Assert.Equal(("甲", "voiceprint"), (speakers[1].Name, speakers[1].NameSource));
        Assert.Equal(("說話者 2", "default", "乙", "聲音跟之前的乙很像"), (speakers[2].Name, speakers[2].NameSource, speakers[2].SuggestedName, speakers[2].SuggestionReason));
        Assert.Null(speakers[3].SuggestedName);
        // 很像甲（0.93）但也很像乙（0.85），差不到 0.15 → 問，不直接帶入
        var close = Meeting("close", (1, V(1, 0.4f, 0, 0)));
        Assert.Equal(0, db.MatchVoiceprints(close));
        Assert.Equal("甲", db.Speakers(close).Single().SuggestedName);
        // AI 猜的名字不蓋過聲紋的建議
        db.SaveSpeakerSuggestions(close, [new SpeakerNaming.Suggestion(1, "丙", "自我介紹", "00:01")]);
        Assert.Equal("甲", db.Speakers(close).Single().SuggestedName);
        // 「是別人」：不含目前的名字，由像到不像
        var candidates = MeetingDetail.Load(db, second)!.SpeakerCandidates;
        Assert.Equal(["乙"], candidates[1]);
        Assert.Equal(["乙", "甲"], candidates[2]);
        Assert.Equal(1, MeetingDetail.Load(db, second)!.ReviewCount);
        Assert.Equal(1, MeetingDetail.Load(db, close)!.ReviewCount);
        // 送出：是 → 帶入並記住聲音
        controller.AnswerSpeakerQuestions(second, new Dictionary<int, string> { [2] = "是" }, new HashSet<int>());
        var answered = db.Speakers(second).Single(s => s.Idx == 2);
        Assert.Equal(("乙", "suggestion", (string?)null), (answered.Name, answered.NameSource, answered.SuggestedName));
        Assert.Equal(2, db.PeopleSummaries().Single(p => p.Name == "乙").VoiceprintCount);
        Assert.Equal(1, db.MeetingRows().Single(r => r.Id == close).ReviewCount);
        Assert.Equal(0, db.MeetingRows().Single(r => r.Id == second).ReviewCount);
        // 不是加名字 → 改成那個名字；不是沒填、略過 → 清掉建議
        controller.AnswerSpeakerQuestions(close, new Dictionary<int, string> { [1] = "不是，丁" }, new HashSet<int>());
        Assert.Equal(("丁", "manual"), (db.Speakers(close).Single().Name, db.Speakers(close).Single().NameSource));
        // 回答「是」之後乙多了一份聲紋：同樣的聲音下次直接帶入，不用再問（越用越少問）
        var again = Meeting("again", (1, V(0.6f, 0.8f, 1, 0)));
        Assert.Equal(1, db.MatchVoiceprints(again));
        Assert.Equal("乙", db.Speakers(again).Single().Name);
        var third = Meeting("third", (1, V(0.6f, 0.8f, 0, 1)), (2, V(1, 0, 0, 1)));
        db.MatchVoiceprints(third);
        Assert.Equal(["乙", "甲"], db.Speakers(third).OrderBy(s => s.Idx).Select(s => s.SuggestedName));
        controller.AnswerSpeakerQuestions(third, new Dictionary<int, string> { [1] = "不是" }, new HashSet<int> { 2 });
        Assert.All(db.Speakers(third), s => Assert.Equal((null, "default"), (s.SuggestedName, s.NameSource)));
    }

    [Fact]
    public void SuggestedFilenamesAreSafeOnWindows()
    {
        var meeting = new Meeting { MeetingDate = "2026-10-21", Title = "A/B: 預算?" };
        Assert.Equal("2026-10-21 A／B： 預算？（逐字稿）.txt", AppController.SuggestedFilename(ExportItem.Transcript, "txt", meeting));
        Assert.Equal("2026-10-21 A／B： 預算？.md", AppController.SuggestedFilename(ExportItem.Notes, "md", meeting));
        Assert.Equal(["第 2 週", "第 10 週", "週會"], new[] { "第 10 週", "週會", "第 2 週" }.Order(NaturalComparer.Instance));
    }

    // MARK: 偵測會議

    sealed class FakeUsage : IMicrophoneUsage
    {
        public HashSet<string> Apps { get; } = [];
        public IReadOnlySet<string> AppsUsingMicrophone() => Apps;
    }

    [Fact]
    public void MeetingDetectorTiming()
    {
        var now = new DateTime(2026, 10, 21, 9, 0, 0, DateTimeKind.Utc);
        var usage = new FakeUsage();
        var settings = AppSettings.InMemory();
        var detector = new MeetingDetector(usage, settings, () => now);
        var recording = false;
        detector.IsRecording = () => recording;
        var prompts = new List<MeetingDetector.Prompt>();
        detector.Prompted += prompts.Add;
        void Advance(double seconds) { for (var t = 0.0; t < seconds; t += 2) { now = now.AddSeconds(2); detector.Tick(); } }

        usage.Apps.Add("C:#Program Files#Zoom#bin#Zoom.exe".Split('#')[^1].ToLowerInvariant());
        detector.Tick();
        Advance(4);
        Assert.Empty(prompts);
        Advance(2);
        var start = Assert.IsType<MeetingDetector.Prompt.Start>(Assert.Single(prompts));
        Assert.Equal("Zoom", start.App.Name);
        Advance(20);
        Assert.Single(prompts);            // 同一次通話只提醒一次

        // 開始錄音，會議結束（停 10 秒）提醒停止
        recording = true;
        Advance(4);
        usage.Apps.Clear();
        Advance(8);
        Assert.Single(prompts);
        Advance(4);
        Assert.IsType<MeetingDetector.Prompt.Stop>(prompts[^1]);
        recording = false;
        Advance(2);

        // 不要再提醒；封裝的 app 用套件家族名稱比對
        detector.Mute("msteams_8wekyb3d8bbwe");
        usage.Apps.Add("MSTeams_8wekyb3d8bbwe");
        Advance(10);
        Assert.Equal(2, prompts.Count);
        Assert.Equal(["msteams_8wekyb3d8bbwe"], AppSettings.InMemory().StringList("x").Concat(settings.StringList(MeetingDetector.MutedKey)));
        detector.Unmute("msteams_8wekyb3d8bbwe");
        Assert.Empty(settings.StringList(MeetingDetector.MutedKey));
        Assert.Equal("Chrome（可能是 Google Meet）", MeetingDetector.DisplayName("chrome.exe"));
        Assert.Equal("thebrowsercompany.arc", MeetingDetector.Known("TheBrowserCompany.Arc_ttt1ap7aakyb4"));
        Assert.Null(MeetingDetector.Known("notepad.exe"));
    }

    // MARK: 更新

    sealed class FakeUpdates(string version, Dictionary<string, string> files, byte[] manifest, string signature, int[]? progressSteps = null, Task? gate = null) : IUpdatePlatform
    {
        public int Downloads { get; private set; }
        public string CurrentVersion => "3.6.0";
        public string Arch => "x64";
        public bool Applied { get; private set; }
        public bool AppliedOnExit { get; private set; }
        public bool Deleted { get; private set; }
        public bool IsMetered { get; set; }
        public bool IsOffline
        {
            get { if (!offline) OnlineReads++; return offline; }
            set { offline = value; if (value) OnlineReads = 0; }
        }
        bool offline;
        /// <summary>上次沒有網路之後，被問了幾次「有沒有網路」而回答「有」（背景下載在網路剛回來時要多看一輪，R169.11）</summary>
        public int OnlineReads { get; private set; }
        /// <summary>開始下載的那一刻的 OnlineReads</summary>
        public int OnlineReadsAtDownload { get; private set; }
        /// <summary>檢查了幾次（沒有網路時不該檢查）</summary>
        public int Checks { get; private set; }
        /// <summary>下載時丟的例外（例如連線中斷的 IOException）；丟之前先叫 OnProgress</summary>
        public Exception? DownloadError { get; set; }
        /// <summary>每次回報進度時（測試在這裡開始錄音）</summary>
        public Action? OnProgress { get; set; }
        /// <summary>檢查時找到的版本（測試中途換成更新的）</summary>
        public string Found { get; set; } = version;
        /// <summary>每次檢查依序等一個（模擬兩個檢查同時在等網路）</summary>
        public Queue<Task> CheckGates { get; } = new();
        /// <summary>檢查時丟的例外（例如 HttpClient 逾時的 TaskCanceledException）</summary>
        public Exception? CheckError { get; set; }
        public async Task<(string Version, string? Notes)?> Check(CancellationToken cancel)
        {
            Checks++;
            if (CheckGates.TryDequeue(out var gate)) await gate;
            if (CheckError is { } error) throw error;
            return (Found, "說明");
        }
        public async Task<IReadOnlyDictionary<string, string>> Download(string v, Action<int> progress, CancellationToken cancel)
        {
            Downloads++;
            OnlineReadsAtDownload = OnlineReads;
            if (DownloadError is { } failure) { OnProgress?.Invoke(); throw failure; }
            Present.Add(v);
            foreach (var p in progressSteps ?? []) { OnProgress?.Invoke(); progress(p); }
            if (gate is not null) await gate.WaitAsync(cancel);
            cancel.ThrowIfCancellationRequested();
            return files;
        }
        public Task<(byte[] Manifest, string Signature)> FetchManifest(string v, CancellationToken cancel) => Task.FromResult((manifest, signature));
        public void DeleteDownloads(string v) { Deleted = true; Present.Remove(v); }
        /// <summary>還在的更新檔（下載過、沒刪掉的版本）；測試可以拿掉，當成 Velopack 清掉了</summary>
        public HashSet<string> Present { get; } = [];
        public bool HasDownloaded(string v) => Present.Contains(v);
        public void ApplyAndRestart(string v) => Applied = true;
        public void ApplyOnExit(string v) => AppliedOnExit = true;
    }

    [Fact]
    public async Task UpdatesAreVerifiedBeforeApplying()
    {
        var (privateKey, publicKey) = UpdateSignature.Generate();
        var (otherPrivate, _) = UpdateSignature.Generate();
        var package = Path.Combine(home.Path, "ShiyinApp-3.6.1-full.nupkg");
        File.WriteAllBytes(package, Encoding.UTF8.GetBytes("package"));
        var files = new Dictionary<string, string> { ["ShiyinApp-3.6.1-full.nupkg"] = package };
        UpdateManifest Manifest(string version = "3.6.1", string arch = "x64", string? sha = null) =>
            new(version, arch, [new("ShiyinApp-3.6.1-full.nupkg", 7, sha ?? await_sha(package))]);
        static string await_sha(string p) => ModelStore.Sha256(p).GetAwaiter().GetResult();
        // 套用前先存畫面上還沒存的字；沒有要套用就不用
        var saved = 0;
        async Task<(bool Applied, string? Reason)> Run(UpdateManifest m, string key, string version = "3.6.1", bool busy = false)
        {
            var bytes = Encoding.UTF8.GetBytes(m.Json());
            var platform = new FakeUpdates(version, files, bytes, UpdateSignature.Sign(bytes, key));
            var updater = new Updater(platform, publicKey, AppSettings.InMemory(), () => busy)
            {
                BeforeRestart = () => { Assert.False(platform.Applied); saved++; return Task.CompletedTask; },
            };
            var reason = await updater.Install(version);
            Assert.Equal(reason is not null, platform.Deleted);
            return (platform.Applied, reason);
        }
        Assert.Equal((true, null), await Run(Manifest(), privateKey));
        Assert.Contains("更新金鑰不符", (await Run(Manifest(), otherPrivate)).Reason);
        Assert.Contains("SHA-256", (await Run(Manifest(sha: new string('a', 64)), privateKey)).Reason);
        Assert.Contains("版本", (await Run(Manifest(version: "3.6.2"), privateKey)).Reason);
        Assert.Contains("格式", (await Run(Manifest(arch: "arm64"), privateKey)).Reason);
        Assert.Contains("版本", (await Run(Manifest(version: "3.6.0"), privateKey, version: "3.6.0")).Reason);
        Assert.Contains("進行中", (await Run(Manifest(), privateKey, busy: true)).Reason);
        Assert.Equal(1, saved);
        Assert.True(Updater.IsNewer("3.6.10", "3.6.9"));
        Assert.False(Updater.IsNewer("3.6", "3.6.0"));
        Assert.Null(UpdateManifest.Parse(Encoding.UTF8.GetBytes("""{"version":"1","arch":"x64","files":[{"name":"../x","size":1,"sha256":"a"}]}""")));
    }

    [Fact]
    public async Task UpdateDownloadReportsEachPercentOnce()
    {
        // Velopack 的回呼同一個百分比會來好幾次：變了才通知（R10.6、design-windows §14.2）
        var platform = new FakeUpdates("3.6.1", [], [], "", [0, 0, 10, 10, 10, 45, 100, 100]);
        var updater = new Updater(platform, UpdateSignature.Generate().Public, AppSettings.InMemory(), () => false);
        var seen = new List<string>();
        updater.Changed += () => seen.Add(updater.Current is Updater.State.Downloading ? updater.Current.Label : updater.Current.GetType().Name);
        await updater.Install("3.6.1");
        Assert.Equal(["正在下載更新 0%…", "正在下載更新 10%…", "正在下載更新 45%…", "正在下載更新 100%…", "Installing", "Failed"], seen);

        // 下載中再按一次（設定頁和主視窗的詢問各按一次）不會再下載一次
        var gate = new TaskCompletionSource();
        var slow = new FakeUpdates("3.6.1", [], [], "", [5], gate.Task);
        var second = new Updater(slow, UpdateSignature.Generate().Public, AppSettings.InMemory(), () => false);
        var first = second.Install("3.6.1");
        Assert.Null(await second.Install("3.6.1"));
        gate.SetResult();
        await first;
        Assert.Equal(1, slow.Downloads);
    }

    /// <summary>檢查、下載都失敗的平台（更新的統計用）；取消時丟 OperationCanceledException，下載丟 DownloadError</summary>
    sealed class BrokenUpdates : IUpdatePlatform
    {
        public Exception DownloadError = new IOException("disk full");
        public string CurrentVersion => "3.6.0";
        public string Arch => "x64";
        public Task<(string Version, string? Notes)?> Check(CancellationToken cancel) => throw new HttpRequestException("offline");
        public Task<IReadOnlyDictionary<string, string>> Download(string v, Action<int> progress, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            throw DownloadError;
        }
        public Task<(byte[] Manifest, string Signature)> FetchManifest(string v, CancellationToken cancel) => throw new NotSupportedException();
        public void DeleteDownloads(string v) { }
        public void ApplyAndRestart(string v) { }
    }

    /// <summary>
    /// 更新的匿名統計（R149、M§125.2）：檢查失敗、開始下載、更新失敗各記一次，失敗再記原因（R149.4）；取消的不算失敗；錄音中被擋下算失敗。
    /// HttpClient 逾時（沒有人取消的 OperationCanceledException）算下載失敗；Velopack 自己的例外算其他，狀態不會停在下載中
    /// </summary>
    [Fact]
    public async Task UpdaterReportsUsageEvents()
    {
        var events = new List<string>();
        var busy = false;
        var platform = new BrokenUpdates();
        var updater = new Updater(platform, UpdateSignature.Generate().Public, AppSettings.InMemory(), () => busy, events.Add);
        await updater.Check(userInitiated: false);
        Assert.Equal(["checkFailed"], events);
        events.Clear();
        Assert.Equal("disk full", await updater.Install("3.6.1"));
        Assert.Equal(["started", "failed", "failedDownload"], events);
        events.Clear();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Equal("已取消更新，舊版沒有改動", await updater.Install("3.6.1", cancel.Token));
        Assert.Equal(["started"], events);
        events.Clear();
        platform.DownloadError = new TaskCanceledException("timeout");
        Assert.Equal("timeout", await updater.Install("3.6.1"));
        Assert.Equal(["started", "failed", "failedDownload"], events);
        events.Clear();
        platform.DownloadError = new InvalidOperationException("velopack");
        Assert.Equal("velopack", await updater.Install("3.6.1"));
        Assert.Equal(["started", "failed", "failedOther"], events);
        Assert.IsType<Updater.State.Failed>(updater.Current);
        events.Clear();
        busy = true;
        Assert.Contains("進行中", await updater.Install("3.6.1"));
        Assert.Equal(["started", "failed", "failedBusy"], events);
    }

    /// <summary>
    /// 沒有網路時自動檢查、背景下載不開始；斷線造成的失敗不記進統計，照樣約一小時後再試（R169.11，同 Mac）。
    /// 手動檢查、使用者按的下載照樣試、照樣記；有網路還是連不到、驗證不過的照樣記
    /// </summary>
    [Fact]
    public async Task OfflineIsNotAnUpdateFailure()
    {
        var events = new List<string>();
        var recording = false;
        var platform = SignedUpdates(out var publicKey);
        var settings = AppSettings.InMemory();
        var ready = 0;
        Updater Make()
        {
            var made = new Updater(platform, publicKey, settings, () => false, events.Add, () => recording) { Poll = TimeSpan.FromMilliseconds(20) };
            made.ReadyToRestart += (_, _) => ready++;
            return made;
        }
        var updater = Make();

        // 自動檢查：沒有網路就不檢查，什麼都不記、上次檢查的時間也不動
        platform.IsOffline = true;
        Assert.False(await updater.CheckAutomatically());
        Assert.Equal(0, platform.Checks);
        Assert.Empty(events);
        Assert.Null(settings.Double("updateLastChecked"));

        // 檢查到一半斷線：不記檢查失敗；手動檢查照樣記
        platform.CheckError = new HttpRequestException("offline");
        await updater.Check(userInitiated: false);
        Assert.Empty(events);
        Assert.IsType<Updater.State.Failed>(updater.Current);
        await updater.Check(userInitiated: true);
        Assert.Equal(["checkFailed"], events);
        // 網路剛回來的那一次先不檢查（DNS 可能還沒好），下一次才檢查；有網路還是連不到：照樣記
        events.Clear();
        platform.IsOffline = false;
        Assert.False(await updater.CheckAutomatically());
        Assert.Equal(2, platform.Checks);
        Assert.Empty(events);
        Assert.True(await updater.CheckAutomatically());
        Assert.Equal(["checkFailed"], events);
        Assert.Equal(3, platform.Checks);

        // 背景下載：等錄音的期間斷線，錄完不開始下載；網路回來才下載
        events.Clear();
        platform.CheckError = null;
        recording = true;
        await updater.Check(userInitiated: false);
        platform.IsOffline = true;
        recording = false;
        await Task.Delay(120);
        Assert.Equal(0, platform.Downloads);
        Assert.Empty(events);
        Assert.IsType<Updater.State.Available>(updater.Current);
        platform.IsOffline = false;
        await updater.Staging!;
        Assert.Equal("3.6.1", updater.StagedVersion);
        Assert.Equal(1, platform.Downloads);
        // 網路剛回來的那一輪不下載，多看一輪還有網路才開始（看了兩次）
        Assert.Equal(2, platform.OnlineReadsAtDownload);
        // 下載好會問一次「準備好了」（在執行緒池上）：等它問完再比，後面清掉時才不會晚到一筆
        await Until(() => ready == 1);
        Assert.Equal(["started", "prompted"], events);

        // 背景下載到一半斷線：不記失敗，約一小時後再試
        events.Clear();
        platform.Present.Clear();
        settings = AppSettings.InMemory();
        updater = Make();
        platform.DownloadError = new IOException("connection reset", new System.Net.Sockets.SocketException());
        platform.OnProgress = () => platform.IsOffline = true;
        await updater.Check(userInitiated: false);
        await updater.Staging!;
        Assert.Equal(["started"], events);
        Assert.IsType<Updater.State.Failed>(updater.Current);
        var sinceChecked = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - settings.Double("updateLastChecked")!.Value;
        Assert.InRange(sinceChecked, 23 * 3600 - 5, 23 * 3600 + 5);

        // 使用者按的下載失敗：沒有網路也照樣記
        events.Clear();
        Assert.Equal("connection reset", await updater.Install("3.6.1"));
        Assert.Equal(["started", "failed", "failedDownload"], events);

        // 有網路、背景下載失敗：照樣記
        events.Clear();
        platform.OnProgress = null;
        platform.IsOffline = false;
        await updater.Check(userInitiated: false);
        await updater.Staging!;
        Assert.Equal(["started", "failed", "failedDownload"], events);

        // 每小時的迴圈：沒有網路時一直不檢查（每隔一小段再看），網路回來就自己檢查
        var looped = SignedUpdates(out var loopKey);
        looped.Found = "3.6.0";
        looped.IsOffline = true;
        var loop = new Updater(looped, loopKey, AppSettings.InMemory(), () => false)
            { FirstCheckDelay = TimeSpan.Zero, OfflinePoll = TimeSpan.FromMilliseconds(20) };
        using var stop = new CancellationTokenSource();
        var running = loop.RunAutomaticChecks(stop.Token);
        await Task.Delay(150);
        Assert.Equal(0, looped.Checks);
        looped.IsOffline = false;
        await Until(() => looped.Checks == 1);
        // 檢查過了（沒有新版）：迴圈回到一小時看一次，不會一直檢查
        await Task.Delay(100);
        Assert.Equal(1, looped.Checks);
        Assert.IsType<Updater.State.UpToDate>(loop.Current);
        stop.Cancel();
        await running;

        // 只算連線類的：驗證不過、Velopack 自己的例外，就算剛好沒有網路也照樣算
        Assert.True(Updater.IsNetworkPause(new HttpRequestException("x"), userInitiated: false, offline: true));
        Assert.True(Updater.IsNetworkPause(new TaskCanceledException("timeout"), userInitiated: false, offline: true));
        Assert.False(Updater.IsNetworkPause(new HttpRequestException("x"), userInitiated: false, offline: false));
        Assert.False(Updater.IsNetworkPause(new HttpRequestException("x"), userInitiated: true, offline: true));
        Assert.True(Updater.IsNetworkPause(new HttpIOException(HttpRequestError.ResponseEnded), userInitiated: false, offline: true));
        // 磁碟滿了、讀不到下載好的檔案也是 IOException：不是連線的問題
        Assert.False(Updater.IsNetworkPause(new IOException("disk full"), userInitiated: false, offline: true));
        Assert.False(Updater.IsNetworkPause(new InvalidOperationException("velopack"), userInitiated: false, offline: true));
        Assert.False(Updater.IsNetworkPause(new UpdateException("sha", UpdateFailure.Download), userInitiated: false, offline: true));
        Assert.False(Updater.IsNetworkPause(new UpdateException("sig", UpdateFailure.Signature), userInitiated: false, offline: true));
    }

    /// <summary>找到新版怎麼做（R169、M§142.1）：同 Mac 的 UpdaterTests.testNewVersionAction（Windows 沒有「不能寫入」）</summary>
    [Fact]
    public void NewVersionActions()
    {
        Updater.NewVersionAction Decide(string? staged = null, bool user = false, bool recording = false, bool metered = false) =>
            Updater.Decide("9.1.0", staged, user, recording, metered);
        Assert.Equal(Updater.NewVersionAction.Stage, Decide());
        Assert.Equal(Updater.NewVersionAction.Stage, Decide(user: true));
        Assert.Equal(Updater.NewVersionAction.Nothing, Decide(staged: "9.1.0"));
        Assert.Equal(Updater.NewVersionAction.OfferAgain, Decide(staged: "9.1.0", user: true));
        Assert.Equal(Updater.NewVersionAction.Stage, Decide(staged: "9.0.0"));
        Assert.Equal(Updater.NewVersionAction.Ask, Decide(metered: true));
        Assert.Equal(Updater.NewVersionAction.Ask, Decide(user: true, metered: true));
        Assert.Equal(Updater.NewVersionAction.WaitThenStage, Decide(recording: true));
        // 錄音中的自動檢查遇到計量付費連線也等錄完才問，不在會議中跳出來
        Assert.Equal(Updater.NewVersionAction.WaitThenStage, Decide(recording: true, metered: true));
        Assert.Equal(Updater.NewVersionAction.Ask, Decide(user: true, recording: true));
        Assert.Equal(Updater.NewVersionAction.Ask, Decide(user: true, recording: true, metered: true));
    }

    /// <summary>驗證過的更新檔：說明、簽章都對的假平台</summary>
    FakeUpdates SignedUpdates(out string publicKey, int[]? progress = null, Task? gate = null)
    {
        var (privateKey, pub) = UpdateSignature.Generate();
        publicKey = pub;
        var package = Path.Combine(home.Path, "ShiyinApp-3.6.1-full.nupkg");
        File.WriteAllBytes(package, Encoding.UTF8.GetBytes("package"));
        var manifest = new UpdateManifest("3.6.1", "x64", [new("ShiyinApp-3.6.1-full.nupkg", 7, ModelStore.Sha256(package).GetAwaiter().GetResult())]);
        var bytes = Encoding.UTF8.GetBytes(manifest.Json());
        return new FakeUpdates("3.6.1", new() { ["ShiyinApp-3.6.1-full.nupkg"] = package }, bytes, UpdateSignature.Sign(bytes, privateKey), progress, gate);
    }

    /// <summary>
    /// 背景下載好、結束時套用（R169.1～R169.3）：自動檢查不先問、下載驗證好才問一次（「準備好了」），不重開；
    /// 結束時交給 Velopack 套用；再自動檢查不再下載、不再問，手動檢查再問一次
    /// </summary>
    [Fact]
    public async Task BackgroundUpdateIsReadyThenAppliedOnExit()
    {
        var platform = SignedUpdates(out var publicKey);
        var events = new List<string>();
        var updater = new Updater(platform, publicKey, AppSettings.InMemory(), () => false, events.Add, () => false) { Poll = TimeSpan.FromMilliseconds(20) };
        var asked = new List<string>();
        var ready = new List<string>();
        updater.AskToInstall += (v, _) => asked.Add(v);
        updater.ReadyToRestart += (v, n) => ready.Add($"{v} {n}");
        await updater.Check(userInitiated: false);
        Assert.False(updater.DownloadInForeground);
        await updater.Staging!;
        await Until(() => ready.Count == 1);
        Assert.Equal(new Updater.State.Ready("3.6.1", "說明"), updater.Current);
        Assert.Equal("3.6.1 已經下載好，結束拾音時會自動更新", updater.Current.Label);
        Assert.Equal(["3.6.1 說明"], ready);
        Assert.Empty(asked);
        Assert.False(platform.Applied);
        Assert.Equal(["started", "prompted"], events);

        await updater.Check(userInitiated: false);
        Assert.Equal(1, platform.Downloads);
        await Task.Delay(100);
        Assert.Single(ready);
        await updater.Check(userInitiated: true);
        await Until(() => ready.Count == 2);
        Assert.Equal(1, platform.Downloads);

        updater.ApplyOnExit();
        Assert.True(platform.AppliedOnExit);
        Assert.False(platform.Applied);
    }

    /// <summary>計量付費連線（R169.4）：照 R10.6 先問、不下載</summary>
    [Fact]
    public async Task MeteredNetworkAsksFirst()
    {
        var platform = SignedUpdates(out var publicKey);
        platform.IsMetered = true;
        var updater = new Updater(platform, publicKey, AppSettings.InMemory(), () => false);
        var asked = new List<string>();
        updater.AskToInstall += (v, _) => asked.Add(v);
        await updater.Check(userInitiated: false);
        Assert.Equal(["3.6.1"], asked);
        Assert.Null(updater.Staging);
        Assert.Equal(0, platform.Downloads);
        Assert.IsType<Updater.State.Available>(updater.Current);
    }

    /// <summary>
    /// 錄音（R169.5）：錄音中不開始下載，錄完才下載；背景下載中開始錄音就停下來（不算失敗），錄完重新下載。
    /// 工作中（轉錄、整理）可以下載，但「準備好了」等工作結束才問；「重新開啟並更新」說要等
    /// </summary>
    [Fact]
    public async Task BackgroundUpdateWaitsForRecording()
    {
        var platform = SignedUpdates(out var publicKey, progress: [10, 50]);
        var events = new List<string>();
        var (recording, working) = (true, false);
        var updater = new Updater(platform, publicKey, AppSettings.InMemory(), () => recording || working, events.Add, () => recording) { Poll = TimeSpan.FromMilliseconds(20) };
        var ready = 0;
        updater.ReadyToRestart += (_, _) => ready++;
        await updater.Check(userInitiated: false);
        await Task.Delay(100);
        Assert.Equal(0, platform.Downloads);
        Assert.IsType<Updater.State.Available>(updater.Current);

        // 錄完了、開始下載；下載到一半又開始錄音
        platform.OnProgress = () => { if (platform.Downloads == 1) recording = true; };
        recording = false;
        await Until(() => platform.Downloads == 1 && recording);
        await Until(() => updater.Current is Updater.State.Available);
        Assert.True(platform.Deleted);
        Assert.DoesNotContain("failed", events);

        // 錄完：重新下載；這時在轉錄，準備好了先不問
        platform.OnProgress = null;
        working = true;
        recording = false;
        await updater.Staging!;
        Assert.Equal(2, platform.Downloads);
        Assert.IsType<Updater.State.Ready>(updater.Current);
        await Task.Delay(100);
        Assert.Equal(0, ready);
        Assert.Contains("結束後再重新開啟", await updater.RestartNow());
        Assert.False(platform.Applied);
        working = false;
        await Until(() => ready == 1);
        Assert.Null(await updater.RestartNow());
        Assert.True(platform.Applied);
    }

    /// <summary>
    /// 下載好的新版跟 Current 分開記（code review 2026-12-22）：之後檢查到更新的版本（先問、下載失敗）時，下載好的照樣結束時套用。
    /// 背景下載中手動檢查：改成使用者按的（主視窗看得到進度、結束前會問）
    /// </summary>
    [Fact]
    public async Task StagedUpdateSurvivesNewerVersion()
    {
        var gate = new TaskCompletionSource();
        var platform = SignedUpdates(out var publicKey, progress: [10], gate: gate.Task);
        var updater = new Updater(platform, publicKey, AppSettings.InMemory(), () => false, null, () => false) { Poll = TimeSpan.FromMilliseconds(20) };
        await updater.Check(userInitiated: false);
        await Until(() => updater.Current is Updater.State.Downloading);
        Assert.False(updater.DownloadInForeground);
        await updater.Check(userInitiated: true);
        Assert.True(updater.DownloadInForeground);
        gate.SetResult();
        await updater.Staging!;
        Assert.Equal("3.6.1", updater.StagedVersion);

        platform.Found = "3.6.2";
        platform.IsMetered = true;
        await updater.Check(userInitiated: false);
        Assert.Equal(new Updater.State.Available("3.6.2", "說明"), updater.Current);
        // 3.6.2 下載了但說明是 3.6.1 的：驗證不過，照樣是 3.6.1 準備好
        Assert.NotNull(await updater.Install("3.6.2"));
        Assert.Equal(new Updater.State.Ready("3.6.1", "說明"), updater.Current);
        updater.ApplyOnExit();
        Assert.True(platform.AppliedOnExit);
    }

    /// <summary>
    /// 下載更新的版本時 Velopack 清掉了下載好的那一版、新的又驗證不過：不再說「準備好了」，結束時也不套用（code review 2026-12-22）
    /// </summary>
    [Fact]
    public async Task StagedUpdateForgottenWhenPackageIsGone()
    {
        var platform = SignedUpdates(out var publicKey, progress: [10]);
        var settings = AppSettings.InMemory();
        var updater = new Updater(platform, publicKey, settings, () => false, null, () => false) { Poll = TimeSpan.FromMilliseconds(20) };
        await updater.Check(userInitiated: false);
        await updater.Staging!;
        Assert.Equal("3.6.1", updater.StagedVersion);
        platform.Found = "3.6.2";
        platform.OnProgress = () => platform.Present.Remove("3.6.1");
        Assert.NotNull(await updater.Install("3.6.2"));
        Assert.Null(updater.StagedVersion);
        Assert.IsType<Updater.State.Failed>(updater.Current);
        updater.ApplyOnExit();
        Assert.False(platform.AppliedOnExit);
        Assert.Null(settings.String("updateStagedVersion"));
    }

    /// <summary>
    /// 當機、強制結束後下次打開（Velopack 啟動時不自動套用）：驗證過的那一版找回來，結束時套用；更新檔不在了就忘掉
    /// </summary>
    [Fact]
    public async Task StagedUpdateRestoredAfterCrash()
    {
        var platform = SignedUpdates(out var publicKey);
        var settings = AppSettings.InMemory();
        var first = new Updater(platform, publicKey, settings, () => false, null, () => false) { Poll = TimeSpan.FromMilliseconds(20) };
        await first.Check(userInitiated: false);
        await first.Staging!;

        var next = new Updater(platform, publicKey, settings, () => false, null, () => false);
        next.Restore();
        Assert.Equal(new Updater.State.Ready("3.6.1", null), next.Current);
        next.ApplyOnExit();
        Assert.True(platform.AppliedOnExit);

        platform.Present.Clear();
        var gone = new Updater(platform, publicKey, settings, () => false, null, () => false);
        gone.Restore();
        Assert.Null(gone.StagedVersion);
        Assert.IsType<Updater.State.Idle>(gone.Current);
        Assert.Null(settings.String("updateStagedVersion"));
    }

    /// <summary>背景下載中手動檢查（改成使用者按的）：之後開始錄音也不停下來，下載好馬上問（code review 2026-12-22）</summary>
    [Fact]
    public async Task PromotedDownloadIsNotPausedByRecording()
    {
        var gate = new TaskCompletionSource();
        var recording = false;
        var platform = SignedUpdates(out var publicKey, progress: [10], gate: gate.Task);
        var updater = new Updater(platform, publicKey, AppSettings.InMemory(), () => false, null, () => recording) { Poll = TimeSpan.FromMilliseconds(20) };
        var offered = 0;
        updater.ReadyToRestart += (_, _) => offered++;
        await updater.Check(userInitiated: false);
        await Until(() => updater.Current is Updater.State.Downloading);
        await updater.Check(userInitiated: true);
        recording = true;
        gate.SetResult();
        await updater.Staging!;
        Assert.Equal("3.6.1", updater.StagedVersion);
        await Until(() => offered == 1);
    }

    /// <summary>
    /// 等錄音結束的期間又檢查到更新的版本：錄完下載新的那一版；背景下載中結束拾音：下次打開就再檢查（code review 2026-12-22）
    /// </summary>
    [Fact]
    public async Task BackgroundWaitTakesNewestVersionAndRetriesAfterQuit()
    {
        var recording = true;
        var platform = SignedUpdates(out var publicKey);
        var settings = AppSettings.InMemory();
        var updater = new Updater(platform, publicKey, settings, () => false, null, () => recording) { Poll = TimeSpan.FromMilliseconds(20) };
        platform.Found = "3.6.0.5";
        await updater.Check(userInitiated: false);
        var waiting = updater.Staging!;
        platform.Found = "3.6.1";
        await updater.Check(userInitiated: false);
        Assert.Equal(new Updater.State.Available("3.6.1", "說明"), updater.Current);

        // 還在等錄音時結束：下次打開不用等 24 小時
        updater.ApplyOnExit();
        Assert.False(platform.AppliedOnExit);
        Assert.True(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - settings.Double("updateLastChecked")!.Value >= 24 * 3600 - 5);

        recording = false;
        await waiting;
        Assert.Equal("3.6.1", updater.StagedVersion);
        Assert.Equal(1, platform.Downloads);
    }

    /// <summary>手動檢查開始的下載，好的時候正在錄音、轉錄：等忙完才問「準備好了」，不在會議中跳出來（code review 2026-12-22）</summary>
    [Fact]
    public async Task ManualDownloadWaitsUntilNotBusyToAsk()
    {
        var busy = false;
        var gate = new TaskCompletionSource();
        var platform = SignedUpdates(out var publicKey, progress: [10], gate: gate.Task);
        var updater = new Updater(platform, publicKey, AppSettings.InMemory(), () => busy, null, () => false) { Poll = TimeSpan.FromMilliseconds(20) };
        var offered = 0;
        updater.ReadyToRestart += (_, _) => offered++;
        await updater.Check(userInitiated: true);
        await Until(() => updater.Current is Updater.State.Downloading);
        busy = true;
        gate.SetResult();
        await updater.Staging!;
        Assert.Equal("3.6.1", updater.StagedVersion);
        await Task.Delay(200);
        Assert.Equal(0, offered);
        busy = false;
        await Until(() => offered == 1);
    }

    /// <summary>
    /// 關機、登出、當機時沒套用成（Windows 不會經過「結束拾音」）：下次打開、主視窗出來前先套用並重開；
    /// 同一版只試一次，套用失敗、重開還是舊版的話照舊結束時套用（code review 2026-12-22）
    /// </summary>
    [Fact]
    public async Task LeftoverUpdateAppliedAtStartupOnce()
    {
        var platform = SignedUpdates(out var publicKey);
        var settings = AppSettings.InMemory();
        var first = new Updater(platform, publicKey, settings, () => false, null, () => false) { Poll = TimeSpan.FromMilliseconds(20) };
        Assert.False(first.ApplyLeftoverAtStartup());
        await first.Check(userInitiated: false);
        await first.Staging!;

        var next = new Updater(platform, publicKey, settings, () => false, null, () => false);
        Assert.True(next.ApplyLeftoverAtStartup());
        Assert.True(platform.Applied);

        var again = new Updater(platform, publicKey, settings, () => false, null, () => false);
        Assert.False(again.ApplyLeftoverAtStartup());
        again.Restore();
        Assert.Equal("3.6.1", again.StagedVersion);
        again.ApplyOnExit();
        Assert.True(platform.AppliedOnExit);
    }

    /// <summary>
    /// 同一版不問兩次：還在等忙完的詢問被手動檢查的詢問取代；「重新開啟並更新」時更新檔被清掉了要說（code review 2026-12-22）
    /// </summary>
    [Fact]
    public async Task ReadyOfferedOnceAndMissingPackageReported()
    {
        var busy = true;
        var platform = SignedUpdates(out var publicKey);
        var updater = new Updater(platform, publicKey, AppSettings.InMemory(), () => busy, null, () => false) { Poll = TimeSpan.FromMilliseconds(20) };
        var offered = 0;
        updater.ReadyToRestart += (_, _) => offered++;
        await updater.Check(userInitiated: false);
        await updater.Staging!;
        await Task.Delay(100);
        Assert.Equal(0, offered);
        // 手動檢查（已經準備好）：馬上問一次
        await updater.Check(userInitiated: true);
        await Until(() => offered == 1);
        busy = false;
        await Task.Delay(200);
        Assert.Equal(1, offered);

        platform.Present.Clear();
        Assert.NotNull(await updater.RestartNow());
        Assert.False(platform.Applied);
        Assert.Null(updater.StagedVersion);
    }

    /// <summary>背景下載中按「下載並更新」：接手這次下載（看得到進度），下載好就重新開啟（code review 2026-12-22）</summary>
    [Fact]
    public async Task InstallTakesOverBackgroundDownload()
    {
        var gate = new TaskCompletionSource();
        var platform = SignedUpdates(out var publicKey, progress: [10], gate: gate.Task);
        var updater = new Updater(platform, publicKey, AppSettings.InMemory(), () => false, null, () => false) { Poll = TimeSpan.FromMilliseconds(20) };
        await updater.Check(userInitiated: false);
        await Until(() => updater.Current is Updater.State.Downloading);
        Assert.Null(await updater.Install("3.6.1"));
        Assert.True(updater.DownloadInForeground);
        Assert.False(platform.Applied);
        gate.SetResult();
        await updater.Staging!;
        Assert.True(platform.Applied);
        Assert.Equal(1, platform.Downloads);
    }

    /// <summary>手動檢查等網路的期間自動檢查開始了背景下載：不再下載一次，改成使用者按的（看得到進度；code review 2026-12-22）</summary>
    [Fact]
    public async Task ManualCheckJoinsDownloadStartedDuringCheck()
    {
        var download = new TaskCompletionSource();
        var platform = SignedUpdates(out var publicKey, progress: [10], gate: download.Task);
        var auto = new TaskCompletionSource();
        var manual = new TaskCompletionSource();
        platform.CheckGates.Enqueue(auto.Task);
        platform.CheckGates.Enqueue(manual.Task);
        var updater = new Updater(platform, publicKey, AppSettings.InMemory(), () => false, null, () => false) { Poll = TimeSpan.FromMilliseconds(20) };
        var a = updater.Check(userInitiated: false);
        var m = updater.Check(userInitiated: true);
        auto.SetResult();
        await a;
        await Until(() => updater.Current is Updater.State.Downloading);
        Assert.False(updater.DownloadInForeground);
        manual.SetResult();
        await m;
        Assert.True(updater.DownloadInForeground);
        Assert.IsType<Updater.State.Downloading>(updater.Current);
        download.SetResult();
        await updater.Staging!;
        Assert.Equal(1, platform.Downloads);
    }

    /// <summary>
    /// 主視窗收著、打開時已經在錄音、轉錄：「準備好了」先不問，等不忙了再問；手動檢查的照樣馬上問（R169.2，code review 2026-12-22）
    /// </summary>
    [Fact]
    public async Task ReadyPromptHeldWhileBusy()
    {
        var busy = false;
        var platform = SignedUpdates(out var publicKey);
        var updater = new Updater(platform, publicKey, AppSettings.InMemory(), () => busy, null, () => false) { Poll = TimeSpan.FromMilliseconds(20) };
        var offered = 0;
        updater.ReadyToRestart += (_, _) => offered++;
        await updater.Check(userInitiated: false);
        await updater.Staging!;
        await Until(() => offered == 1);
        busy = true;
        Assert.True(updater.HoldReadyPrompt);
        updater.OfferWhenIdle("3.6.1");
        await Task.Delay(150);
        Assert.Equal(1, offered);
        busy = false;
        await Until(() => offered == 2);
        Assert.False(updater.HoldReadyPrompt);

        busy = true;
        await updater.Check(userInitiated: true);
        await Until(() => offered == 3);
        Assert.False(updater.HoldReadyPrompt);
    }

    /// <summary>結束時已經交給 Velopack 套用、馬上又打開：啟動時不再套用一次（第十三次 code review）</summary>
    [Fact]
    public async Task ReopenAfterExitApplyDoesNotApplyAgain()
    {
        var platform = SignedUpdates(out var publicKey);
        var settings = AppSettings.InMemory();
        var first = new Updater(platform, publicKey, settings, () => false, null, () => false) { Poll = TimeSpan.FromMilliseconds(20) };
        await first.Check(userInitiated: false);
        await first.Staging!;
        first.ApplyOnExit();
        Assert.True(platform.AppliedOnExit);

        var reopened = new Updater(platform, publicKey, settings, () => false, null, () => false);
        Assert.False(reopened.ApplyLeftoverAtStartup());
        Assert.False(platform.Applied);
    }

    /// <summary>檢查逾時（HttpClient 丟 TaskCanceledException）：算檢查失敗，不停在「正在檢查」（第十四次 code review）</summary>
    [Fact]
    public async Task CheckTimeoutIsAFailure()
    {
        var platform = SignedUpdates(out var publicKey);
        platform.CheckError = new TaskCanceledException("timeout");
        var updater = new Updater(platform, publicKey, AppSettings.InMemory(), () => false, null, () => false);
        await updater.Check(userInitiated: false);
        Assert.IsType<Updater.State.Failed>(updater.Current);
    }

    /// <summary>
    /// 等錄音結束的背景下載：錄完時換成計量付費連線就不下載、改成先問；檢查決定先問了，迴圈也不再自己下載（R169.4，第十九次 code review）
    /// </summary>
    [Fact]
    public async Task BackgroundWaitAsksWhenNetworkBecomesMetered()
    {
        var recording = true;
        var platform = SignedUpdates(out var publicKey);
        var updater = new Updater(platform, publicKey, AppSettings.InMemory(), () => recording, null, () => recording) { Poll = TimeSpan.FromMilliseconds(20) };
        var asked = new List<string>();
        updater.AskToInstall += (v, _) => asked.Add(v);
        await updater.Check(userInitiated: false);
        Assert.IsType<Updater.State.Available>(updater.Current);
        platform.IsMetered = true;
        recording = false;
        await updater.Staging!;
        Assert.Equal(["3.6.1"], asked);
        Assert.Equal(0, platform.Downloads);

        // 錄音中手動檢查（先問）：背景的迴圈停掉，錄完不自己下載
        recording = true;
        platform.IsMetered = false;
        var second = new Updater(platform, publicKey, AppSettings.InMemory(), () => recording, null, () => recording) { Poll = TimeSpan.FromMilliseconds(20) };
        await second.Check(userInitiated: false);
        var loop = second.Staging!;
        await second.Check(userInitiated: true);
        recording = false;
        await loop;
        Assert.Equal(0, platform.Downloads);

        // 一開始就是計量付費連線、錄音中自動檢查：錄音中不問（不在會議中跳出來），錄完才問，也不下載（第二十一次 code review）
        recording = true;
        platform.IsMetered = true;
        var third = new Updater(platform, publicKey, AppSettings.InMemory(), () => recording, null, () => recording) { Poll = TimeSpan.FromMilliseconds(20) };
        var thirdAsked = new List<string>();
        third.AskToInstall += (v, _) => thirdAsked.Add(v);
        await third.Check(userInitiated: false);
        await Task.Delay(100);
        Assert.Empty(thirdAsked);
        recording = false;
        await third.Staging!;
        Assert.Equal(["3.6.1"], thirdAsked);
        Assert.Equal(0, platform.Downloads);
    }

    static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    /// <summary>更新失敗的原因（R149.4）：鍵同 Mac 的 UsageStats.UpdateFailure（Mac 的 testUpdateFailureReason）</summary>
    [Fact]
    public void UpdateFailureKeys()
    {
        Assert.Equal("failedBusy", Updater.FailureKey(new UpdateException("x", UpdateFailure.Busy)));
        Assert.Equal("failedDownload", Updater.FailureKey(new UpdateException("x", UpdateFailure.Download)));
        Assert.Equal("failedSignature", Updater.FailureKey(new UpdateException("x", UpdateFailure.Signature)));
        Assert.Equal("failedOther", Updater.FailureKey(new UpdateException("x")));
        Assert.Equal("failedDownload", Updater.FailureKey(new HttpRequestException("x")));
        Assert.Equal("failedOther", Updater.FailureKey(new UnauthorizedAccessException()));
    }

    // MARK: 提問、回報問題

    [Fact]
    public async Task AskMeetingAndAllMeetings()
    {
        var bodies = new List<JsonNode>();
        server.Handle = async c =>
        {
            using var reader = new StreamReader(c.Request.InputStream);
            var body = JsonNode.Parse(await reader.ReadToEndAsync())!;
            lock (bodies) bodies.Add(body);
            var tool = body["tool_choice"]!["name"]!.GetValue<string>();
            var input = tool == "save_search_keywords"
                ? JsonNode.Parse("""{"keywords":["預算"," x "]}""")
                : body["tools"]![0]!["input_schema"]!.ToJsonString().Contains("meetingId")
                    ? JsonNode.Parse("""{"answer":"下週決定","found":true,"citations":[{"meetingId":1,"time":"00:01","quote":"預算"},{"meetingId":99,"time":"00:02","quote":"x"}]}""")
                    : JsonNode.Parse("""{"answer":"要省錢","found":true,"citations":[{"time":"00:01","quote":"預算"}]}""");
            var bytes = Encoding.UTF8.GetBytes(new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["name"] = tool, ["input"] = input }) }.ToJsonString());
            await c.Response.OutputStream.WriteAsync(bytes);
            c.Response.Close();
        };
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "anthropic" });
        var id = db.InsertMeeting(new Meeting { Title = "預算會議", MeetingDate = DateText.String(DateOnly.FromDateTime(DateTime.Now)) }, null).Id!.Value;
        db.SaveTranscript(id, [new Segment { MeetingId = id, Start = 1, End = 2, Text = "我們要討論預算", Speaker = 1 }], 2, 1);
        var ask = new AskService(db, settings, Llm());
        var record = await ask.AskMeeting(id, "  結論是？ ", default);
        Assert.Equal("結論是？", record.Question);
        Assert.Equal("要省錢", AskPrompt.Answer.Decode(record.Answer)!.Text);
        Assert.Single(db.Questions(id));
        // 問到哪一步（R133.2、M§107）：先想要找什麼，再用這些詞找到幾場
        var phases = new List<AskPhase>();
        var all = await ask.AskAll("預算怎麼決定", AskScope.Recent, null, default, phases.Add);
        Assert.IsType<AskPhase.Keywords>(phases[0]);
        var answering = Assert.IsType<AskPhase.Answering>(phases[1]);
        Assert.Equal(["預算"], answering.Words);
        Assert.Equal(1, answering.Count);
        var answer = AskPrompt.Answer.Decode(all.Answer)!;
        Assert.Equal(["預算"], answer.Keywords!);
        Assert.Equal([id], answer.MeetingIds!);
        // 不在這幾場會議裡的出處拿掉
        Assert.DoesNotContain(answer.Citations, c => c.MeetingId == 99);
        Assert.Equal("recent", all.Scope);
        Assert.Null(answer.Folder);
        // 範圍是「目前的資料夾」：回答記下是哪個資料夾（重新回答用原本的，2026-12-15 code review）
        var folder = db.CreateFolder("專案 A");
        db.SetFolder([id], folder);
        var inFolder = await ask.AskAll("預算怎麼決定", AskScope.Folder, folder, default);
        Assert.Equal("folder", inFolder.Scope);
        Assert.Equal(folder, AskPrompt.Answer.Decode(inFolder.Answer)!.Folder);
        Assert.Equal([id], AskPrompt.Answer.Decode(inFolder.Answer)!.MeetingIds!);
        Assert.Null(ask.UnavailableReason);
        Assert.NotNull(new AskService(db, AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" }), Llm()).UnavailableReason);
    }

    /// <summary>在紀錄、標題改字之後建議一起改逐字稿（R163、M§137）：就地改一條紀錄、改標題（重新命名也走 UpdateInfo）都會出建議；
    /// 逐字稿找不到、整句改寫時不出；ClearTermFix 收起來</summary>
    [Fact]
    public void EditingNotesOrTitleOffersTranscriptFix()
    {
        var controller = Controller(AppSettings.InMemory(), out _);
        var id = db.InsertMeeting(new Meeting { SourceFilename = "週會", Title = "Lumio 進度週會", MeetingDate = "2026-12-15", Source = "import" }, null).Id!.Value;
        db.SaveTranscript(id, [new Segment { MeetingId = id, End = 2, Text = "李佳欣你可以嗎", Speaker = 1 },
                               new Segment { MeetingId = id, Start = 2, End = 4, Text = "我們看一下 Lumio 的進度", Speaker = 1 }], 4, 1);
        // 存紀錄時會議標題換成紀錄給的標題（使用者沒鎖住時），所以兩邊一樣
        db.SaveNotes(id, new MeetingNotes { Title = "Lumio 進度週會", Summary = [new("請李佳欣寫還原步驟")] }, "claude", "整理", NotesSource.Generated);

        EditItem(controller, id, NoteItemRef.Summary(0), "請李嘉欣寫還原步驟");
        Assert.Equal(new TermFixOffer(id, new TermFix.Offer("李佳欣", "李嘉欣", 1)), controller.TermFix);

        controller.UpdateInfo(id, "Lumeo 進度週會", "2026-12-15", "");
        Assert.Equal(new TermFixOffer(id, new TermFix.Offer("Lumio", "Lumeo", 1)), controller.TermFix);
        controller.ClearTermFix();
        Assert.Null(controller.TermFix);

        // 改回逐字稿沒有的寫法（「李嘉欣」不在逐字稿）：不出建議
        EditItem(controller, id, NoteItemRef.Summary(0), "請李佳欣寫還原步驟");
        Assert.Null(controller.TermFix);
        // 再出一次建議，然後整句改寫：不出建議，上一個也清掉
        EditItem(controller, id, NoteItemRef.Summary(0), "請李嘉欣寫還原步驟");
        Assert.NotNull(controller.TermFix);
        EditItem(controller, id, NoteItemRef.Summary(0), "下週再說");
        Assert.Null(controller.TermFix);

        // 還沒有標題（畫面上是檔名）：第一次取名不是換掉一個詞，不提示
        var untitled = db.InsertMeeting(new Meeting { SourceFilename = "Zoom 0115.m4a", MeetingDate = "2026-12-15", Source = "import" }, null).Id!.Value;
        db.SaveTranscript(untitled, [new Segment { MeetingId = untitled, End = 2, Text = "0115 那天的會", Speaker = 1 }], 2, 1);
        controller.UpdateInfo(untitled, "Zoom 週會", "2026-12-15", "");
        Assert.Null(controller.TermFix);
    }

    /// <summary>
    /// 提問邊產生邊顯示（R161、M§136.4、design-windows §11.83）：Anthropic 的 event-stream 一小段一小段交給 AskRun.Partial、最後存成一題（含 AI 的建議）；
    /// 停止時存到目前為止的、標 stopped；重新回答換掉同一題（同一個 id，位置不變），追問只帶那一題前面的
    /// </summary>
    [Fact]
    public async Task AskStreamsStopsAndReplaces()
    {
        const string full = """{"answer":"小王負責寄信，下週三前寄出。","points":[{"text":"小王寫範本","sources":[1]}],"suggestions":["可以先問小王語氣"],"found":true,"citations":[{"time":"00:03","quote":"我來寫"}]}""";
        var delay = 20;
        var bodies = new List<JsonNode>();
        server.Handle = async c =>
        {
            using (var reader = new StreamReader(c.Request.InputStream)) lock (bodies) bodies.Add(JsonNode.Parse(reader.ReadToEnd())!);
            c.Response.ContentType = "text/event-stream";
            c.Response.SendChunked = true;
            async Task Send(string data)
            {
                var bytes = Encoding.UTF8.GetBytes("data: " + data + "\n\n");
                await c.Response.OutputStream.WriteAsync(bytes);
                await c.Response.OutputStream.FlushAsync();
                await Task.Delay(delay);
            }
            try
            {
                await Send("""{"type":"content_block_start","index":0,"content_block":{"type":"tool_use","name":"save_answer","input":{}}}""");
                for (var i = 0; i < full.Length; i += 6)
                    await Send(new JsonObject { ["type"] = "content_block_delta", ["index"] = 0,
                        ["delta"] = new JsonObject { ["type"] = "input_json_delta", ["partial_json"] = full[i..Math.Min(full.Length, i + 6)] } }.ToJsonString());
                await Send("""{"type":"message_delta","delta":{"stop_reason":"tool_use"}}""");
            }
            catch (Exception e) when (e is IOException or System.Net.HttpListenerException or ObjectDisposedException) { }   // 停止時 app 先斷線
            try { c.Response.Close(); } catch (Exception e) when (e is System.Net.HttpListenerException or ObjectDisposedException) { }
        };
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "anthropic" });
        var id = db.InsertMeeting(new Meeting { SourceFilename = "週會", MeetingDate = "2026-12-15", Source = "import" }, null).Id!.Value;
        var ask = new AskService(db, settings, Llm());

        // 1. 出字、存成一題
        var drafts = new List<AskPrompt.Answer>();
        var first = await ask.AskMeeting(id, "誰寄信？", default, new AskRun { Question = "誰寄信？", Partial = a => { lock (drafts) drafts.Add(a); } });
        Assert.True((bool)bodies[^1]["stream"]!);
        lock (drafts) Assert.NotEmpty(drafts);
        var saved = AskPrompt.Answer.Decode(first.Answer)!;
        Assert.Equal(["可以先問小王語氣"], saved.Suggestions!);
        Assert.Equal(["00:03"], saved.Citations.Select(c => c.Time));
        Assert.False(saved.Stopped);

        // 2. 停止：存到目前為止的、標 stopped
        delay = 120;
        var source = new CancellationTokenSource();
        var run = new AskRun { Question = "第二題", Partial = _ => { } };
        var task = ask.AskMeeting(id, "第二題", source.Token, run);
        for (var i = 0; i < 60 && run.Draft is not { Text.Length: > 0 }; i++) await Task.Delay(100);
        Assert.NotNull(run.Draft);
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        var stopped = ask.SaveStopped(run)!;
        Assert.True(AskPrompt.Answer.Decode(stopped.Answer)!.Stopped);
        Assert.Equal(["誰寄信？", "第二題"], db.Questions(id).Select(q => q.Question));

        // 3. 重新回答第一題：換掉同一題，追問只帶那一題前面的（第一題前面沒有）
        delay = 1;
        var again = await ask.AskMeeting(id, "誰寄信？", default, new AskRun { Question = "誰寄信？", Replacing = first.Id, Partial = _ => { } });
        Assert.Equal(first.Id, again.Id);
        Assert.Equal([first.Id, stopped.Id], db.Questions(id).Select(q => q.Id));
        Assert.DoesNotContain("第二題", bodies[^1]["messages"]![0]!["content"]!.GetValue<string>());
        Assert.False(AskPrompt.Answer.Decode(db.Question(first.Id!.Value)!.Answer)!.Stopped);

        // 3b. 重新回答到一半停止：原本的回答留著，寫到一半的不存（R161.5）
        var original = db.Question(first.Id!.Value)!.Answer;
        delay = 120;
        var reSource = new CancellationTokenSource();
        var reRun = new AskRun { Question = "誰寄信？", Replacing = first.Id, Partial = _ => { } };
        var reTask = ask.AskMeeting(id, "誰寄信？", reSource.Token, reRun);
        for (var i = 0; i < 60 && reRun.Draft is not { Text.Length: > 0 }; i++) await Task.Delay(100);
        Assert.NotNull(reRun.Draft);
        reSource.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reTask);
        Assert.Null(ask.SaveStopped(reRun));
        Assert.Equal(original, db.Question(first.Id!.Value)!.Answer);
        Assert.Equal([first.Id, stopped.Id], db.Questions(id).Select(q => q.Id));
        delay = 1;

        // 4. 刪除一題
        db.DeleteQuestion(stopped.Id!.Value);
        Assert.Equal([first.Id], db.Questions(id).Select(q => q.Id));

        // 5. 重新回答中那一題被刪掉（清除問答紀錄）：新加一題，回答不會不見
        db.DeleteQuestion(first.Id!.Value);
        var revived = await ask.AskMeeting(id, "誰寄信？", default, new AskRun { Question = "誰寄信？", Replacing = first.Id, Partial = _ => { } });
        Assert.Equal([revived.Id], db.Questions(id).Select(q => q.Id));
        Assert.NotEqual(first.Id, revived.Id);
    }

    /// <summary>
    /// 錄音中提問（R154、M§129.2）：送出時的即時逐字稿、存好的我的筆記、標記重點送到整理工具，system 是錄音中的版本；存成 scope live；
    /// 錄完之後在提問分頁追問，之前的問答包含錄音中問的
    /// </summary>
    [Fact]
    public async Task AskLiveUsesTheLiveTranscriptAndSavesLiveScope()
    {
        var bodies = new List<JsonNode>();
        server.Handle = async c =>
        {
            using var reader = new StreamReader(c.Request.InputStream);
            var body = JsonNode.Parse(await reader.ReadToEndAsync())!;
            lock (bodies) bodies.Add(body);
            var input = JsonNode.Parse("""{"answer":"決定下週上線","found":true,"points":[{"text":"下週上線","sources":[1]}],"citations":[{"time":"00:03","quote":"下週上線"},{"time":"不是時間","quote":"x"}]}""");
            var bytes = Encoding.UTF8.GetBytes(new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["name"] = "save_answer", ["input"] = input }) }.ToJsonString());
            await c.Response.OutputStream.WriteAsync(bytes);
            c.Response.Close();
        };
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "anthropic" });
        var id = db.InsertMeeting(new Meeting { SourceFilename = "錄音 2026-12-05 14:00", MeetingDate = "2026-12-05", Source = "recording",
                                                UserNotes = "[00:02] 預算再確認" }, null).Id!.Value;
        db.AddBookmark(id, 4);
        var ask = new AskService(db, settings, Llm());
        // 還在變的那一句不在 LiveLines 裡（Recorder 的 VolatileText），這裡只給定稿的句子；空的不送
        var record = await ask.AskLive(id, "  剛剛決定什麼？ ", [new Recorder.LiveLine(1, 2, "我們先看預算"), new Recorder.LiveLine(2.5, 3, " "),
            new Recorder.LiveLine(3, 5, "決定下週上線")], default);
        Assert.Equal(("剛剛決定什麼？", "live"), (record.Question, record.Scope));
        // 出處同單場的規則檢查：時間格式不對的拿掉
        var answer = AskPrompt.Answer.Decode(record.Answer)!;
        Assert.Equal(["00:03"], answer.Citations.Select(c => c.Time));
        Assert.True(db.Questions(id).Single().IsLive);
        static List<string> Strings(JsonNode? node) => node switch
        {
            JsonValue v when v.TryGetValue<string>(out var text) => [text],
            JsonObject o => [.. o.SelectMany(p => Strings(p.Value))],
            JsonArray a => [.. a.SelectMany(Strings)],
            _ => [],
        };
        var sent = string.Join("\n", Strings(bodies.Single()));
        Assert.Contains(AskPrompt.LiveSystem(MeetingLanguage.Zh), sent);
        Assert.Contains("即時逐字稿（[時間] 內容；會議進行中，還沒分說話者）：\n[00:01] 我們先看預算\n[00:03] 決定下週上線\n", sent);
        Assert.Contains("使用者筆記（[時間] 是做筆記時的錄音時間）：\n[00:02] 預算再確認", sent);
        Assert.Contains("重點標記：00:04", sent);
        Assert.DoesNotContain("會議紀錄（JSON）", sent);
        // 錄完之後在提問分頁追問：照原本的規則（最近 3 組），包含錄音中問的
        await ask.AskMeeting(id, "誰負責？", default);
        var followUp = string.Join("\n", Strings(bodies[1]));
        Assert.Contains("之前的問答（追問時參考）：\nQ：剛剛決定什麼？\nA：決定下週上線\n- 下週上線", followUp);
        Assert.Contains(AskPrompt.MeetingSystem(MeetingLanguage.Zh), followUp);
        Assert.Equal([true, false], db.Questions(id).Select(q => q.IsLive));
    }

    [Fact]
    public void PrioritizeTranscriptionMovesQueuedMeetingsAhead()
    {
        // 先轉錄這場（R122、M§96）：執行中的不動；選到的排到最前面、彼此照原本的先後；後按的更前面；已經在最前面時選單不出現
        var controller = Controller(AppSettings.InMemory(), out _);
        var notices = new List<string>();
        controller.Notice += notices.Add;
        var (a, b, c, d) = (Meet("A"), Meet("B"), Meet("C"), Meet("D"));
        long Meet(string title) => db.InsertMeeting(new Meeting { Title = title }, null).Id!.Value;
        foreach (var id in new[] { a, b, c, d }) db.Enqueue(id, JobKind.Transcribe);
        Assert.Equal(a, db.ClaimNext(JobLane.Transcribe)!.MeetingId);
        Assert.Equal([b, c, d], controller.TranscribeQueue());

        Assert.Equal([d], AppController.PrioritizeTargets([b, c, d], [d]));
        Assert.Empty(AppController.PrioritizeTargets([b, c, d], [b]));            // 已經是下一個
        Assert.Empty(AppController.PrioritizeTargets([b, c, d], [c, b]));         // 已經是最前面兩場
        Assert.Equal([c, d], AppController.PrioritizeTargets([b, c, d], [a, d, c]));   // 照隊伍的順序，執行中的不算
        Assert.Empty(AppController.PrioritizeTargets([b, c, d], [a]));

        controller.PrioritizeTranscription([d], announce: true);
        Assert.Equal([d, b, c], controller.TranscribeQueue());
        Assert.Equal("「D」排在下一個轉錄", notices[^1]);
        controller.PrioritizeTranscription([c, b], announce: true);
        Assert.Equal([b, c, d], controller.TranscribeQueue());
        Assert.Equal("這 2 場排到最前面，接著轉錄", notices[^1]);
        controller.PrioritizeTranscription([b], announce: true);              // 已經是下一個：不改、不提示
        Assert.Equal(2, notices.Count);

        // 新排的（重試、匯入）在最後；結束拾音時執行中的放回最前面，下次先轉它
        var e = Meet("E");
        db.Enqueue(e, JobKind.Transcribe);
        db.ReleaseRunning();
        Assert.Equal([a, b, c, d, e], controller.TranscribeQueue());
        Assert.Equal(a, db.ClaimNext(JobLane.Transcribe)!.MeetingId);
        Assert.Equal(b, db.ClaimNext(JobLane.Transcribe)!.MeetingId);
    }

    /// <summary>依回答修正進行中又送回答（M§31.2）：只有 revise 時可以接著排；還有別種工作（整理、壓縮…）時要擋（同 Mac）</summary>
    [Fact]
    public void ActiveJobsExceptRevise()
    {
        var id = db.InsertMeeting(new Meeting { Title = "週會" }, null).Id!.Value;
        Assert.False(db.HasActiveJobs(id));
        db.Enqueue(id, JobKind.Revise);
        Assert.True(db.HasActiveJobs(id));
        Assert.False(db.HasActiveJobs(id, except: JobKind.Revise));
        db.Enqueue(id, JobKind.Summarize);
        Assert.True(db.HasActiveJobs(id, except: JobKind.Revise));
    }

    [Fact]
    public void ProblemReportHasNoMeetingContent()
    {
        var id = db.InsertMeeting(new Meeting { Title = "機密的併購會議" }, null).Id!.Value;
        var job = db.Enqueue(id, JobKind.Summarize);
        db.ClaimNext(JobLane.Llm);
        db.Finish(job.Id!.Value, JobStatus.Failed, "逐字稿內容：機密", "LLMError.failed");
        var text = ProblemReport.Text(db, AppSettings.InMemory(), new ProblemReport.Environment("3.6.0", "12", "Windows 11 24H2（26100.2314）", "Snapdragon X", 16L << 30, "Adreno", "CPU"));
        Assert.Contains("- 拾音 3.6.0（build 12）", text);
        Assert.Contains("summarize：LLMError.failed", text);
        Assert.Contains("記憶體 16 GB", text);
        Assert.DoesNotContain("機密", text);
        Assert.DoesNotContain("企業伺服器", text);
        Assert.StartsWith("https://github.com/juinwei7/Shiyin/issues/new?title=&body=", ProblemReport.Url(text));

        // 登入企業伺服器時：只寫有沒有連、伺服器的版本，不寫網址和帳號（R52.3）
        var account = new EnterpriseAccount("amy@example.com", "Amy", "範例公司", "breeze", true, "1.0.0");
        text = ProblemReport.Text(db, AppSettings.InMemory(), new ProblemReport.Environment("3.6.0", "12", "Windows", "CPU", 16L << 30, "GPU", "CPU"), account, true);
        Assert.Contains("- 企業伺服器：已登入（伺服器 1.0.0）", text);
        Assert.Contains("- 轉錄：Breeze ASR 25；", text);
        var server = AppSettings.InMemory(new Dictionary<string, string> { ["transcriptionEngine"] = "server" });
        text = ProblemReport.Text(db, server, new ProblemReport.Environment("3.6.0", "12", "Windows", "CPU", 16L << 30, "GPU", "CPU"), account, true);
        Assert.Contains("- 轉錄：企業伺服器；", text);
        Assert.DoesNotContain("amy@example.com", text);
        Assert.DoesNotContain("範例公司", text);
        text = ProblemReport.Text(db, AppSettings.InMemory(), new ProblemReport.Environment("3.6.0", "12", "Windows", "CPU", 16L << 30, "GPU", "CPU"), account with { ServerVersion = null }, false);
        Assert.Contains("- 企業伺服器：登入已失效（伺服器 ?）", text);
    }
}
